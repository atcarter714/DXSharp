using System.Runtime.InteropServices;
using FleetBattler.Orbits;

namespace FleetBattler;

// One hauler in flight on a lane: launched at Launch on the conic that leaves Start (relative to Center, km) at Velocity
// (km/s) and reaches the lane's far end at Arrive (seconds since J2000). Center is the Sun for a lane between planets, or
// the planet a lane to one of its moons is flown about. Its place at any moment follows from the conic alone, so a
// hauler costs nothing between its launch and its arrival.
internal readonly record struct FreightHaul( int Lane, bool Back, double Launch, double Arrive, Vector3d Start, Vector3d Velocity, int Center,
    FreightLoad Load ) {
    internal int Origin => FreightCatalog.Table.Lanes[Lane].Origin( Back );
    internal int Destination => FreightCatalog.Table.Lanes[Lane].Destination( Back );
}

// The Sol campaign's commercial traffic (Content/freight.json). The Free Merchants and the belt organizations each run
// haulers on their lanes; a hauler leaves each end every few days on the cheapest transfer arc within its schedule, or
// stays in port when that arc is too dear, so lanes between planets run in launch seasons. The organizations' books settle
// at the exchange (Organizations.cs); the haulers carry the goods, and a hauler raiders take costs its operator its cargo.
// Raiders with no site worth taking lie in wait at the port with the most cargo coming in, and a hauler that comes in
// where Sol's warships stand pays an escort fee. Freight runs at true scale in Sol only.
internal sealed partial class FleetSimulation {
    private readonly List<FreightHaul> _hauls = new( );
    private bool _freightOpened;
    internal static FreightTable Freight => FreightCatalog.Table;
    internal bool FreightActive => OrganizationsActive && TrueScale;
    internal ReadOnlySpan<FreightHaul> Hauls => CollectionsMarshal.AsSpan( _hauls );
    internal int HaulsLaunched { get; private set; }
    internal int HaulsDelivered { get; private set; }
    // Launches a lane's schedule called for that stayed in port because every arc cost more than its maxDeltaV.
    internal int HaulsHeld { get; private set; }
    internal int HaulsSeized { get; private set; }
    internal int HaulsEscorted { get; private set; }
    internal int EscortFees { get; private set; }
    internal int LastSeizedLane { get; private set; } = -1;
    internal int LastSeizedBody { get; private set; } = -1;
    internal int LastEscortedLane { get; private set; } = -1;
    internal int LastEscortedBody { get; private set; } = -1;
    internal int LastEscortFee { get; private set; }
    // Units of each commodity raiders have taken from haulers, indexed by Commodity.
    private readonly int[] _plundered = new int[OrganizationTable.CommodityCount];
    internal int Plundered( Commodity commodity ) => _plundered[(int)commodity];

    // The belt organization that runs a lane, or -1 for the Free Merchants.
    internal static int LaneOrganization( FreightLane lane ) => Array.IndexOf( OrganizationTable.Members, lane.Operator );

    // Where a hauler is at time t (heliocentric km), or null before its launch or after its arrival.
    internal WorldPoint? HaulPosition( in FreightHaul haul, double t ) => ArcPosition( haul.Launch, haul.Arrive, haul.Start, haul.Velocity, haul.Center, t );

    private WorldPoint? ArcPosition( double launch, double arrive, Vector3d start, Vector3d velocity, int center, double t ) {
        if ( t < launch || t > arrive ) return null;
        var system = SolSystem;
        var (position, _) = Kepler.Propagate( start, velocity, system.Mu[center], t - launch );
        if ( center != 0 ) position += system.PositionOf( center, t );
        return new WorldPoint( position.X, position.Y, position.Z );
    }

    // Laden haulers bound for body that arrive within days.
    internal int CargoInbound( int body, double days ) {
        double now = SolNow, until = now + days * Ephemeris.Day;
        int units = 0;
        foreach ( var haul in Hauls )
            if ( haul.Destination == body && haul.Arrive <= until ) units += haul.Load.Units;
        return units;
    }

