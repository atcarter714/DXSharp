using FleetBattler.Orbits;

namespace InteropQualification;

// The orbital mechanics core: exact two-body motion, the true-scale solar ephemeris on the 2075 calendar, Lambert
// transfers, and patched conics in which gravity assists happen by themselves.
internal static class OrbitQualification {
    private const double Day = Ephemeris.Day, Au = Ephemeris.AstronomicalUnit, Degrees = Math.PI / 180;

    internal static void Run( ) {
        VerifyConics( );
        VerifyPropagation( );
        VerifySolEphemeris( );
        VerifyProximaEphemeris( );
        VerifyCalendar( );
        VerifyLambert( );
        VerifyLambertRevolutions( );
        VerifyFlyby( );
        VerifySpheres( );
        VerifyLunarSlingshot( );
    }

    private static void VerifyLambertRevolutions( ) {
        const double mu = 398600.4418;
        var from = new Vector3d( 7200, 0, 0 );
        var to = new Vector3d( 3600, 7700, 0 );
        for ( int laps = 1; laps <= 3; ++laps ) {
            double seconds = (laps + 1) * 9200;
            var (lower, upper) = Lambert.Revolutions( from, to, seconds, mu, Vector3d.UnitZ, laps );
            Require( lower.Valid && upper.Valid && (lower.Departure - upper.Departure).Length > .01,
                "a multi-revolution Lambert search finds both distinct branches" );
            var (lowPosition, _) = Kepler.Propagate( from, lower.Departure, mu, seconds );
            var (highPosition, _) = Kepler.Propagate( from, upper.Departure, mu, seconds );
            Require( (lowPosition - to).Length < .01 && (highPosition - to).Length < .01,
                "both multi-revolution branches propagate to the requested intercept" );
        }
    }

    private static void VerifyConics( ) {
        const double mu = 398600.4418;
        OrbitalElements[] orbits = [
            new( 7000, 0.001, 51.6 * Degrees, 30 * Degrees, 40 * Degrees, 1.2, 0 ),
            new( 26_600, 0.74, 63.4 * Degrees, 200 * Degrees, 270 * Degrees, 3.0, 0 ),
            new( 42_164, 0, 0, 0, 0, 0.5, 0 ),
            new( 384_400, 0.0549, 175 * Degrees, 10 * Degrees, 80 * Degrees, -2.0, 0 ),
            new( -20_000, 1.8, 28 * Degrees, 300 * Degrees, 15 * Degrees, 0.7, 0 ),
        ];
        bool same = true;
        foreach ( var orbit in orbits ) {
            var (position, velocity) = Kepler.State( orbit, mu, 5000 );
            var back = Kepler.Elements( position, velocity, mu, 5000 );
            var (again, againVelocity) = Kepler.State( back, mu, 5000 );
            same &= Vector3d.Distance( position, again ) < 1e-6 * position.Length && Vector3d.Distance( velocity, againVelocity ) < 1e-6 * velocity.Length;
            same &= Math.Abs( back.SemiMajorAxis - orbit.SemiMajorAxis ) < 1e-6 * Math.Abs( orbit.SemiMajorAxis ) && Math.Abs( back.Eccentricity - orbit.Eccentricity ) < 1e-9;
            double energy = velocity.LengthSquared / 2 - mu / position.Length;
            same &= Math.Abs( energy + mu / (2 * orbit.SemiMajorAxis) ) < 1e-9 * Math.Abs( energy );
        }
        Require( same, "an orbit's state and its elements convert both ways for circular, eccentric, retrograde and hyperbolic orbits" );
        var gto = orbits[1];
        Require( Math.Abs( gto.Period( mu ) - Math.Tau * Math.Sqrt( Math.Pow( 26_600, 3 ) / mu ) ) < 1e-6 && Math.Abs( Kepler.CircularSpeed( mu, 6378 ) - 7.905 ) < .001 &&
            Math.Abs( Kepler.EscapeSpeed( mu, 6378 ) - 11.18 ) < .01, "periods and circular and escape speeds follow Kepler and Newton" );
    }

