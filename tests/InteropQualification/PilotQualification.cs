using FleetBattler.Orbits;
using FleetBattler;

namespace InteropQualification;

// Orders turned into flights. Each ship gets one order (orbit a body, or meet a ship or moonlet) and the pilot plans
// every burn itself from where the ship really is, for the FlightSystem to fly: transfers to the Moon and Mars, a climb
// home from the Moon, a scout from Europa to Saturn, a meeting with Phobos, a change of orbit about the Sun, a rendezvous in low Earth orbit, and a
// ship saved from falling into the Moon.
internal static class PilotQualification {
    private const double Day = Ephemeris.Day, EconomySeconds = 1440;

    internal static void Run( ) {
        VerifyOrbitPreview( );
        VerifyMoon( );
        VerifyMars( );
        VerifyMarsSurveyWindow( );
        VerifyMarsDecember( );
        VerifyHome( );
        VerifyEuropaToSaturn( );
        VerifyPhobos( );
        VerifyPhobosWithoutPropellant( );
        VerifySunOrbit( );
        VerifyRendezvous( );
        VerifyFuelRescue( );
        VerifyFall( );
    }

    internal static void VerifyOrbitPreview( ) {
        int earth = Sol.Find( "earth" ), moon = Sol.Find( "moon" );
        var (position, velocity) = Circular( earth, Sol.Radius[earth] + 400 );
        FlightStore source = new( 1 );
        int ship = source.Add( Drive.Hulls["Scout"], earth, position, velocity );
        Maneuver original = new( Start + 300, new Vector3d( 0, .01, 0 ) );
        source.Schedule( ship, original );
        var destination = PilotGoal.Orbit( moon, Sol.Radius[moon] + 100 );
        OrbitOrderPreview preview = new( );
        Require( preview.CanStart( Sol, source, ship, destination, Start, 0 ), "a fueled scout can begin a lunar transfer" );
        source.Tons[ship] = source.InertTons( ship );
        Require( !preview.CanStart( Sol, source, ship, destination, Start, 0 ) &&
            source.Plan[ship] == original && source.Planned[ship] && source.Position[ship] == position && source.Velocity[ship] == velocity,
            "a fuel-infeasible candidate leaves the source flight and pending burn untouched" );
        Console.WriteLine( "PASS: first-leg orbit preview rejects a fuel-infeasible candidate without mutating the active flight." );
    }

    private static Ephemeris Sol => Ephemeris.Sol;
    private static double Start => CampaignCalendar.Current.StartSeconds;

    // A one-ship (or two-ship) flight: the stores, the clock and a loop that steps the ships and lets the pilot decide.
    private sealed class Flight {
        internal readonly FlightStore Ships = new( 2 );
        internal readonly PilotStore Pilots = new( 2 );
        internal double Time = Start;
        internal double Full;
        internal readonly HashSet<PilotPhase> Seen = [];
        internal double Departed = double.NaN;

        internal int Add( string hull, int body, Vector3d position, Vector3d velocity ) =>
            Ships.Add( Drive.Hulls[hull], body, position, velocity, faction: 1 );

        internal void Order( int ship, PilotGoal goal ) {
            Pilots.Assign( Ships, ship, goal );
            Full = Ships.DeltaVLeft( ship );
        }

        // Steps until the ship has arrived (or is lost, or stranded) or the limit passes.
        internal bool Fly( double limit, double step = EconomySeconds, int ship = 0 ) {
            for ( double end = Time + limit; Time < end; ) {
                FlightSystem.Step( Sol, Ships, Time, step );
                Time += step;
                Pilot.Step( Sol, Ships, Pilots, Time );
                var phase = Pilots.Phase[ship];
                Seen.Add( phase );
                if ( double.IsNaN( Departed ) && Ships.DeltaVLeft( ship ) < Full - 1e-9 ) Departed = Time;
                if ( phase is PilotPhase.Arrived or PilotPhase.Lost or PilotPhase.Stranded ) return phase == PilotPhase.Arrived;
            }
            return false;
        }

        internal double Used( int ship = 0 ) => Full - Ships.DeltaVLeft( ship );
        internal OrbitalElements Orbit( int ship = 0 ) => Kepler.Elements( Ships.Position[ship], Ships.Velocity[ship], Sol.Mu[Ships.Body[ship]], Time );
    }