    private void AdvanceFreight( ) {
        if ( !FreightActive || Tick % Pacing.TicksPerDay != 0 ) return;
        double now = SolNow;
        if ( !_freightOpened ) OpenFreight( now );
        for ( int i = 0; i < _hauls.Count; ) {
            if ( _hauls[i].Arrive > now ) { ++i; continue; }
            var haul = _hauls[i];
            _hauls.RemoveAt( i );
            Arrive( haul );
        }
        AdvanceExpansion( now );
        int day = Tick / Pacing.TicksPerDay;
        var lanes = Freight.Lanes;
        for ( int lane = 0; lane < lanes.Length; ++lane ) {
            if ( (day + lane * 3) % lanes[lane].EveryDays != 0 ) continue;
            Launch( lane, back: false, now );
            Launch( lane, back: true, now );
        }
    }

    // The first time freight runs, every lane is already busy: each hauler its schedule would have sent off since the
    // longest trip it could be on is put in flight where it would be now, in launch order.
    private void OpenFreight( double now ) {
        _freightOpened = true;
        var lanes = Freight.Lanes;
        int day = Tick / Pacing.TicksPerDay;
        var opening = new List<(double Launch, int Lane, bool Back)>( );
        for ( int lane = 0; lane < lanes.Length; ++lane ) {
            var row = lanes[lane];
            double longest = LongestTrip( row );
            int last = day - 1 - ((day - 1 + lane * 3) % row.EveryDays + row.EveryDays) % row.EveryDays;
            for ( int launch = last; (day - launch) * Ephemeris.Day < longest; launch -= row.EveryDays ) {
                double at = now - (day - launch) * Ephemeris.Day;
                opening.Add( (at, lane, false) );
                opening.Add( (at, lane, true) );
            }
        }
        opening.Sort( ( a, b ) => a.Launch != b.Launch ? a.Launch.CompareTo( b.Launch ) : a.Lane != b.Lane ? a.Lane.CompareTo( b.Lane ) : a.Back.CompareTo( b.Back ) );
        foreach ( var (at, lane, back) in opening ) Launch( lane, back, at, now, counted: false );
    }

    // Flight times tried for a launch, as fractions of the Hohmann transfer time between the two ends' orbits.
    private static ReadOnlySpan<double> TripFactors => [0.6, 0.7, 0.8, 0.9, 1.0, 1.1, 1.25, 1.4, 1.6];

    private double LongestTrip( FreightLane lane ) => TripFactors[^1] * HohmannSeconds( lane.From, lane.To );

    // The body a lane between two bodies is flown about, and the body standing in for each end in that frame (a moon of
    // another planet is flown from its planet; the frame's own body is an end only for a lane to one of its moons).
    private (int Center, int A, int B) LaneFrame( int from, int to ) {
        var parent = SolSystem.Parent;
        if ( parent[to] == from ) return (from, from, to);
        if ( parent[from] == to ) return (to, from, to);
        if ( parent[from] == parent[to] ) return (parent[from], from, to);
        return (0, Planet( from ), Planet( to ));

        int Planet( int body ) {
            while ( parent[body] != 0 ) body = parent[body];
            return body;
        }
    }

    // The radius an end of a lane sits at in the lane's frame: its orbit about the frame's body, or a low parking orbit
    // when the end is the frame's body itself.
    private double LaneRadius( int center, int end ) => end == center ? SolSystem.Radius[center] * 1.1 + 300 : SolSystem.Orbits[end].SemiMajorAxis;

    private double HohmannSeconds( int from, int to ) {
        var (center, a, b) = LaneFrame( from, to );
        double half = (LaneRadius( center, a ) + LaneRadius( center, b )) / 2;
        return Math.PI * Math.Sqrt( half * half * half / SolSystem.Mu[center] );
    }

    // An end's place and velocity in the lane's frame at t: its orbit about the frame's body, or a parking orbit about the
    // body itself, which a hauler leaves on the side that suits it.
    private (Vector3d Position, Vector3d Velocity) LaneEnd( int center, int end, double t ) {
        var system = SolSystem;
        if ( end != center ) {
            var (position, velocity) = system.StateOf( end, t );
            if ( center == 0 ) return (position, velocity);
            var (origin, drift) = system.StateOf( center, t );
            return (position - origin, velocity - drift);
        }
        return (default, default);
    }