    private static void VerifyPropagation( ) {
        const double sun = 1.32712440018e11;
        var mars = new OrbitalElements( 1.5237 * Au, 0.0934, 1.85 * Degrees, 49.6 * Degrees, 286.5 * Degrees, 0.3, 0 );
        var (r0, v0) = Kepler.State( mars, sun, 0 );
        bool agree = true;
        foreach ( double days in new[] { .1, 30, 400, 686.9 * 10 + 13, -250 } ) {
            var (r, v) = Kepler.Propagate( r0, v0, sun, days * Day );
            var (expected, expectedVelocity) = Kepler.State( mars, sun, days * Day );
            agree &= Vector3d.Distance( r, expected ) < 1e-8 * expected.Length && Vector3d.Distance( v, expectedVelocity ) < 1e-8 * expectedVelocity.Length;
        }
        var escape = new OrbitalElements( -15_000, 1.4, 10 * Degrees, 0, 0, -3, 0 );
        var (h0, hv0) = Kepler.State( escape, 398600.4418, 0 );
        foreach ( double seconds in new[] { 60.0, 3600, 86_400 * 3 } ) {
            var (r, v) = Kepler.Propagate( h0, hv0, 398600.4418, seconds );
            var (expected, expectedVelocity) = Kepler.State( escape, 398600.4418, seconds );
            agree &= Vector3d.Distance( r, expected ) < 1e-7 * expected.Length && Vector3d.Distance( v, expectedVelocity ) < 1e-7 * expectedVelocity.Length;
        }
        Require( agree, "universal-variable propagation lands where Kepler's equation puts an ellipse or a hyperbola, forward or back, over many revolutions" );
        // A departure hyperbola carried out from just past periapsis in short steps. A step of a second or so gives a
        // first guess on the wrong side of zero, which once sent the solver into a mirror-image state.
        var leaving = new OrbitalElements( -44_409, 1.168, 30 * Degrees, 0, 0, .01, 0 );
        var (lr, lv) = Kepler.State( leaving, 398600.4418, 0 );
        bool steady = true;
        foreach ( double seconds in new[] { 1.0, 7, 1440 } ) {
            var (r, v) = (lr, lv);
            for ( double elapsed = 0; elapsed < 86_400; elapsed += seconds ) (r, v) = Kepler.Propagate( r, v, 398600.4418, seconds );
            var (expected, _) = Kepler.State( leaving, 398600.4418, Math.Ceiling( 86_400 / seconds ) * seconds );
            steady &= Vector3d.Distance( r, expected ) < 1e-6 * expected.Length;
        }
        Require( steady, "a hyperbola carried out in steps of a second, seven seconds or 24 minutes stays on its conic" );
    }

    private static void VerifySolEphemeris( ) {
        var sol = Ephemeris.Sol;
        int sun = 0, earth = sol.Find( "earth" ), moon = sol.Find( "moon" ), jupiter = sol.Find( "jupiter" ), mars = sol.Find( "mars" );
        Require( sol.Count == 45 && earth > 0 && moon > 0 && Math.Abs( sol.Radius[sun] / sol.Radius[earth] - 109.2 ) < .2 &&
            Math.Abs( sol.Radius[jupiter] / sol.Radius[earth] - 10.97 ) < .05,
            "Sol loads every body at its true size: the Sun is 109 Earths across and Jupiter 11" );
        Require( Math.Abs( sol.Orbits[moon].SemiMajorAxis - 384_400 ) < 1000 && Math.Abs( sol.Period( earth ) / Day - 365.256 ) < .05 &&
            Math.Abs( sol.Period( jupiter ) / Day - 4332.6 ) < 3 && Math.Abs( sol.Period( mars ) / Day - 687.0 ) < .5,
            "the Moon is 384,400 km out and planetary years follow from true distances and the Sun's mass" );
        // Every moon's period follows from its true distance and its planet's mass, and matches the catalogue. Pluto's
        // small moons go round the Pluto and Charon pair, which a single centre makes about six percent slow.
        using var document = FleetBattler.FleetContent.Read( "bodies", "bodies" );
        bool periods = true;
        int moons = 0;
        foreach ( var row in document.RootElement.GetProperty( "bodies" ).EnumerateArray( ) ) {
            if ( !row.TryGetProperty( "periodDays", out var catalogue ) || catalogue.GetDouble( ) <= 0 ) continue;
            int body = row.GetProperty( "index" ).GetInt32( );
            double share = sol.Period( body ) / Day / catalogue.GetDouble( );
            periods &= Math.Abs( share - 1 ) < (sol.Parent[body] == sol.Find( "pluto" ) && sol.Ids[body] != "charon" ? .08 : .02);
            ++moons;
        }
        Require( periods && moons == 29, "every moon's period comes out of gravity and its true distance, within two percent of the catalogue" );
        Require( Math.Abs( sol.SphereOfInfluence[earth] - 924_000 ) < 30_000 && Math.Abs( sol.SphereOfInfluence[moon] - 66_100 ) < 2_000 &&
            sol.SphereOfInfluence[sol.Find( "phobos" )] == 0, "spheres of influence: Earth's reaches 924,000 km, the Moon's 66,000, and Phobos, whose pull reaches less than its own size from it, has none" );
        // Uranus lies on its side, and so do its moons' orbits, which sit in its equator.
        var (ariel, _) = sol.Local( sol.Find( "ariel" ), 0 );
        var (later, _) = sol.Local( sol.Find( "ariel" ), .5 * Day );
        var plane = Vector3d.Cross( ariel, later ).Normalized;
        Require( Math.Abs( Math.Acos( plane.Z ) / Degrees - 97.8 ) < 2, "Uranus's moons orbit in its tilted equator" );
        Span<Vector3d> positions = stackalloc Vector3d[sol.Count], velocities = stackalloc Vector3d[sol.Count];
        sol.Evaluate( CampaignCalendar.SecondsAt( new DateTime( 2075, 1, 1, 0, 0, 0, DateTimeKind.Utc ) ), positions, velocities );
        double longitude = Math.Atan2( positions[earth].Y, positions[earth].X ) / Degrees;
        double distance = positions[earth].Length / Au;
        Require( longitude is > 98 and < 101 && distance is > .981 and < .986 && Math.Abs( velocities[earth].Length - 30.28 ) < .1 &&
            Vector3d.Distance( positions[moon], positions[earth] ) is > 356_000 and < 407_000,
            "on 2075-01-01 Earth is near perihelion, 0.983 AU out with the Sun at longitude 280 degrees, moving 30.3 km/s" );
    }