    private static (Vector3d Position, Vector3d Velocity) Circular( int body, double radius, double angle = 0, Basis? plane = null ) {
        double speed = Kepler.CircularSpeed( Sol.Mu[body], radius );
        var (sin, cos) = Math.SinCos( angle );
        var basis = plane ?? Basis.Ecliptic;
        return (basis.Apply( new( radius * cos, radius * sin, 0 ) ), basis.Apply( new( -speed * sin, speed * cos, 0 ) ));
    }

    private static bool Round( in OrbitalElements orbit, double radius ) =>
        orbit.Bound && Math.Abs( orbit.Periapse / radius - 1 ) < .05 && Math.Abs( orbit.Apoapse / radius - 1 ) < .05;

    // From a 400 km parking orbit to a 100 km orbit about the Moon: a translunar burn planned by Lambert, aimed beside the
    // Moon, corrected on the way, set to the right periapsis inside the Moon's sphere and captured. The pilot gets there
    // whether it is called every minute or every 24 minutes, and the same orders fly the same way every time.
    private static void VerifyMoon( ) {
        int earth = Sol.Find( "earth" ), moon = Sol.Find( "moon" );
        double radius = Sol.Radius[moon] + 100;
        double[] days = new double[2], used = new double[2];
        Vector3d replay = default;
        for ( int run = 0; run < 3; ++run ) {
            var flight = new Flight( );
            var (r, v) = Circular( earth, Sol.Radius[earth] + 400 );
            flight.Add( "Scout", earth, r, v );
            flight.Order( 0, PilotGoal.Orbit( moon, radius ) );
            bool arrived = flight.Fly( 30 * Day, run == 1 ? 60 : EconomySeconds );
            var orbit = flight.Orbit( );
            Require( arrived && flight.Ships.Body[0] == moon && Round( orbit, radius ),
                $"a scout ordered to the Moon settles into a 100 km lunar orbit ({flight.Pilots.Phase[0]}, body {flight.Ships.Body[0]}, {orbit.Periapse - Sol.Radius[moon]:F0} by {orbit.Apoapse - Sol.Radius[moon]:F0} km, run {run})" );
            if ( run < 2 ) {
                days[run] = (flight.Time - Start) / Day;
                used[run] = flight.Used( );
            }
            if ( run == 0 ) replay = flight.Ships.Position[0];
            else if ( run == 2 ) Require( flight.Ships.Position[0] == replay, "the same orders fly the same way, to the last bit" );
        }
        Require( days[0] < 12 && used[0] < 4.6 && used[1] < 4.6 && Math.Abs( used[0] / used[1] - 1 ) < .1,
            $"the trip takes days, not weeks, and about the delta-v a real lunar mission needs, at either step ({days[0]:F1} and {days[1]:F1} days, {used[0]:F2} and {used[1]:F2} km/s)" );
    }

    // From low Earth orbit to a 500 km orbit about Mars: the pilot finds the late-2075 window, waits for it in its
    // parking orbit, leaves on the window's asymptote, corrects course and captures.
    private static void VerifyMars( ) {
        int earth = Sol.Find( "earth" ), mars = Sol.Find( "mars" );
        double radius = Sol.Radius[mars] + 500;
        var flight = new Flight { Time = CampaignCalendar.SecondsAt( new DateTime( 2075, 1, 1, 0, 0, 0, DateTimeKind.Utc ) ) };
        double start = flight.Time;
        var (r, v) = Circular( earth, Sol.Radius[earth] + 400 );
        flight.Add( "Scout", earth, r, v );
        flight.Order( 0, PilotGoal.Orbit( mars, radius ) );
        bool arrived = flight.Fly( 3 * 365 * Day );
        var orbit = flight.Orbit( );
        var left = CampaignCalendar.Format( flight.Departed );
        Require( arrived && flight.Ships.Body[0] == mars && Round( orbit, radius ) && flight.Seen.Contains( PilotPhase.Waiting ),
            $"a scout ordered to Mars waits for the window and settles into a 500 km orbit ({flight.Pilots.Phase[0]}, body {flight.Ships.Body[0]}, left {left}, {orbit.Periapse - Sol.Radius[mars]:F0} by {orbit.Apoapse - Sol.Radius[mars]:F0} km)" );
        double waited = (flight.Departed - start) / Day, trip = (flight.Time - flight.Departed) / Day;
        Require( waited > 250 && waited < 400 && trip > 150 && trip < 400 && flight.Used( ) < 7.5,
            $"it waits most of a year for the window, then spends most of a year on the way ({waited:F0} days waiting, {trip:F0} days flying, {flight.Used( ):F2} km/s)" );
    }

