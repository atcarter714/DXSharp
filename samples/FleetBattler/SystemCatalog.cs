using System.Text.Json;

namespace FleetBattler;

// A star system the campaign flies at true scale: its catalogue (names, classes, colours and board axes, one row per
// body) and the ephemeris that places and flies it, read from the same content file. Sol reads bodies.json. Proxima
// reads proxima.json, a fixture of measured values with each row's source, whose system table also gives the star's
// luminosity and the navigable chart's edge. Every other star is generated in the same format (see
// StarSystemGenerator) and flown the same way, unless scale.json's star-systems row puts them back on the classic board
// (see CelestialSystem).
//
// Physics asks a system for its catalogue and ephemeris; whether a system is Sol is a separate question for the story
// (the homeworld's industry, the expedition, Sol's named moons), so a second true-scale system needs no Sol checks.
internal sealed class SystemCatalog {
    internal readonly int System;
    internal readonly string File;
    internal readonly SolarBody[] Bodies;
    internal readonly Orbits.Ephemeris Ephemeris;
    // The star's luminosity in Suns, which sets how much light a world gets at a distance (see ColonyFood.Sunlight).
    internal readonly float LuminositySolar;
    // Radius of the navigable chart in AU.
    internal readonly float EdgeAu;
    // The star's surface temperature in kelvin, which colours it.
    internal readonly int TemperatureK;
    // The belt the board's particles and rings draw, inner and outer edge in AU, and any further rings the chart traces
    // (Sol's Kuiper belt).
    internal readonly (float Inner, float Outer) BeltAu;
    internal readonly float[] RingsAu;
    // The fixture's version and the date its values were read, for a measured system; 0 and empty for Sol.
    internal readonly int Fixture;
    internal readonly string Retrieved;
    private readonly float[] _reach;

    internal int Count => Bodies.Length;
    internal ref readonly SolarBody Get( int body ) => ref Bodies[body];
    internal int Find( string id ) => Array.FindIndex( Bodies, body => string.Equals( body.Id, id, StringComparison.OrdinalIgnoreCase ) );

    private static SystemCatalog? _sol, _proxima;
    private static readonly SystemCatalog?[] _generated = new SystemCatalog?[CelestialSystem.SystemCount];
    internal static SystemCatalog Sol => _sol ??= new( 0, "bodies", Orbits.Ephemeris.Sol );
    internal static SystemCatalog Proxima => _proxima ??= new( FleetSimulation.Proxima, "proxima", Orbits.Ephemeris.Load( "proxima" ) );

    // A generated system is built once and kept: it depends only on the system's index.
    internal static SystemCatalog Generated( int system ) {
        if ( system < 2 || system >= CelestialSystem.SystemCount ) throw new ArgumentOutOfRangeException( nameof(system) );
        if ( _generated[system] is { } built ) return built;
        using var document = StarSystemGenerator.Build( system );
        return _generated[system] = new( system, $"generated/{StarSystemGenerator.Slug( system )}",
            Orbits.Ephemeris.Parse( document.RootElement, $"generated/{StarSystemGenerator.Slug( system )}" ), document );
    }

    // The true-scale catalogue of a system, or null for a system drawn on the classic board. Sol and Proxima are always
    // true scale; the generated systems are too, unless the caller asks for the board. A caller that does not say
    // (null) takes scale.json's star-systems default, which is also what the title menu's STAR SYSTEMS row starts on.
    internal static SystemCatalog? For( int system, bool? classicBoard = null ) => system switch {
        0 => Sol,
        FleetSimulation.Proxima => Proxima,
        _ when classicBoard ?? !SolarCatalog.Scale.StarSystemsTrueScale => null,
        _ => Generated( system )
    };

