using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Framework.Workloads;

namespace FleetBattler;

// Place.X is the ship's height above the frame's origin, so a ship in Sol is drawn where it really is, above or below the
// ecliptic; the other components are spare. Boards that play in the plane leave it zero.
[StructLayout( LayoutKind.Sequential )]
internal readonly record struct ShipInstance( Vector2 Center, Vector2 Heading, Vector4 Tint, Vector4 Motion = default, Vector4 Place = default );

internal readonly record struct FleetSelection( int Squad, int Ship = -1 ) {
    internal bool IsShip => Ship >= 0;
}

internal enum FlightOrder { Idle, Move, Orbit, Survey, Attack }
internal readonly record struct FlightPlan( FlightOrder Order, WorldPoint Destination, int Body, int Target );
internal readonly record struct FleetClockSample( double AchievedWarp, int PendingTicks, double DiscardedTicks ) {
    internal bool Behind => PendingTicks > 0 || DiscardedTicks >= 1;
}

internal sealed class FleetClock {
    internal const float DefaultSpeed = 1, MinSpeed = .125f, MaxSpeed = 256;
    private static ReadOnlySpan<float> Speeds => [MinSpeed, .25f, .5f, .75f, DefaultSpeed, 1.5f, 2, 3, 4, 8, 16, 32, 64, 128, MaxSpeed];

    internal static float Change( float current, bool faster ) {
        int index = Speeds.IndexOf( current );
        return Speeds[Math.Clamp( index + (faster ? 1 : -1), 0, Speeds.Length - 1 )];
    }

    private double _remaining;
    // Ticks a frame the work budget has let through lately, while the simulation runs behind the clock; infinite while
    // it keeps up. Capping each frame at this steady pace advances the world the same distance every frame, where
    // stopping wherever the budget ran out moved it in uneven jumps that made routes and contacts shudder at high speed.
    private double _pace = double.PositiveInfinity;
    internal float Interpolation => (float)Math.Clamp( _remaining / FleetSimulation.StepSeconds, 0, 1 );
    internal FleetClockSample Sample { get; private set; }
    internal void Reset( ) {
        _remaining = 0;
        _pace = double.PositiveInfinity;
        Sample = default;
    }

    internal float Advance( FleetSimulation fleet, double elapsed, float speed, bool paused, Action? afterStep = null, TimeSpan workBudget = default ) {
        if ( paused ) {
            Sample = new( 0, (int)(_remaining / FleetSimulation.StepSeconds), 0 );
            return 0;
        }
        double scaled = Math.Clamp( elapsed, 0, 0.125 ) * speed;
        double requested = _remaining + Math.Max( elapsed, 0 ) * speed;
        _remaining = Math.Min( _remaining + scaled, 1536 * FleetSimulation.StepSeconds );
        bool budgeted = workBudget > TimeSpan.Zero;
        // Running behind, the clock gives up the time it cannot make up rather than banking it: a bank of a thousand
        // ticks kept the world racing on for a second after the speed came down.
        if ( budgeted && double.IsFinite( _pace ) ) _remaining = Math.Min( _remaining, Math.Max( 2 * scaled, 2 * FleetSimulation.StepSeconds ) );
        double discardedTicks = Math.Max( 0, requested - _remaining ) / FleetSimulation.StepSeconds;
        long started = budgeted ? Stopwatch.GetTimestamp( ) : 0;
        int steps = 0, cap = budgeted && double.IsFinite( _pace ) ? (int)Math.Clamp( Math.Ceiling( _pace ), 1, 768 ) : 768;
        bool outOfTime = false;
        while ( steps < cap && _remaining >= FleetSimulation.StepSeconds ) {
            fleet.Step( );
            afterStep?.Invoke( );
            ++steps;
            _remaining -= FleetSimulation.StepSeconds;
            if ( started != 0 && Stopwatch.GetElapsedTime( started ) >= workBudget ) {
                outOfTime = true;
                break;
            }
        }
        if ( budgeted ) {
            if ( outOfTime ) _pace = double.IsFinite( _pace ) ? .8 * _pace + .2 * steps : steps;
            // A frame that ran its whole pace in time lets the pace grow, until the clock catches up and the cap lifts.
            else if ( double.IsFinite( _pace ) )
                _pace = _remaining < FleetSimulation.StepSeconds ? double.PositiveInfinity : _pace * 1.05 + 1;
        }
        double simulated = steps * FleetSimulation.StepSeconds;
        Sample = new( elapsed > 0 ? simulated / elapsed : 0, (int)(_remaining / FleetSimulation.StepSeconds), discardedTicks );
        return (float)simulated;
    }
}

internal sealed partial class FleetSimulation {
    internal const int MaxShips = 10_000;
    internal const int DefaultShips = 72;
    internal const int WingSize = 6, WingCost = 60, WingGoal = 2;
    internal const int CaptureDuration = 90, IncomeInterval = 60, IncomeAmount = 15;
    internal const double StepSeconds = 1.0 / 60;
    private const int SquadsPerFaction = 6;
    private const float Pitch = 3.9f, MaxSpeed = 36, Response = 0.09f;
    private const float TurnStep = 5.3f * (float)StepSeconds;
    internal const float OrbitalTurnStep = 2.8f * (float)StepSeconds;
    private readonly SpatialGrid _grid;
    private readonly ShipStore _ships;
    private readonly BodyStore _bodyStore;
    private readonly SquadStore _squads;
    private readonly bool _rivalPatrol;
    private readonly float _targetLimit;
    private int _amberFirst, _incomeTicks;
    private uint _seed;

    internal struct Squad {
        internal int First, Count, Faction, Alive, FleetId;
        internal HullRole Role;
        internal FleetStance Stance;
        internal ShipDesign Design;
        internal WorldPoint Home, Center, Anchor;
        internal Vector2 Direction;
        // How fast a campaign formation is swinging round, in radians a second.
        internal float Spin;
        internal Order Order;
        // AUTO work for prospectors, freighters and tankers (see Automation.cs).
        internal bool Automated;
    }

    internal struct Order {
        internal WorldPoint Target;
        internal float Phase, Radius;
        internal Transfer Transfer;
        internal byte Body, Construction;
        internal ServiceOrder Service;
        internal int Enemy, ServiceTicks;
        // Friendly fuel rendezvous target plus one; generation guards reused ship slots.
        internal int FuelTarget, FuelGeneration;
        internal FleetBattler.Orbits.TransitObjective Objective;
        // A contact too far off to chase straight (see FleetCombat.LongChase), plus one. The order flies a planned
        // transfer to the contact's planet and becomes an attack once the contact is within reach (see FollowPursuit).
        internal int Pursuit;
        internal bool Detached, Survey, Waypoint, Rejoining, Settlement;
        // The parking orbit a ship keeps flying while it waits for its departure window (see DepartureWindow), until
        // the transfer starts. HoldBody is the body plus one, and zero once there is nothing to wait for.
        internal byte HoldBody;
        internal float HoldPhase, HoldRadius;
    }