    private static void VerifyMarsDecember( ) {
        int earth = Sol.Find( "earth" ), mars = Sol.Find( "mars" ), deimos = Sol.Find( "deimos" ), phobos = Sol.Find( "phobos" );
        foreach ( int destination in new[] { mars, deimos, phobos } ) {
            var flight = new Flight { Time = CampaignCalendar.SecondsAt( new DateTime( 2075, 12, 4, 4, 5, 0, DateTimeKind.Utc ) ) };
            double earthParking = Sol.Mu[earth] / (SolarCatalog.Scale.ParkingSpeedKms * SolarCatalog.Scale.ParkingSpeedKms);
            var (r, v) = Circular( earth, earthParking );
            flight.Add( "Scout", earth, r, v );
            flight.Order( 0, PilotGoal.Orbit( destination, Pilot.Parking( Sol, destination ) ) );
            bool arrived = flight.Fly( 2 * 365 * Day, 60 );
            Require( arrived && flight.Ships.Body[0] == mars,
                $"the December scout reaches {destination} in Mars space ({flight.Pilots.Phase[0]}, host {flight.Ships.Body[0]}, {flight.Used( ):F2} km/s, {CampaignCalendar.Format( flight.Time )})" );
            if ( destination == mars ) {
                flight.Order( 0, PilotGoal.Orbit( phobos, Pilot.Parking( Sol, phobos ) ) );
                Require( flight.Fly( 20 * Day, 60 ) && flight.Ships.Body[0] == mars,
                    $"the scout rendezvous with Phobos after parking at Mars ({flight.Pilots.Phase[0]}, {flight.Used( ):F2} km/s, {CampaignCalendar.Format( flight.Time )})" );
            }
        }
    }

    private static void VerifyMarsSurveyWindow( ) {
        int earth = Sol.Find( "earth" ), mars = Sol.Find( "mars" );
        var flight = new Flight { Time = CampaignCalendar.SecondsAt( new DateTime( 2075, 6, 4, 0, 48, 0, DateTimeKind.Utc ) ) };
        var (position, velocity) = Circular( earth, Pilot.Parking( Sol, earth ) );
        flight.Add( "Scout", earth, position, velocity );
        flight.Order( 0, PilotGoal.Orbit( mars, Pilot.Parking( Sol, mars ) ) );
        Require( flight.Fly( 2 * 365 * Day, 60 ), $"the June Mars order reaches orbit ({flight.Pilots.Phase[0]} / {flight.Pilots.Failure[0]})" );
        // Surveying and issuing follow-up orders take time, so launch the local intercept from a different phase.
        double until = flight.Time + 2 * Day;
        while ( flight.Time < until ) {
            FlightSystem.Step( Sol, flight.Ships, flight.Time, 60 );
            flight.Time += 60;
            Pilot.Step( Sol, flight.Ships, flight.Pilots, flight.Time );
        }
        foreach ( int moon in new[] { Sol.Find( "phobos" ), Sol.Find( "deimos" ) } ) {
            flight.Order( 0, PilotGoal.Orbit( moon, Pilot.Parking( Sol, moon ) ) );
            Require( flight.Fly( 15 * Day, 60 ) && flight.Ships.Body[0] == mars,
                $"the June scout can rendezvous with {moon} ({flight.Pilots.Phase[0]} / {flight.Pilots.Failure[0]}, {flight.Ships.DeltaVLeft( 0 ):F2} km/s left)" );
        }
    }