    private SystemCatalog( int system, string file, Orbits.Ephemeris ephemeris, JsonDocument? generated = null ) {
        (System, File, Ephemeris) = (system, file, ephemeris);
        if ( generated is not null ) Bodies = Load( file, generated.RootElement, ephemeris );
        else {
            using var table = FleetContent.Read( file, "bodies" );
            Bodies = Load( file, table.RootElement, ephemeris );
        }
        _reach = BuildReach( Bodies );
        if ( system == 0 ) {
            (LuminositySolar, EdgeAu, TemperatureK, Fixture, Retrieved) = (1, SolarCatalog.Scale.SystemEdgeAu, 5772, 0, "");
            BeltAu = (SolarCatalog.MainBeltInnerAu, SolarCatalog.MainBeltOuterAu);
            RingsAu = [SolarCatalog.KuiperInnerAu, SolarCatalog.KuiperOuterAu];
            return;
        }
        var owned = generated is null ? FleetContent.Read( file, "system" ) : null;
        using var ownedTable = owned;
        var rows = (owned ?? generated!).RootElement.GetProperty( "system" ).EnumerateArray( ).ToArray( );
        if ( rows.Length != 1 ) throw new InvalidDataException( $"{file}.json needs exactly one system row." );
        var row = rows[0];
        LuminositySolar = CatalogJson.Number( row, "luminositySolar", 1e-5f, 1e6f, float.NaN );
        EdgeAu = CatalogJson.Number( row, "edgeAu", .05f, 200, float.NaN );
        TemperatureK = CatalogJson.Int( row, "temperatureK", 1500, 50_000, 0 );
        Fixture = CatalogJson.Int( row, "fixture", 1, 1000, 0 );
        Retrieved = row.TryGetProperty( "retrieved", out var date ) ? date.GetString( ) ?? "" : "";
        BeltAu = (CatalogJson.Number( row, "beltInnerAu", .01f, 200, float.NaN ), CatalogJson.Number( row, "beltOuterAu", .01f, 200, float.NaN ));
        RingsAu = [];
        if ( !(BeltAu.Inner < BeltAu.Outer && BeltAu.Outer < EdgeAu) )
            throw new InvalidDataException( $"{file}.json's system row needs beltInnerAu below beltOuterAu, inside edgeAu." );
        if ( float.IsNaN( LuminositySolar ) || float.IsNaN( EdgeAu ) || TemperatureK == 0 || Fixture == 0 || Retrieved.Length == 0 )
            throw new InvalidDataException( $"{file}.json's system row needs luminositySolar, edgeAu, temperatureK, fixture and retrieved." );
        for ( int i = 1; i < Bodies.Length; ++i )
            if ( Bodies[i].Parent == 0 && HeliocentricAxis( i ) >= EdgeAu * SolarCatalog.Scale.EarthOrbit )
                throw new InvalidDataException( $"{file}.json body {Bodies[i].Id} orbits outside edgeAu." );
    }

    private const float Degrees = MathF.PI / 180;

