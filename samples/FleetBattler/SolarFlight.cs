using System.Numerics;
using FleetBattler.Orbits;

namespace FleetBattler;

// How a drawn route point moves as the chart's time moves on: the planet it is drawn about, the moment that planet is
// taken at, and how much of the planet's motion since then it follows (1 about the planet, 0 for a point fixed in
// space, and between the two on a climb out of the planet's sphere).
internal readonly record struct RouteAnchor( int Planet, double Time, float Follow );

// The campaign's solar system at true scale. Sol's world unit is the kilometre: the Sun, the planets and the moons sit
// where the ephemeris puts them on the campaign's calendar, on their real, tilted orbits and at their real sizes, so the
// Moon is 384,000 km from Earth and the Sun is a hundred Earths across.
//
// Ships here are flown, not animated. Every ship has a row in a FlightStore, holding its state about whichever body's
// sphere of influence it is in, and a Pilot that turns its orders into burns: an orbit order becomes a goal to settle
// into orbit about that body, an attack becomes a goal to meet the target ship. The FlightSystem moves every row along
// its conic, or through its burn, by the calendar time each tick spans, and the ship's world position is its body's
// position plus its row's. So a trip takes what the physics says it takes: days to the Moon, months to Mars, and longer
// than a hull's tanks allow to the outer planets until better drives come.
//
// Orders keep the shape the rest of the game reads. An order is in transit (Transfer.End past the current tick) until
// its ships have settled into their orbit, and Transfer.End is when the pilot expects to arrive. Gameplay that waits on
// an arrival, such as a survey or a service, sees the same thing it saw on the old board.
internal sealed partial class FleetSimulation {
    private FlightStore? _flight;
    private PilotStore? _pilots;
    // The order each ship's pilot was last given, so a pilot is only re-tasked when its orders change.
    private PilotGoal[]? _assigned;

    // The ephemeris this system is flown on: Sol's, or Proxima's from its fixture.
    private Ephemeris SolSystem => Physical.Ephemeris;

    // How far an astronomical unit is in Sol's world units, kilometres. It stands in for the board's radius in Sol, so a
    // zoom or reach measured in board radii is one measured in AU.
    internal const float AuKm = (float)Ephemeris.AstronomicalUnit;

    // Seconds since J2000 at a world tick on Sol's calendar.
    internal double SolSeconds( int worldTick ) => CampaignCalendar.Current.StartSeconds + CalendarTick( worldTick ) * 60.0;
    internal double SolNow => SolSeconds( WorldTick );

    // Every body at its true position (heliocentric, km) and true radius at time t.
    internal void SolPoses( double t, Span<BodyPose> bodies ) {
        var system = SolSystem;
        Span<Vector3d> positions = stackalloc Vector3d[system.Count];
        Span<Vector3d> velocities = stackalloc Vector3d[system.Count];
        // The flight step reads this same instant again for every coasting ship (see Ephemeris.Prime).
        system.Prime( t );
        system.Evaluate( t, positions, velocities );
        for ( int i = 0; i < bodies.Length; ++i )
            bodies[i] = new( new WorldPoint( positions[i].X, positions[i].Y, positions[i].Z ), (float)system.Radius[i] );
    }

    private void OpenSolFlight( int capacity ) {
        if ( SolSystem.Count != _bodyStore.Count )
            throw new InvalidDataException( $"{Physical.File}.json and the ephemeris disagree on how many bodies the system has." );
        _flight = new FlightStore( capacity );
        // The board turns a hull OrbitalTurnStep radians a tick, so a half turn takes pi / OrbitalTurnStep ticks.
        _pilots = new PilotStore( capacity ) { TurnSeconds = Math.PI / OrbitalTurnStep * 60 * Pacing.CalendarMinutesPerTick };
        _assigned = new PilotGoal[capacity];
    }

    // The body whose sphere of influence holds a point: the deepest one, so a point near the Moon is the Moon's.
    internal int SolHost( WorldPoint point ) {
        var system = SolSystem;
        int host = 0;
        for ( bool deeper = true; deeper; ) {
            deeper = false;
            for ( int body = 1; body < system.Count; ++body ) {
                if ( system.Parent[body] != host || system.SphereOfInfluence[body] <= 0 ) continue;
                double reach = system.SphereOfInfluence[body];
                if ( WorldPoint.DistanceSquared( point, _bodyStore.Poses[body].Center ) >= reach * reach ) continue;
                host = body;
                deeper = true;
                break;
            }
        }
        return host;
    }

    // The planet whose space holds a point: the planet itself for a point about it or one of its moons, 0 between the
    // planets.
    internal int SolPlanetSpace( WorldPoint point ) {
        var system = SolSystem;
        int host = SolHost( point );
        while ( host > 0 && system.Parent[host] != 0 ) host = system.Parent[host];
        return host;
    }

    // Where a ship parks at a body: the pilot's low parking orbit, or for a giant planet whose low orbits are too fast
    // to capture into, the height where a circular orbit slows to scale.json's parking speed, kept well inside the
    // planet's sphere of influence. The Sun has no such limit. Each further ship of a squad parks a little higher, so a
    // squad keeps a loose formation instead of piling onto one point.
    private float SolParking( int body, int slot ) {
        var system = SolSystem;
        double radius = Pilot.Parking( system, body );
        if ( body != 0 ) {
            double speed = SolarCatalog.Scale.ParkingSpeedKms;
            radius = Math.Max( radius, Math.Min( system.Mu[body] / (speed * speed), system.SphereOfInfluence[body] * .25 ) );
        }
        return (float)radius + slot * Pitch;
    }

    private static Vector3d Relative( WorldPoint point, WorldPoint origin ) => new( point.X - origin.X, point.Y - origin.Y, point.Z - origin.Z );

    private static Drive DriveOf( HullRole role ) => Drive.Hulls[role.ToString( )];

    // A ship's drive as its faction builds it: the hull's nuclear-thermal drive, with the exhaust speed of the best drive
    // research the player has finished (research.json's exhaustPercent). Delta-v grows with exhaust speed, so the Long
    // Burn Drive is what puts Jupiter and the outer planets in reach.
    private Drive ShipDrive( HullRole role, int faction ) {
        var drive = DriveOf( role );
        if ( faction != 0 ) return drive;
        int percent = 100;
        // Every project counts, the data-only ones research.json adds after the built-in topics included.
        for ( var topic = (ResearchTopic)0; (int)topic < ResearchCatalog.Current.Count; ++topic )
            if ( Researched( topic ) ) percent = Math.Max( percent, Tech( topic ).ExhaustPercent );
        return drive with { ExhaustKmS = drive.ExhaustKmS * percent / 100 };
    }

    // A design's drive as the player's yards would build it today, for the ship designer.
    internal Drive DesignDrive( HullRole role, HullFit fit ) => fit.Apply( ShipDrive( role, 0 ) );

    // A ship's drive as built for its squad's design: the faction's drive with the design's tanks, engine and hold.
    private Drive ShipDrive( int ship ) => ShipDrive( ship, Role( SquadronOf( ship ) ), _flight!.Faction[ship] );
    private Drive ShipDrive( int ship, HullRole role, int faction ) => _squads[SquadronOf( ship )].Design.Fit.Apply( ShipDrive( role, faction ) );

    // After a refit changes a ship's fittings, its flight row takes the new drive; propellant and cargo it can no
    // longer hold are left at the yard, and a port fills the rest.
    private void RefitSolShip( int ship ) {
        if ( _flight is not { } flight || ship >= flight.Count ) return;
        var drive = ShipDrive( ship );
        double propellant = Math.Clamp( flight.Tons[ship] - flight.InertTons( ship ), 0, drive.PropellantTons );
        flight.DryTons[ship] = drive.DryTons;
        flight.ThrustKn[ship] = drive.ThrustKn;
        flight.ExhaustKmS[ship] = drive.ExhaustKmS;
        flight.CargoCapacity[ship] = drive.CargoCapacity;
        flight.CargoTons[ship] = Math.Min( flight.CargoTons[ship], drive.CargoCapacity );
        flight.Tons[ship] = drive.DryTons + flight.CargoTons[ship] + propellant;
    }

    // Gives a new ship its flight row: in a circular orbit about the body whose sphere it starts in, prograde in the
    // ecliptic, and no lower than that body's parking orbit.
    private void PlaceSolShip( int ship, HullRole role, int faction ) {
        var position = _ships.Positions[ship];
        int host = SolHost( position );
        var offset = Relative( position, _bodyStore.Poses[host].Center );
        double low = Pilot.Parking( SolSystem, host );
        if ( offset.Length < low ) offset = offset.Length > 1e-6 ? offset.Normalized * low : new Vector3d( low, 0, 0 );
        PutSolShip( ship, role, faction, host, offset );
    }

    private void PutSolShip( int ship, HullRole role, int faction, int host, Vector3d offset ) {
        double speed = Math.Sqrt( SolSystem.Mu[host] / offset.Length );
        var along = Vector3d.Cross( Vector3d.UnitZ, offset );
        if ( along.LengthSquared < 1e-12 ) along = Vector3d.UnitX;
        _flight!.Put( ship, ShipDrive( ship, role, faction ), host, offset, along.Normalized * speed, (byte)faction, faction == 0 );
        _pilots!.Release( ship );
        _assigned![ship] = default;
        WriteSolShip( ship, snap: true );
        _ships.PreviousPositions[ship] = _ships.Positions[ship];
        _ships.PreviousHeadings[ship] = _ships.Headings[ship];
    }