    // From a low lunar orbit back to a 400 km orbit about Earth: out of the Moon's sphere against its motion, down to the
    // right perigee, and a long braking burn there.
    private static void VerifyHome( ) {
        int earth = Sol.Find( "earth" ), moon = Sol.Find( "moon" );
        double radius = Sol.Radius[earth] + 400;
        var flight = new Flight( );
        var (r, v) = Circular( moon, Sol.Radius[moon] + 100 );
        flight.Add( "Scout", moon, r, v );
        flight.Order( 0, PilotGoal.Orbit( earth, radius ) );
        bool arrived = flight.Fly( 30 * Day );
        var orbit = flight.Orbit( );
        Require( arrived && flight.Ships.Body[0] == earth && Round( orbit, radius ) && flight.Used( ) < 5,
            $"a scout ordered home from the Moon climbs out and settles into low Earth orbit ({flight.Pilots.Phase[0]}, {(flight.Time - Start) / Day:F1} days, {orbit.Periapse - Sol.Radius[earth]:F0} by {orbit.Apoapse - Sol.Radius[earth]:F0} km, {flight.Used( ):F2} km/s)" );
    }

    // A long burn scout parked at Europa and sent to Saturn climbs out of Europa onto a high orbit about Jupiter, waits there for its
    // launch window and leaves Jupiter with enough left to settle into Saturn's parking orbit. Dropping to a low Jupiter
    // orbit first, or leaving Jupiter's pull at the edge of its sphere to the midpoint correction, strands it.
    private static void VerifyEuropaToSaturn( ) {
        int jupiter = Sol.Find( "jupiter" ), europa = Sol.Find( "europa" ), saturn = Sol.Find( "saturn" );
        double speed = SolarCatalog.Scale.ParkingSpeedKms;
        double parked = Math.Max( Pilot.Parking( Sol, europa ), Math.Min( Sol.Mu[europa] / (speed * speed), Sol.SphereOfInfluence[europa] * .25 ) );
        double radius = Math.Max( Pilot.Parking( Sol, saturn ), Math.Min( Sol.Mu[saturn] / (speed * speed), Sol.SphereOfInfluence[saturn] * .25 ) );
        var flight = new Flight( );
        flight.Time = Start + 1685 * Day;
        var (r, v) = Circular( europa, parked );
        // Jupiter is past the reach of the starting drive, so the scout flies with the long burn drive that opens it.
        var scout = Drive.Hulls["Scout"];
        flight.Ships.Add( scout with { ExhaustKmS = scout.ExhaustKmS * ResearchCatalog.Current[ResearchTopic.Drive].ExhaustPercent / 100 }, europa, r, v, faction: 1 );
        flight.Order( 0, PilotGoal.Orbit( saturn, radius ) );
        double lowest = double.PositiveInfinity, left = double.NaN;
        bool arrived = false;
        for ( double end = flight.Time + 4500 * Day; flight.Time < end && !arrived; ) {
            arrived = flight.Fly( 10 * Day );
            int body = flight.Ships.Body[0];
            if ( body == jupiter ) lowest = Math.Min( lowest, flight.Ships.Position[0].Length );
            if ( double.IsNaN( left ) && body != jupiter && body != europa ) left = flight.Time;
            if ( flight.Pilots.Phase[0] is PilotPhase.Lost or PilotPhase.Stranded ) break;
        }
        var orbit = flight.Orbit( );
        string state = $"{flight.Pilots.Phase[0]} at {Sol.Ids[flight.Ships.Body[0]]}, {(flight.Time - Start) / Day - 1685:F0} days, {flight.Ships.DeltaVLeft( 0 ):F2} of {flight.Full:F2} km/s left, lowest over Jupiter {lowest:F0} km";
        Require( !double.IsNaN( left ), $"a scout sent from Europa to Saturn leaves Jupiter's sphere ({state})" );
        Require( lowest > 100_000, $"the scout waits for its window high above Jupiter, not in a low parking orbit ({state})" );
        Require( arrived && flight.Ships.Body[0] == saturn && Round( orbit, radius ) && flight.Ships.DeltaVLeft( 0 ) > 1,
            $"the scout settles into Saturn's parking orbit with a reserve ({state})" );
        Console.WriteLine( $"PASS: Europa to Saturn: {state}" );
    }