    // Planetary a and e are rounded from their sources. Distances follow scale.json, true proportions by default; sizes
    // stay enlarged so they read, and moon orbits keep their true size in radii of their enlarged planets. A body that
    // gives no period takes the one Kepler's third law gives about this system's star.
    private static SolarBody[] Load( string file, JsonElement root, Orbits.Ephemeris system ) {
        var rows = root.GetProperty( "bodies" ).EnumerateArray( ).ToArray( );
        if ( rows.Length != system.Count ) throw new InvalidDataException( $"{file}.json and its ephemeris disagree on how many bodies there are." );
        var bodies = new SolarBody[rows.Length];
        var planetRadii = new float[bodies.Length];
        // The star's mass in Suns, so a planet's period follows from its axis about this star.
        float starMass = (float)(system.Mu[0] / Orbits.Ephemeris.SunMu);
        var scale = SolarCatalog.Scale;
        foreach ( var row in rows ) {
            int i = CatalogJson.Int( row, "index", 0, bodies.Length - 1 );
            if ( bodies[i].Name is not null ) throw new InvalidDataException( $"Duplicate body index {i} in {file}.json." );
            int parent = CatalogJson.Int( row, "parent", i == 0 ? -1 : 0, i - 1 );
            float au = CatalogJson.Number( row, "axisAu", 0.001f, 1000, 0 );
            planetRadii[i] = au > 0 ? 0 : CatalogJson.Number( row, "planetRadii", 0, 1000, 0 );
            float axis = au > 0 ? SolarCatalog.Axis( au ) : 0;
            float days = CatalogJson.Number( row, "periodDays", 0, 1_000_000, Period( au, starMass ) );
            if ( i > 0 && (axis <= 0 && planetRadii[i] <= 0 || days <= 0) ) throw new InvalidDataException( $"Body {i} of {file}.json requires a positive axis and period." );
            var rgb = row.GetProperty( "color" ).EnumerateArray().Select( c => c.GetSingle() ).ToArray();
            if ( rgb.Length != 3 || rgb.Any( c => !float.IsFinite( c ) || c < 0 || c > 1 ) )
                throw new InvalidDataException( $"Invalid color for body {i} of {file}.json." );
            bodies[i] = new( CatalogJson.Text( row, "name", 32 ), CatalogJson.Text( row, "kind", 40 ), parent, axis,
                CatalogJson.Number( row, "eccentricity", 0, 0.999f, 0 ), CatalogJson.Number( row, "radius", 0.001f, 1, 0.05f ) * scale.BodySize,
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
        if ( bodies.Any( body => body.Name is null ) ) throw new InvalidDataException( $"Missing body in {file}.json." );
        OnTheDate( bodies, system );
        // A moon's orbit is its true size, as the ephemeris has it, on the same scale as the planets' orbits: the Moon
        // 384,000 km from Earth, Io 422,000 km from Jupiter. Parents come before their moons.
        for ( int i = 1; i < bodies.Length; ++i )
            if ( planetRadii[i] > 0 ) {
                float parentRadius = bodies[bodies[i].Parent].Radius * CelestialSystem.CampaignBodyScale;
                if ( planetRadii[i] * scale.MoonDistance <= 1 + (bodies[i].Radius + 0.001f) / parentRadius )
                    throw new InvalidDataException( $"Body {i} of {file}.json would orbit inside its planet." );
                int real = system.Find( bodies[i].Id );
                if ( real <= 0 ) throw new InvalidDataException( $"Body {i} of {file}.json has no orbit in the ephemeris." );
                bodies[i] = bodies[i] with { Axis = (float)(system.Orbits[real].SemiMajorAxis / Orbits.Ephemeris.AstronomicalUnit) * scale.EarthOrbit };
            }
        return bodies;
    }

    // A period in days at this axis about a star of this many Suns. Sol's star is one Sun, so its periods are the
    // sidereal year scaled by Kepler's third law, as bodies.json has always used.
    private static float Period( float au, float starMass ) =>
        (float)SolarCatalog.EarthYearDays * MathF.Pow( au, 1.5f ) / MathF.Sqrt( starMass );

    // Puts every body that circles the star where it really is on the campaign's start date. Its phase is its real mean
    // anomaly on that date, from the J2000 elements in the content file, and its orbit is turned so that it stands at its
    // real ecliptic longitude, which leaves the perihelion within a degree or so of the real one's direction projected
    // onto the board's plane. Moons keep their catalogue phases, since the campaign calendar paces them.
    private static void OnTheDate( SolarBody[] bodies, Orbits.Ephemeris system ) {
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
            var (x, y) = SolarCatalog.TrackOffset( bodies, i, placed.Phase );
            var where = system.PositionOf( real, start );
            bodies[i] = placed with { Perihelion = (float)Math.IEEERemainder( Math.Atan2( where.Y, where.X ) - Math.Atan2( y, x ), Math.Tau ) };
        }
    }

    // How far a planet's moon system reaches, in board radii: past its outermost moon's apoapsis with a little room.
    internal float SystemReach( int planet ) => _reach[planet];
    private static float[] BuildReach( SolarBody[] catalog ) {
        var reach = new float[catalog.Length];
        for ( int i = 1; i < catalog.Length; ++i ) {
            ref readonly var body = ref catalog[i];
            if ( body.Parent == 0 ) reach[i] = MathF.Max( reach[i], body.Radius * 4 + .3f );
            else reach[body.Parent] = MathF.Max( reach[body.Parent], body.Axis * (1 + body.Eccentricity) + .4f );
        }
        return reach;
    }

    // A body's distance from the star in board radii: its own axis, or its planet's for a moon.
    internal float HeliocentricAxis( int body ) {
        while ( Bodies[body].Parent > 0 ) body = Bodies[body].Parent;
        return Bodies[body].Axis;
    }

    // Starlight at a body as a fraction of what Earth gets from the Sun: the star's luminosity over the square of the
    // distance in AU.
    internal float Insolation( int body ) {
        float au = SolarCatalog.AuOf( HeliocentricAxis( body ) );
        return LuminositySolar / (au * au);
    }
}
