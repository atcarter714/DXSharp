using System.Numerics;

namespace FleetBattler;

// How the computer-run factions see and decide. Sampling fills the tactical picture with every armed ship and a probe at
// every squad and every place the AI weighs; the doctrines below read it. A ship's power is the fight left in it: hull,
// shield and armor, times its hull's naval weight on the frontier.
internal sealed partial class FleetSimulation {
    // How far around a squad and around a raid site the picture counts.
    private const float SquadReach = 42, SiteReach = 36;
    private readonly TacticalPicture _tactics;
    // Which facility each body's site probe was taken for, and the probe of the skirmish site. A probe index of -1 is unset.
    private readonly int[] _siteProbe;
    private readonly PlanetFacility[] _siteProbeFacility;
    private int _captureProbe = -1, _probedSquads;

    // Where the picture is solved. The CPU by default; the app hands every system the GPU solver when it has one.
    internal ITacticalSolver TacticalSolver {
        get => _tactics.Solver;
        set => _tactics.Solver = value ?? CpuTacticalSolver.Instance;
    }

    private bool TacticsActive => _battle && (_rivalPatrol || Frontier);

    // What the doctrines decided, for tests and the after-action numbers: squads pulled back, and thinks where the rival
    // held its reserves short of the site because they couldn't outweigh the defence yet.
    internal int Withdrawals { get; private set; }
    internal int Musters { get; private set; }
    internal int EnemyOf( int squad ) => _squads[squad].Order.Enemy - 1;
    internal WorldPoint OrderTarget( int squad ) => _squads[squad].Order.Target;
    internal WorldPoint Home( int squad ) => _squads[squad].Home;

    internal int ShipPower( int ship ) {
        if ( !Alive( ship ) ) return 0;
        var role = Role( SquadronOf( ship ) );
        int weight = Frontier ? NavalWeight( role ) : 1;
        return weight * (_ships.Hull[ship] + _ships.Shield[ship] + _ships.Armor[ship]);
    }

    internal int SquadPower( int squad ) {
        ref readonly var unit = ref _squads[squad];
        int power = 0;
        for ( int ship = unit.First; ship < unit.First + unit.Count; ++ship ) power += ShipPower( ship );
        return power;
    }

    // The sensors phase of Step: takes a new sample every Interval ticks, Lag ticks before the AI reads it.
    private void SampleTactics( ) {
        if ( !TacticsActive || !TacticalPicture.SampleDue( Tick ) ) return;
        var request = _tactics.Begin( Tick );
        for ( int ship = 0; ship < Count; ++ship ) {
            int power = ShipPower( ship );
            if ( power == 0 ) continue;
            var (x, y) = TacticalPoint( _ships.Positions[ship] );
            request.Contacts[request.ContactCount++] = new( ) { X = x, Y = y, Faction = SideOf( ship ), Power = power };
        }
        _probedSquads = SquadCount;
        int squadReach = TacticalFrame.Reach( SquadReach );
        for ( int squad = 0; squad < SquadCount; ++squad )
            AddProbe( request, _squads[squad].Center, _squads[squad].Alive > 0 ? squadReach : 0 );
        _captureProbe = Frontier ? -1 : AddProbe( request, Site, TacticalFrame.Reach( SiteRadius + 20 ) );
        Array.Fill( _siteProbe, -1 );
        if ( Frontier ) {
            int siteReach = TacticalFrame.Reach( SiteReach );
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                if ( RaidTarget( body ) is not { } facility ) continue;
                _siteProbeFacility[body] = facility;
                _siteProbe[body] = AddProbe( request, SitePositionAt( body, facility, Tick, _bodyStore.Poses[body].Center ), siteReach );
            }
        }
        _tactics.Submit( );

