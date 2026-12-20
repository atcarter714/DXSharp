using DXSharp.Framework.Workloads;
using FleetBattler.Orbits;

namespace InteropQualification;

// The campaign's one clock and the ships that fly on it: exact frame counting with warp drops, real drives, coasts and
// finite burns that land in the same place at any warp, and a full Earth-to-Mars mission planned and flown with the
// same physics.
internal static class FlightQualification {
    private const double Day = Ephemeris.Day, EconomySeconds = 1440, Degrees = Math.PI / 180;

    internal static void Run( ) {
        VerifyClock( );
        VerifyDrives( );
        VerifyCoastAtAnyWarp( );
        VerifyFiniteBurn( );
        VerifyWarpDrops( );
        VerifyMarsMission( );
    }

    private static void VerifyClock( ) {
        var calendar = CampaignCalendar.Current;
        var clock = new CampaignClock( calendar, EconomySeconds );
        int day = calendar.DefaultWarp, week = Array.IndexOf( calendar.WarpNames, "1 WEEK/S" ), month = calendar.Warps.Length - 1;
        int periods = 0;
        for ( int i = 0; i < CampaignClock.FramesPerSecond; ++i ) periods += clock.Step( );
        Require( clock.Seconds == calendar.StartSeconds + Day && periods == 60 && clock.Date == new DateTime( 2050, 4, 2, 0, 0, 0, DateTimeKind.Utc ),
            "at a day a second, sixty steps are one game day and sixty economy periods of 24 minutes" );
        clock.Warp = week;
        Require( week > day && clock.Step( ) == 7 && clock.StepSeconds == 7 * EconomySeconds, "a step at a week a second settles seven economy periods" );
        clock.Warp = 0;
        int first = -1, count = 0;
        for ( int i = 1; i <= 86_400; ++i ) {
            int settled = clock.Step( );
            count += settled;
            if ( settled > 0 && first < 0 ) first = i;
        }
        Require( count == 1 && first == 86_400 && clock.StepSeconds == CampaignClock.RealStep,
            "at real time a step is a sixtieth of a second, and the economy settles once every 24 game minutes" );
        clock.Warp = month;
        long before = clock.Frames;
        for ( int i = 0; i < 60 * 60 * 10; ++i ) clock.Step( );
        Require( clock.Frames - before == 36_000L * (long)calendar.Warps[month] &&
            clock.Seconds - calendar.StartSeconds == Day + 8 * EconomySeconds + 36_000.0 * calendar.Warps[month] / CampaignClock.FramesPerSecond &&
            clock.Date.Year == 2100,
            "the clock counts whole frames, so fifty years at a month a second land on the exact second" );
        clock.Warp = day;
        clock.Cap = 0;
        bool dropped = clock.Dropped && clock.Effective == 0 && clock.StepSeconds == CampaignClock.RealStep;
        clock.Cap = month;
        Require( dropped && !clock.Dropped && clock.Effective == day && clock.LevelFor( EconomySeconds ) == day && clock.LevelFor( 1e-6 ) == 0,
            "a cap drops the clock below the chosen warp, and lifting it climbs back by itself" );
        Require( calendar.BurnFrames == 120 && calendar.ContactKm == 5000 && calendar.ContactWarp == 0,
            "clock.json sets how long a burn plays and how close hostile ships drop to real time" );
    }

    private static void VerifyDrives( ) {
        var hulls = Drive.Hulls;
        var scout = hulls["Scout"];
        var corvette = hulls["Corvette"];
        var titan = hulls["Titan"];
        Require( hulls.Count == Enum.GetValues<FleetBattler.HullRole>().Length &&
            Enum.GetValues<FleetBattler.HullRole>().All( role => hulls.ContainsKey( role.ToString() ) ) && Math.Abs( scout.FullDeltaV - 11.46 ) < .01 && Math.Abs( corvette.FullAcceleration * 1000 - 1.8 ) < 1e-9 &&
            titan.FullDeltaV < corvette.FullDeltaV && titan.FullAcceleration < corvette.FullAcceleration,
            "every hull has a real drive: scouts carry the most delta-v, capital ships the least, and big hulls accelerate slowly" );
        var tanker = hulls["Tanker"];
        Require( tanker.CargoCapacity == 4000 && tanker.LoadedTons == 10200 &&
            Math.Abs( tanker.FullDeltaV - 12 * Math.Log( 10200d / 5200d ) ) < 1e-9 &&
            Math.Abs( tanker.FullAcceleration - 6000d / 10200d / 1000d ) < 1e-12 &&
            tanker.FullDeltaV > 8 && tanker.FullDeltaV < scout.FullDeltaV,
            "a loaded tanker includes cargo in its acceleration and rocket equation without burning its payload" );
        double tons = corvette.FullTons, flow = Drive.Flow( corvette.ThrustKn, corvette.ExhaustKmS );
        Require( Math.Abs( Drive.BurnSeconds( tons, corvette.FullDeltaV, corvette.ThrustKn, corvette.ExhaustKmS ) - corvette.PropellantTons / flow ) < 1e-6 &&
            Math.Abs( flow - .2 ) < 1e-12,
            "burn times follow the rocket equation: a corvette's full delta-v takes its whole propellant load at 200 kg a second" );
    }