    // Proxima from its fixture: values read from the NASA Exoplanet Archive, every row naming its source, and periods that
    // come out of the star's mass and each planet's distance rather than being copied in.
    private static void VerifyProximaEphemeris( ) {
        var catalog = FleetBattler.SystemCatalog.Proxima;
        var proxima = catalog.Ephemeris;
        int b = proxima.Find( "proxima-b" ), c = proxima.Find( "proxima-c" ), d = proxima.Find( "proxima-d" ), belt = proxima.Find( "cinder-belt" );
        Require( FleetBattler.SystemCatalog.For( 1 ) == catalog && FleetBattler.SystemCatalog.For( 0 ) == FleetBattler.SystemCatalog.Sol &&
            FleetBattler.SystemCatalog.For( 2 ) is { Retrieved: "generated", Count: 5 } && FleetBattler.SystemCatalog.For( 2, classicBoard: true ) is null &&
            FleetBattler.SystemCatalog.For( 1, classicBoard: true ) == catalog && FleetBattler.SystemCatalog.Sol.Count == sol( ) && proxima.Count == 5 &&
            catalog.Fixture == 1 && catalog.Retrieved == "2026-12-12",
            "Sol and Proxima each have a true-scale catalogue, Proxima's from fixture version 1 read on 2026-12-12; other systems are generated, or keep the board on request" );
        Require( b == FleetBattler.FleetSimulation.Homeworld && catalog.Get( b ).Name == "RECEIVER WORLD" && catalog.Get( c ).Name == "MAGNUS" &&
            catalog.Get( d ).Name == "EMBER" && belt == FleetBattler.CelestialSystem.OuterBelt,
            "Proxima b is the Receiver World in the homeworld slot, with c as Magnus, d as Ember and the belt in the outer belt slot" );
        Require( Math.Abs( proxima.Orbits[b].SemiMajorAxis / Au - 0.04856 ) < 1e-6 && Math.Abs( proxima.Period( b ) / Day - 11.1868 ) < .01 &&
            Math.Abs( proxima.Period( d ) / Day - 5.122 ) < .005 && proxima.Period( c ) / Day is > 1818 and < 1996,
            "Proxima b is 0.04856 AU out and its 11.19-day year, like d's 5.12 days and c's 1900, follows from the star's 0.1221 solar masses" );
        Require( Math.Abs( proxima.Radius[0] / 695_700 - 0.141 ) < .001 && Math.Abs( proxima.Mu[0] / Ephemeris.SunMu - 0.1221 ) < 1e-4 &&
            Math.Abs( proxima.Mu[b] / 398600.4418 - 1.07 ) < .001 && catalog.Insolation( b ) is > .6f and < .72f,
            "Proxima is 0.141 Suns across and Proxima b, at least 1.07 Earth masses, gets about two thirds of Earth's sunlight" );
        using var document = FleetBattler.FleetContent.Read( "proxima", "bodies" );
        int sourced = 0, fictional = 0, candidates = 0;
        foreach ( var row in document.RootElement.GetProperty( "bodies" ).EnumerateArray( ) ) {
            if ( row.TryGetProperty( "source", out var source ) && source.GetString( )!.Length > 20 ) ++sourced;
            if ( row.TryGetProperty( "fictional", out var made ) && made.GetBoolean( ) ) ++fictional;
            if ( row.TryGetProperty( "candidate", out var maybe ) && maybe.GetBoolean( ) ) ++candidates;
        }
        Require( sourced == 5 && fictional == 1 && candidates == 1,
            "every Proxima row names its source, the belt is marked fictional and planet c a candidate" );
        // Ships fly here at true scale: Proxima b's sphere of influence is about 107,000 km.
        Require( proxima.SphereOfInfluence[b] is > 100_000 and < 115_000, "Proxima b's sphere of influence reaches about 107,000 km" );

        static int sol( ) => Ephemeris.Sol.Count;
    }

