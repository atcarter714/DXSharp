using System.Numerics;
using System.Text.Json;

namespace FleetBattler;

internal readonly record struct SolarBody( string Name, string Kind, int Parent, float Axis, float Eccentricity,
    float Radius, float Phase, float Period, Vector3 Color, float PhysicalAxis = 0,
    int Habitability = 0, BodyClass Class = BodyClass.SmallBody, float RotationHours = 24, bool RetrogradeOrbit = false, string Id = "",
    float AxialTilt = 0, float PoleLongitude = 0, float Perihelion = 0 ) {
    // A moon that keeps one face to its planet: it turns once per orbit, the same way it orbits. The campaign calendar
    // slows moons down (see MoonPacing), so such a moon turns with its paced orbit rather than its catalogue hours.
    internal bool Synchronous => Parent > 0 && RotationHours != 0 && (RotationHours < 0) == RetrogradeOrbit &&
        MathF.Abs( MathF.Abs( RotationHours ) - Period * 24 ) <= Period * 24 * .02f;

    // The north pole in world space, from the axial tilt and the ecliptic longitude it leans toward.
    internal Vector3 Pole => BodyAxes.Pole( AxialTilt, PoleLongitude );
}

// Solar system scale from Content/scale.json. Distances are in board radii unless a name says AU.
internal sealed record SolarScale( float EarthOrbit, float DistanceExponent, float BodySize, float MoonDistance,
    float TravelSqrtBeyondAu, float UnpoweredReachAu, float SystemEdgeAu, float ClosestZoom, float MinBodyPixels, float ShipSize,
    float ParkingSpeedKms, float MinShipPixels ) {
    // Whether the stars beyond Sol and Proxima are generated at true scale (the default) or drawn on the classic board.
    internal bool StarSystemsTrueScale { get; init; } = true;
    // How many times a weapon's modules.json range reaches in a true-scale system, where ships close at kilometres a second.
    internal float TrueScaleWeaponRange { get; init; } = 250;

    internal static SolarScale Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "scale" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        float Value( string id, string key, float min, float max ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"scale.json is missing the '{id}' row." );
            float value = CatalogJson.Number( row, key, min, max, float.NaN );
            return float.IsNaN( value ) ? throw new InvalidDataException( $"scale.json row '{id}' requires '{key}'." ) : value;
        }
        var scale = new SolarScale( Value( "earth-orbit", "boardRadii", .5f, 400 ), Value( "distance-exponent", "factor", .2f, 1 ),
            Value( "body-size", "factor", .1f, 10 ), Value( "moon-distance", "factor", .1f, 10 ), Value( "travel-sqrt-beyond", "au", .05f, 100 ),
            Value( "unpowered-reach", "au", .1f, 100 ), Value( "system-edge", "au", 5, 200 ), Value( "closest-zoom", "boardRadii", 1e-8f, 1 ),
            Value( "min-body-pixels", "pixels", 0, 16 ), Value( "ship-size", "factor", .1f, 2 ), Value( "parking-speed", "kms", 1, 20 ),
            Value( "min-ship-pixels", "pixels", 0, 32 ) );
        if ( scale.UnpoweredReachAu >= scale.SystemEdgeAu ) throw new InvalidDataException( "scale.json unpowered-reach must be inside system-edge." );
        if ( rows.TryGetValue( "star-systems", out var stars ) ) {
            if ( !stars.TryGetProperty( "trueScale", out var flag ) || flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False) )
                throw new InvalidDataException( "scale.json row 'star-systems' requires 'trueScale': true or false." );
            scale = scale with { StarSystemsTrueScale = flag.GetBoolean( ) };
        }
        if ( rows.TryGetValue( "weapon-range", out var weapons ) )
            scale = scale with { TrueScaleWeaponRange = CatalogJson.Number( weapons, "factor", 1, 1000, 250 ) };
        return scale;
    }
}

internal static class SolarCatalog {
    // Transfer times are tuned against this Earth orbit, so pushing earth-orbit out makes Sol emptier, not slower.
    internal const float PacingEarthOrbit = 3.4f;
    private static SolarScale? _scale;
    internal static SolarScale Scale => _scale ??= LoadScale( );
    private static SolarScale LoadScale( ) {
        using var document = FleetContent.Read( "scale", "scale" );
        return SolarScale.Parse( document.RootElement );
    }
    internal const double EarthYearDays = 365.25636;
    internal const int TicksPerDay = 24 * 60;
    internal const int EarthYearTicks = (int)(EarthYearDays * TicksPerDay);
    internal static double CalendarDays( double tick ) => Math.Max( 0, tick ) / TicksPerDay;
    internal const float MainBeltInnerAu = 2.1f, MainBeltOuterAu = 3.3f;
    internal const float KuiperInnerAu = 30, KuiperOuterAu = 50;
    internal const int Ceres = 11, Vesta = 12, Pluto = 13, Halley = 14, Charon = 15, Europa = 16, Titan = 17, Triton = 18;
    // Sol's catalogue: bodies.json read for drawing and the board, beside the ephemeris that flies it (see SystemCatalog).
    private static SolarBody[] Catalog => SystemCatalog.Sol.Bodies;

    internal static ref readonly SolarBody Get( int index ) => ref Catalog[index];
    internal static int Find( string id ) => Array.FindIndex( Catalog, body => string.Equals( body.Id, id, StringComparison.OrdinalIgnoreCase ) );