    // Parks a squad in orbit about host, spread around it from where the squad is.
    private void ParkSol( int squadIndex, int host ) {
        ref var squad = ref _squads[squadIndex];
        var from = Relative( squad.Center, _bodyStore.Poses[host].Center );
        double start = Math.Atan2( from.Y, from.X );
        squad.Order = new Order { Body = (byte)(host + 1) };
        for ( int ship = squad.First, slot = 0; ship < squad.First + squad.Count; ++ship, ++slot ) {
            if ( !Alive( ship ) ) continue;
            double radius = SolParking( host, slot ), angle = start + slot * Pitch / radius;
            PutSolShip( ship, squad.Role, squad.Faction, host, new Vector3d( Math.Cos( angle ) * radius, Math.Sin( angle ) * radius, 0 ) );
            _pilots!.Assign( _flight!, ship, _assigned![ship] = PilotGoal.Orbit( host, radius ) );
        }
        squad.Center = squad.Anchor = _ships.Positions[squad.First];
    }

    // An order to take up orbit about host, or, with a waypoint, to fly to that point: an orbit about whichever body's
    // sphere holds it, at its distance from that body. The ships are in transit from now until their pilots settle them.
    private Order SolOrder( FleetSelection unit, int host, bool survey, WorldPoint? waypoint, float orbitRadius = 0 ) {
        var previous = EffectiveOrder( unit );
        if ( waypoint is { } point ) {
            int around = SolHost( point );
            float radius = MathF.Max( WorldPoint.Distance( point, _bodyStore.Poses[around].Center ), (float)Pilot.Parking( SolSystem, around ) );
            return new Order {
                Body = (byte)(around + 1), Radius = radius, Survey = survey, Detached = unit.IsShip, Waypoint = true, Target = point,
                Transfer = InTransit( Center( unit ), point )
            };
        }
        if ( previous.Body == host + 1 && !previous.Waypoint && previous.Radius == orbitRadius &&
             previous.Enemy == 0 && previous.FuelTarget == 0 && previous.Service == ServiceOrder.None && previous.Construction == 0 && (!unit.IsShip || previous.Detached || ShipCount( unit.Squad ) == 1) ) {
            previous.Survey = survey;
            previous.Detached = unit.IsShip;
            return previous;
        }
        var to = _bodyStore.Poses[host].Center;
        return new Order { Body = (byte)(host + 1), Radius = orbitRadius, Survey = survey, Detached = unit.IsShip,
            Target = to, Transfer = InTransit( Center( unit ), to ) };
    }

    private Transfer InTransit( WorldPoint from, WorldPoint to, int start = -1, int end = -1 ) =>
        new( start < 0 ? Tick : start, Math.Max( end, Tick + 1 ), from, to, default, default, default );

    // What a ship's pilot is told to do under an order.
    internal TransitObjective NavigationObjective { get; set; }
    internal void CycleNavigationObjective( ) => NavigationObjective = (TransitObjective)(((int)NavigationObjective + 1) % 3);

    private PilotGoal SolGoal( in Order order, int ship, int slot ) =>
        SolGoalCore( order, ship, slot ) with { Objective = order.Objective };

    private PilotGoal SolGoalCore( in Order order, int ship, int slot ) {
        int contact = order.Enemy - 1;
        if ( order.FuelTarget > 0 && Alive( order.FuelTarget - 1 ) &&
             ShipGeneration( order.FuelTarget - 1 ) == order.FuelGeneration )
            return PilotGoal.Meet( order.FuelTarget - 1, 5 );
        if ( Alive( contact ) ) return PilotGoal.Meet( contact, StandOff( ship ) );
        if ( order.Body != 0 ) {
            int body = order.Body - 1;
            if ( order.Construction != 0 ) return ConstructionBerth( body, (PlanetFacility)(order.Construction - 1) );
            return PilotGoal.Orbit( body, order.Radius > 0 ? order.Radius + slot * Pitch : SolParking( body, slot ) );
        }
        int host = SolHost( order.Target );
        float radius = MathF.Max( WorldPoint.Distance( order.Target, _bodyStore.Poses[host].Center ), SolParking( host, slot ) );
        return PilotGoal.Orbit( host, radius );
    }

    private float StandOff( int ship ) => SideOf( ship ) == 0 && WeaponUpgrade ? 12 : 10;

    // An already flying unit keeps its current goal until a replacement can be planned from its current state.
    // Preview uses an independent flight row and pilot; a rejection never cancels burns or changes orders or AUTO.
    bool CanReplaceOrbit( FleetSelection unit, in Order order ) => ReplaceOrbitBlock( unit, order, out _ ) == OrbitPreviewBlock.None;