    private static void VerifyCalendar( ) {
        var calendar = CampaignCalendar.Current;
        Require( calendar.Start == new DateTime( 2050, 4, 1, 0, 0, 0, DateTimeKind.Utc ) && Math.Abs( calendar.StartSeconds / Day - 18352.5 ) < 1e-9 &&
            CampaignCalendar.Format( calendar.StartSeconds + 1.5 * Day ) == "2050.04.02 12:00" && calendar.Warps[0] == 1 &&
            calendar.Warps[calendar.DefaultWarp] == Day && calendar.WarpNames.Length == calendar.Warps.Length,
            "the campaign starts on 2050-04-01 at a day a second, with warps from real time up" );
    }

    private static void VerifyLambert( ) {
        const double sun = 1.32712440018e11;
        // Lambert recovers the velocity of a known orbit between two of its points: short way, long way and hyperbolic.
        bool recovered = true;
        foreach ( var (orbit, mu, seconds) in new[] {
            (new OrbitalElements( 1.3 * Au, 0.2, 3 * Degrees, 20 * Degrees, 60 * Degrees, .4, 0 ), sun, 120 * Day),
            (new OrbitalElements( 1.3 * Au, 0.2, 3 * Degrees, 20 * Degrees, 60 * Degrees, .4, 0 ), sun, 420 * Day),
            (new OrbitalElements( -30_000, 1.5, 0, 0, 0, -1, 0 ), 398600.4418, 4 * 3600.0) } ) {
            var (r1, v1) = Kepler.State( orbit, mu, 0 );
            var (r2, v2) = Kepler.State( orbit, mu, seconds );
            var normal = Vector3d.Cross( r1, v1 ).Normalized;
            var solution = Lambert.Solve( r1, r2, seconds, mu, normal );
            recovered &= solution.Valid && Vector3d.Distance( solution.Departure, v1 ) < 1e-6 * v1.Length && Vector3d.Distance( solution.Arrival, v2 ) < 1e-6 * v2.Length;
        }
        Require( recovered, "Lambert's problem recovers the orbit through two points for short, long and hyperbolic transfers" );
        // A near-Hohmann Earth-to-Mars transfer leaves Earth about 2.9 km/s faster than Earth and takes about 259 days.
        double r1m = Au, r2m = 1.524 * Au, hohmann = Math.PI * Math.Sqrt( Math.Pow( (r1m + r2m) / 2, 3 ) / sun );
        var (sin, cos) = Math.SinCos( 179 * Degrees );
        var transfer = Lambert.Solve( new( r1m, 0, 0 ), new( r2m * cos, r2m * sin, 0 ), hohmann, sun, Vector3d.UnitZ );
        double excess = transfer.Departure.Length - Kepler.CircularSpeed( sun, r1m );
        Require( transfer.Valid && Math.Abs( hohmann / Day - 259 ) < 1 && Math.Abs( excess - 2.94 ) < .15,
            "a Hohmann transfer to Mars takes 259 days and leaves Earth 2.9 km/s faster than Earth" );
    }

    private static void VerifyFlyby( ) {
        const double jupiter = 1.26686534e8;
        double turn = Flyby.TurnAngle( jupiter, 6, 5 * 71_492 );
        var outgoing = Flyby.Outgoing( new( 6, 0, 0 ), Vector3d.UnitZ, jupiter, 5 * 71_492 );
        Require( Math.Abs( Flyby.PeriapsisFor( jupiter, 6, turn ) - 5 * 71_492 ) < 1e-3 && Math.Abs( outgoing.Length - 6 ) < 1e-12 &&
            Math.Abs( Math.Atan2( outgoing.Y, outgoing.X ) - turn ) < 1e-12 && turn > 90 * Degrees,
            "a close Jupiter pass turns a 6 km/s excess velocity more than a right angle without changing its size" );
    }