    // A ship about Earth on a 500 by 2000 km orbit, carried one day in big steps and in small ones.
    private static void VerifyCoastAtAnyWarp( ) {
        var sol = Ephemeris.Sol;
        int earth = sol.Find( "earth" );
        double mu = sol.Mu[earth], t0 = CampaignCalendar.Current.StartSeconds;
        var orbit = new OrbitalElements( 6378 + 1250, 750 / (6378.0 + 1250), .5, 1, 2, 0, t0 );
        var (r, v) = Kepler.State( orbit, mu, t0 );
        var coarse = new FlightStore( 1 );
        var fine = new FlightStore( 1 );
        coarse.Add( Drive.Hulls["Scout"], earth, r, v );
        fine.Add( Drive.Hulls["Scout"], earth, r, v );
        for ( int i = 0; i < 60; ++i ) FlightSystem.Step( sol, coarse, t0 + i * EconomySeconds, EconomySeconds );
        for ( int i = 0; i < 8640; ++i ) FlightSystem.Step( sol, fine, t0 + i * 10.0, 10 );
        var (expected, _) = Kepler.State( orbit, mu, t0 + Day );
        Require( Vector3d.Distance( coarse.Position[0], expected ) < 1e-3 && Vector3d.Distance( fine.Position[0], expected ) < 1e-3 &&
            coarse.Body[0] == earth && coarse.Mode[0] == FlightMode.Coast,
            "a coasting ship lands on the same spot of its orbit at a day a second or at a few seconds a step" );
    }

    // A one km/s prograde burn from low Earth orbit, flown as one 24-minute step and as many short ones.
    private static void VerifyFiniteBurn( ) {
        var sol = Ephemeris.Sol;
        int earth = sol.Find( "earth" );
        double mu = sol.Mu[earth], t0 = CampaignCalendar.Current.StartSeconds, radius = 6378 + 400;
        double circular = Kepler.CircularSpeed( mu, radius );
        var corvette = Drive.Hulls["Corvette"];
        var stores = new[] { new FlightStore( 1 ), new FlightStore( 1 ) };
        // The ship reaches +x at the burn's centre, where prograde is +y.
        double node = t0 + 1200;
        var (sin, cos) = Math.SinCos( -circular / radius * 1200 );
        foreach ( var store in stores ) {
            store.Add( corvette, earth, new( radius * cos, radius * sin, 0 ), new( -circular * sin, circular * cos, 0 ) );
            store.Schedule( 0, new( node, new( 0, 1, 0 ) ) );
        }
        double start = stores[0].BurnStart( 0 ), seconds = (node - start) * 2;
        FlightSystem.Step( sol, stores[0], t0, 2400 );
        var threaded = new ThreadPoolWorkScheduler( 4 );
        for ( int i = 0; i < 240; ++i ) FlightSystem.Step( sol, stores[1], t0 + i * 10.0, 10, threaded );
        var a = stores[0];
        var b = stores[1];
        double used = corvette.FullDeltaV - a.DeltaVLeft( 0 );
        Require( Math.Abs( used - 1 ) < 1e-9 && Math.Abs( a.Tons[0] - corvette.FullTons * Math.Exp( -1 / corvette.ExhaustKmS ) ) < 1e-9 &&
            a.Mode[0] == FlightMode.Coast && !a.Planned[0] && seconds > 500 && seconds < 600,
            "a burn spends exactly its delta-v by the rocket equation, over the nine minutes a corvette's thrust needs" );
        Require( Vector3d.Distance( a.Position[0], b.Position[0] ) < .01 && Vector3d.Distance( a.Velocity[0], b.Velocity[0] ) < 1e-6 && Math.Abs( a.Tons[0] - b.Tons[0] ) < 1e-9,
            $"a burn leaves the ship in the same place whether it is flown in one big step or many small threaded ones ({Vector3d.Distance( a.Position[0], b.Position[0] ):G3} km, {Vector3d.Distance( a.Velocity[0], b.Velocity[0] ):G3} km/s, {a.Tons[0] - b.Tons[0]:G3} t, {a.Mode[0]} {b.Mode[0]})" );
        var orbit = Kepler.Elements( a.Position[0], a.Velocity[0], mu, t0 + 2400 );
        double impulsive = 1 / (2 / radius - Math.Pow( circular + 1, 2 ) / mu);
        Require( Math.Abs( orbit.SemiMajorAxis / impulsive - 1 ) < .01 && orbit.Periapse > radius - 30,
            $"a finite prograde burn raises the orbit almost as much as an instant kick, losing a little to gravity ({orbit.SemiMajorAxis:F0} against {impulsive:F0} km, periapsis {orbit.Periapse:F0} km)" );
    }

