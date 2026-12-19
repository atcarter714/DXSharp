using System.Numerics;

namespace FleetBattler;

internal readonly record struct BodyPose( WorldPoint Center, float Radius );

internal static class CelestialSystem {
    internal const int OuterBelt = 4, FrontierBodyCount = 5, BodyCount = 45;
    // Campaign bodies are this much larger than their catalog size, so they read at system scale. The scale is part of
    // each body's radius, so what is drawn is what ships orbit and steer around.
    internal const float CampaignBodyScale = 1.4f;
    internal const float BeltAxis = 1.72f;
    internal const float RockyAxis = 0.45f, GiantAxis = 0.91f, MoonAxis = 0.145f;
    internal const float RockyEccentricity = 0.16f, GiantEccentricity = 0.12f, MoonEccentricity = 0.08f;
    internal const int SystemCount = 128, AuthoredCount = 6;
    private static readonly string[] Names = ["HELIOS", "PROXIMA", "NEREID", "VESPER", "TETHYS", "PEREGRINE",
        .. Enumerable.Range( 1, SystemCount - AuthoredCount ).Select( number => $"DX {number:D3}" )];
    private static readonly Vector2[] Positions = BuildMap();
    private static Vector2[] BuildMap() {
        List<Vector2> positions = [
            new( .34f, .74f ), new( .24f, .67f ), new( .72f, .64f ),
            new( .24f, .31f ), new( .57f, .19f ), new( .81f, .37f )
        ];
        // Proxima Centauri is the nearest star to Sol, about 4.24 light-years off, so no generated star sits nearer to Sol
        // than it does, with room to spare for the stars' heights off the plane.
        float clear = Vector2.Distance( positions[0], positions[1] ) * 1.15f;
        var random = new Random( 2184 );
        while ( positions.Count < SystemCount ) {
            float radius = .13f + .34f * MathF.Sqrt( random.NextSingle() );
            float arm = random.Next( 3 ) * MathF.Tau / 3;
            float angle = arm + radius * 8.7f + (random.NextSingle() - .5f) * .98f;
            var (sine, cosine) = MathF.SinCos( angle );
            var point = new Vector2( .5f + cosine * radius, .5f + sine * radius );
            if ( Vector2.DistanceSquared( point, positions[0] ) >= clear * clear &&
                 positions.All( other => Vector2.DistanceSquared( point, other ) >= .020f * .020f ) )
                positions.Add( point );
        }
        return positions.ToArray();
    }
    internal static ReadOnlySpan<string> Systems => Names;
    internal static ReadOnlySpan<Vector2> MapPositions => Positions;

    internal static string Name( int system, int body ) => (system, body) switch {
        (0, 0) => "HELIOS", (0, 1) => "AURELIA", (0, 2) => "BRONTES", (0, 3) => "SELENE", (0, 4) => "FAR REACH",
        (1, 0) => "PROXIMA", (1, 1) => "RECEIVER WORLD", (1, 2) => "MAGNUS", (1, 3) => "EMBER", (1, 4) => "CINDER BELT",
        (2, 0) => "NEREID", (2, 1) => "PELAGOS", (2, 2) => "THALASSA", (2, 3) => "ECHO", (2, 4) => "DARK SHOAL",
        (3, 0) => "VESPER", (3, 1) => "HEARTH", (3, 2) => "FARLIGHT", (3, 3) => "CINDER", (3, 4) => "LANTERN BELT",
        (4, 0) => "TETHYS", (4, 1) => "QUILL", (4, 2) => "OBERON", (4, 3) => "WATCH", (4, 4) => "SILENT RING",
        (5, 0) => "PEREGRINE", (5, 1) => "FAR HAVEN", (5, 2) => "CROWN", (5, 3) => "WISP", (5, 4) => "ICE WAKE",
        (_, 0) => Names[system],
        (_, 1) => $"{Names[system]} B",
        (_, 2) => $"{Names[system]} C",
        (_, 3) => $"{Names[system]} B I",
        (_, 4) => $"{Names[system]} BELT",
        _ => throw new ArgumentOutOfRangeException( nameof(body) )
    };