    private static void VerifySpheres( ) {
        var sol = Ephemeris.Sol;
        int earth = sol.Find( "earth" ), moon = sol.Find( "moon" );
        double t = CampaignCalendar.Current.StartSeconds;
        Span<SphereChange> changes = stackalloc SphereChange[8];
        // Escape: a ship leaving low Earth orbit at 12 km/s crosses out of Earth's sphere onto a conic about the Sun.
        var direction = Vector3d.Cross( Vector3d.UnitZ, sol.PositionOf( moon, t ) - sol.PositionOf( earth, t ) ).Normalized;
        var start = new CoastState( earth, -direction * 6_778, Vector3d.Cross( Vector3d.UnitZ, -direction ) * 12, t );
        var end = PatchedConics.Coast( sol, start, 20 * Day, changes, out int count );
        Require( count >= 1 && changes[count - 1].Event == CoastEvent.Left && end.Body == 0 &&
            Math.Abs( end.Position.Length - Au ) < .1 * Au, "an escaping ship leaves Earth's sphere and carries on about the Sun" );
        // A ship that falls straight down onto the Moon stops at its surface.
        var above = new CoastState( moon, new( 0, 0, 3_000 ), Vector3d.Zero, t );
        var landed = PatchedConics.Coast( sol, above, Day, changes, out count );
        Require( count == 1 && changes[0].Event == CoastEvent.Impact && Math.Abs( landed.Position.Length - sol.Radius[moon] ) < 1,
            "a ship that falls onto the Moon stops at its surface" );
        // Capture finds the deepest sphere that holds a point.
        var (moonAt, moonVelocity) = sol.StateOf( moon, t );
        var captured = PatchedConics.Capture( sol, moonAt + new Vector3d( 10_000, 0, 0 ), moonVelocity, t );
        Require( captured.Body == moon && Math.Abs( captured.Position.Length - 10_000 ) < 1e-6 && PatchedConics.Dominant( sol, sol.PositionOf( earth, t ) + new Vector3d( 0, 0, 500_000 ), t ) == earth,
            "a point beside the Moon is in the Moon's sphere, and one half a million km above Earth in Earth's" );
    }

    private static void VerifyLunarSlingshot( ) {
        var sol = Ephemeris.Sol;
        int earth = sol.Find( "earth" ), moon = sol.Find( "moon" );
        double t = CampaignCalendar.Current.StartSeconds, flight = 3 * Day;
        // Aim from a low Earth orbit at a point 10,000 km on the Earth side of where the Moon will be in three days. The ship arrives
        // slow, near the top of its climb, the Moon overtakes it, and its pull swings the ship round: the ship leaves the
        // Moon's sphere as fast relative to the Moon as it came in, but turned, and so faster relative to Earth. Nobody
        // planned an assist; the conics produce it.
        var (moonThen, moonVelocity) = sol.Local( moon, t + flight );
        var normal = Vector3d.Cross( moonThen, moonVelocity ).Normalized;
        var target = moonThen - moonThen.Normalized * 10_000;
        var departure = Vector3d.Rotate( -moonThen.Normalized, normal, 20 * Degrees ) * 6_778;
        var solution = Lambert.Solve( departure, target, flight, sol.Mu[earth], normal );
        Span<SphereChange> changes = stackalloc SphereChange[8];
        var start = new CoastState( earth, departure, solution.Departure, t );
        double before = solution.Departure.LengthSquared / 2 - sol.Mu[earth] / departure.Length;
        var end = PatchedConics.Coast( sol, start, 5 * Day, changes, out int count );
        bool passed = solution.Valid && count >= 2 && changes[0].Event == CoastEvent.Entered && changes[0].To == moon &&
            changes[1].Event == CoastEvent.Left && changes[1].From == moon;
        double inSpeed = passed ? changes[0].Velocity.Length : 0;
        double outSpeed = 0, after = before;
        if ( passed ) {
            // The speed relative to the Moon on leaving its sphere, from the state just inside it.
            var (exitPosition, exitVelocity) = (changes[1].Position, changes[1].Velocity);
            var (moonLater, moonLaterVelocity) = sol.Local( moon, changes[1].Time );
            outSpeed = (exitVelocity - moonLaterVelocity).Length;
            after = exitVelocity.LengthSquared / 2 - sol.Mu[earth] / exitPosition.Length;
            _ = moonLater;
        }
        Require( passed && end.Body != moon && Math.Abs( inSpeed - outSpeed ) < 2e-3 * inSpeed && after - before > .3,
            "a ship falling past the Moon leaves its sphere as fast relative to the Moon as it came in, and faster relative to Earth" );
    }

    private static void Require( bool condition, string name ) {
        if ( !condition ) throw new InvalidOperationException( $"Orbit qualification failed: {name}." );
    }
}