    private static void VerifyWarpDrops( ) {
        var sol = Ephemeris.Sol;
        var calendar = CampaignCalendar.Current;
        int earth = sol.Find( "earth" );
        double mu = sol.Mu[earth], radius = 6378 + 400, circular = Kepler.CircularSpeed( mu, radius );
        var clock = new CampaignClock( calendar, EconomySeconds );
        var store = new FlightStore( 3 );
        int ship = store.Add( Drive.Hulls["Corvette"], earth, new( radius, 0, 0 ), new( 0, circular, 0 ), faction: 1, watched: true );
        double node = clock.Seconds + 6 * 3600;
        store.Schedule( ship, new( node, new( 0, 1, 0 ) ) );
        int fullSpeed = 0, burning = 0, slowest = int.MaxValue;
        bool climbedBack = false, sawStart = false;
        for ( int i = 0; i < 200_000 && !climbedBack; ++i ) {
            clock.Cap = FlightSystem.WarpCap( store, clock );
            if ( clock.Effective == calendar.DefaultWarp ) ++fullSpeed;
            bool wasCoasting = store.Mode[ship] == FlightMode.Coast && store.Planned[ship];
            FlightSystem.Step( sol, store, clock.Seconds, clock.StepSeconds );
            if ( store.Mode[ship] == FlightMode.Burn ) {
                ++burning;
                slowest = Math.Min( slowest, clock.Effective );
                sawStart |= wasCoasting && clock.StepSeconds * 10 < 600;
            }
            clock.Step( );
            climbedBack = !store.Planned[ship] && store.Mode[ship] == FlightMode.Coast && FlightSystem.WarpCap( store, clock ) >= calendar.DefaultWarp;
        }
        Require( fullSpeed > 0 && burning >= calendar.BurnFrames && sawStart && climbedBack && slowest < calendar.DefaultWarp,
            "a watched ship's burn drops the warp so it plays over at least two seconds, and the clock climbs back when it ends" );
        store.Add( Drive.Hulls["Corvette"], earth, new( radius + 100, 2000, 0 ), new( 0, circular, 0 ), faction: 2 );
        Require( FlightSystem.WarpCap( store, clock ) == calendar.ContactWarp, "hostile ships within 5000 km hold the clock at real time" );
        store.Faction[1] = 1;
        Require( FlightSystem.WarpCap( store, clock ) == calendar.Warps.Length - 1, "ships of one faction near each other leave the warp alone" );
    }

