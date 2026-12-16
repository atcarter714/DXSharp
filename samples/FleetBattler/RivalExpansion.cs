using System.Numerics;
using System.Runtime.InteropServices;
using FleetBattler.Orbits;

namespace FleetBattler;

// A belt organization's claim ship in flight to a world it wants: launched at Launch on the conic that leaves Start
// (relative to Center, km) at Velocity (km/s), arriving at Arrive (seconds since J2000).
internal readonly record struct ClaimVoyage( int Org, int Body, double Launch, double Arrive, Vector3d Start, Vector3d Velocity, int Center );

// The belt organizations race Sol for the solar system (the "expansion" row and each charter's prospects in
// Content/organizations.json). From a set campaign week an organization with energy to spare sends a claim ship to the
// first free world on its list; the ship flies a real transfer arc, and on arrival the world becomes its outpost unless
// Sol got there first with a colony, works or warships. An outpost feeds its owner's week and keeps Sol from settling or
// building there until Sol buys it out or holds it with warships for weeks on end. Runs in true-scale Sol, with freight.
internal sealed partial class FleetSimulation {
    private readonly List<ClaimVoyage> _claimVoyages = new( );
    internal ReadOnlySpan<ClaimVoyage> ClaimVoyages => CollectionsMarshal.AsSpan( _claimVoyages );
    internal static ExpansionTable Expansion => Belt.Expansion;
    internal bool ExpansionActive => FreightActive && Expansion.MaxOutposts > 0;
    // Flight times for a claim ship, as fractions of the Hohmann time: shorter than a hauler's schedule, since an
    // organization racing for a world pays for speed.
    private static ReadOnlySpan<double> ClaimFactors => [0.35, 0.45, 0.6, 0.75, 0.9, 1.0];

    internal int ClaimsSent => _orgs.ClaimsSent;
    internal int OutpostsFounded => _orgs.Founded;
    internal int ClaimsRebuffed => _orgs.Rebuffed;
    internal int OutpostsBoughtOut => _orgs.BoughtOut;
    internal int OutpostsTaken => _orgs.Taken;
    // The last claim ship sent, outpost founded, ship turned back and outpost taken or bought: organization and body.
    internal (int Org, int Body) LastClaimSent { get; private set; } = (-1, -1);
    internal (int Org, int Body) LastFounded { get; private set; } = (-1, -1);
    internal (int Org, int Body) LastRebuffed { get; private set; } = (-1, -1);
    internal (int Org, int Body) LastTaken { get; private set; } = (-1, -1);

    // The organization holding body as an outpost, or -1.
    internal int OutpostOwner( int body ) {
        if ( !ExpansionActive || (uint)body >= 64 ) return -1;
        for ( int org = 0; org < OrganizationCount; ++org )
            if ( ((Orgs.Outposts[org] >> body) & 1) != 0 ) return org;
        return -1;
    }

    internal const int CharterIncome = 3;
    internal bool SharedOutpost( int body ) => OutpostOwner( body ) >= 0 && (_orgs.LicensedOutposts & (1ul << body)) != 0;

    internal bool CharterOutpost( int body ) {
        int org = OutpostOwner( body );
        if ( org < 0 || SharedOutpost( body ) || Orgs.Standing[org] < Expansion.BuyoutStanding ) return false;
        _orgs.LicensedOutposts |= 1ul << body;
        return true;
    }

    private void CollectCharterIncome( ) {
        for ( int org = 0; org < OrganizationCount; ++org ) {
            int royalty = BitOperations.PopCount( _orgs.LicensedOutposts & _orgs.Outposts[org] ) * CharterIncome;
            int transfer = Math.Min( royalty, Math.Min( _orgs.Energy[org], Math.Max( 0, ResourceCapacity.Energy - Energy ) ) );
            _orgs.Energy[org] -= transfer;
            Energy += transfer;
        }
    }

    internal int OutpostCount( int org ) => BitOperations.PopCount( Orgs.Outposts[org] );
    internal ulong OutpostsOf( int org ) => ExpansionActive ? Orgs.Outposts[org] : 0;
    // The body org's claim ship is bound for, or -1.
    internal int ClaimShipBound( int org ) => Orgs.ClaimShip[org];
    // Campaign weeks in a row Sol's warships have held an outpost body.
    internal int SiegeWeeks( int body ) => (uint)body < 64 ? Orgs.Siege[body] : 0;

    // Whether Sol already holds body: people there, works ordered or standing there, or warships parked in its orbit.
    internal bool SolHolds( int body ) {
        if ( _population[body] > 0 || OccupiedSlots( body, SiteLayer.Surface ) + OccupiedSlots( body, SiteLayer.Orbit ) > 0 ) return true;
        var (_, guard) = PortWatch( body );
        return guard - PlatformGuard( body ) > 0;
    }

    // The first world on org's list that nobody holds, nobody's claim ship is bound for and Sol has not taken, or -1.
    internal int NextProspect( int org ) {
        foreach ( int body in Belt.Charters[org].Prospects ) {
            if ( OutpostOwner( body ) >= 0 || SolHolds( body ) ) continue;
            if ( Orgs.ClaimShip[0] == body || Orgs.ClaimShip[1] == body ) continue;
            return body;
        }
        return -1;
    }

    // Whether org can send a claim ship this week.
    private bool CanExpand( int org ) {
        var table = Expansion;
        return ExpansionActive && _orgs.Week >= table.StartWeek && _orgs.ClaimShip[org] < 0 && OutpostCount( org ) < table.MaxOutposts &&
            _orgs.Energy[org] >= table.ClaimCost + table.ReserveEnergy && NextProspect( org ) >= 0;
    }

