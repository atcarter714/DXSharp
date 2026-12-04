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
    // Planetary a and e are rounded from the JPL J2000 approximate elements. Distances follow scale.json, true
    // proportions by default; sizes stay enlarged so they read, and moon orbits keep their true size in radii of their
    // enlarged planets. Periods share the campaign calendar.
    private static readonly SolarBody[] Catalog = Load();

    private static SolarBody[] Load() {
        using var data = FleetContent.Read( "bodies", "bodies" );
        var bodies = new SolarBody[CelestialSystem.BodyCount];
        var planetRadii = new float[bodies.Length];
        foreach ( var row in data.RootElement.GetProperty( "bodies" ).EnumerateArray() ) {
            int i = CatalogJson.Int( row, "index", 0, bodies.Length - 1 );
            if ( bodies[i].Name is not null ) throw new InvalidDataException( $"Duplicate body index {i}." );
            int parent = CatalogJson.Int( row, "parent", i == 0 ? -1 : 0, i - 1 );
            float au = CatalogJson.Number( row, "axisAu", 0.001f, 1000, 0 );
            planetRadii[i] = au > 0 ? 0 : CatalogJson.Number( row, "planetRadii", 0, 1000, 0 );
            float axis = au > 0 ? Axis( au ) : 0;
            float days = CatalogJson.Number( row, "periodDays", 0, 1_000_000, Period( au ) );
            if ( i > 0 && (axis <= 0 && planetRadii[i] <= 0 || days <= 0) ) throw new InvalidDataException( $"Body {i} requires a positive axis and period." );
            var rgb = row.GetProperty( "color" ).EnumerateArray().Select( c => c.GetSingle() ).ToArray();
            if ( rgb.Length != 3 || rgb.Any( c => !float.IsFinite( c ) || c < 0 || c > 1 ) )
                throw new InvalidDataException( $"Invalid color for body {i}." );
            bodies[i] = new( CatalogJson.Text( row, "name", 32 ), CatalogJson.Text( row, "kind", 40 ), parent, axis,
                CatalogJson.Number( row, "eccentricity", 0, 0.999f, 0 ), CatalogJson.Number( row, "radius", 0.001f, 1, 0.05f ) * Scale.BodySize,
                CatalogJson.Number( row, "phase", 0, 1, 0 ), days, new( rgb[0], rgb[1], rgb[2] ),
                row.TryGetProperty( "retrogradeComet", out var comet ) && comet.GetBoolean() ? au : 0,
                CatalogJson.Int( row, "habitability", 0, 100, 0 ),
                row.TryGetProperty( "class", out var type ) ? CatalogJson.EnumId<BodyClass>( type ) : i switch {
                    0 => BodyClass.Star, 2 or 8 => BodyClass.GasGiant, 3 => BodyClass.Moon,
                    1 or 5 or 6 or 7 => BodyClass.Terrestrial, 9 or 10 => BodyClass.IceGiant, _ => BodyClass.SmallBody
                }, CatalogJson.Number( row, "rotationHours", -10000, 10000, 24 ),
                row.TryGetProperty( "retrogradeOrbit", out var reverse ) && reverse.GetBoolean(), CatalogJson.Text( row, "id", 80 ),
                CatalogJson.Number( row, "axialTilt", 0, 180, 0 ) * Degrees, CatalogJson.Number( row, "poleLongitude", 0, 360, 0 ) * Degrees );
        }
        if ( bodies.Any( body => body.Name is null ) ) throw new InvalidDataException( "Missing solar body." );
        OnTheDate( bodies );
        // A moon's orbit is its true size, as the ephemeris has it, on the same scale as the planets' orbits: the Moon
        // 384,000 km from Earth, Io 422,000 km from Jupiter. Parents come before their moons.
        var system = Orbits.Ephemeris.Sol;
        for ( int i = 1; i < bodies.Length; ++i )
            if ( planetRadii[i] > 0 ) {
                float parentRadius = bodies[bodies[i].Parent].Radius * CelestialSystem.CampaignBodyScale;
                if ( planetRadii[i] * Scale.MoonDistance <= 1 + (bodies[i].Radius + 0.001f) / parentRadius )
                    throw new InvalidDataException( $"Body {i} would orbit inside its planet." );
                int real = system.Find( bodies[i].Id );
                if ( real <= 0 ) throw new InvalidDataException( $"Body {i} has no orbit in the ephemeris." );
                bodies[i] = bodies[i] with { Axis = (float)(system.Orbits[real].SemiMajorAxis / Orbits.Ephemeris.AstronomicalUnit) * Scale.EarthOrbit };
            }
        return bodies;
    }

    // Puts every body that circles the Sun where it really is on the campaign's start date. Its phase is its real mean
    // anomaly on that date, from the J2000 elements in bodies.json, and its orbit is turned so that it stands at its real
    // ecliptic longitude, which leaves the perihelion within a degree or so of the real one's direction projected onto
    // the ecliptic (the board's plane). Moons keep their catalogue phases, since the campaign calendar paces them.
    private static void OnTheDate( SolarBody[] bodies ) {
        var system = Orbits.Ephemeris.Sol;
        double start = Orbits.CampaignCalendar.Current.StartSeconds;
        for ( int i = 1; i < bodies.Length; ++i ) {
            if ( bodies[i].Parent != 0 ) continue;
            int real = system.Find( bodies[i].Id );
            if ( real <= 0 || system.Parent[real] != 0 ) continue;
            var orbit = system.Orbits[real];
            double mean = orbit.MeanAnomaly + orbit.MeanMotion( system.Mu[0] ) * (start - orbit.Epoch);
            double phase = mean / Math.Tau;
            var placed = bodies[i] with { Phase = (float)(phase - Math.Floor( phase )), Perihelion = 0 };
            bodies[i] = placed;
            var (x, y) = TrackOffset( bodies, i, placed.Phase );
            var where = system.PositionOf( real, start );
            bodies[i] = placed with { Perihelion = (float)Math.IEEERemainder( Math.Atan2( where.Y, where.X ) - Math.Atan2( y, x ), Math.Tau ) };
        }
    }

    internal static ref readonly SolarBody Get( int index ) => ref Catalog[index];
    internal static int Find( string id ) => Array.FindIndex( Catalog, body => string.Equals( body.Id, id, StringComparison.OrdinalIgnoreCase ) );

    private const float Degrees = MathF.PI / 180;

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

    private static (double X, double Y) TrackOffset( SolarBody[] catalog, int index, double phase ) {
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
    internal static float SystemReach( int planet ) => _reach[planet];
    private static readonly float[] _reach = BuildReach( );
    private static float[] BuildReach( ) {
        var reach = new float[Catalog.Length];
        for ( int i = 1; i < Catalog.Length; ++i ) {
            ref readonly var body = ref Catalog[i];
            if ( body.Parent == 0 ) reach[i] = MathF.Max( reach[i], body.Radius * 4 + .3f );
            else reach[body.Parent] = MathF.Max( reach[body.Parent], body.Axis * (1 + body.Eccentricity) + .4f );
        }
        return reach;
    }

    internal static float HeliocentricAxis( int body ) {
        while ( Catalog[body].Parent > 0 ) body = Catalog[body].Parent;
        return Catalog[body].Axis;
    }
    private static float Period( float au ) => (float)EarthYearDays * MathF.Pow( au, 1.5f );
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