    // The first reason a ship of the unit can't take the order now, and which ship.
    OrbitPreviewBlock ReplaceOrbitBlock( FleetSelection unit, in Order order, out int blocked ) {
        blocked = -1;
        ref readonly var squad = ref _squads[unit.Squad];
        var flight = _flight!;
        var pilots = _pilots!;
        var preview = _orbitPreview ??= new( );
        for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship ) {
            if ( unit.IsShip && ship != unit.Ship || !Alive( ship ) || HeldOnVoyage( ship ) || !pilots.Active[ship] ||
                 pilots.Phase[ship] is PilotPhase.Idle or PilotPhase.Arrived or PilotPhase.Lost or PilotPhase.Stranded ) continue;
            var goal = SolGoal( order, ship, ship - squad.First );
            if ( _assigned![ship] == goal ) continue;
            var block = preview.Check( SolSystem, flight, ship, goal, SolNow, pilots.TurnSeconds );
            if ( block != OrbitPreviewBlock.None ) { blocked = ship; return block; }
        }
        return OrbitPreviewBlock.None;
    }

    OrbitOrderPreview? _orbitPreview;

    // Navigation's motion phase in Sol: orders become pilot goals, the flight system moves every ship by the time this
    // tick spans, the pilots plan their next burns, and the ships' world positions follow their rows.
    private void MoveSolShips( ) {
        _motion.BeginPlanning( Count );
        var flight = _flight!;
        var pilots = _pilots!;
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 ) continue;
            if ( squad.Order.Pursuit != 0 ) squad.Order = new Order { Enemy = squad.Order.Pursuit, Target = squad.Center };
            if ( squad.Order.Enemy != 0 ) {
                Chase( ref squad.Order, squad.Center, SquadVelocity( i ), i, out _ );
                if ( squad.Faction == 0 && squad.Order.Enemy == 0 ) squad.Order = ResumeOrbit( new( i ), squad.Center );
            }
            for ( int ship = squad.First, slot = 0; ship < squad.First + squad.Count; ++ship, ++slot ) {
                _ships.PreviousPositions[ship] = _ships.Positions[ship];
                _ships.PreviousHeadings[ship] = _ships.Headings[ship];
                if ( !Alive( ship ) ) {
                    Ground( ship );
                    continue;
                }
                if ( HeldOnVoyage( ship ) ) continue;
                ref var solo = ref _ships.Orders[ship];
                if ( solo.Rejoining ) solo = default;
                if ( solo.Detached && solo.Pursuit != 0 ) solo = new Order { Enemy = solo.Pursuit, Target = _ships.Positions[ship], Detached = true };
                if ( solo.Detached && solo.Enemy != 0 ) {
                    Chase( ref solo, _ships.Positions[ship], _ships.Velocities[ship], i, out _ );
                    if ( squad.Faction == 0 && solo.Enemy == 0 ) solo = ResumeOrbit( new( i, ship ), _ships.Positions[ship] );
                }
                var goal = SolGoal( solo.Detached ? solo : squad.Order, ship, slot );
                if ( pilots.Active[ship] && _assigned![ship] == goal ) continue;
                pilots.Assign( flight, ship, goal );
                _assigned![ship] = goal;
            }
        }
       
        double now = SolSeconds( WorldTick ), next = SolSeconds( WorldTick + 1 );
        if ( _preStepTons.Length < Capacity ) {
            Array.Resize( ref _preStepTons, Capacity );
            Array.Resize( ref _burnPulseAt, Capacity );
            Array.Resize( ref _burnPulseGeneration, Capacity );
        }
        flight.Tons.AsSpan( 0, Count ).CopyTo( _preStepTons );
        FlightSystem.Step( SolSystem, flight, now, next - now, Scheduler );
        long pulseAt = Environment.TickCount64;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) || flight.Tons[ship] >= _preStepTons[ship] - 1e-6 ) continue;
            _burnPulseAt[ship] = pulseAt;
            _burnPulseGeneration[ship] = ShipGeneration( ship );
        }
        Pilot.Step( SolSystem, flight, pilots, next );
        for ( int ship = 0; ship < Count; ++ship )
            if ( Alive( ship ) && !HeldOnVoyage( ship ) ) {
                WriteSolShip( ship );
                Refuel( ship );
                DrawFromFuelHold( ship );
            }
       
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Alive == 0 ) continue;
            squad.Order.Transfer = Progress( squad.Order, i, -1 );
            if ( squad.Order.Enemy == 0 && squad.Order.Body != 0 ) squad.Anchor = squad.Order.Target = _bodyStore.Poses[squad.Order.Body - 1].Center;
            for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship ) {
                ref var solo = ref _ships.Orders[ship];
                if ( Alive( ship ) && solo.Detached ) solo.Transfer = Progress( solo, i, ship );
            }
        }
    }

    // Assign the goal immediately so the order shows up while paused. Moving-target searches wait for a simulation tick.
    private void PlanSol( FleetSelection unit ) {
        ref var squad = ref _squads[unit.Squad];
        var flight = _flight!;
        var pilots = _pilots!;
        for ( int ship = squad.First, slot = 0; ship < squad.First + squad.Count; ++ship, ++slot ) {
            if ( !Alive( ship ) || ship >= _flight!.Count || unit.IsShip && ship != unit.Ship || HeldOnVoyage( ship ) ) continue;
            ref var solo = ref _ships.Orders[ship];
            if ( solo.Rejoining ) solo = default;
            if ( !unit.IsShip && solo.Detached ) continue;
            Refuel( ship );
            var goal = SolGoal( solo.Detached ? solo : squad.Order, ship, slot );
            if ( !pilots.Active[ship] || _assigned![ship] != goal || pilots.Phase[ship] == PilotPhase.Stranded ) {
                pilots.Assign( flight, ship, goal );
                _assigned![ship] = goal;
            }
            if ( goal.Ship < 0 ) Pilot.Update( SolSystem, flight, pilots, ship, SolNow );
        }
        if ( unit.IsShip ) _ships.Orders[unit.Ship].Transfer = Progress( _ships.Orders[unit.Ship], unit.Squad, unit.Ship );
        else squad.Order.Transfer = Progress( squad.Order, unit.Squad, -1 );
    }

    // A dead ship's row stops flying, and its pilot stands down.
    private void Ground( int ship ) {
        if ( ship >= _flight!.Count ) return;
        _flight.Mode[ship] = FlightMode.Down;
        _pilots!.Release( ship );
        _assigned![ship] = default;
    }

    // A ship's world position, velocity and heading from its flight row. A coasting ship holds its attitude, as a real
    // one does, rather than swinging round to follow its velocity; it turns only to line up for its next burn, and holds
    // the burn's line while burning. A tick of the campaign calendar is many minutes of flight, so the drawn turn is held
    // to the same rate per tick as everywhere else, and a ship never snaps from one heading to another. Its thrust always
    // follows the burn itself; only the drawing lags if a burn comes sooner than the turn can finish. snap sets the
    // heading outright, for a ship just placed.
    private void WriteSolShip( int ship, bool snap = false ) {
        var flight = _flight!;
        var body = _bodyStore.Poses[flight.Body[ship]].Center;
        var position = flight.Position[ship];
        var velocity = flight.Velocity[ship];
        _ships.Positions[ship] = body.Offset( position.X, position.Y, position.Z );
        _ships.Velocities[ship] = new( (float)velocity.X, (float)velocity.Y );
        Vector3d? aim = null;
        if ( flight.Mode[ship] == FlightMode.Burn ) aim = flight.BurnSteer[ship] switch {
            Orbits.Steering.Prograde => velocity,
            Orbits.Steering.Retrograde => -velocity,
            _ => flight.BurnAxis[ship]
        };
        else if ( flight.Planned[ship] ) {
            var burn = flight.Plan[ship];
            aim = burn.Steer switch {
                Orbits.Steering.Prograde => velocity,
                Orbits.Steering.Retrograde => -velocity,
                _ => burn.DeltaV
            };
        }
        var current = _ships.Headings[ship];
        bool unset = snap || current.LengthSquared( ) < 0.5f;
        var facing = aim ?? (unset ? velocity : default);
        var flat = new Vector2( (float)facing.X, (float)facing.Y );
        if ( flat.LengthSquared( ) > 1e-12f ) {
            var goal = Vector2.Normalize( flat );
            _ships.Headings[ship] = unset ? goal : Steering.TurnToward( current, goal, OrbitalTurnStep );
        }
        _ships.Thrust[ship] = flight.Mode[ship] == FlightMode.Burn ? 1 : 0;
    }

    // A ship settled in orbit where its faction keeps supplies tops its tanks up: Earth and its Moon, any world the
    // player has settled, any body with a working depot or a skimmer drawing propellant from its atmosphere, and, for
    // every other faction, wherever it stops, since their logistics are off the chart.
    private void Refuel( int ship ) {
        var pilots = _pilots!;
        // A ship parked for its launch window fills up too, before it leaves: the course it waits for was planned on the
        // tanks it had, and the wait is the last chance to top them up.
        if ( pilots.Phase[ship] is not (PilotPhase.Arrived or PilotPhase.Trimming or PilotPhase.Stranded or PilotPhase.Waiting) ) return;
        var flight = _flight!;
        if ( flight.Mode[ship] != FlightMode.Coast ) return;
        if ( pilots.Phase[ship] == PilotPhase.Waiting && flight.Planned[ship] ) return;
        int body = flight.Body[ship];
        bool supplied = SideOf( ship ) != 0 || RefuelsAt( body );
        if ( !supplied ) return;
        if ( pilots.Phase[ship] == PilotPhase.Stranded ) {
            var orbit = Kepler.Elements( flight.Position[ship], flight.Velocity[ship], SolSystem.Mu[body], SolNow );
            if ( !orbit.Bound || orbit.Periapse <= SolSystem.Radius[body] || orbit.Apoapse >= SolSystem.SphereOfInfluence[body] ) return;
        }
        var drive = ShipDrive( ship );
        bool refit = flight.ExhaustKmS[ship] < drive.ExhaustKmS;
        // The hold of a ship about to leave stays as it was loaded: a tanker sent on a rescue carries the shortfall it
        // was given, light enough for the trip.
        bool waiting = pilots.Phase[ship] == PilotPhase.Waiting;
        if ( !refit && flight.Tons[ship] >= drive.FullTons + flight.CargoTons[ship] && (waiting || flight.CargoTons[ship] >= flight.CargoCapacity[ship]) ) return;
        // A port also refits a ship with the newest drive its faction has researched.
        flight.ExhaustKmS[ship] = drive.ExhaustKmS;
        if ( !waiting ) flight.CargoTons[ship] = flight.CargoCapacity[ship];
        flight.Tons[ship] = drive.FullTons + flight.CargoTons[ship];
        if ( pilots.Phase[ship] == PilotPhase.Stranded ) pilots.Assign( flight, ship, pilots.Goal[ship] );
    }

    internal bool RefuelsAt( int body ) => TrueScale && body > 0 && body < _population.Length &&
        (body == Homeworld || string.Equals( CatalogBody( body ).Id, "moon", StringComparison.OrdinalIgnoreCase ) || _population[body] > 0 ||
         _sites.Online( PlanetFacility.Depot, body, Tick ) || _sites.Online( PlanetFacility.Skimmer, body, Tick ));

    internal (float Fraction, double DeltaV, int Body)? Propellant( FleetSelection unit ) {
        if ( _flight is not { } flight || RouteShip( unit ) is not (>= 0 and var ship) ) return null;
        var drive = ShipDrive( ship );
        float fraction = drive.PropellantTons > 0 ? (float)Math.Clamp( (flight.Tons[ship] - flight.InertTons( ship )) / drive.PropellantTons, 0, 1 ) : 0;
        return (fraction, flight.DeltaVLeft( ship ), flight.Body[ship]);
    }

    // Whether an order's ships are still on their way, as the rest of the game reads it from Transfer: in transit until
    // every ship flying it has settled at its goal, with End the tick its pilots expect to arrive.
    // An attack is on its way the same way while its pilots fly to the contact's planet, so a chase across the system
    // shows its voyage; once a pilot closes on the contact in the same sphere, the fight is an intercept.
    private Transfer Progress( in Order order, int squad, int only ) {
        int contact = order.Enemy - 1;
        int fuelTarget = order.FuelTarget - 1;
        bool delivery = order.FuelTarget > 0 && Alive( fuelTarget ) && ShipGeneration( fuelTarget ) == order.FuelGeneration;
        int goal = delivery ? _flight!.Body[fuelTarget] : order.Enemy != 0 ? (Alive( contact ) ? _flight!.Body[contact] : -1) : order.Body - 1;
        if ( goal < 0 ) return default;
        var pilots = _pilots!;
        ref readonly var unit = ref _squads[squad];
        double arrival = 0;
        bool moving = false;
        for ( int ship = only >= 0 ? only : unit.First; ship < (only >= 0 ? only + 1 : unit.First + unit.Count); ++ship ) {
            if ( !Alive( ship ) || only < 0 && _ships.Orders[ship].Detached ) continue;
            var phase = pilots.Phase[ship];
            if ( phase is PilotPhase.Arrived or PilotPhase.Lost ||
                !delivery && order.Construction == 0 && phase == PilotPhase.Trimming && _flight!.Body[ship] == goal ) continue;
            if ( contact >= 0 && _flight!.Body[ship] == goal ) continue;
            moving = true;
            var leg = pilots.Leg[ship];
            // A ship bound for a berth still has to line up with it after the leg that brings it down to the berth's height.
            double rendezvous = leg.Aim == PilotLeg.Target ? 0 : Pilot.Rendezvous( SolSystem, pilots.Goal[ship] );
            if ( leg.State != LegState.None && leg.Arrival > leg.Departure && leg.Arrival > SolNow ) {
                arrival = Math.Max( arrival, leg.Arrival + rendezvous );
                pilots.Foreseen[ship] = 0;
                continue;
            }
            // A pilot learns its arrival only once the leg to the goal is planned: after trimming its orbit, climbing out
            // of a moon's sphere first, or braking into orbit at the end. Until then the order reads the course the pilot
            // will search for from the orbit the ship is in now, worked out once, and never less than a Hohmann
            // transfer's time from where the ship is, so the forecast is never a tick away while a voyage lies ahead.
            double foreseen = pilots.Foreseen[ship];
            if ( !delivery && contact < 0 && (foreseen == 0 || foreseen <= SolNow) ) {
                foreseen = Pilot.Forecast( SolSystem, _flight!, pilots, ship, SolNow );
                pilots.Foreseen[ship] = double.IsNaN( foreseen ) || foreseen <= SolNow ? double.NaN : foreseen;
            }
            double estimate = SolNow + HohmannSeconds( _flight!.Body[ship], _flight.Position[ship].Length, goal, order.Radius );
            arrival = Math.Max( arrival, rendezvous + (delivery || contact >= 0 || double.IsNaN( pilots.Foreseen[ship] ) ? estimate : Math.Max( estimate, pilots.Foreseen[ship] )) );
        }
        if ( !moving ) return default;
        double seconds = SolSeconds( WorldTick + 1 ) - SolSeconds( WorldTick );
        int end = arrival > 0 && seconds > 0 ? Tick + 1 + (int)Math.Min( int.MaxValue / 4, Math.Ceiling( (arrival - SolNow) / seconds ) ) : Tick + 1;
        // A ship still flying always reads at least a tick from arrival once this tick ends, even when its pilot has no
        // arrival time yet (departing or capturing) or is running past the one it expected, so an order never reads as
        // arrived before its ships have settled.
        end = Math.Max( end, Tick + 2 );
        // The destination is the rendezvous: where the target body will be when the pilots expect to arrive. An orbit
        // about the Sun has no body to meet, so it is the point the order was given at, which sets the orbit's size.
        var to = goal == 0 && order.Waypoint ? order.Target : _bodyStore.Poses[goal].Center;
        if ( arrival > SolNow && goal != 0 ) {
            var meet = SolSystem.PositionOf( goal, arrival );
            to = new WorldPoint( meet.X, meet.Y, meet.Z );
        }
        int start = order.Transfer.End != 0 ? order.Transfer.Start : Tick;
        return InTransit( order.Transfer.End != 0 ? order.Transfer.From : Center( new FleetSelection( squad, only ) ), to, start, end );
    }

    // The time a Hohmann transfer takes from a ship at radius about body to a parking orbit at target: half the transfer
    // ellipse about the two's nearest common ancestor, between their orbits about it.
    private double HohmannSeconds( int body, double radius, int target, float targetRadius ) {
        var system = SolSystem;
        int common = body;
        while ( !Descends( target, common ) ) common = system.Parent[common];
        int leaving = body == common ? -1 : ChildToward( body, common ), reaching = target == common ? -1 : ChildToward( target, common );
        double from = leaving < 0 ? radius : system.Orbits[leaving].SemiMajorAxis;
        double to = reaching >= 0 ? system.Orbits[reaching].SemiMajorAxis : targetRadius > 0 ? targetRadius : SolParking( target, 0 );
        double half = (from + to) / 2;
        double flight = Math.PI * Math.Sqrt( half * half * half / system.Mu[common] );
        if ( leaving < 0 || reaching < 0 ) return flight;
        // Between two bodies circling the same parent, the transfer leaves when the target leads by the angle it will
        // cover during the flight, so the forecast adds the wait for that line-up (circular orbits in the ecliptic).
        double outward = Math.Tau / system.Period( leaving ), inward = Math.Tau / system.Period( reaching );
        if ( Math.Abs( outward - inward ) < 1e-15 ) return flight;
        var centre = _bodyStore.Poses[common].Center;
        var a = _bodyStore.Poses[leaving].Center - centre;
        var b = _bodyStore.Poses[reaching].Center - centre;
        double lead = Math.Atan2( b.Y, b.X ) - Math.Atan2( a.Y, a.X ), wanted = Math.PI - inward * flight;
        double synodic = Math.Tau / Math.Abs( outward - inward );
        double wait = (wanted - lead) / (inward - outward);
        wait -= Math.Floor( wait / synodic ) * synodic;
        return wait + flight;

        bool Descends( int child, int ancestor ) {
            for ( int at = child; ; at = SolSystem.Parent[at] ) {
                if ( at == ancestor ) return true;
                if ( at <= 0 ) return false;
            }
        }

        // The body on child's line of parents that orbits ancestor directly.
        int ChildToward( int child, int ancestor ) {
            while ( SolSystem.Parent[child] != ancestor ) child = SolSystem.Parent[child];
            return child;
        }
    }

    // A moonlet rendezvous holds station in the parent's frame. It counts as settled once the pilot matches the target.
    private bool SolSettledAt( FleetSelection unit, int body ) {
        if ( EffectiveOrder( unit ) is not { Body: var host, Transfer.End: 0 } || host != body + 1 ) return false;
        bool moonlet = SolSystem.SphereOfInfluence[body] <= 0;
        int frame = moonlet ? SolSystem.Parent[body] : body;
        ref readonly var group = ref _squads[unit.Squad];
        int first = unit.IsShip ? unit.Ship : group.First, end = unit.IsShip ? first + 1 : first + group.Count;
        for ( int ship = first; ship < end; ++ship )
            if ( Alive( ship ) && (unit.IsShip || (!_ships.Orders[ship].Detached && !_ships.Orders[ship].Rejoining)) && _flight!.Body[ship] == frame &&
                 (_pilots!.Phase[ship] == PilotPhase.Arrived || (!moonlet && _pilots.Phase[ship] == PilotPhase.Trimming)) ) return true;
        return false;
    }

    // After the calendar itself changes, every pilot plans afresh from where its ship now is.
    private void ReplanSol( ) {
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) || !_pilots!.Active[ship] ) continue;
            _pilots.Assign( _flight!, ship, _pilots.Goal[ship] );
            WriteSolShip( ship );
        }
    }

    // How a ship's pilot sees its trip, for the HUD.
    internal PilotPhase SolPhase( int ship ) => _pilots is { } pilots && (uint)ship < (uint)pilots.Phase.Length ? pilots.Phase[ship] : PilotPhase.Idle;
    internal double SolDeltaV( int ship ) => _flight is { } flight && (uint)ship < (uint)flight.Count ? flight.DeltaVLeft( ship ) : 0;

    internal bool RouteExceedsRange( FleetSelection unit ) => _pilots is { } pilots && RouteShip( unit ) is >= 0 and var ship &&
        pilots.Phase[ship] == PilotPhase.Stranded && pilots.Failure[ship] == PilotFailure.Range;

    internal double RouteFuelRequired( FleetSelection unit ) => _pilots is { } pilots && RouteShip( unit ) is >= 0 and var ship &&
        pilots.Phase[ship] == PilotPhase.Stranded ? pilots.RequiredDeltaV[ship] : 0;

    internal string StrandedStatus( FleetSelection unit ) =>
        _pilots is { } pilots && RouteShip( unit ) is >= 0 and var ship ? pilots.Failure[ship] switch {
            PilotFailure.NoTransfer => "NO SAFE TRANSFER",
            PilotFailure.Propellant => "LOW PROPELLANT",
            PilotFailure.Range => "ROUTE EXCEEDS RANGE",
            PilotFailure.TargetLost => "TARGET LOST",
            _ => "STRANDED"
        } : "STRANDED";
    // The most a ship's engine can change its velocity in a second at its present mass, in km/s².
    internal double SolAcceleration( int ship ) => _flight is { } flight && (uint)ship < (uint)flight.Count && flight.Tons[ship] > 0
        ? flight.ThrustKn[ship] / flight.Tons[ship] / 1000 : 0;
    // While a ship burns, how its thrust lines up with its motion about its body: 1 straight ahead (prograde), -1 straight
    // back. NaN while it coasts.
    internal double SolBurnAlignment( int ship ) => _flight is { } flight && (uint)ship < (uint)flight.Count && flight.Mode[ship] == FlightMode.Burn &&
        flight.Velocity[ship].LengthSquared > 0 && flight.BurnAxis[ship].LengthSquared > 0
            ? Vector3d.Dot( flight.BurnAxis[ship].Normalized, flight.Velocity[ship].Normalized ) : double.NaN;
    // When the ship's next burn is planned for, in seconds, or NaN when none is.
    internal double SolPlannedBurn( int ship ) => _flight is { } flight && (uint)ship < (uint)flight.Count && flight.Planned[ship] ? flight.Plan[ship].Time : double.NaN;
    internal int SolBody( int ship ) => _flight is { } flight && (uint)ship < (uint)flight.Count ? flight.Body[ship] : 0;

    // Use the ship's physical orbit. A ship can still be circling its origin while its order already names the destination.
    internal int SolFollowBody( FleetSelection unit ) {
        int ship = RouteShip( unit );
        if ( ship < 0 && !unit.IsShip && ShipCount( unit.Squad ) == 1 ) {
            ref readonly var squad = ref _squads[unit.Squad];
            for ( int candidate = squad.First; candidate < squad.First + squad.Count; ++candidate )
                if ( Alive( candidate ) ) { ship = candidate; break; }
        }
        if ( ship < 0 ) return -1;
        var flight = _flight!;
        int body = flight.Body[ship];
        if ( body <= 0 ) return -1;
        double localLimit = SolSystem.SphereOfInfluence[body] * .35;
        var position = flight.Position[ship];
        if ( position.Length > localLimit ) return -1;
        if ( _pilots!.Phase[ship] is PilotPhase.Departing or PilotPhase.Capturing ) return body;
        var orbit = Kepler.Elements( position, flight.Velocity[ship], SolSystem.Mu[body], SolNow );
        return orbit.Bound && orbit.Apoapse <= localLimit ? body : -1;
    }

    // What a ship's external camera looks at, nearest concern first: a hostile it engages within sensor range, then a
    // body it surveys once it is there, then the body it orbits or works at, then the body it leaves or is bound for,
    // then the body whose space it is in. Contact is a ship index and Body a body index, each -1 when unused; both are
    // -1 in open space far from anything.
    internal (int Body, int Contact) CameraSubject( int ship ) {
        if ( !TrueScale || !Alive( ship ) ) return (-1, -1);
        int squad = _ships.SquadOf[ship];
        var plan = Plan( new FleetSelection( squad, ship ) );
        // A hostile the ship is ordered to engage, within its sensors' reach.
        if ( plan.Target >= 0 && Alive( plan.Target ) && SideOf( plan.Target ) != SideOf( ship ) &&
             WorldPoint.Distance( _ships.Positions[plan.Target], _ships.Positions[ship] ) <= CameraContactRange )
            return (-1, plan.Target);
        int local = SolBody( ship );
        // A body the ship is surveying, once it is there: the moon under the scanner, not the planet it circles.
        for ( int body = 1; body < _sites.SurveyUnits.Length; ++body )
            if ( _sites.SurveyUnits[body] is { } surveyor && surveyor.Squad == squad && (!surveyor.IsShip || surveyor.Ship == ship) &&
                 (local == body || plan.Body == body && RouteTicks( new( squad, ship ) ) == 0) )
                return (body, -1);
        int follow = SolFollowBody( new FleetSelection( squad, ship ) );
        if ( follow > 0 ) return (follow, -1);
        if ( plan.Body > 0 && plan.Body == local ) return (plan.Body, -1);
        // Bound elsewhere: watch the world it leaves until that falls behind, then the one it is heading for, so the
        // approach shows the destination growing ahead.
        if ( plan.Body > 0 ) {
            if ( local > 0 && _flight!.Position[ship].Length < SolSystem.SphereOfInfluence[local] * CameraDepartureReach ) return (local, -1);
            return (plan.Body, -1);
        }
        return (local > 0 ? local : -1, -1);
    }

    // The share of a body's sphere of influence within which a departing ship's camera still watches it.
    internal const double CameraDepartureReach = .2;

    // How far, in km, a hostile can be and still be what the camera watches: the local sensor scope's reach.
    internal const float CameraContactRange = 50_000;

    // ----- Routes as the HUD draws them -----

    // How many points a drawn route in Sol takes. A route here is a sampled conic, smooth at this count at any zoom.
    internal const int SolRoutePoints = 257;

    // The ship whose flight stands for a unit's route: the ship itself, or the squad's first living ship that flies the
    // squad's own order.
    private int RouteShip( FleetSelection unit ) {
        if ( unit.IsShip ) return Alive( unit.Ship ) ? unit.Ship : -1;
        ref readonly var squad = ref _squads[unit.Squad];
        for ( int ship = squad.First; ship < squad.First + squad.Count; ++ship )
            if ( Alive( ship ) && !_ships.Orders[ship].Detached ) return ship;
        return -1;
    }

    private NavigationPhase SolRoutePhase( FleetSelection unit ) {
        var order = EffectiveOrder( unit );
        int ship = RouteShip( unit );
        if ( ship < 0 ) return NavigationPhase.Parked;
        var phase = _pilots!.Phase[ship];
        if ( phase == PilotPhase.Stranded ) return NavigationPhase.Stranded;
        if ( phase == PilotPhase.Planning ) return NavigationPhase.Planning;
        if ( order.Enemy != 0 && order.Transfer.End <= Tick ) return NavigationPhase.Intercept;
        if ( order.Transfer.End == 0 && order.FuelTarget == 0 ) return NavigationPhase.Parked;
        bool burning = _flight!.Mode[ship] == FlightMode.Burn;
        return phase switch {
            PilotPhase.Idle or PilotPhase.Waiting => NavigationPhase.Window,
            PilotPhase.Departing => burning ? NavigationPhase.Burn
                : SolDeparture( ship ) is not null ? NavigationPhase.Window : NavigationPhase.Coast,
            PilotPhase.Closing when SolDeparture( ship ) is not null => NavigationPhase.Window,
            PilotPhase.Cruising or PilotPhase.Closing => burning ? NavigationPhase.Correction : NavigationPhase.Coast,
            PilotPhase.Capturing or PilotPhase.Trimming when _flight.Body[ship] != (_pilots.Goal[ship].Ship >= 0 ? _flight.Body[_pilots.Goal[ship].Ship] : _pilots.Goal[ship].Body) => burning ? NavigationPhase.Correction : NavigationPhase.Planning,
            // Inbound on the capture hyperbola with the capture burn still ahead: an unpowered approach, not yet settling.
            PilotPhase.Capturing when !burning && SolPlannedBurn( ship ) - SolNow > ApproachLead => NavigationPhase.Approach,
            PilotPhase.Capturing or PilotPhase.Trimming => burning && SolBurnAlignment( ship ) < -.25
                ? NavigationPhase.Brake : NavigationPhase.Settling,
            PilotPhase.Arrived when order.FuelTarget != 0 => NavigationPhase.Settling,
            _ => NavigationPhase.Parked
        };
    }

    // How long before the capture burn a ship coasting in counts as settling rather than on approach.
    private const double ApproachLead = 10 * 60;

    // Ticks until the capture burn, for a ship on its approach.
    internal int CaptureBurnTicks( FleetSelection unit ) {
        if ( !TrueScale || RouteShip( unit ) is not (>= 0 and var ship) || _pilots!.Phase[ship] != PilotPhase.Capturing ) return 0;
        double burn = SolPlannedBurn( ship );
        return burn > SolNow ? (int)Math.Ceiling( (burn - SolNow) / (60 * Pacing.CalendarMinutesPerTick) ) : 0;
    }

    private double? SolDeparture( int ship ) {
        var leg = _pilots!.Leg[ship];
        if ( leg.State == LegState.Window && leg.Departure > SolNow ) return leg.Departure;
        if ( leg.State != LegState.Departing || !_flight!.Planned[ship] ) return null;
        double ignition = _flight.BurnStart( ship );
        return ignition > SolNow ? ignition : null;
    }

    // What a player should hear right after ordering a unit to a body when the trip won't start at once: a route its
    // propellant can't fly, no transfer yet, or a departure window still days away. Null when it simply leaves.
    internal string? RouteNotice( FleetSelection unit, int body ) {
        if ( !TrueScale || _pilots is not { } pilots || RouteShip( unit ) is not (>= 0 and var ship) ) return null;
        string name = BodyName( body ), who = ShipName( ship ) ?? RoleName( Role( unit.Squad ) );
        if ( pilots.Phase[ship] == PilotPhase.Stranded )
            return pilots.Failure[ship] switch {
                PilotFailure.Range or PilotFailure.Propellant when pilots.RequiredDeltaV[ship] > 0 =>
                    $"{who} CAN'T REACH {name}: NEEDS {pilots.RequiredDeltaV[ship]:0.0} KM/S, HAS {SolDeltaV( ship ):0.0} / SEND A TANKER OR A LONGER-RANGED HULL",
                PilotFailure.Range or PilotFailure.Propellant => $"{who} LACKS PROPELLANT FOR {name} / REFUEL OR SEND A TANKER",
                PilotFailure.NoTransfer => $"NO SAFE TRANSFER TO {name} YET / {who} HOLDS AND RETRIES",
                PilotFailure.TargetLost => $"{name} CAN'T BE TRACKED / ORDER CANCELED",
                _ => $"{who} CAN'T PLOT A ROUTE TO {name}"
            };
        if ( SolDeparture( ship ) is { } departure && departure - SolNow > 86_400 ) {
            int days = (int)Math.Ceiling( (departure - SolNow) / 86_400 );
            return $"{who} TO {name} / LEAVES IN {days} DAY{(days == 1 ? "" : "S")} ON THE NEXT TRANSFER WINDOW";
        }
        return null;
    }

    internal int DepartureTicks( FleetSelection unit ) {
        if ( !TrueScale || RouteShip( unit ) is not (>= 0 and var ship) || SolDeparture( ship ) is not { } departure ) return 0;
        return (int)Math.Ceiling( (departure - SolNow) / (60 * Pacing.CalendarMinutesPerTick) );
    }

    internal bool SolRouteBurning( FleetSelection unit ) =>
        RouteShip( unit ) is >= 0 and var ship && _flight!.Mode[ship] == FlightMode.Burn;

    // The HUD only advertises an arrival when the active leg targets the order's destination.
    internal int ScheduledArrivalTicks( FleetSelection unit ) {
        if ( !TrueScale ) return RouteTicks( unit );
        if ( RouteShip( unit ) is not (>= 0 and var ship) ) return 0;
        var leg = _pilots!.Leg[ship];
        if ( leg.State is LegState.None or LegState.Matching || leg.Arrival <= SolNow ||
             _pilots.Phase[ship] is PilotPhase.Capturing or PilotPhase.Trimming or PilotPhase.Stranded or PilotPhase.Planning ) return 0;
        var order = EffectiveOrder( unit );
        var goal = _pilots.Goal[ship];
        int plannedTarget = goal.Ship >= 0 || goal.HasBerth || order.Body > 0 && SolSystem.SphereOfInfluence[order.Body - 1] <= 0
            ? PilotLeg.Target : order.Body - 1;
        return leg.Aim == plannedTarget ? (int)Math.Ceiling( (leg.Arrival - SolNow) / (60 * Pacing.CalendarMinutesPerTick) ) : 0;
    }

    // A short, live tangent to the cached forecast. At hull scale the first cached point can be many screens away.
    internal double SolRouteLead( FleetSelection unit, WorldPoint visual, float halfHeight, Span<WorldPoint> points, bool aboutPlanet = false ) {
        int ship = RouteShip( unit );
        if ( ship < 0 ) return 0;
        var state = _flight!.State( ship, SolNow );
        // Drawn the way the route is: when the route is drawn about the planet as it stands now, so is the lead, and it
        // runs along the drawn orbit rather than along the planet's own path round the Sun.
        int planet = aboutPlanet ? RoutePlanet( state.Body ) : 0;
        var here = ChartPosition( state, state.Time, planet );
        double duration = Math.Min( 3600, 5 * halfHeight / Math.Max( 0.001, ChartVelocity( state, state.Time, planet ).Length ) );
        for ( int i = 0; i < points.Length; ++i ) {
            double elapsed = duration * (i + 1) / points.Length;
            var (position, velocity) = Kepler.Propagate( state.Position, state.Velocity, SolSystem.Mu[state.Body], elapsed );
            var delta = ChartPosition( new CoastState( state.Body, position, velocity, state.Time + elapsed ), state.Time, planet ) - here;
            points[i] = visual.Offset( delta.X, delta.Y, delta.Z );
        }
        return duration;
    }

    // The route ahead as points in world space: the ship's present conic, followed through every sphere it crosses, until
    // its pilot expects to arrive (or for one lap of an orbit it is waiting in). The ship's next planned burn is part of
    // the route: before a departure the drawn path rides the parking orbit to the burn point and then leaves on the
    // transfer, so what is drawn is the trajectory the ship will fly. points[0] is where the ship is drawn, and
    // destination is the rendezvous: where the target body will be when the pilot expects to arrive. Returns how many
    // points it wrote, 0 when there is no route.
    // The route as the HUD draws it. A route sampled evenly in time from the ship would slide every point along the
    // curve each frame, and an ellipse sampled evenly in time is all corners where it swings round fastest. Instead the
    // points sit at fixed directions of flight along each conic the ship will coast on, one conic for each sphere it
    // passes through: one point for every turn of RouteTurnStep in the direction it travels (wider when the route turns
    // further than the points allow), counted back from where it leaves that sphere or arrives. While the ship coasts the
    // conics stay put, so the points stay put and the ship flies past them. Before a planned departure the drawn path
    // rides the parking orbit to the burn on points a fixed time apart, counted back from the burn. Render callers
    // also receive sample times and can distinguish the predicted coast from the separate rendezvous marker.
    private const int SolParkingPoints = 48;
    private const int CaptureOrbitPoints = 72;
    private const double RouteTurnStep = 1.5 * Math.PI / 180;
    // How far the chart's direction may turn across a stretch before it is cut. It sits clear of RouteTurnStep, so a
    // stretch about the Sun, which turns by exactly a step, is never cut on one frame and left whole on the next.
    private const double RouteCutTurn = 1.8 * Math.PI / 180;

    private int SolDrawnRoute( FleetSelection unit, Span<WorldPoint> points, Span<double> times, Span<RouteAnchor> anchors,
        out WorldPoint destination, out float along, float interpolation ) {
        along = 0;
        var order = EffectiveOrder( unit );
        destination = order.Transfer.To;
        int ship = RouteShip( unit );
        int target = order.Enemy - 1;
        if ( Alive( target ) ) destination = VisualPosition( target, interpolation );
        else if ( order.Transfer.End <= Tick ) return 0;
        if ( ship < 0 || points.Length < SolParkingPoints + 8 ) return 0;
        var flight = _flight!;
        var system = SolSystem;
        double start = SolSeconds( WorldTick );
        var state = flight.State( ship, start );
        var leg = _pilots!.Leg[ship];
        bool legged = leg.State != LegState.None && leg.Arrival > start;
        var burn = flight.Planned[ship] ? flight.Plan[ship] : default;
        // Without a transfer leg, the only known endpoint is the next maneuver. A full coasting orbit
        // would look like a planned loop around the Sun or a final orbit the pilot hasn't established.
        double until = legged ? leg.Arrival : burn.Time;
        if ( until <= start || _pilots.Phase[ship] is PilotPhase.Idle or PilotPhase.Waiting ) return 0;
        Span<SphereChange> changes = stackalloc SphereChange[FlightStore.EventSlots];
        bool burning = flight.Planned[ship] && burn.Time > start && burn.Time < until;
        var main = state;
        int beforeBurnCrossings = 0;
        if ( burning ) {
            main = PatchedConics.Coast( system, state, burn.Time - start, changes, out beforeBurnCrossings );
            // A prediction can hit a surface or exhaust its work budget before the burn.
            if ( main.Time < burn.Time ) {
                until = main.Time;
                main = state;
                burning = false;
            }
        }
        if ( burning ) {
            double dv = Math.Min( burn.DeltaV.Length, flight.DeltaVLeft( ship ) );
            var push = burn.Steer switch {
                Orbits.Steering.Prograde => main.Velocity.Normalized * dv,
                Orbits.Steering.Retrograde => main.Velocity.Normalized * -dv,
                _ => burn.DeltaV.Normalized * dv
            };
            main = main with { Velocity = main.Velocity + push };
        }
        int count = 0;
        WriteRoutePoint( points, times, anchors, ref count, VisualCenter( unit, interpolation ), start, default );
        // The coast after it, one conic for each sphere it passes through: at fixed directions of flight along each,
        // counted back from where it leaves that sphere (or arrives), and the crossing itself.
        double from = burning ? burn.Time : start;
        var forecast = PatchedConics.Coast( system, main, until - from, changes, out int crossings );
        until = crossings > changes.Length ? changes[^1].Time : forecast.Time;
        crossings = Math.Min( crossings, changes.Length );
        Span<CoastState> starts = stackalloc CoastState[crossings + 1];
        Span<double> ends = stackalloc double[crossings + 1];
        starts[0] = main;
        for ( int c = 0; c < crossings; ++c ) {
            ends[c] = changes[c].Time;
            starts[c + 1] = new CoastState( changes[c].To, changes[c].Position, changes[c].Velocity, changes[c].Time );
        }
        ends[crossings] = until;
        // A route that stays within the sphere of the planet the ship is at (a capture, a trim, a trip out to one of its
        // moons) is drawn about that planet as it stands now (see ChartPosition), and moves on with it. A route that leaves
        // the sphere is drawn where the ship will really be.
        int planet = RoutePlanet( state.Body );
        for ( int c = 0; c <= crossings && planet != 0; ++c )
            if ( RoutePlanet( starts[c].Body ) != planet ) planet = 0;
        var frame = planet != 0 ? new RouteAnchor( planet, start, 1 ) : default;
        // A route that climbs out of the planet's sphere starts about the planet as it stands now too, and eases into where
        // the ship will really be as it nears the sphere's edge (see ChartPosition), so the parking orbit reads as an orbit
        // and not as a wave smeared along the planet's path.
        int leaving = planet == 0 ? RoutePlanet( state.Body ) : 0;
        // The parking orbit up to the burn, on points a fixed time apart counted back from the burn.
        if ( burning && beforeBurnCrossings == 0 ) {
            var parking = Kepler.Elements( state.Position, state.Velocity, system.Mu[state.Body], start );
            if ( parking.Bound ) {
                double gap = parking.Period( system.Mu[state.Body] ) / SolParkingPoints;
                // From the ship all the way round to the burn, laps and all: drawn about the planet, every lap lies on
                // the same ring, so whole laps in the middle are left out. Starting only one lap before the burn drew a
                // chord from the ship straight across the orbit.
                int first = (int)Math.Min( 1 << 20, Math.Ceiling( (burn.Time - start) / gap ) - 1 );
                int skip = Math.Max( 0, (first - SolParkingPoints) / SolParkingPoints ) * SolParkingPoints;
                for ( int j = first; j >= 0; --j ) {
                    if ( skip > 0 && j == first - SolParkingPoints ) j -= skip;
                    double time = burn.Time - j * gap;
                    if ( time <= start ) continue;
                    WriteRoutePoint( points, times, anchors, ref count, Place( OnConic( state, time ), out var anchor ), time, anchor );
                }
            } else {
                // Coming in on a hyperbola to a capture burn. Points a fixed time apart crowd the far, straight part and
                // leave the swing past the planet, where the burn is, as a few long chords. So the approach is cut at
                // fixed turns of the direction of flight, counted back from the burn, and they keep their places as the
                // ship flies on.
                var approach = new FlightConic( state, system.Mu[state.Body] );
                double from0 = approach.Turn( start ), to = approach.Turn( burn.Time );
                double cut = Math.Max( RouteTurnStep, Math.Abs( to - from0 ) / Math.Max( 1, points.Length / 2 - count ) );
                int first = (int)Math.Ceiling( Math.Abs( to - from0 ) / cut );
                for ( int j = first; j >= 0; --j ) {
                    double time = j == 0 ? burn.Time : approach.TimeAtTurn( to - Math.Sign( to - from0 ) * j * cut );
                    if ( !(time > start) || time > burn.Time ) continue;
                    WriteRoutePoint( points, times, anchors, ref count, Place( OnConic( state, time ), out var anchor ), time, anchor );
                }
            }
        }
        // One step of turn for the whole route, so the points keep their places as the ship flies on. On the conic the
        // ship is on, the turn already flown since its departure counts too.
        double total = 0;
        for ( int c = 0; c <= crossings; ++c ) {
            var conic = new FlightConic( starts[c], system.Mu[starts[c].Body] );
            // The conic after a burn starts at the burn: its turn before then is a path the ship never flies.
            double origin = c == 0 ? (legged && !burning ? Math.Min( conic.Turn( from ), conic.Turn( Math.Max( leg.Departure, from - 50 * 365.25 * Ephemeris.Day ) ) ) : conic.Turn( from )) : conic.Turn( starts[c].Time );
            total += conic.Turn( ends[c] ) - origin;
        }
        int room = points.Length - count - crossings - 2;
        double step = Math.Max( RouteTurnStep, total / Math.Max( 1, room ) );
        for ( int c = 0; c <= crossings && count < points.Length - 1; ++c ) {
            var conic = new FlightConic( starts[c], system.Mu[starts[c].Body] );
            double first = c == 0 ? from : starts[c].Time, turnEnd = conic.Turn( ends[c] );
            int steps = (int)Math.Min( points.Length - 2 - count, Math.Ceiling( (turnEnd - conic.Turn( first )) / step ) - 1 );
            // Inside a planet's sphere the conic is about a planet that is itself moving, so a fixed turn about the planet
            // is not a fixed turn on the chart. Each stretch between two fixed points is cut into equal times, as many as
            // the chart's direction of flight turns across it in steps; the cuts depend only on the two ends, so they stay
            // put too. The stretch the ship is on starts at the fixed point behind it, and only the cuts ahead are drawn.
            double behind = conic.TimeAtTurn( turnEnd - (Math.Max( 0, steps ) + 1) * step );
            // Before a hyperbola's far end there is no fixed point to find, so the stretch then starts at the departure.
            var last = OnConic( starts[c], Math.Max( behind, c == 0 ? (legged && !burning ? Math.Min( leg.Departure, first ) : first) : starts[c].Time ) );
            var lastDirection = Chart( last ).Normalized;
            for ( int k = Math.Max( 0, steps ); k >= 0 && count < points.Length - 1; --k ) {
                double time = k == 0 ? ends[c] : conic.TimeAtTurn( turnEnd - k * step );
                if ( !(time > last.Time) || time > ends[c] ) continue;
                var next = OnConic( starts[c], time );
                var nextDirection = Chart( next ).Normalized;
                double turned = Math.Acos( Math.Clamp( Vector3d.Dot( lastDirection, nextDirection ), -1, 1 ) );
                int cuts = (int)Math.Min( points.Length - 2 - count, Math.Ceiling( turned / RouteCutTurn ) - 1 );
                for ( int j = 1; j <= cuts; ++j ) {
                    double cut = last.Time + (next.Time - last.Time) * j / (cuts + 1);
                    if ( cut > first ) WriteRoutePoint( points, times, anchors, ref count, Place( OnConic( starts[c], cut ), out var anchor ), cut, anchor );
                }
                if ( time > first && (k > 0 || c < crossings || !times.IsEmpty) && count < points.Length - 1 )
                    WriteRoutePoint( points, times, anchors, ref count, Place( next, out var anchor ), time, anchor );
                last = next;
                lastDirection = nextDirection;
            }
        }
        // A capture or trim with no transfer leg ends at its burn. Past it lies the orbit the burn makes, drawn once round
        // from the burn point, rather than a straight line from the burn to wherever the order ends: the route then shows
        // the ship swinging in, burning at the bottom and closing into orbit, as it will fly.
        bool closed = false;
        if ( !legged && !burning && flight.Planned[ship] && burn.Time > start && order.Enemy == 0 && planet != 0 &&
             _pilots.Phase[ship] is PilotPhase.Capturing or PilotPhase.Trimming && forecast.Time >= burn.Time - 1 &&
             points.Length - count > CaptureOrbitPoints / 2 ) {
            double dv = Math.Min( burn.DeltaV.Length, flight.DeltaVLeft( ship ) );
            var push = burn.Steer switch {
                Orbits.Steering.Prograde => forecast.Velocity.Normalized * dv,
                Orbits.Steering.Retrograde => forecast.Velocity.Normalized * -dv,
                _ => burn.DeltaV.Normalized * dv
            };
            var after = forecast with { Velocity = forecast.Velocity + push };
            var orbit = Kepler.Elements( after.Position, after.Velocity, system.Mu[after.Body], after.Time );
            if ( orbit.Bound && RoutePlanet( after.Body ) == planet ) {
                if ( times.IsEmpty || count == 0 || times[Math.Min( count, times.Length ) - 1] < burn.Time )
                    WriteRoutePoint( points, times, anchors, ref count, Place( forecast, out var anchor ), burn.Time, anchor );
                var conic = new FlightConic( after, system.Mu[after.Body] );
                double turn = conic.Turn( burn.Time );
                int steps = Math.Min( CaptureOrbitPoints, points.Length - 1 - count );
                for ( int k = 1; k <= steps; ++k ) {
                    double time = conic.TimeAtTurn( turn + Math.Tau * k / steps );
                    WriteRoutePoint( points, times, anchors, ref count, Place( OnConic( after, time ), out var anchor ), time, anchor );
                }
                closed = count > 1;
            }
        }
        // An orbit about the Sun has no rendezvous to draw a line to: the route ends where the coast it draws does, and
        // the ship settles somewhere on that circle. Nor does a capture drawn on into its orbit.
        // Nor does a route whose last coast is an orbit about the body ordered to: a line on from there would run from the
        // orbit into the middle of the planet.
        bool inOrbit = order.Body > 1 && planet != 0 && starts[crossings].Body == order.Body - 1;
        if ( order.Enemy == 0 && (order.Body == 1 || closed || inOrbit) && count > 1 ) destination = points[count - 1];
        else {
            // The rendezvous is where the target will be on arrival. A route that ends in the sphere it is drawn about
            // now ends about the planet as it stands now, and so does its rendezvous.
            RouteAnchor anchor = default;
            if ( order.Enemy == 0 && planet != 0 ) {
                anchor = frame;
                var shift = system.PositionOf( planet, start ) - system.PositionOf( planet, ends[crossings] );
                destination = destination.Offset( shift.X, shift.Y, shift.Z );
            }
            WriteRoutePoint( points, times, anchors, ref count, destination, double.PositiveInfinity, anchor );
        }
        // How far the ship is along the route, measured back from its end.
        double remaining = 0;
        for ( int i = count - 1; i > 1; --i ) remaining += WorldPoint.Distance( points[i - 1], points[i] );
        if ( count > 1 ) along = (float)(-remaining - WorldPoint.Distance( points[0], points[1] ));
        return count;

        // The forecast already found the boundaries. All samples of this segment use its single two-body conic.
        CoastState OnConic( in CoastState segment, double time ) {
            var (position, velocity) = Kepler.Propagate( segment.Position, segment.Velocity, system.Mu[segment.Body], time - segment.Time );
            return new CoastState( segment.Body, position, velocity, time );
        }

        // The direction of flight on the chart, as the route is drawn there.
        Vector3d Chart( in CoastState at ) => ChartVelocity( at, start, planet, leaving );

        WorldPoint Place( in CoastState at, out RouteAnchor anchor ) {
            var position = ChartPosition( at, start, planet, leaving );
            anchor = planet != 0 ? frame
                : leaving != 0 && RoutePlanet( at.Body ) == leaving ? new RouteAnchor( leaving, start, 1 - (float)Escape( at, leaving ).Weight )
                : default;
            return new WorldPoint( position.X, position.Y, position.Z );
        }
    }

    // A ship in a planet's sphere coasts on a conic about a planet that is itself moving round the Sun at tens of km/s,
    // far faster than the ship circles it. Drawn where the planet will be at each moment, a parking orbit a few thousand
    // km across stretches into a spring hundreds of thousands of km long, and a capture smears into a wave along the
    // planet's path. So a route that stays in the planet's sphere is drawn about the planet as it stands at one
    // reference moment, as a chart about the planet would show it. The planet is the body that orbits the Sun: a moon's
    // sphere is drawn about its planet too, with the moon where it will be, so a trip to the Moon reads as a path about
    // Earth. A route that leaves the sphere is drawn where the ship will be, since the planet moves on by many times its
    // sphere's size while the ship climbs out of it, and no one picture of the climb fits both ends.
    private int RoutePlanet( int body ) {
        var system = SolSystem;
        while ( body > 0 && system.Parent[body] > 0 ) body = system.Parent[body];
        return body > 0 && system.SphereOfInfluence[body] > 0 ? body : 0;
    }

    // Where a point on a coast is drawn: about the planet as it stands at reference, or where it will be when planet is 0.
    // A route that leaves the sphere of the planet it starts in is drawn about that planet (leaving) as it stands at
    // reference near the planet, and where the ship will really be at the sphere's edge, eased between the two by how far
    // out the point is. The ease is flat at both ends, so the climb joins the crossing without a corner.
    private Vector3d ChartPosition( in CoastState at, double reference, int planet, int leaving = 0 ) {
        var system = SolSystem;
        var body = system.PositionOf( at.Body, at.Time ) + at.Position;
        if ( planet != 0 ) return body - system.PositionOf( planet, at.Time ) + system.PositionOf( planet, reference );
        if ( leaving == 0 || RoutePlanet( at.Body ) != leaving ) return body;
        var (weight, _, _) = Escape( at, leaving );
        var then = system.PositionOf( leaving, at.Time );
        return body - then + system.PositionOf( leaving, reference ) + (then - system.PositionOf( leaving, reference )) * weight;
    }

    // The direction a coast runs on the chart as ChartPosition draws it.
    private Vector3d ChartVelocity( in CoastState at, double reference, int planet, int leaving = 0 ) {
        var system = SolSystem;
        var velocity = system.StateOf( at.Body, at.Time ).Velocity + at.Velocity;
        if ( planet != 0 ) return velocity - system.StateOf( planet, at.Time ).Velocity;
        if ( leaving == 0 || RoutePlanet( at.Body ) != leaving ) return velocity;
        var (weight, slope, climb) = Escape( at, leaving );
        var host = system.StateOf( leaving, at.Time );
        // The planet's own motion counts in as the weight grows, and the growing weight carries the planet's shift with it.
        return velocity - host.Velocity * (1 - weight) +
               (host.Position - system.PositionOf( leaving, reference )) * (slope * climb);
    }

    // How far a point on a climb out of a planet's sphere is drawn where the ship will really be (smootherstep of its
    // distance over the sphere's radius), the weight's rate per unit of that ratio, and the ratio's rate per second.
    private (double Weight, double Slope, double Climb) Escape( in CoastState at, int planet ) {
        var system = SolSystem;
        var relative = system.PositionOf( at.Body, at.Time ) + at.Position - system.PositionOf( planet, at.Time );
        var motion = system.StateOf( at.Body, at.Time ).Velocity + at.Velocity - system.StateOf( planet, at.Time ).Velocity;
        double sphere = system.SphereOfInfluence[planet], distance = relative.Length;
        double x = Math.Clamp( distance / sphere, 0, 1 );
        double weight = x * x * x * (x * (x * 6 - 15) + 10), slope = distance < sphere ? 30 * x * x * (x - 1) * (x - 1) : 0;
        double climb = distance > 0 ? Vector3d.Dot( relative, motion ) / (distance * sphere) : 0;
        return (weight, slope, climb);
    }

    // A route point sampled seconds ago, moved on with the planet it is drawn about.
    internal WorldPoint FollowRoute( WorldPoint point, RouteAnchor anchor, double seconds ) {
        if ( anchor.Planet <= 0 || anchor.Follow == 0 || seconds == 0 ) return point;
        var system = SolSystem;
        var shift = (system.PositionOf( anchor.Planet, anchor.Time + seconds ) - system.PositionOf( anchor.Planet, anchor.Time )) * anchor.Follow;
        return point.Offset( shift.X, shift.Y, shift.Z );
    }

    private static void WriteRoutePoint( Span<WorldPoint> points, Span<double> times, Span<RouteAnchor> anchors, ref int count, WorldPoint point,
        double time, RouteAnchor anchor ) {
        if ( count < times.Length ) times[count] = time;
        if ( count < anchors.Length ) anchors[count] = anchor;
        points[count++] = point;
    }

    // A coasting conic about one body, read by the direction the ship travels along it rather than by time: Turn is the
    // flight direction's angle through the orbit plane, unwrapped over whole laps (true anomaly less the flight-path
    // angle), and TimeAtTurn is its inverse.
    private readonly struct FlightConic {
        private readonly double _e, _mean, _epoch, _motion;
        private readonly bool _bound;

        internal FlightConic( in CoastState state, double mu ) {
            var orbit = Kepler.Elements( state.Position, state.Velocity, mu, state.Time );
            // A parabola sits on neither formula; a hair off it is drawn the same.
            _e = Math.Abs( orbit.Eccentricity - 1 ) < 1e-6 ? orbit.Eccentricity + 2e-6 : orbit.Eccentricity;
            _bound = _e < 1;
            _mean = orbit.MeanAnomaly;
            _epoch = orbit.Epoch;
            _motion = orbit.MeanMotion( mu );
        }

        private double Path( double anomaly ) => Math.Atan2( _e * Math.Sin( anomaly ), 1 + _e * Math.Cos( anomaly ) );

        // The unwrapped true anomaly at a time.
        private double Anomaly( double time ) {
            double mean = _mean + _motion * (time - _epoch);
            if ( !_bound ) {
                double h = Kepler.HyperbolicAnomaly( mean, _e );
                return 2 * Math.Atan( Math.Sqrt( (_e + 1) / (_e - 1) ) * Math.Tanh( h / 2 ) );
            }
            double laps = Math.Floor( (mean + Math.PI) / Math.Tau );
            double eccentric = Kepler.EccentricAnomaly( mean - laps * Math.Tau, _e );
            return 2 * Math.Atan2( Math.Sqrt( 1 + _e ) * Math.Sin( eccentric / 2 ), Math.Sqrt( 1 - _e ) * Math.Cos( eccentric / 2 ) ) + laps * Math.Tau;
        }

        private double TimeAtAnomaly( double anomaly ) {
            double mean;
            if ( !_bound ) {
                double h = 2 * Math.Atanh( Math.Clamp( Math.Sqrt( (_e - 1) / (_e + 1) ) * Math.Tan( anomaly / 2 ), -1 + 1e-12, 1 - 1e-12 ) );
                mean = _e * Math.Sinh( h ) - h;
            } else {
                double laps = Math.Floor( (anomaly + Math.PI) / Math.Tau ), within = anomaly - laps * Math.Tau;
                double eccentric = 2 * Math.Atan2( Math.Sqrt( 1 - _e ) * Math.Sin( within / 2 ), Math.Sqrt( 1 + _e ) * Math.Cos( within / 2 ) );
                mean = eccentric - _e * Math.Sin( eccentric ) + laps * Math.Tau;
            }
            return _epoch + (mean - _mean) / _motion;
        }

        internal double Turn( double time ) {
            double anomaly = Anomaly( time );
            return anomaly - Path( anomaly );
        }

        // The perifocal velocity points along (-sin(v), e + cos(v)). Its direction gives sin(v - turn) = e sin(turn).
        internal double TimeAtTurn( double turn ) {
            if ( !_bound ) {
                double limit = Math.Asin( 1 / _e );
                turn = Math.Clamp( turn, -limit, limit );
            }
            return TimeAtAnomaly( turn + Math.Asin( Math.Clamp( _e * Math.Sin( turn ), -1, 1 ) ) );
        }
    }

    private int SolRoute( FleetSelection unit, Span<WorldPoint> points, out WorldPoint destination, float interpolation ) {
        var order = EffectiveOrder( unit );
        destination = order.Transfer.To;
        int ship = RouteShip( unit );
        int target = order.Enemy - 1;
        if ( Alive( target ) ) destination = VisualPosition( target, interpolation );
        else if ( order.Transfer.End <= Tick ) return 0;
        if ( ship < 0 || points.Length < 2 ) return 0;
        var flight = _flight!;
        double start = SolSeconds( WorldTick );
        var state = flight.State( ship, start );
        var leg = _pilots!.Leg[ship];
        double horizon = leg.State != LegState.None && leg.Arrival > start ? leg.Arrival - start : 0;
        if ( horizon <= 0 || _pilots.Phase[ship] is PilotPhase.Idle or PilotPhase.Waiting ) {
            var orbit = Kepler.Elements( state.Position, state.Velocity, SolSystem.Mu[state.Body], start );
            horizon = orbit.Bound ? Math.Min( orbit.Period( SolSystem.Mu[state.Body] ), 2 * 365.25 * Ephemeris.Day ) : 60 * Ephemeris.Day;
        }
        Span<SphereChange> changes = stackalloc SphereChange[FlightStore.EventSlots];
        // The planned burn, taken as an impulse at its centre: a burn lasts minutes on a route of days.
        var burn = flight.Planned[ship] ? flight.Plan[ship] : default;
        bool burning = flight.Planned[ship] && burn.Time > start && burn.Time < start + horizon;
        var after = state;
        if ( burning ) {
            after = PatchedConics.Coast( SolSystem, state, burn.Time - start, changes, out _ );
            double dv = Math.Min( burn.DeltaV.Length, flight.DeltaVLeft( ship ) );
            var push = burn.Steer switch {
                Orbits.Steering.Prograde => after.Velocity.Normalized * dv,
                Orbits.Steering.Retrograde => after.Velocity.Normalized * -dv,
                _ => burn.DeltaV.Normalized * dv
            };
            after = after with { Velocity = after.Velocity + push };
        }
        points[0] = VisualCenter( unit, interpolation );
        for ( int i = 1; i < points.Length; ++i ) {
            double seconds = horizon * i / (points.Length - 1);
            var at = burning && start + seconds > burn.Time
                ? PatchedConics.Coast( SolSystem, after, start + seconds - after.Time, changes, out _ )
                : PatchedConics.Coast( SolSystem, state, seconds, changes, out _ );
            var body = SolSystem.PositionOf( at.Body, at.Time );
            points[i] = new WorldPoint( body.X + at.Position.X, body.Y + at.Position.Y, body.Z + at.Position.Z );
        }
        return points.Length;
    }
}