    // Sends org's claim ship to its next prospect from its home; false when no transfer arc solves.
    private bool SendClaimShip( int org ) {
        int body = NextProspect( org );
        if ( body < 0 ) return false;
        double now = SolNow;
        var arc = CheapestArc( Belt.Charters[org].Home, body, now, ClaimFactors );
        if ( double.IsInfinity( arc.Cost ) ) return false;
        _orgs.Energy[org] -= Expansion.ClaimCost;
        _orgs.ClaimShip[org] = body;
        ++_orgs.ClaimsSent;
        LastClaimSent = (org, body);
        _claimVoyages.Add( new( org, body, now, arc.Arrive, arc.Start, arc.Velocity, arc.Center ) );
        return true;
    }

    internal WorldPoint? ClaimPosition( in ClaimVoyage voyage, double t ) =>
        ClaimState( voyage, t )?.Position;

    internal (WorldPoint Position, Vector3d Velocity)? ClaimState( in ClaimVoyage voyage, double t ) =>
        ArcState( voyage.Launch, voyage.Arrive, voyage.Start, voyage.Velocity, voyage.Center, t );

    // Daily: claim ships that have arrived found their outposts, or turn back where Sol got there first.
    private void AdvanceExpansion( double now ) {
        if ( !ExpansionActive ) return;
        for ( int i = 0; i < _claimVoyages.Count; ) {
            var voyage = _claimVoyages[i];
            if ( voyage.Arrive > now ) { ++i; continue; }
            _claimVoyages.RemoveAt( i );
            _orgs.ClaimShip[voyage.Org] = -1;
            if ( SolHolds( voyage.Body ) || OutpostOwner( voyage.Body ) >= 0 ) {
                ++_orgs.Rebuffed;
                LastRebuffed = (voyage.Org, voyage.Body);
                continue;
            }
            _orgs.Outposts[voyage.Org] |= 1ul << voyage.Body;
            _orgs.Siege[voyage.Body] = 0;
            ++_orgs.Founded;
            LastFounded = (voyage.Org, voyage.Body);
        }
    }

    // Weekly: Sol's warships holding an outpost body with more than its guard wear it down; after seizeWeeks in a row
    // the outpost is Sol's to build on, and its owner holds it against the player.
    private void SiegeOutposts( ) {
        if ( !ExpansionActive ) return;
        var table = Expansion;
        for ( int org = 0; org < OrganizationCount; ++org ) {
            ulong held = _orgs.Outposts[org];
            while ( held != 0 ) {
                int body = BitOperations.TrailingZeroCount( held );
                held &= held - 1;
                if ( SharedOutpost( body ) ) { _orgs.Siege[body] = 0; continue; }
                var (_, guard) = PortWatch( body );
                if ( guard - PlatformGuard( body ) <= table.OutpostGuard ) { _orgs.Siege[body] = 0; continue; }
                if ( ++_orgs.Siege[body] < table.SeizeWeeks ) continue;
                _orgs.Outposts[org] &= ~(1ul << body);
                _orgs.Siege[body] = 0;
                _orgs.Standing[org] = Math.Max( 0, _orgs.Standing[org] - table.SeizeLoss );
                _orgs.Pact[org] = false;
                ++_orgs.Taken;
                LastTaken = (org, body);
            }
        }
    }

    // Why Sol cannot buy out the outpost on body now, or null.
    internal string? BuyoutBlock( int body ) {
        int org = OutpostOwner( body );
        if ( org < 0 ) return "NO OUTPOST THERE";
        if ( Orgs.Standing[org] < Expansion.BuyoutStanding ) return $"NEEDS {Expansion.BuyoutStanding} STANDING";
        return Energy < Expansion.BuyoutCost ? "NOT ENOUGH ENERGY" : null;
    }

    // Pays the owner to give up its outpost on body; the payment it cannot store is spent on the move.
    internal bool BuyOutpost( int body ) {
        if ( BuyoutBlock( body ) is not null ) return false;
        int org = OutpostOwner( body );
        Energy -= Expansion.BuyoutCost;
        _orgs.Energy[org] = Math.Min( Belt.Charters[org].EnergyStorage, _orgs.Energy[org] + Expansion.BuyoutCost );
        _orgs.Outposts[org] &= ~(1ul << body);
        _orgs.LicensedOutposts &= ~(1ul << body);
        _orgs.Siege[body] = 0;
        ++_orgs.BoughtOut;
        LastTaken = (org, body);
        return true;
    }

    // A scene for a check: org's outpost already standing on body.
    internal void FoundOutpost( int org, int body ) {
        _ = Orgs;
        _orgs.Outposts[org] |= 1ul << body;
        _orgs.Siege[body] = 0;
    }

    private void AppendExpansion( Action<uint> append ) {
        if ( !ExpansionActive ) return;
        append( (uint)_orgs.LicensedOutposts );
        append( (uint)(_orgs.LicensedOutposts >> 32) );
        foreach ( ulong held in _orgs.Outposts ) { append( (uint)held ); append( (uint)(held >> 32) ); }
        foreach ( int body in _orgs.ClaimShip ) append( (uint)body );
        foreach ( int weeks in _orgs.Siege ) if ( weeks != 0 ) append( (uint)weeks );
        append( (uint)_orgs.ClaimsSent ); append( (uint)_orgs.Founded ); append( (uint)_orgs.Rebuffed ); append( (uint)_orgs.BoughtOut ); append( (uint)_orgs.Taken );
        foreach ( var voyage in ClaimVoyages ) append( (uint)(long)voyage.Arrive );
    }
}