    // moons lengthens satellite periods, so moons stay readable and reachable on the campaign calendar.
    internal static void Evaluate( int system, int tick, float radius, Span<BodyPose> bodies, bool campaign = false, MoonPacing moons = default ) {
        EvaluateCatalog( system, tick, radius, bodies, campaign, moons );
        if ( !campaign ) return;
        for ( int i = 0; i < bodies.Length; ++i ) bodies[i] = bodies[i] with { Radius = bodies[i].Radius * CampaignBodyScale };
    }

    private static void EvaluateCatalog( int system, int tick, float radius, Span<BodyPose> bodies, bool campaign, MoonPacing moons ) {
        if ( system == 0 && bodies.Length == BodyCount ) {
            SolarCatalog.Evaluate( tick, radius, bodies, moons );
            return;
        }
        double moonOffsetDays = moons.OffsetDays;
        if ( system >= AuthoredCount ) {
            ref readonly var profile = ref Exoplanets.Get( system );
            var primary = new Vector2( -.18f, -.13f ) * radius;
            double campaignDays = SolarCatalog.CalendarDays( tick );
            bodies[0] = new( primary, profile.StarRadius * radius );
            bodies[1] = new( Around( primary, profile.InnerAxis * radius, profile.Eccentricity, profile.Phase + campaignDays / profile.InnerPeriod ), profile.InnerRadius * radius );
            bodies[2] = new( Around( primary, profile.OuterAxis * radius, GiantEccentricity, profile.Phase + .43 + campaignDays / profile.OuterPeriod ), profile.OuterRadius * radius );
            bodies[3] = new( Around( bodies[1].Center, MoonAxis * radius, MoonEccentricity, profile.Phase + campaignDays / (39 + moonOffsetDays) ), .022f * radius );
            if ( bodies.Length > OuterBelt )
                bodies[OuterBelt] = new( Around( primary, BeltAxis * radius, .06f, profile.Phase + campaignDays / 1100 ), .028f * radius );
            return;
        }
        double days = campaign || bodies.Length == BodyCount ? SolarCatalog.CalendarDays( tick ) : tick * FleetSimulation.StepSeconds;
        var sun = new Vector2( -0.31f + system * 0.045f, -0.33f + system * 0.07f ) * radius;
        var rocky = Around( sun, RockyAxis * radius, RockyEccentricity, 0.24 + system * 0.25 + days / 115 );
        var giant = Around( sun, GiantAxis * radius, GiantEccentricity, 0.98 + system * 0.16 + days / 310 );
        var moon = Around( rocky, MoonAxis * radius, MoonEccentricity, 0.21 + system * 0.21 + days / (39 + moonOffsetDays) );
        bodies[0] = new( sun, 0.117f * radius );
        bodies[1] = new( rocky, 0.064f * radius );
        bodies[2] = new( giant, 0.103f * radius );
        bodies[3] = new( moon, 0.026f * radius );
        if ( bodies.Length > OuterBelt )
            bodies[OuterBelt] = new( Around( sun, BeltAxis * radius, 0.06f, 0.09 + system * 0.15 + days / 860 ), 0.033f * radius );
    }

    // The place on an orbit around focus at this phase (0 to 1 is one lap), kept in doubles so a far planet keeps its
    // precision.
    internal static WorldPoint Around( WorldPoint focus, double axis, double eccentricity, double phase ) =>
        focus.Offset( OrbitOffset( axis, eccentricity, phase ) );

    // The same place as an offset from the focus, narrowed for drawing and shape checks.
    internal static Vector2 OrbitPoint( float axis, float eccentricity, double phase ) {
        var (x, y) = OrbitOffset( axis, eccentricity, phase );
        return new( (float)x, (float)y );
    }

    // Solves Kepler's equation for the eccentric anomaly and returns the offset from the focus.
    internal static (double X, double Y) OrbitOffset( double axis, double eccentricity, double phase ) {
        double mean = (phase - Math.Floor( phase )) * Math.Tau;
        double anomaly = eccentricity > 0.8 ? Math.PI : mean;
        int iterations = eccentricity > 0.8 ? 12 : 5;
        for ( int i = 0; i < iterations; ++i )
            anomaly -= (anomaly - eccentricity * Math.Sin( anomaly ) - mean) / (1 - eccentricity * Math.Cos( anomaly ));
        return (axis * (Math.Cos( anomaly ) - eccentricity), axis * Math.Sqrt( 1 - eccentricity * eccentricity ) * Math.Sin( anomaly ));
    }