    // Sends one hauler off at time at on the cheapest arc the schedule allows. counted is false while the opening traffic
    // is being placed, which a campaign's launch counts leave out.
    private void Launch( int laneIndex, bool back, double at, double? now = null, bool counted = true ) {
        var table = Freight;
        var lane = table.Lanes[laneIndex];
        var arc = CheapestArc( lane.Origin( back ), lane.Destination( back ), at, TripFactors );
        if ( counted ) {
            if ( arc.Cost > lane.MaxDeltaV ) { ++HaulsHeld; return; }
            if ( _hauls.Count >= table.MaxVoyages ) return;
            ++HaulsLaunched;
        }
        else if ( arc.Cost > lane.MaxDeltaV || _hauls.Count >= table.MaxVoyages || arc.Arrive <= now ) return;
        _hauls.Add( new( laneIndex, back, at, arc.Arrive, arc.Start, arc.Velocity, arc.Center, lane.Load( back ) ) );
    }

    // A transfer from one body to another leaving at time at: the conic (start and velocity relative to Center) and its
    // arrival time, chosen among flight times of factors × the Hohmann time for the lowest departure plus arrival delta-v
    // (Cost, km/s; infinite when no arc solved).
    private (double Cost, double Arrive, Vector3d Start, Vector3d Velocity, int Center) CheapestArc( int from, int to, double at, ReadOnlySpan<double> factors ) {
        var (center, a, b) = LaneFrame( from, to );
        double mu = SolSystem.Mu[center], hohmann = HohmannSeconds( from, to );
        var (r1, v1) = LaneEnd( center, a, at );
        double best = double.PositiveInfinity, flight = 0;
        Vector3d start = default, velocity = default;
        foreach ( double factor in factors ) {
            double seconds = hohmann * factor;
            var (r2, v2) = LaneEnd( center, b, at + seconds );
            var departure = r1;
            var arriving = r2;
            // A lane from a planet to its moon leaves its parking orbit a little short of opposite the moon's arrival point,
            // so the arc sweeps most of a half turn as a Hohmann transfer would (exactly opposite leaves the plane of the
            // arc undefined); a lane from a moon to its planet comes down to the parking orbit the same way.
            const double ShortOfHalfTurn = 0.1;
            if ( a == center ) departure = Vector3d.Rotate( -Unit( r2 ), Vector3d.UnitZ, ShortOfHalfTurn ) * LaneRadius( center, center );
            if ( b == center ) arriving = Vector3d.Rotate( -Unit( r1 ), Vector3d.UnitZ, -ShortOfHalfTurn ) * LaneRadius( center, center );
            var solution = Lambert.Solve( departure, arriving, seconds, mu, Vector3d.UnitZ );
            if ( !solution.Valid ) continue;
            var parking = a == center ? Vector3d.Cross( Vector3d.UnitZ, Unit( departure ) ) * Kepler.CircularSpeed( mu, LaneRadius( center, center ) ) : v1;
            var berth = b == center ? Vector3d.Cross( Vector3d.UnitZ, Unit( arriving ) ) * Kepler.CircularSpeed( mu, LaneRadius( center, center ) ) : v2;
            double cost = (solution.Departure - parking).Length + (solution.Arrival - berth).Length;
            if ( cost >= best ) continue;
            best = cost;
            flight = seconds;
            start = departure;
            velocity = solution.Departure;
        }
        return (best, at + flight, start, velocity, center);

        static Vector3d Unit( Vector3d v ) => v.Length > 0 ? v / v.Length : Vector3d.UnitX;
    }

    // A squad already holding orbit about body, set there without flying it out: how a scenario or a check sets a scene.
    internal int StationSquad( FactionId faction, int ships, HullRole role, int body ) {
        int squad = AddSquad( ships, (int)faction, _bodyStore.Poses[body].Center + new System.Numerics.Vector2( OrbitRadius( body, ships ), 0 ), role );
        Park( squad, body );
        return squad;
    }

    // Raiders lying in wait at a port and the guard there: Sol's warships whose orders hold them at the body, counted by
    // naval weight, and the body's defense platform.
    internal (int Raiders, int Guard) PortWatch( int body ) {
        int raiders = 0, guard = PlatformGuard( body );
        for ( int squad = 0; squad < SquadCount; ++squad ) {
            int ships = ShipCount( squad );
            if ( ships == 0 || EffectiveOrder( new( squad ) ) is not { Body: var host, Transfer.End: 0 } || host != body + 1 ) continue;
            var faction = (FactionId)_squads[squad].Faction;
            if ( faction == FactionId.Raiders ) raiders += ships;
            else if ( faction == FactionId.Sol && IsWarship( Role( squad ) ) ) guard += NavalWeight( Role( squad ) ) * ships;
        }
        return (raiders, guard);
    }