    // How far a moon that keeps one face to its planet has turned, in radians, at a calendar tick (fractions allowed).
    // It turns with its orbit, so its prime meridian faces the planet as the IAU defines it. The orbit's mean motion
    // drives it, so on an eccentric orbit the moon librates a little, as the real Moon does. radius and moons are the
    // ones Evaluate places it with.
    internal static float LockedSpin( int index, double calendarTick, float radius, MoonPacing moons = default ) {
        ref readonly var body = ref Catalog[index];
        double phase = body.Phase + CalendarDays( calendarTick ) / moons.Period( body.Period, body.Axis * radius, body.Eccentricity );
        return (float)(Math.IEEERemainder( body.RetrogradeOrbit ? -phase : phase, 1 ) * Math.Tau - Math.PI / 2);
    }

    internal static float SpinRadians( int tick, float interpolation, float hours ) {
        if ( hours == 0 ) return 0;
        double days = CalendarDays( tick - 1 + (double)interpolation );
        return (float)(Math.IEEERemainder( days * 24 / hours, 1 ) * Math.Tau);
    }

    internal static void Evaluate( int tick, float radius, Span<BodyPose> bodies, MoonPacing moons = default ) {
        double days = CalendarDays( tick );
        bodies[0] = new( Vector2.Zero, Catalog[0].Radius * radius );
        for ( int i = 1; i < bodies.Length; ++i ) {
            ref readonly var body = ref Catalog[i];
            double period = body.Parent > 0 ? moons.Period( body.Period, body.Axis * radius, body.Eccentricity ) : body.Period;
            var (x, y) = TrackOffset( i, body.Phase + days / period );
            bodies[i] = new( bodies[body.Parent].Center.Offset( (x * radius, y * radius) ), body.Radius * radius );
        }
    }

    // Where a body sits relative to its parent at this phase, in board radii and in doubles.
    internal static (double X, double Y) TrackOffset( int index, double phase ) => TrackOffset( Catalog, index, phase );

    internal static (double X, double Y) TrackOffset( SolarBody[] catalog, int index, double phase ) {
        ref readonly var body = ref catalog[index];
        if ( body.PhysicalAxis == 0 ) return Turn( body, CelestialSystem.OrbitOffset( body.Axis, body.Eccentricity, body.RetrogradeOrbit ? -phase : phase ) );
        // Map the comet's true heliocentric distance, so a compressed scale bends its orbit the same way as the planets'.
        var (x, y) = CelestialSystem.OrbitOffset( body.PhysicalAxis, body.Eccentricity, -phase );
        double au = Math.Sqrt( x * x + y * y );
        double scale = Scale.EarthOrbit * Math.Pow( au, Scale.DistanceExponent ) / au;
        return Turn( body, (x * scale, y * scale) );
    }

    // An offset from the orbit's own axes (perihelion along +x) to the board's, which are the ecliptic's.
    private static (double X, double Y) Turn( in SolarBody body, (double X, double Y) offset ) {
        if ( body.Perihelion == 0 ) return offset;
        var (sin, cos) = Math.SinCos( body.Perihelion );
        return (offset.X * cos - offset.Y * sin, offset.X * sin + offset.Y * cos);
    }

    // A point on a body's drawn orbit, with fraction running once around it. A track sampled by time, as TrackOffset
    // is, crosses a comet's whole perihelion passage in one segment and draws it as a long straight V. This walks the
    // eccentric anomaly instead, packed toward both apsides on very eccentric orbits, so the sharp ends stay curved.
    internal static Vector2 TrackPoint( int index, double fraction ) {
        ref readonly var body = ref Catalog[index];
        double e = body.Eccentricity, around = fraction * Math.Tau;
        double anomaly = e > 0.5 ? around - 0.425 * Math.Sin( 2 * around ) : around;
        float axis = body.PhysicalAxis > 0 ? body.PhysicalAxis : body.Axis;
        var point = new Vector2( (float)(axis * (Math.Cos( anomaly ) - e)), (float)(axis * Math.Sqrt( 1 - e * e ) * Math.Sin( anomaly )) );
        if ( body.PhysicalAxis > 0 ) point *= Axis( point.Length( ) ) / point.Length( );
        var (x, y) = Turn( body, (point.X, point.Y) );
        return new( (float)x, (float)y );
    }

    // Heliocentric distance in board radii for a distance in AU, and back.
    internal static float Axis( float au ) => Scale.EarthOrbit * MathF.Pow( au, Scale.DistanceExponent );
    internal static float AuOf( float axis ) => MathF.Pow( axis / Scale.EarthOrbit, 1 / Scale.DistanceExponent );
    internal static float EdgeAxis => Axis( Scale.SystemEdgeAu );

    // How far a planet's moon system reaches, in board radii: past its outermost moon's apoapsis with a little room.
    internal static float SystemReach( int planet ) => SystemCatalog.Sol.SystemReach( planet );

    internal static float HeliocentricAxis( int body ) => SystemCatalog.Sol.HeliocentricAxis( body );
}

// How the campaign calendar slows moons down. OffsetDays is added to every moon's period. SpeedLimit, in world units per
// calendar day, is the fastest a moon may travel around its planet: a moon on a wide orbit whose period would carry it
// faster takes a longer period instead. The limit holds at periapsis, where an eccentric orbit is fastest. Both are zero
// off the campaign, where moons keep their catalogue periods.
internal readonly record struct MoonPacing( double OffsetDays, double SpeedLimit ) {
    internal double Period( double days, double axis, double eccentricity ) {
        days += OffsetDays;
        if ( SpeedLimit <= 0 ) return days;
        double fastest = Math.Tau * axis * Math.Sqrt( (1 + eccentricity) / (1 - eccentricity) ) / SpeedLimit;
        return Math.Max( days, fastest );
    }
}