    // Phobos is too small to have a sphere of influence, so meeting it means matching its orbit about Mars and holding
    // station behind it.
    private static void VerifyPhobos( ) {
        int mars = Sol.Find( "mars" ), phobos = Sol.Find( "phobos" );
        var flight = new Flight( );
        var (r, v) = Circular( mars, 4500, 2, Sol.Frames[phobos] );
        flight.Add( "Scout", mars, r, v );
        flight.Order( 0, new PilotGoal( phobos, 0 ) );
        bool arrived = flight.Fly( 10 * Day );
        var (position, velocity) = Sol.Local( phobos, flight.Time );
        double distance = (flight.Ships.Position[0] - position).Length, drift = (flight.Ships.Velocity[0] - velocity).Length * 1000;
        double standoff = Math.Max( 3 * Sol.Radius[phobos], 20 );
        Require( arrived && flight.Ships.Body[0] == mars && Math.Abs( distance - standoff ) < standoff * .5 && drift < 5 && flight.Used( ) < 2,
            $"a scout ordered to Phobos holds station a few dozen km behind it ({flight.Pilots.Phase[0]}, {distance:F1} km, {drift:F1} m/s, {flight.Used( ):F2} km/s, {(flight.Time - Start) / Day:F1} days)" );
    }

    private static void VerifyPhobosWithoutPropellant( ) {
        int mars = Sol.Find( "mars" ), phobos = Sol.Find( "phobos" );
        var flight = new Flight( );
        var (r, v) = Circular( mars, 4500, 2, Sol.Frames[phobos] );
        flight.Add( "Scout", mars, r, v );
        flight.Ships.Tons[0] = flight.Ships.DryTons[0];
        flight.Order( 0, PilotGoal.Orbit( phobos, Pilot.Parking( Sol, phobos ) ) );
        Require( !flight.Fly( Day ) && flight.Pilots.Phase[0] == PilotPhase.Stranded &&
            flight.Pilots.Failure[0] == PilotFailure.Propellant && !flight.Ships.Planned[0] && Round( flight.Orbit( ), 4500 ),
            "a scout without propellant reports the cause and stays in its current Mars orbit" );
    }

    // A ship in deep space at 1 AU, well clear of Earth, ordered to circle the Sun at 1.3 AU: a Hohmann transfer.
    private static void VerifySunOrbit( ) {
        double au = Ephemeris.AstronomicalUnit, radius = 1.3 * au;
        int earth = Sol.Find( "earth" );
        var flight = new Flight( );
        var earthAt = Sol.PositionOf( earth, Start );
        var (r, v) = Circular( 0, au, Math.Atan2( earthAt.Y, earthAt.X ) + Math.PI / 3 );
        flight.Add( "Scout", 0, r, v );
        flight.Order( 0, PilotGoal.Orbit( 0, radius ) );
        bool arrived = flight.Fly( 2 * 365 * Day );
        var orbit = flight.Orbit( );
        Require( arrived && flight.Ships.Body[0] == 0 && Round( orbit, radius ) && flight.Time - Start < 300 * Day && flight.Used( ) < 4.2,
            $"a scout ordered out to 1.3 AU flies a Hohmann transfer in half a year or so ({flight.Pilots.Phase[0]}, {(flight.Time - Start) / Day:F0} days, {orbit.Periapse / au:F3} by {orbit.Apoapse / au:F3} AU, {flight.Used( ):F2} km/s)" );
    }