        int AddProbe( TacticalRequest request, WorldPoint at, int reach ) {
            var (x, y) = TacticalPoint( at );
            request.Probes[request.ProbeCount] = new( ) { X = x, Y = y, Reach = reach };
            return request.ProbeCount++;
        }
    }

    // Where the picture puts a point. On a board, the point itself. Across Sol at true scale the board's reaches, tens of
    // kilometres, would never find two ships together, and the planets lie far past the picture's fixed-point range. There
    // the place that counts for a fight is the planet's own space, the sphere of influence of a planet and its moons: every
    // point in it maps to that planet's one cell of the picture, set well apart from the others. Points between the planets
    // map at one unit per million kilometres from the Sun, so a squad still sees warships coasting tens of millions of
    // kilometres away.
    private const int SolRegion = 1 << 24, SolRegionSpacing = 1 << 16;
    private const double SolCruiseScale = 1e-6;

    private (int X, int Y) TacticalPoint( WorldPoint at ) {
        if ( !TrueScale ) return (TacticalFrame.Fix( at.X ), TacticalFrame.Fix( at.Y ));
        int planet = SolPlanetSpace( at );
        return planet == 0
            ? (TacticalFrame.Fix( at.X * SolCruiseScale ), TacticalFrame.Fix( at.Y * SolCruiseScale ))
            : (SolRegion + planet * SolRegionSpacing, 0);
    }

    // Whether two points are close enough for a fight or a blockade: within reach on a board, in the same planet's space
    // in Sol, or within reach at the picture's scale between the planets.
    private bool WithinReach( WorldPoint a, WorldPoint b, float reach ) {
        if ( !TrueScale ) return WorldPoint.DistanceSquared( a, b ) <= reach * reach;
        var (ax, ay) = TacticalPoint( a );
        var (bx, by) = TacticalPoint( b );
        return TacticalFrame.Covers( new TacticalProbe { X = ax, Y = ay, Reach = TacticalFrame.Reach( reach ) }, new TacticalContact { X = bx, Y = by } );
    }

    private TacticalRequest? Tactics( ) => TacticsActive ? _tactics.Latest( Tick, Scheduler ) : null;

    // Power within reach of a point, summed over the factions the filter picks. Reads the picture's probe when there is one
    // and counts the ships themselves otherwise, such as for a squad launched since the last sample.
    private int PowerAround( TacticalRequest? picture, int probe, WorldPoint at, float reach, int side, bool hostile ) {
        if ( picture is not null && probe >= 0 ) {
            ref readonly var reading = ref picture.Readings[probe];
            int power = 0;
            for ( int faction = 0; faction < (int)FactionId.Count; ++faction )
                if ( Counts( faction ) ) power += reading[faction];
            return power;
        }
        var (areaX, areaY) = TacticalPoint( at );
        var area = new TacticalProbe { X = areaX, Y = areaY, Reach = TacticalFrame.Reach( reach ) };
        int total = 0;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) || !Counts( SideOf( ship ) ) ) continue;
            var (x, y) = TacticalPoint( _ships.Positions[ship] );
            if ( TacticalFrame.Covers( area, new TacticalContact { X = x, Y = y } ) ) total += ShipPower( ship );
        }
        return total;

        bool Counts( int faction ) => hostile ? IsHostile( side, faction ) : faction == side;
    }

    private int SquadProbe( TacticalRequest? picture, int squad ) => picture is not null && squad < _probedSquads ? squad : -1;

    private int SiteProbe( TacticalRequest? picture, int body, PlanetFacility facility ) =>
        picture is not null && _siteProbe[body] >= 0 && _siteProbeFacility[body] == facility ? _siteProbe[body] : -1;

    private int HostileNearSquad( TacticalRequest? picture, int squad ) =>
        PowerAround( picture, SquadProbe( picture, squad ), Center( squad ), SquadReach, _squads[squad].Faction, hostile: true );

    // A squad down to under 40% of its hull, facing more than one and a half times its own power, falls back.
    private bool Outmatched( TacticalRequest? picture, int squad ) {
        if ( picture is null ) return false;
        ref readonly var unit = ref _squads[squad];
        int hull = 0, full = 0;
        for ( int ship = unit.First; ship < unit.First + unit.Count; ++ship ) {
            if ( !Alive( ship ) ) continue;
            hull += _ships.Hull[ship];
            full += Frontier ? MaxHull( unit.Role ) : HullCapacity;
        }
        return full > 0 && hull * 5 < full * 2 && HostileNearSquad( picture, squad ) * 2 > SquadPower( squad ) * 3;
    }

    // The skirmish rival, every 90 ticks once the match is under way. It strikes the player squad near the site with the
    // least support, sends only as many squads as it takes to outweigh that support by 30%, and gathers short of the site
    // instead of feeding squads in one at a time when its reserves can't. A squad in the capture zone is always contested.
    // Badly damaged squads that are outmatched fall back home. The number of squads it may send grows as the match goes on.
    private void UpdateRival( ) {
        if ( !_rivalPatrol || Tick < 240 || (Tick - 240) % 90 != 0 || CyanCount == 0 ) return;
        int reserves = Tick >= 1_140 ? 3 : Tick >= 600 ? 2 : 1;
        var picture = Tactics( );

        // The weakest player squad with a ship near the site. Squads in the capture zone count half, so they come first.
        int target = -1, targetSquad = -1;
        long weakest = long.MaxValue;
        float watch = SiteRadius + 20;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) || SideOf( ship ) != 0 ) continue;
            float distance = WorldPoint.Distance( _ships.Positions[ship], Site );
            if ( distance >= watch ) continue;
            int squad = SquadronOf( ship );
            long support = PowerAround( picture, SquadProbe( picture, squad ), Center( squad ), SquadReach, 1, hostile: true );
            if ( distance < SiteRadius ) support /= 2;
            // Ties go to the ship nearest the site, in whole tenths of a unit.
            long score = support * 100_000 + (long)(distance * 10);
            if ( score >= weakest ) continue;
            weakest = score;
            target = ship;
            targetSquad = squad;
        }
        bool contested = target >= 0 && WorldPoint.Distance( _ships.Positions[target], Site ) < SiteRadius;
        int need = target >= 0
            ? PowerAround( picture, SquadProbe( picture, targetSquad ), Center( targetSquad ), SquadReach, 1, hostile: true ) * 13 / 10
            : 0;
        var objective = target >= 0 ? _ships.Positions[target] : Site;

        // Rival squads nearest the objective go first.
        Span<int> ready = stackalloc int[SquadCount];
        int candidates = 0;
        for ( int i = _amberFirst; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Faction != 1 || squad.Alive == 0 ) continue;
            if ( Outmatched( picture, i ) ) {
                if ( squad.Order.Enemy != 0 || squad.Order.Target == Site ) {
                    Move( i, squad.Home );
                    ++Withdrawals;
                }
                continue;
            }
            int at = candidates++;
            float distance = WorldPoint.DistanceSquared( squad.Center, objective );
            while ( at > 0 && WorldPoint.DistanceSquared( _squads[ready[at - 1]].Center, objective ) > distance ) {
                ready[at] = ready[at - 1];
                --at;
            }
            ready[at] = i;
        }
        int sent = 0, power = 0;
        while ( sent < candidates && sent < reserves && (target < 0 || sent == 0 || power < need) )
            power += SquadPower( ready[sent++] );
        bool gather = target >= 0 && !contested && power < need;
        if ( gather ) ++Musters;
        for ( int k = 0; k < sent; ++k ) {
            int i = ready[k];
            ref var squad = ref _squads[i];
            if ( gather ) {
                var away = squad.Home - Site;
                var rally = Site + (away.LengthSquared( ) > 0.01f ? Vector2.Normalize( away ) : Vector2.UnitX) * (SiteRadius + 16);
                if ( squad.Order.Enemy != 0 || WorldPoint.DistanceSquared( squad.Order.Target, rally ) > 4 ) Move( i, rally );
            } else if ( target >= 0 ) {
                if ( squad.Order.Enemy != target + 1 ) Attack( new( i ), target );
            } else if ( squad.Order.Enemy != 0 || squad.Order.Target != Site ) Move( i, Site );
        }

        for ( int i = _amberFirst; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Faction != 1 || squad.Alive == 0 || squad.Order.Enemy != 0 || squad.Order.Target == Site ) continue;
            if ( ready[..sent].Contains( i ) ) continue;
            float direction = ((Tick / 360 + i) & 1) == 0 ? -1 : 1;
            Move( i, squad.Home + new Vector2( -5, direction * 6 ) );
        }
    }
}