    internal FleetSimulation( int ships, uint seed, bool rivalPatrol = false, int system = 0, bool battle = false, bool frontier = false,
        bool? classicBoard = null ) {
        if ( ships is < 2 or > MaxShips ) throw new ArgumentOutOfRangeException( nameof(ships) );
        if ( (uint)system >= CelestialSystem.Systems.Length ) throw new ArgumentOutOfRangeException( nameof(system) );
        PlayerFaction.Join( this );
        SystemIndex = system;
        Frontier = frontier;
        // classicBoard keeps a generated system on the compact board (Sol and Proxima are always true scale); null
        // takes scale.json's star-systems default. The campaign hands the choice on to every system it opens.
        ClassicBoard = classicBoard ?? !SolarCatalog.Scale.StarSystemsTrueScale;
        _physical = frontier ? SystemCatalog.For( system, ClassicBoard ) : null;
        _bodyStore = new BodyStore( _physical?.Count ?? (frontier ? CelestialSystem.FrontierBodyCount : CelestialSystem.OuterBelt) );
        _seed = seed;
        _campaignSeed = seed;
        _rivalPatrol = rivalPatrol;
        int capacity = frontier ? FrontierCapacity : ships + WingGoal * WingSize;
        _squads = new SquadStore( frontier ? FrontierCapacity : 2 * SquadsPerFaction + WingGoal );
        _battle = battle;
        _ships = new ShipStore( capacity, refits: frontier );
        int cyan = frontier ? 3 : (ships + 1) / 2;
        int largestSquad = (cyan + SquadsPerFaction - 1) / SquadsPerFaction;
        float formationRadius = MathF.Ceiling( MathF.Sqrt( largestSquad * 1.6f ) ) * Pitch;
        BoardRadius = TrueScale ? AuKm : MathF.Max( 92 + Math.Min( system, CelestialSystem.AuthoredCount - 1 ) * 12, formationRadius * 2.85f + 22 );
        _grid = new SpatialGrid( capacity, NavigationRadius, ShipMotionSystem.AvoidRadius, bounded: !TrueScale );
        _weapons = new WeaponSystem( _ships, _squads, _grid, _effects, this, frontier );
        _clearance = new BodyClearance( _bodyStore.Count, BodyClassOf, BodyParent );
        _traffic = frontier && !TrueScale ? new TrafficSense( capacity, NavigationRadius ) : null;
        _motion = new ShipMotionSystem( _ships, _grid, this, _clearance, capacity, _squads.Capacity, _traffic );
        _tactics = new TacticalPicture( capacity, _squads.Capacity + _bodyStore.Count + 1 );
        _siteProbe = new int[_bodyStore.Count];
        _siteProbeFacility = new PlanetFacility[_bodyStore.Count];
        if ( TrueScale ) {
            OpenSolFlight( capacity );
            SolPoses( SolSeconds( 0 ), _bodyStore.Poses );
        }
        else CelestialSystem.Evaluate( SystemIndex, 0, BoardRadius, _bodyStore.Poses, Frontier );
        _bodyStore.Poses.CopyTo( _bodyStore.PreviousPoses, 0 );
        _targetLimit = NavigationRadius - formationRadius * 0.6f;
        Site = new( BoardRadius * 0.14f, -BoardRadius * 0.07f );
        SiteRadius = MathF.Max( 8, BoardRadius * 0.093f );
        if ( frontier ) {
            if ( IsSol ) OpenFrontier( );
            else {
                var contact = system switch { 3 => FactionId.Compact, 4 or 5 => FactionId.Consortium, _ => FactionId.Merchants };
                // At true scale a berth is the body's parking orbit, kilometres out; a board keeps its fixed offset.
                var berth = TrueScale ? new Vector2( OrbitRadius( 2, 1 ), 0 ) : new Vector2( 30, 5 );
                int merchant = AddSquad( 1, (int)contact, _bodyStore.Poses[2].Center + berth, HullRole.Freighter );
                Park( merchant, 2 );
                if ( system >= 3 ) {
                    var visitor = contact == FactionId.Compact ? FactionId.Consortium : FactionId.Compact;
                    Park( AddSquad( 1, (int)visitor, _bodyStore.Poses[1].Center + new Vector2( -17, 6 ), HullRole.Freighter ), 1 );
                }
            }
        }
        else {
            AddFleet( cyan, 0 );
            _amberFirst = SquadCount;
            AddFleet( ships - cyan, 1 );
        }
    }

    private int _ephemerisEpoch;
    internal int WorldTick => _ephemerisEpoch + Tick;

    internal void AlignEphemeris( int campaignTick ) {
        if ( ExpeditionArrived || IsSol ) return;
        _ephemerisEpoch = campaignTick - Tick;
        RematchOrbits( );
    }