    // A hauler at the end of its trip: raiders who outnumber the guard take it, and its operator loses the cargo from its
    // stores and the exchange price of that commodity climbs; under Sol's guard out past Earth's moons a laden hauler pays
    // the escort fee.
    private void Arrive( in FreightHaul haul ) {
        var table = Freight;
        var lane = table.Lanes[haul.Lane];
        int body = haul.Destination, org = LaneOrganization( lane );
        var (raiders, guard) = PortWatch( body );
        if ( raiders > guard && haul.Load.Units > 0 ) {
            ++HaulsSeized;
            LastSeizedLane = haul.Lane;
            LastSeizedBody = body;
            int c = (int)haul.Load.Cargo;
            _plundered[c] += haul.Load.Units;
            if ( org >= 0 ) {
                ref int stock = ref Orgs.Stock[org * OrganizationTable.CommodityCount + c];
                stock -= Math.Min( stock, haul.Load.Units );
            }
            ref int price = ref Orgs.PricePercent[c];
            price = Math.Clamp( price + haul.Load.Units * Belt.ImpactPercent, Belt.MinPercent, Belt.MaxPercent );
            return;
        }
        ++HaulsDelivered;
        // Raiders never come near Earth and its moons, so a hauler pays for an escort only out where they do.
        if ( guard - PlatformGuard( body ) <= 0 || haul.Load.Units == 0 || !PirateRaidBody( body ) ) return;
        int fee = Math.Min( table.EscortFee, ResourceCapacity.Energy - Energy );
        if ( org >= 0 ) {
            fee = Math.Min( fee, Orgs.Energy[org] );
            Orgs.Energy[org] -= fee;
            Orgs.Standing[org] = Math.Min( 100, Orgs.Standing[org] + table.EscortStanding );
        }
        Energy += fee;
        EscortFees += fee;
        ++HaulsEscorted;
        LastEscortedLane = haul.Lane;
        LastEscortedBody = body;
        LastEscortFee = fee;
    }

    // The port raiders with no site worth taking lie in wait at: the one with the most laden cargo arriving within the
    // watch, less a charge for the distance to it, or -1. A port whose guard is over four fifths of their strength is
    // passed over, and the port they already hold counts half again, so they do not wander off for a little more.
    internal int FreightAmbush( WorldPoint from, int strength, int holding = -1 ) {
        if ( !FreightActive || Freight.WatchDays == 0 ) return -1;
        double until = SolNow + Freight.WatchDays * Ephemeris.Day;
        Span<int> cargo = stackalloc int[_bodyStore.Count];
        foreach ( var haul in Hauls )
            if ( haul.Arrive <= until ) cargo[haul.Destination] += haul.Load.Units;
        int best = -1;
        float score = 0;
        for ( int body = 1; body < cargo.Length; ++body ) {
            if ( cargo[body] == 0 || !PirateRaidBody( body ) ) continue;
            var (_, guard) = PortWatch( body );
            if ( guard * 5 >= strength * 4 ) continue;
            float value = cargo[body] * (body == holding ? 1.5f : 1) - (float)(WorldPoint.Distance( from, _bodyStore.Poses[body].Center ) / AuKm) * 20;
            if ( value > score ) { best = body; score = value; }
        }
        return best;
    }

    private void AppendFreight( Action<uint> append ) {
        if ( !FreightActive ) return;
        append( (uint)_hauls.Count ); append( (uint)HaulsLaunched ); append( (uint)HaulsDelivered ); append( (uint)HaulsHeld );
        append( (uint)HaulsSeized ); append( (uint)HaulsEscorted ); append( (uint)EscortFees );
        foreach ( int units in _plundered ) append( (uint)units );
        foreach ( var haul in Hauls ) {
            append( (uint)haul.Lane | (haul.Back ? 0x8000_0000u : 0) );
            append( (uint)(long)haul.Arrive );
        }
    }
}