    // A survey scout parked in low Earth orbit takes the cheapest Mars window after 2075-01-01, burns out of orbit at the
    // right point, corrects course twice in deep space, and captures into orbit about Mars: planned with Lambert and
    // flown by the FlightSystem, with nothing scripted.
    private static void VerifyMarsMission( ) {
        var sol = Ephemeris.Sol;
        int earth = sol.Find( "earth" ), mars = sol.Find( "mars" );
        double start = CampaignCalendar.SecondsAt( new DateTime( 2075, 1, 1, 0, 0, 0, DateTimeKind.Utc ) );
        var window = TransferPlanner.Search( sol, earth, mars, start, 800 * Day, 2 * Day, 120 * Day, 360 * Day, 4 * Day );
        Require( window.Valid && window.Cost < 7 && window.Departure >= start && window.Arrival - window.Departure > 120 * Day,
            $"a Mars window opens within 26 months of the start, on a months-long transfer ({CampaignCalendar.Format( window.Departure )}, {(window.Arrival - window.Departure) / Day:F0} days, {window.Cost:F2} km/s excess)" );

        var scout = Drive.Hulls["Scout"];
        double parking = sol.Radius[earth] + 400;
        var departure = TransferPlanner.Departure( sol.Mu[earth], parking, window.DepartureExcess, window.Departure );
        double t = window.Departure - 2 * 3600;
        var store = new FlightStore( 1 );
        var (r, v) = departure.ParkingState( t );
        store.Add( scout, earth, r, v, faction: 1, watched: true );
        store.Schedule( 0, TransferPlanner.Refine( sol, store, 0, t, departure.Burn, window.DepartureExcess ) );
        double full = store.DeltaVLeft( 0 );
        const double step = EconomySeconds;
        bool Fly( Func<bool> done, double limit ) {
            for ( double end = t + limit; t < end; t += step ) {
                FlightSystem.Step( sol, store, t, step );
                if ( store.Mode[0] == FlightMode.Down ) return false;
                if ( done( ) ) { t += step; return true; }
            }
            return false;
        }
        Fly( ( ) => !store.Planned[0] && store.Mode[0] == FlightMode.Coast, Day );
        var burnt = Kepler.Elements( store.Position[0], store.Velocity[0], sol.Mu[earth], t );
        double excess = Math.Sqrt( -sol.Mu[earth] / burnt.SemiMajorAxis );
        bool left = Fly( ( ) => store.Body[0] == 0, 20 * Day );
        double used = full - store.DeltaVLeft( 0 );
        var (shipVelocity, earthVelocity) = (PatchedConics.Heliocentric( sol, store.State( 0, t ) ).Velocity, sol.StateOf( earth, t ).Velocity);
        double heading = Math.Acos( Math.Clamp( Vector3d.Dot( (shipVelocity - earthVelocity).Normalized, window.DepartureExcess.Normalized ), -1, 1 ) ) / Degrees;
        Require( left && Math.Abs( excess - window.DepartureExcess.Length ) < .01 && heading < 1 && used > departure.Burn.DeltaV.Length && used < departure.Burn.DeltaV.Length * 1.15,
            $"the scout's half-hour burn out of low Earth orbit, tuned for gravity losses, leaves on the planned asymptote at the planned speed ({used:F2} km/s spent, {excess:F3} of {window.DepartureExcess.Length:F3} km/s, {heading:F2} degrees off)" );

        var aim = new Vector3d( 0, 0, 12_000 );
        double corrections = 0;
        foreach ( double fraction in new[] { 0.0, 0.6 } ) {
            Fly( ( ) => false, Math.Max( 0, window.Departure + (window.Arrival - window.Departure) * fraction - t ) );
            var (position, velocity) = PatchedConics.Heliocentric( sol, store.State( 0, t ) );
            double node = t + 3600;
            (position, velocity) = Kepler.Propagate( position, velocity, sol.Mu[0], 3600 );
            var dv = TransferPlanner.Correction( sol, position, velocity, node, sol.PositionOf( mars, window.Arrival ) + aim, window.Arrival );
            corrections += dv.Length;
            store.Schedule( 0, new( node, dv ) );
            Fly( ( ) => !store.Planned[0] && store.Mode[0] == FlightMode.Coast, Day );
        }
        bool arrived = Fly( ( ) => store.Body[0] == mars, window.Arrival - t + 20 * Day );
        Require( arrived && corrections < .3 && Math.Abs( t - window.Arrival ) < 5 * Day,
            $"two deep-space corrections bring the scout into Mars's sphere of influence on schedule ({corrections * 1000:F0} m/s, {(t - window.Arrival) / Day:F1} days off)" );

        double mu = sol.Mu[mars];
        var approach = Kepler.Elements( store.Position[0], store.Velocity[0], mu, t );
        var capture = TransferPlanner.Capture( mu, store.Position[0], store.Velocity[0], t, approach.Periapse * 4 );
        store.Schedule( 0, capture );
        Fly( ( ) => !store.Planned[0] && store.Mode[0] == FlightMode.Coast, capture.Time - t + Day );
        var orbit = Kepler.Elements( store.Position[0], store.Velocity[0], mu, t );
        Require( approach.Periapse > sol.Radius[mars] && store.Body[0] == mars && orbit.Bound && orbit.Periapse > sol.Radius[mars] &&
            store.DeltaVLeft( 0 ) > 0 && capture.DeltaV.Length > 1,
            $"the scout captures into orbit about Mars with propellant to spare ({orbit.Periapse - sol.Radius[mars]:F0} by {orbit.Apoapse - sol.Radius[mars]:F0} km, {store.DeltaVLeft( 0 ):F2} km/s left)" );
    }

    private static void Require( bool condition, string name ) {
        if ( !condition ) throw new InvalidOperationException( $"Fleet flight check failed: {name}." );
    }
}