    // minPixels keeps a body visible as a point when the whole true-scale solar system is in view.
    // A body as a screen disc: its center in pixels, its radius in pixels and its depth. origin is the render origin the
    // matrix was built around (see CameraFrame).
    internal static Vector4 Project( BodyPose body, WorldPoint origin, float boardRadius, Matrix4x4 viewProjection, int width, int height, float halfHeight,
        float displayScale = 1, float minPixels = 0 ) {
        var local = body.Center - origin;
        var clip = Vector4.Transform( new Vector4( local.X, (float)(body.Center.Z - origin.Z), local.Y, 1 ), viewProjection );
        float pixels = body.Radius * displayScale * height / (2 * halfHeight);
        return new( (clip.X / clip.W + 1) * width * 0.5f, (1 - clip.Y / clip.W) * height * 0.5f,
            body.Radius > 0 ? MathF.Max( pixels, minPixels ) : pixels, clip.Z / clip.W );
    }

    internal static float MinBodyPixels( FleetSimulation fleet, int body ) {
        if ( !fleet.TrueScale ) return 0;
        // Give the discs a readable hierarchy on the system map. Their physical radii take over as the camera closes in.
        float pixels = SolarCatalog.Scale.MinBodyPixels;
        return fleet.CatalogBody( body ).Class switch {
            BodyClass.Star => pixels * 5,
            BodyClass.GasGiant or BodyClass.IceGiant => pixels * 2.5f,
            BodyClass.Terrestrial or BodyClass.SuperEarth => pixels * 1.6f,
            _ => pixels
        };
    }
}

internal enum BodyClass { Star, Terrestrial, SuperEarth, IceGiant, GasGiant, Moon, SmallBody }

internal readonly record struct ExoplanetSystem( int Temperature, float StarRadius, float InnerAxis, float OuterAxis,
    float InnerPeriod, float OuterPeriod, float InnerRadius, float OuterRadius, float Eccentricity, float Phase,
    BodyClass InnerClass, BodyClass OuterClass, int Habitability,
    // The physical star and orbits the board values are drawn from, which the true-scale system generator builds on.
    float MassSolar = 1, float LuminositySolar = 1, float InnerAu = 1, float OuterAu = 3 );

internal static class Exoplanets {
    private static readonly ExoplanetSystem[] Profiles = Enumerable.Range( 0, CelestialSystem.SystemCount )
        .Select( Generate ).ToArray();

    internal static ref readonly ExoplanetSystem Get( int system ) => ref Profiles[system];

    private static ExoplanetSystem Generate( int index ) {
        var random = new Random( 8239 + index * 997 );
        float population = random.NextSingle();
        var (mass, luminosity, temperature) = population switch {
            < .70f => (.35f, .022f, 3400),
            < .87f => (.72f, .24f, 4550),
            < .97f => (1f, 1f, 5750),
            _ => (1.25f, 2.6f, 6500)
        };
        float innerAu = MathF.Sqrt( luminosity ) * MathF.Pow( 2, (random.NextSingle() - .5f) * 4 );
        float outerAu = innerAu * (2.8f + random.NextSingle() * 2);
        float insolation = luminosity / (innerAu * innerAu);
        int score = Math.Clamp( 65 - (int)(MathF.Abs( MathF.Log2( insolation ) ) * 23) - random.Next( 3, 30 ), 0, 65 );
        // A temperate orbit is commoner than an atmosphere humans can use.
        if ( insolation is > .72f and < 1.28f && random.NextSingle() < .14f ) score = random.Next( 78, 94 );
        return new( temperature, .083f + .026f * mass, .48f + random.NextSingle() * .10f,
            .99f + random.NextSingle() * .2f, Period( innerAu ), Period( outerAu ),
            .033f + random.NextSingle() * .024f, .071f + random.NextSingle() * .041f,
            random.NextSingle() * .19f, random.NextSingle(),
            random.NextSingle() < .60f ? BodyClass.Terrestrial : BodyClass.SuperEarth,
            random.NextSingle() < .60f ? BodyClass.IceGiant : BodyClass.GasGiant, score,
            MassSolar: mass, LuminositySolar: luminosity, InnerAu: innerAu, OuterAu: outerAu );

        float Period( float axis ) => 365.25636f * MathF.Sqrt( axis * axis * axis / mass );
    }
}