    // Moves the bodies to where the calendar now puts them, after the calendar itself changed: a campaign scenario's own
    // calendar, or a remote chart catching up with Sol. Every squad parked in orbit moves with its body, and takes the
    // velocity its orbit has on the new calendar, since a ship only changes velocity by its engines from then on.
    private void RematchOrbits( ) {
        EvaluateBodies( WorldTick, _bodyStore.Poses );
        _bodyStore.Poses.CopyTo( _bodyStore.PreviousPoses, 0 );
        if ( !Frontier ) return;
        if ( TrueScale ) {
            ReplanSol( );
            return;
        }
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 || squad.Order.Body == 0 || squad.Order.Enemy != 0 || squad.Order.Transfer.End != 0 ) continue;
            var center = Berth( squad.Order, Tick, out _ );
            var velocity = (Berth( squad.Order, Tick + 1, out _ ) - center) / (float)StepSeconds;
            squad.Center = squad.Anchor = center;
            for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship ) {
                if ( !Alive( ship ) || _ships.Orders[ship].Detached ) continue;
                _ships.Positions[ship] = _ships.PreviousPositions[ship] = center + RotateSlot( _ships.Offsets[ship], squad.Direction );
                _ships.Velocities[ship] = velocity;
            }
        }
    }

    // Body poses at a world tick. Campaign scenarios read the ephemeris on the campaign calendar.
    private void EvaluateBodies( int worldTick, Span<BodyPose> bodies ) {
        if ( TrueScale ) SolPoses( SolSeconds( worldTick ), bodies );
        else CelestialSystem.Evaluate( SystemIndex, CalendarTick( worldTick ), BoardRadius, bodies, Frontier, MoonPacing );
    }

    // How far a body has turned on its axis, in radians, drawn interpolation of the way from the last tick to this one.
    // A Sol moon that keeps one face to its planet turns with its orbit on the campaign calendar, as its pose does.
    // Everything else turns once per rotationHours of world time (fallbackHours outside Sol), which keeps fast spinners
    // such as Jupiter from strobing at high game speed.
    internal float BodySpin( int body, float interpolation, float fallbackHours ) {
        if ( !TrueScale ) return SolarCatalog.SpinRadians( WorldTick, interpolation, fallbackHours );
        ref readonly var catalog = ref CatalogBody( body );
        if ( !catalog.Synchronous ) return SolarCatalog.SpinRadians( WorldTick, interpolation, catalog.RotationHours );
        // A locked moon turns its longitude zero toward its planet, wherever their true orbits put the two.
        var toPlanet = WorldPoint.Delta( VisualBody( catalog.Parent, interpolation ).Center, VisualBody( body, interpolation ).Center );
        var facing = new Vector3( toPlanet.X, toPlanet.Z, toPlanet.Y );
        var (x0, _, z0) = BodyAxes.Frame( catalog.Pole, 0 );
        return MathF.Atan2( Vector3.Dot( facing, x0 ), Vector3.Dot( facing, z0 ) );
    }

    // How the campaign calendar slows moons down: see the moon-period-offset and moon-speed-limit rows of pacing.json.
    private MoonPacing MoonPacing => FrontierProgression
        ? new( Pacing.Table.MoonPeriodOffsetDays, Pacing.Table.MoonSpeedLimit * Pacing.TicksPerDay * StepSeconds ) : default;

    // CPU batch work for this system. Inline unless the host hands in a threaded scheduler; results match either way.
    internal IWorkScheduler Scheduler { get; init; } = InlineWorkScheduler.Instance;

    // A job that fills one row of body poses per calendar tick (see CalendarTick), rows laid end to end in poses. The
    // ephemeris is pure, so rows run on any thread and give the same poses as EvaluateBodies.
    private EphemerisRowsJob EphemerisRows( int[] calendarTicks, BodyPose[] poses ) =>
        new( SystemIndex, BoardRadius, Frontier, MoonPacing, calendarTicks, poses, _bodyStore.Poses.Length );

    private readonly record struct EphemerisRowsJob( int System, float Radius, bool Campaign, MoonPacing MoonPacing,
        int[] CalendarTicks, BodyPose[] Poses, int Bodies ) : IBatchJob {
        public void Execute( WorkRange range ) {
            for ( int row = range.Start; row < range.End; ++row )
                CelestialSystem.Evaluate( System, CalendarTicks[row], Radius, Poses.AsSpan( row * Bodies, Bodies ), Campaign, MoonPacing );
        }
    }

    internal int SystemIndex { get; }
    internal bool CanChartSystem( int system ) => (uint)system < CelestialSystem.Systems.Length &&
        (!Frontier || system == 0 || AstrometryUpgrade);
    // The system's true-scale catalogue and ephemeris in the campaign (see SystemCatalog), or null on a classic board.
    private readonly SystemCatalog? _physical;
    // Physics: this system is flown at true scale, in kilometres, on its ephemeris.
    internal bool TrueScale => _physical is not null;
    // Story: this is Sol in the campaign, with the homeworld's industry, the first crossing's departure and Sol's named
    // moons. Kept apart from TrueScale, so a second true-scale system needs no Sol checks.
    internal bool IsSol => Frontier && SystemIndex == 0;
    internal SystemCatalog Physical => _physical ?? throw new InvalidOperationException( "This system is not flown at true scale." );
    internal ref readonly SolarBody CatalogBody( int body ) => ref Physical.Get( body );
    internal string BodyName( int body ) => _bodyNames[body] ?? (TrueScale ? CatalogBody( body ).Name : CelestialSystem.Name( SystemIndex, body ));
    internal BodyClass BodyClassOf( int body ) {
        if ( TrueScale ) return CatalogBody( body ).Class;
        var profile = Exoplanets.Get( SystemIndex );
        return body switch {
            0 => BodyClass.Star, 3 => BodyClass.Moon,
            1 => SystemIndex < CelestialSystem.AuthoredCount ? BodyClass.Terrestrial : profile.InnerClass,
            2 => SystemIndex < CelestialSystem.AuthoredCount ? BodyClass.GasGiant : profile.OuterClass,
            _ => BodyClass.SmallBody
        };
    }

    // The body a body orbits: the star (0) for a planet, the planet for a moon. Off the solar chart the one moon circles
    // the rocky world.
    internal int BodyParent( int body ) => body == 0 ? 0 : TrueScale ? CatalogBody( body ).Parent : body == 3 ? 1 : 0;

    internal string BodyClassName( int body ) {
        var profile = Exoplanets.Get( SystemIndex );
        return BodyClassOf( body ) switch {
            BodyClass.Star => SystemIndex >= CelestialSystem.AuthoredCount ? $"MAIN SEQUENCE / {profile.Temperature} K" : "PRIMARY STAR",
            BodyClass.Terrestrial => "TERRESTRIAL", BodyClass.SuperEarth => "SUPER-EARTH",
            BodyClass.IceGiant => "ICE GIANT", BodyClass.GasGiant => "GAS GIANT",
            BodyClass.Moon => "MOON", _ => "SMALL BODY"
        };
    }
    internal string SystemName => IsSol ? "SOLAR SYSTEM" : CelestialSystem.Systems[SystemIndex];
    internal ReadOnlySpan<BodyPose> Bodies => _bodyStore.Poses;
    internal BodyPose VisualBody( int body, float interpolation ) =>
        new( WorldPoint.Mix( _bodyStore.PreviousPoses[body].Center, _bodyStore.Poses[body].Center, interpolation ), _bodyStore.Poses[body].Radius );
    internal float BoardRadius { get; }
    internal WorldPoint Site { get; }
    internal float SiteRadius { get; }
    internal int Count { get; private set; }
    internal int Capacity => _ships.Positions.Length;
    internal int SquadCount => _squads.Count;
    internal int Tick { get; private set; }
    internal int Owner { get; private set; } = -1;
    internal int Capturing { get; private set; } = -1;
    internal int CaptureTicks { get; private set; }
    internal bool Contested { get; private set; }
    internal int Ore { get => PlayerFaction.Ore; private set => PlayerFaction.Ore = value; }
    internal int WingsBuilt { get; private set; }
    internal ReadOnlySpan<WorldPoint> Positions => _ships.Positions.AsSpan( 0, Count );

    internal bool AnySelectedInSquad( int index, ReadOnlySpan<bool> selected ) {
        ref readonly var squad = ref _squads[index];
        return selected.Slice( squad.First, squad.Count ).Contains( true );
    }

    internal WorldPoint Center( int squad ) => _squads[squad].Center;
    internal WorldPoint Target( int squad ) => _squads[squad].Anchor;
    internal WorldPoint Center( FleetSelection selected ) => selected.IsShip ? _ships.Positions[selected.Ship] : Center( selected.Squad );
    // Where a ship or unit is drawn between ticks. These stay in doubles: far from the Sun a float steps several pixels
    // at close zoom, so the renderer subtracts the camera's origin before it narrows a point to a float.
    internal WorldPoint VisualPosition( int ship, float interpolation ) => WorldPoint.Mix( _ships.PreviousPositions[ship], _ships.Positions[ship], interpolation );
    internal WorldPoint VisualCenter( FleetSelection selected, float interpolation ) {
        if ( selected.IsShip ) return VisualPosition( selected.Ship, interpolation );
        ref readonly var squad = ref _squads[selected.Squad];
        var sum = new WorldSum( );
        for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship )
            if ( Alive( ship ) ) sum.Add( VisualPosition( ship, interpolation ) );
        return squad.Alive == 0 ? squad.Center : sum.Mean( squad.Alive );
    }

    // A ship flying an order of its own rather than its squad's.
    internal bool FliesAlone( int ship ) => (uint)ship < (uint)Count && _ships.Orders[ship].Detached;

    private Order EffectiveOrder( FleetSelection selected ) => selected.IsShip && _ships.Orders[selected.Ship].Detached
        ? _ships.Orders[selected.Ship] : _squads[selected.Squad].Order;

    internal bool Orbiting( FleetSelection selected ) => EffectiveOrder( selected ).Body != 0;

    internal FlightPlan Plan( FleetSelection selected ) {
        var order = EffectiveOrder( selected );
        int engaged = (order.Enemy != 0 ? order.Enemy : order.Pursuit) - 1;
        if ( Alive( engaged ) ) return new( FlightOrder.Attack, _ships.Positions[engaged], -1, engaged );
        if ( order.Body != 0 ) {
            int body = order.Body - 1;
            if ( Frontier ) {
                var plotted = order.Transfer.End > Tick ? order.Transfer.To : Center( selected );
                return new( order.Survey ? FlightOrder.Survey : order.Waypoint && order.Transfer.End > Tick ? FlightOrder.Move : FlightOrder.Orbit,
                    plotted, order.Waypoint ? -1 : body, -1 );
            }
            int count = selected.IsShip && order.Detached ? 1 : Math.Max( 1, ShipCount( selected.Squad ) );
            var (sin, cos) = MathF.SinCos( order.Phase );
            var destination = _bodyStore.Poses[body].Center + new Vector2( cos, sin ) * OrbitRadius( body, count );
            return new( order.Survey ? FlightOrder.Survey : FlightOrder.Orbit, destination, body, -1 );
        }
        var target = order.Target;
        if ( selected.IsShip && !order.Detached )
            target += RotateSlot( _ships.Offsets[selected.Ship], _squads[selected.Squad].Direction );
        return new( WorldPoint.DistanceSquared( Center( selected ), target ) > 1 ? FlightOrder.Move : FlightOrder.Idle, target, -1, -1 );
    }
    internal static bool UsesHaulerModel( HullRole role ) => role is HullRole.Miner or HullRole.Freighter or HullRole.Colony or HullRole.Prospector or HullRole.Tanker;

    internal int ActiveFrigates {
        get {
            int count = 0;
            for ( int squad = 0; squad < SquadCount; ++squad )
                if ( Role( squad ) == HullRole.Frigate ) count += ShipCount( squad );
            return count;
        }
    }

    internal int ActiveProspectors {
        get {
            int count = 0;
            for ( int i = 0; i < SquadCount; ++i )
                if ( IsPlayerSquad( i ) && Role( i ) == HullRole.Prospector ) count += ShipCount( i );
            return count;
        }
    }

    internal int ActiveMiners( ) {
        int count = 0;
        for ( int i = 0; i < SquadCount; ++i )
            if ( IsPlayerSquad( i ) && Role( i ) == HullRole.Miner ) count += ShipCount( i );
        return count;
    }

    internal int FirstPlayerSquad( ) {
        for ( int i = 0; i < SquadCount; ++i )
            if ( IsPlayerSquad( i ) && ShipCount( i ) > 0 ) return i;
        return -1;
    }

    internal int ShipCount( int squad ) => _squads[squad].Alive;
    internal int FirstShip( int squad ) => _squads[squad].First;
    internal bool IsPlayerSquad( int squad ) => _squads[squad].Faction == 0;
    internal bool IsScoutSquad( int squad ) => IsPlayerSquad( squad ) && Role( squad ) == HullRole.Scout;

    internal int FindSquad( WorldPoint point ) {
        int closest = 0;
        float best = float.PositiveInfinity;
        for ( int i = 0; i < SquadCount; ++i ) {
            if ( _squads[i].Faction != 0 || _squads[i].Alive == 0 ) continue;
            float distance = WorldPoint.DistanceSquared( point, _squads[i].Center );
            if ( distance >= best ) continue;
            best = distance;
            closest = i;
        }
        return closest;
    }

    internal FleetSelection Pick( WorldPoint location, bool group, float maxDistance ) {
        int closest = -1;
        float best = maxDistance * maxDistance;
        for ( int i = 0; i < Count; ++i ) {
            if ( !Alive( i ) || SideOf( i ) != 0 ) continue;
            float distance = WorldPoint.DistanceSquared( _ships.Positions[i], location );
            if ( distance >= best ) continue;
            best = distance;
            closest = i;
        }
        return closest >= 0 ? new( _ships.SquadOf[closest], group ? -1 : closest ) : new( FindSquad( location ) );
    }

    internal void Move( int squad, WorldPoint destination ) => Move( new FleetSelection( squad ), destination );

    internal bool Move( FleetSelection selected, WorldPoint destination ) {
        if ( !double.IsFinite( destination.X ) || !double.IsFinite( destination.Y ) )
            throw new ArgumentOutOfRangeException( nameof(destination) );
        var target = destination.Clamp( _targetLimit );
        if ( !CanReach( selected, target ) ) return false;
        SetOrder( selected, Frontier ? PlotTransfer( selected, 0, false, target ) : new Order { Target = target, Detached = selected.IsShip } );
        return true;
    }

    internal bool Orbit( FleetSelection selected, int body ) {
        if ( (uint)body >= (uint)_bodyStore.Poses.Length ) throw new ArgumentOutOfRangeException( nameof(body) );
        if ( Frontier && !CanReach( selected, body ) ) return false;
        var order = OrbitalOrder( selected, body, survey: false );
        order.Construction = 0;
        order.Service = ServiceOrder.None;
        order.Settlement = false;
        if ( TrueScale && IsPlayerSquad( selected.Squad ) && !_stepping && !_dutyOrder ) {
            order.Objective = NavigationObjective;
            if ( !CanReplaceOrbit( selected, order ) ) return false;
        }
        SetOrder( selected, order );
        return true;
    }

    // Why Orbit would refuse this unit and body right now, in words a notice can show, or null when it would take it.
    internal string? OrbitBlock( FleetSelection selected, int body ) {
        if ( (uint)body >= (uint)_bodyStore.Poses.Length ) return "NO SUCH BODY";
        string name = BodyName( body );
        if ( Frontier && !CanReach( selected, body ) ) {
            if ( IsSol && body == CelestialSystem.OuterBelt ) return $"{name} NEEDS THE LONG BURN DRIVE / RESEARCH IT FIRST";
            float au = SolarCatalog.AuOf( Physical.HeliocentricAxis( body ) );
            float reach = SolarCatalog.Scale.UnpoweredReachAu * Flight( selected.Squad ).Range;
            return $"{name} IS {au:0.0} AU OUT, PAST THIS HULL'S {reach:0.0} AU REACH / RESEARCH LONG BURN DRIVE";
        }
        if ( !TrueScale || !IsPlayerSquad( selected.Squad ) || _stepping || _dutyOrder ) return null;
        var order = OrbitalOrder( selected, body, survey: false );
        order.Construction = 0;
        order.Service = ServiceOrder.None;
        order.Settlement = false;
        order.Objective = NavigationObjective;
        var block = ReplaceOrbitBlock( selected, order, out int ship );
        string who = ship >= 0 ? ShipName( ship ) ?? "A SHIP" : "A SHIP";
        return block switch {
            Orbits.OrbitPreviewBlock.Burning => $"{who} IS MID-BURN / ORDER {name} AGAIN WHEN THE BURN ENDS",
            Orbits.OrbitPreviewBlock.NoRoute => $"NO TRANSFER TO {name} FROM HERE NOW / TRY AGAIN LATER OR FROM ORBIT",
            Orbits.OrbitPreviewBlock.Propellant => $"{who} LACKS PROPELLANT FOR {name} / REFUEL AT A DEPOT OR TANKER",
            _ => null
        };
    }

    private Order OrbitalOrder( FleetSelection selected, int body, bool survey ) {
        if ( Frontier ) return PlotTransfer( selected, body, survey );
        var delta = Center( selected ) - _bodyStore.Poses[body].Center;
        return new( ) { Body = (byte)(body + 1), Phase = MathF.Atan2( delta.Y, delta.X ), Detached = selected.IsShip, Survey = survey };
    }

    internal void Rejoin( FleetSelection selected ) {
        if ( !selected.IsShip ) return;
        _ships.Orders[selected.Ship] = new Order { Rejoining = Frontier && _ships.Orders[selected.Ship].Detached };
        RefreshSurveys( );
    }

    private void SetOrder( FleetSelection selected, Order order ) {
        if ( (uint)selected.Squad >= (uint)SquadCount ||
             selected.IsShip && ((uint)selected.Ship >= (uint)Count || _ships.SquadOf[selected.Ship] != selected.Squad) )
            throw new ArgumentOutOfRangeException( nameof(selected) );
        // A player's order takes the squad off AUTO; automation's own orders and the step's don't.
        if ( !_stepping && !_dutyOrder ) _squads[selected.Squad].Automated = false;
        if ( TrueScale && IsPlayerSquad( selected.Squad ) ) order.Objective = NavigationObjective;
        if ( selected.IsShip ) {
            _ships.Orders[selected.Ship] = order;
            if ( TrueScale ) PlanSol( selected );
            RefreshSurveys( );
            return;
        }
        ref var squad = ref _squads[selected.Squad];
        squad.Order = order;
        // A skirmish formation faces its new point at once; a campaign one swings round to it while planning.
        if ( !Frontier && order.Body == 0 && WorldPoint.DistanceSquared( order.Target, squad.Center ) > 0.25f )
            squad.Direction = Vector2.Normalize( order.Target - squad.Center );
        // A ship that flew alone rejoins its squad's formation, except when it is the whole squad: the order was plotted
        // from where that ship already is.
        for ( int i = squad.First; i < squad.First + squad.Count; ++i )
            _ships.Orders[i] = new Order { Rejoining = Frontier && squad.Alive > 1 && (_ships.Orders[i].Detached || _ships.Orders[i].Rejoining) };
        if ( TrueScale ) PlanSol( selected );
        RefreshSurveys( );
    }

    // The orbit a group of count ships, or a facility, holds about body. In Sol that is the body's parking orbit, high
    // above a giant planet, so every orbit a site or a squad holds there is one a ship can actually reach.
    internal float OrbitRadius( int body, int count ) =>
        (TrueScale ? SolParking( body, 0 ) : _bodyStore.Poses[body].Radius * (body == 2 ? 2.4f : 1.35f) + 6) +
        (count == 1 ? 0 : MathF.Sqrt( count ) * Pitch * 0.55f);

    // One fixed tick. The phases always run in this order, and the replay hash depends on it: later phases see what
    // earlier ones wrote this tick. New work joins a named phase rather than reordering them.
    internal void Step( ) {
        bool stepping = _stepping;
        _stepping = true;
        try { AdvanceTick( ); }
        finally { _stepping = stepping; }
    }

    void AdvanceTick( ) {
        // Faction AI: the skirmish rival picks targets before anything moves.
        if ( !Frontier ) UpdateRival( );
        // Ephemeris: body poses for the new tick.
        AdvanceEphemeris( );
        // Spatial index over this tick's starting positions, used by separation and weapons.
        RebuildGrid( );
        // Sensors: every Interval ticks the AI's tactical picture samples these positions, to be read Lag ticks later.
        SampleTactics( );
        // Combat: target acquisition, then volleys resolved in ship order.
        AdvanceAggressiveOrders( );
        ResolveVolley( );
        // Navigation: squads and detached ships move, and capture-zone presence is counted.
        var (cyan, amber) = MoveSquads( );
        if ( !Frontier ) AdvanceSite( cyan, amber );
        // Economy, construction and service on their own counters.
        AdvancePlanets( );
        AdvanceProduction( );
        AdvanceIndustry( );
        AdvanceShipService( );
        AdvanceFuelRendezvous( );
        AdvanceAutomation( );
        ++Tick;
        // Campaign events, dispatches and the Proxima receiver, which read the finished tick.
        AdvanceFrontier( );
        if ( _expeditionArrived ) AdvanceReceiver( );
    }

    private void AdvanceEphemeris( ) {
        _bodyStore.Poses.CopyTo( _bodyStore.PreviousPoses, 0 );
        EvaluateBodies( WorldTick + 1, _bodyStore.Poses );
    }

    private WorldPoint Resolve( ref Order order, int count, out Vector2 tangent ) {
        tangent = Vector2.UnitX;
        if ( order.Body == 0 ) return order.Target;
        int body = order.Body - 1;
        float radius = OrbitRadius( body, count );
        order.Phase = (order.Phase + 14 * (float)StepSeconds / radius) % MathF.Tau;
        var (sin, cos) = MathF.SinCos( order.Phase );
        tangent = new( -sin, cos );
        order.Target = _bodyStore.Poses[body].Center + new Vector2( cos, sin ) * radius;
        return order.Target;
    }

    private static Vector2 RotateSlot( Vector2 offset, Vector2 heading ) =>
        new Vector2( -heading.Y, heading.X ) * offset.X - heading * offset.Y;

    private void AdvanceSite( int cyan, int amber ) {
        Contested = cyan != 0 && amber != 0;
        int dominant = cyan == amber ? -1 : cyan > amber ? 0 : 1;
        if ( dominant != -1 && dominant != Owner ) {
            if ( Capturing != dominant ) {
                CaptureTicks = 0;
                Capturing = dominant;
            }
            if ( ++CaptureTicks == CaptureDuration ) {
                Owner = dominant;
                Capturing = -1;
                CaptureTicks = 0;
                _incomeTicks = 0;
            }
        } else {
            Capturing = -1;
            CaptureTicks = 0;
        }

        if ( Owner != 0 || dominant != 0 || WingsBuilt == WingGoal ) {
            _incomeTicks = 0;
            return;
        }
        if ( ++_incomeTicks == IncomeInterval ) {
            Ore = Math.Min( Ore + IncomeAmount, 999 );
            _incomeTicks = 0;
        }
    }

    // Writes one instance per living ship. Centers are offsets from origin, the camera's render origin, so they keep
    // their precision however far from the Sun the ships are.
    internal int FillInstances( Span<ShipInstance> destination, FleetSelection selected, ReadOnlySpan<bool> selection = default,
        bool groupHulls = false, float interpolation = 1, bool groupMiners = false, bool groupFrigates = false, Span<int> roleCounts = default,
        WorldPoint origin = default ) {
        if ( destination.Length != ActiveCount ) throw new ArgumentException( "Instance span must match the active ship count.", nameof(destination) );
        Span<int> roleOffsets = stackalloc int[roleCounts.Length];
        if ( !roleCounts.IsEmpty ) {
            roleCounts.Clear( );
            for ( int i = 0; i < SquadCount; ++i ) roleCounts[(int)Role( i )] += ShipCount( i );
            int offset = 0;
            for ( int i = 0; i < roleCounts.Length; ++i ) { roleOffsets[i] = offset; offset += roleCounts[i]; }
        }
        int corvettes = ActiveCount, miners = 0, frigates = 0;
        if ( groupHulls ) {
            for ( int i = 0; i < SquadCount; ++i ) {
                if ( IsScoutSquad( i ) ) corvettes -= ShipCount( i );
                if ( groupFrigates && Role( i ) == HullRole.Frigate ) frigates += ShipCount( i );
                if ( groupMiners && UsesHaulerModel( Role( i ) ) ) miners += ShipCount( i );
            }
            corvettes -= miners + frigates;
        }
        int index = 0, frigateIndex = corvettes, scoutIndex = corvettes + frigates, minerIndex = ActiveCount - miners;
        for ( int i = 0; i < SquadCount; ++i ) {
            bool frigate = groupHulls && groupFrigates && Role( i ) == HullRole.Frigate;
            bool scout = groupHulls && IsScoutSquad( i );
            bool miner = groupMiners && UsesHaulerModel( Role( i ) );
            ref readonly var squad = ref _squads[i];
            var tint = Factions.ShipTint( (FactionId)squad.Faction );
            var hull = Frontier ? GameCatalog.Hull( squad.Role ) : null;
            float displayScale = (hull?.Scale ?? (scout ? 0.75f : 1f)) * (TrueScale ? SolarCatalog.Scale.ShipSize : 1);
            int exhaust = Frontier ? (int)squad.Design.Exhaust( squad.Role ) : 0;
            int hullPoints = hull?.HitPoints ?? HullCapacity;
            int end = squad.First + squad.Count;
            for ( int ship = squad.First; ship < end; ++ship ) {
                if ( !Alive( ship ) ) continue;
                bool highlighted = selection.IsEmpty ? ship == selected.Ship || !selected.IsShip && i == selected.Squad : selection[ship];
                var color = squad.Role == HullRole.Colony ? new Vector4( 0.58f, 1.9f, 1.31f, 1 ) : tint;
                if ( highlighted ) color.W = 1.66f;
                var place = VisualPosition( ship, interpolation );
                destination[!roleCounts.IsEmpty ? roleOffsets[(int)squad.Role]++ : frigate ? frigateIndex++ : scout ? scoutIndex++ : miner ? minerIndex++ : index++] = new( place - origin,
                    DrawnHeading( ship, interpolation ), color,
                    new Vector4( DrawnThrust( ship, interpolation ), exhaust + (ship % 173) / 173f,
                        displayScale, (float)_ships.Hull[ship] / hullPoints + (highlighted ? 2 : 0) ), new Vector4( (float)(place.Z - origin.Z), 0, 0, 0 ) );
            }
        }
        return corvettes;
    }

    // account: false leaves out the stores this system shares with its faction, which change whenever another system
    // of the faction earns or spends.
    internal ulong StateHash( bool account = true ) {
        ulong hash = 14695981039346656037;
        if ( Frontier ) {
            Append( (uint)Charter ); Append( (uint)CharterEconomy );
            Append( (uint)_ephemerisEpoch );
            Append( (uint)OreRoyalty );
            foreach ( var project in PlayerFaction.Projects ) Append( (uint)project );
            foreach ( var (shelved, kept) in PlayerFaction.ShelvedResearch ) { Append( (uint)shelved ); Append( (uint)kept.Work ); Append( (uint)kept.Science ); }
            Append( (uint)_pirateControl ); Append( (uint)(_pirateControl >> 32) );
            foreach ( byte damage in _sites.Damage ) Append( damage );
            Append( (uint)_reservedTravelBerths ); Append( (uint)_nextShipName );
            foreach ( int upgrade in _sites.Upgrades ) Append( (uint)upgrade );
            foreach ( byte level in _sites.Levels ) Append( (uint)level );
            foreach ( bool idle in _sites.Idle ) Append( idle ? 1u : 0u );
            foreach ( int pressure in _deskPressure ) Append( (uint)pressure );
            foreach ( int supply in _deskSupply ) Append( (uint)supply );
            foreach ( var hull in WarshipBlueprints ) AppendDesign( Blueprint( hull ) );
            AppendCivilFits( Append );
            Append( _expeditionArrived ? 1u : 0u ); Append( _expeditionDeparted ? 1u : 0u );
            Append( (uint)_nextPatrol ); Append( PaidPatrol ? 1u : 0u );
            Append( (uint)_nextFleetId ); Append( (uint)_raidTick ); Append( (uint)_raidsLaunched );
            Append( (uint)_deposits ); Append( (uint)(_deposits >> 32) ); Append( _secured ? 1u : 0u );
            AppendFood( Append );
            AppendOrganizations( Append );
            AppendFreight( Append );
            AppendVoyages( Append );
            Append( DriveUpgrade ? 1u : 0u ); Append( HabitationUpgrade ? 1u : 0u ); Append( AstrometryUpgrade ? 1u : 0u );
            Append( EscortsUpgrade ? 1u : 0u ); Append( FusionUpgrade ? 1u : 0u );
            Append( (uint)PiracyCycles ); Append( (uint)PirateOreLost ); Append( (uint)PirateEnergyLost );
            Append( (uint)MerchantAgreement ); Append( (uint)MerchantShipments );
            foreach ( var progress in RivalStandings ) {
                Append( (uint)progress.Deadline );
                Append( progress.Winner is { } winner ? (uint)winner + 1 : 0 );
                Append( progress.PlayerCompleted ? 1u : 0u );
            }
            Append( account ? (uint)Energy : 0 ); Append( (uint)ShipsLaunched ); Append( (uint)CorvettesLaunched ); Append( (uint)_researchWork ); Append( ActiveResearch is { } topic ? (uint)topic + 1 : 0 );
            Append( (uint)_researchScience ); Append( unchecked((uint)_oreCarry) ); Append( unchecked((uint)_energyCarry) ); Append( (uint)_scienceCarry );
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                Append( (uint)_yardQueues.ReadyTick[body] ); Append( (uint)_yardQueues.Size( body ) );
                foreach ( var order in YardQueue( body ) ) {
                    Append( (uint)order.Hull ); AppendDesign( order.Design );
                    Append( (uint)order.Cost.Ore ); Append( (uint)order.Cost.Energy ); Append( (uint)order.Duration );
                }
                foreach ( var facility in Facilities ) {
                    var site = Construction( body, facility );
                    Append( (uint)(site.Worker?.Squad ?? -1) ); Append( (uint)(site.Worker?.Ship ?? -1) );
                    AppendVector( site.Orbit ); Append( site.Working ? 1u : 0u ); Append( site.Paused ? 1u : 0u );
                    if ( SiteRemaining( body, facility ) > 0 && site.Paid is { } cost ) {
                        Append( (uint)cost.Ore ); Append( (uint)cost.Energy ); Append( (uint)cost.Science );
                    }
                }
            }
        }
        Append( (uint)SystemIndex ); Append( (uint)Tick ); Append( (uint)Count ); Append( (uint)SquadCount ); Append( _seed );
        Append( (uint)Owner ); Append( (uint)Capturing ); Append( (uint)CaptureTicks ); Append( Contested ? 1u : 0u );
        Append( (uint)ShotsFired ); Append( (uint)ShipsLost ); Append( account ? (uint)Science : 0 ); Append( WeaponUpgrade ? 1u : 0u ); Append( (uint)YardBody ); Append( (uint)YardRemaining ); Append( IndustryUpgrade ? 1u : 0u );
        Append( (uint)_wingFinishTick ); Append( (uint)QueuedWings );
        for ( int i = 0; i < QueuedWings; ++i ) Append( (uint)_wingQueue[i].Duration );
        for ( int body = 0; body < _bodyStore.Poses.Length; ++body ) {
            Append( (uint)(_sites.SurveyUnits[body]?.Squad ?? -1) ); Append( (uint)(_sites.SurveyUnits[body]?.Ship ?? -1) );
            Append( (uint)_sites.Survey[body] ); Append( (uint)_sites[PlanetFacility.Mine][body] ); Append( (uint)_sites[PlanetFacility.Lab][body] );
            if ( Frontier ) {
                Append( BitConverter.SingleToUInt32Bits( _sites.SurveySweep[body] ) ); Append( _sites.Finds[body] );
                Append( (uint)_population[body] ); Append( (uint)_nextGrowth[body] ); Append( (uint)_colonyWork[body] ); Append( (uint)_climateReady[body] );
                Append( (uint)(_colonyShips[body]?.Squad ?? -1) ); Append( (uint)(_colonyShips[body]?.Ship ?? -1) );
                foreach ( var facility in Facilities ) Append( (uint)_sites[facility][body] );
            }
        }
        Append( account ? (uint)Ore : 0 ); Append( (uint)WingsBuilt ); Append( (uint)_incomeTicks ); Append( _rivalPatrol ? 1u : 0u ); Append( _battle ? 1u : 0u );
        for ( int i = 0; i < SquadCount; ++i ) {
            ref readonly var squad = ref _squads[i];
            Append( (uint)squad.Count ); Append( (uint)squad.Faction );
            if ( Frontier ) { Append( (uint)squad.FleetId ); Append( (uint)squad.Role ); Append( (uint)squad.Stance ); AppendDesign( squad.Design ); }
            AppendPoint( squad.Home ); AppendPoint( squad.Center ); AppendVector( squad.Direction ); AppendOrder( squad.Order );
        }
        for ( int i = 0; i < Count; ++i ) {
            AppendVector( _ships.Offsets[i] ); AppendPoint( _ships.Positions[i] );
            AppendVector( _ships.Velocities[i] ); AppendVector( _ships.Headings[i] ); AppendOrder( _ships.Orders[i] );
            Append( _ships.Hull[i] ); Append( (uint)_ships.NextShot[i] );
            if ( Frontier ) {
                Append( _ships.Shield[i] ); Append( _ships.Armor[i] ); Append( (uint)_ships.LastHit[i] );
                if ( _ships.Orders[i].Service == ServiceOrder.Refit ) AppendDesign( _ships.RefitDesigns[i] );
            }
        }
        return hash;

        void AppendDesign( ShipDesign design ) {
            Append( (uint)design.Weapon ); Append( (uint)design.Plates ); Append( (uint)design.Shielding );
            Append( (uint)design.Computer ); Append( (uint)design.Reactor ); Append( (uint)design.Drive );
            // Fittings only join the hash once a design carries any, so older runs keep their hashes.
            var fit = design.Fit;
            if ( !fit.IsStandard ) { Append( 0x46495400u ); Append( fit.Tanks | (uint)fit.Engine << 8 | (uint)fit.Hold << 16 | (uint)fit.Gear << 24 ); }
            // Hardpoints likewise only join once one is filled.
            if ( design.Mounts != 0 ) { Append( 0x4D4E5400u ); Append( (uint)design.Mounts ); Append( (uint)(design.Mounts >> 32) ); }
        }

        void AppendOrder( Order order ) {
            AppendPoint( order.Target ); Append( BitConverter.SingleToUInt32Bits( order.Phase ) );
            if ( Frontier ) {
                var leg = order.Transfer;
                Append( BitConverter.SingleToUInt32Bits( order.Radius ) ); Append( order.Waypoint ? 1u : 0u ); Append( order.Rejoining ? 1u : 0u );
                Append( (uint)order.Pursuit ); Append( order.Construction ); Append( order.Settlement ? 1u : 0u ); Append( (uint)order.Service ); Append( (uint)order.ServiceTicks );
                Append( (uint)leg.Start ); Append( (uint)leg.End ); AppendPoint( leg.From ); AppendPoint( leg.To );
                AppendVector( leg.Departure ); AppendVector( leg.Arrival ); AppendVector( leg.Bend );
                Append( order.HoldBody ); Append( BitConverter.SingleToUInt32Bits( order.HoldPhase ) ); Append( BitConverter.SingleToUInt32Bits( order.HoldRadius ) );
            }
            Append( order.Body ); Append( order.Detached ? 1u : 0u ); Append( order.Survey ? 1u : 0u ); Append( (uint)order.Enemy );
        }

        void AppendPoint( WorldPoint value ) {
            AppendDouble( value.X );
            AppendDouble( value.Y );
        }
        void AppendDouble( double value ) {
            ulong bits = BitConverter.DoubleToUInt64Bits( value );
            Append( (uint)bits );
            Append( (uint)(bits >> 32) );
        }
        void AppendVector( Vector2 value ) {
            Append( BitConverter.SingleToUInt32Bits( value.X ) );
            Append( BitConverter.SingleToUInt32Bits( value.Y ) );
        }

        void Append( uint bits ) {
            for ( int i = 0; i < 32; i += 8 )
                hash = unchecked((hash ^ (byte)(bits >> i)) * 1099511628211);
        }
    }

    private void AddFleet( int ships, int faction ) {
        int squads = Math.Min( ships, SquadsPerFaction );
        for ( int i = 0; i < squads; ++i ) {
            float angle = -0.93f + 1.86f * (i + 0.5f) / squads;
            float radius = BoardRadius * (i % 2 == 0 ? 0.56f : 0.77f);
            var home = new Vector2( MathF.Cos( angle ) * (faction == 0 ? -1 : 1), MathF.Sin( angle ) ) * radius;
            AddSquad( ships / squads + (i < ships % squads ? 1 : 0), faction, home, faction == 0 && i is 0 or 3 ? HullRole.Scout : HullRole.Corvette );
        }
    }

    internal static int MaxHull( HullRole role ) => GameCatalog.Hull( role ).HitPoints;
    internal int ShipGeneration( int ship ) => _ships.Generation[ship];

    private int AddSquad( int count, int faction, WorldPoint center, HullRole role = HullRole.Corvette, ShipDesign design = default ) {
        int squadIndex = SquadCount, first = Count;
        if ( Frontier ) {
            for ( int i = 0; i < SquadCount; ++i ) {
                if ( _squads[i].Alive != 0 || _squads[i].Count != count || _squads[i].Faction != faction ) continue;
                squadIndex = i;
                first = _squads[i].First;
                ClearRetiredOrders( i, first, count );
                break;
            }
        }
        var heading = faction == 0 ? Vector2.UnitX : -Vector2.UnitX;
        int columns = (int)MathF.Ceiling( MathF.Sqrt( count * 1.6f ) );
        var mean = Vector2.Zero;
        for ( int i = 0; i < count; ++i ) {
            int row = count <= 10 ? (int)((MathF.Sqrt( 8 * i + 1 ) - 1) * 0.5f) : i / columns;
            float column = count <= 10 ? i - row * (row + 2) * 0.5f : i % columns + (row & 1) * 0.5f;
            var jitter = (new Vector2( NextUnit( ), NextUnit( ) ) - new Vector2( 0.5f )) * 0.28f;
            var local = new Vector2( column, row * 0.91f ) * Pitch + jitter;
            _ships.Offsets[first + i] = local;
            mean += _ships.Offsets[first + i];
        }
        mean /= count;
        for ( int i = first; i < first + count; ++i ) {
            _ships.Offsets[i] -= mean;
            _ships.PreviousPositions[i] = _ships.Positions[i] = center + RotateSlot( _ships.Offsets[i], heading );
            _ships.SquadOf[i] = squadIndex;
            ++_ships.Generation[i];
            if ( Frontier ) _shipNames[i] = faction == (int)FactionId.Sol ? AssignShipName( role ) : null;
            _ships.Orders[i] = default;
            _ships.Velocities[i] = default;
            _ships.Thrust[i] = 0;
            _ships.Spins[i] = 0;
            _ships.Incoming[i] = 0;
            _ships.RailIncoming[i] = 0;
            _ships.NextShot[i] = Frontier ? Tick : 0;
            _ships.LastHit[i] = Frontier ? Tick : 0;
            _ships.Hull[i] = (byte)(Frontier ? MaxHull( role ) : HullCapacity);
            _ships.Shield[i] = Frontier && IsWarship( role ) ? (byte)design.Shield : (byte)0;
            _ships.Armor[i] = Frontier && IsWarship( role ) ? (byte)design.Armor : (byte)0;
            _ships.PreviousHeadings[i] = _ships.Headings[i] = heading;
        }
        if ( squadIndex == SquadCount ) Count += count;
        _squads.Place( squadIndex, new Squad { First = first, Count = count, Alive = count, Faction = faction, Home = center, Center = center,
            FleetId = ++_nextFleetId, Role = role, Design = design, Anchor = center, Direction = heading, Order = new Order { Target = center } } );
        if ( TrueScale )
            for ( int i = first; i < first + count; ++i ) PlaceSolShip( i, role, faction );
        return squadIndex;
    }

    private float NextUnit( ) {
        _seed = unchecked(_seed + 0x9E3779B9u);
        uint bits = _seed;
        bits = unchecked((bits ^ (bits >> 16)) * 0x85EBCA6Bu);
        bits = unchecked((bits ^ (bits >> 13)) * 0xC2B2AE35u);
        return ((bits ^ (bits >> 16)) >> 8) * (1f / 16_777_216);
    }
}