    // A scout ordered to meet a corvette 30 degrees ahead of it, 20 km higher: an intercept, a velocity match, and
    // station kept 10 km behind.
    // A dry ship in an unsupplied orbit receives fuel from a separately orbiting donor.
    // Use the actual moving-target pilot and integrator, not a synthetic position reset.
    private static void VerifyFuelRescue( ) {
        int mars = Sol.Find( "mars" );
        double radius = Sol.Radius[mars] + 500;
        var flight = new Flight( );
        var (position, velocity) = Circular( mars, radius );
        int donor = flight.Add( "Scout", mars, position, velocity );
        var (targetPosition, targetVelocity) = Circular( mars, radius + 20, Math.PI / 6 );
        int recipient = flight.Add( "Scout", mars, targetPosition, targetVelocity );
        var ships = flight.Ships;
        ships.Tons[recipient] = ships.DryTons[recipient];
        var original = PilotGoal.Orbit( mars, radius + 150 );
        flight.Order( recipient, original );
        Require( !flight.Fly( Day, 60, recipient ) &&
            flight.Pilots.Phase[recipient] == PilotPhase.Stranded &&
            flight.Pilots.Failure[recipient] == PilotFailure.Propellant,
            "dry scout remains stranded in an unsupplied Mars orbit" );
        flight.Order( donor, PilotGoal.Meet( recipient, 5 ) );
        double transferred = 0;
        for ( double end = flight.Time + 10 * Day; flight.Time < end; ) {
            FlightSystem.Step( Sol, ships, flight.Time, 60 );
            flight.Time += 60;
            Pilot.Step( Sol, ships, flight.Pilots, flight.Time );
            if ( flight.Pilots.Phase[donor] is PilotPhase.Stranded or PilotPhase.Lost ) break;
            if ( flight.Pilots.Phase[donor] != PilotPhase.Arrived ) continue;
            double before = ships.Tons[donor] + ships.Tons[recipient];
            transferred = FleetSimulation.SharePropellant( ships, donor, recipient, Drive.Hulls["Scout"].FullTons );
            if ( transferred <= 0 ) continue;
            Require( Math.Abs( before - ships.Tons[donor] - ships.Tons[recipient] ) < 1e-9,
                "physical rescue conserves total vessel mass at transfer" );
            break;
        }
        Require( transferred > 0, $"fuel donor rendezvous succeeds ({flight.Pilots.Phase[donor]} / {flight.Pilots.Failure[donor]}, separation {(ships.Position[donor]-ships.Position[recipient]).Length:F2} km)" );
        flight.Pilots.Release( donor );
        ships.Planned[donor] = false;
        flight.Order( recipient, original );
        Require( flight.Fly( 10 * Day, 60, recipient ) && Round( flight.Orbit( recipient ), original.Radius ),
            $"refueled scout resumes its original mission ({flight.Pilots.Phase[recipient]} / {flight.Pilots.Failure[recipient]})" );
        Console.WriteLine( $"PASS: orbital fuel rescue transferred {transferred:F2} tonnes and resumed the stranded scout's mission." );
    }

    private static void VerifyRendezvous( ) {
        int earth = Sol.Find( "earth" );
        var flight = new Flight( );
        var (r, v) = Circular( earth, Sol.Radius[earth] + 400 );
        flight.Add( "Scout", earth, r, v );
        var (tr, tv) = Circular( earth, Sol.Radius[earth] + 420, Math.PI / 6 );
        int target = flight.Add( "Corvette", earth, tr, tv );
        flight.Order( 0, PilotGoal.Meet( target, 10 ) );
        bool arrived = flight.Fly( 3 * Day );
        double distance = (flight.Ships.Position[0] - flight.Ships.Position[target]).Length;
        double drift = (flight.Ships.Velocity[0] - flight.Ships.Velocity[target]).Length * 1000;
        Require( arrived && distance > 5 && distance < 15 && drift < 5 && flight.Used( ) < .5,
            $"a scout meets a corvette in low orbit and keeps station 10 km behind it ({flight.Pilots.Phase[0]}, {distance:F1} km, {drift:F1} m/s, {flight.Used( ) * 1000:F0} m/s, {(flight.Time - Start) / 3600:F1} h)" );
    }

    // A ship 50,000 km out falling straight at the Moon at 1 km/s: the pilot pushes it aside before it hits, then
    // captures it into orbit.
    private static void VerifyFall( ) {
        int moon = Sol.Find( "moon" );
        double radius = 2000;
        var flight = new Flight( );
        flight.Add( "Scout", moon, new( 50_000, 10, 0 ), new( -1, 0, 0 ) );
        flight.Order( 0, PilotGoal.Orbit( moon, radius ) );
        bool arrived = flight.Fly( 10 * Day );
        var orbit = flight.Orbit( );
        Require( arrived && flight.Ships.Mode[0] != FlightMode.Down && Round( orbit, radius ) && flight.Used( ) < 2,
            $"a ship falling at the Moon is turned aside and captured instead of crashing ({flight.Pilots.Phase[0]}, {orbit.Periapse:F0} by {orbit.Apoapse:F0} km, {flight.Used( ):F2} km/s)" );
    }

    private static void Require( bool condition, string name ) {
        if ( !condition ) throw new InvalidOperationException( $"Fleet pilot check failed: {name}." );
    }
}
