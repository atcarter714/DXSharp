using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FleetBattler;

// Builds a true-scale system for every star beyond Sol and Proxima, in the same row format as proxima.json, so the
// generated systems are flown by the same SystemCatalog and ephemeris code as the measured ones. Each system keeps the
// shape the board always drew (a star, a rocky inner world, an outer giant, a moon of the inner world and a belt) but
// at real distances and sizes: the star's radius from its luminosity and temperature (Stefan-Boltzmann), planets from
// mass-radius relations, periods from Kepler's third law about the star's own mass, and the moon inside its planet's
// Hill sphere. The star class, orbits and habitability come from the system's Exoplanets profile, so the galaxy map,
// the board and the true-scale chart agree on what is there. Nothing here is a measured exoplanet.
internal static class StarSystemGenerator {
    private const double EarthGm = 398_600.4418, JupiterGm = 126_686_534, EarthRadiusKm = 6371, JupiterRadiusKm = 69_911;
    private const double SunRadiusKm = 695_700, SunTemperature = 5772;

    // The authored systems past Proxima have names and a story but no profile of their own: sun-like stars with a
    // marginal rocky world and a gas giant, as the board has always drawn them.
    private static readonly float[] AuthoredInnerAu = [0, 0, .84f, .95f, 1.1f, .75f];

    internal static string Slug( int system ) => CelestialSystem.Systems[system].ToLowerInvariant( ).Replace( ' ', '-' );

    internal static JsonDocument Build( int system ) {
        if ( system < 2 || system >= CelestialSystem.SystemCount ) throw new ArgumentOutOfRangeException( nameof(system) );
        ref readonly var profile = ref Exoplanets.Get( system );
        bool authored = system < CelestialSystem.AuthoredCount;
        float mass = authored ? .92f : profile.MassSolar;
        float luminosity = authored ? .7f : profile.LuminositySolar;
        int temperature = authored ? 5300 : profile.Temperature;
        float innerAu = authored ? AuthoredInnerAu[system] : profile.InnerAu;
        float outerAu = authored ? innerAu * 3.6f : profile.OuterAu;
        var innerClass = authored ? BodyClass.Terrestrial : profile.InnerClass;
        var outerClass = authored ? BodyClass.GasGiant : profile.OuterClass;
        int habitability = authored ? 33 : profile.Habitability;
        // Its own stream, so the board's profiles and the galaxy map stay exactly as they were.
        var random = new Random( 5113 + system * 389 );
        double Between( double low, double high ) => low + random.NextDouble( ) * (high - low);
        double starGm = Orbits.Ephemeris.SunMu * mass;
        string slug = Slug( system );

        // Star: radius from L = 4 pi R^2 sigma T^4, in solar units R = sqrt(L) (T_sun / T)^2.
        double starRadius = Math.Sqrt( luminosity ) * Math.Pow( SunTemperature / temperature, 2 ) * SunRadiusKm;
        var (spectral, starColor, starHours) = temperature switch {
            < 3900 => ("M RED DWARF", new[] { 1.0, .45, .25 }, 1900.0),
            < 5200 => ("K ORANGE DWARF", new[] { 1.0, .72, .45 }, 900.0),
            < 6000 => ("G YELLOW DWARF", new[] { 1.0, .93, .8 }, 600.0),
            _ => ("F WHITE STAR", new[] { .92, .95, 1.0 }, 100.0)
        };

        // Inner world: a rocky planet, its radius from R = M^0.27 in Earth units as proxima.json estimates its worlds.
        double innerMass = innerClass == BodyClass.SuperEarth ? Between( 2, 8 ) : Between( .3, 1.7 );
        double innerRadius = EarthRadiusKm * Math.Pow( innerMass, .27 );
        double innerGm = EarthGm * innerMass;
        double insolation = luminosity / (innerAu * innerAu);
        double innerDays = SolarCatalog.EarthYearDays * Math.Pow( innerAu, 1.5 ) / Math.Sqrt( mass );
        // Close-in worlds are tidally locked: their day is their year.
        bool locked = innerAu < .4 * Math.Cbrt( mass );
        string innerKind = (innerClass, insolation) switch {
            (_, > 1.6) => innerClass == BodyClass.SuperEarth ? "HOT SUPER-EARTH" : "HOT ROCKY WORLD",
            (_, < .4) => innerClass == BodyClass.SuperEarth ? "COLD SUPER-EARTH" : "COLD ROCKY WORLD",
            _ when habitability >= 70 => "TEMPERATE WORLD",
            (BodyClass.SuperEarth, _) => "SUPER-EARTH",
            _ => "ROCKY WORLD"
        };
        double[] innerColor = insolation switch {
            > 1.6 => [.78, .5, .36],
            < .4 => [.7, .72, .78],
            _ when habitability >= 70 => [.34, .54, .68],
            _ => innerClass == BodyClass.SuperEarth ? [.52, .6, .72] : [.62, .52, .44]
        };

        // Outer giant: gas giants are about Jupiter's size whatever their mass; ice giants are Neptune-like.
        bool gas = outerClass == BodyClass.GasGiant;
        double jupiters = Between( .25, 2.4 ), neptunes = Between( .8, 1.5 );
        double outerGm = gas ? JupiterGm * jupiters : EarthGm * 17.1 * neptunes;
        double outerRadius = gas ? JupiterRadiusKm * Between( .92, 1.06 ) : 24_622 * Math.Pow( neptunes, .25 );

        // The moon orbits well inside its planet's Hill sphere, r_H = a (m / 3M)^(1/3), and outside its Roche limit.
        double hill = innerAu * Orbits.Ephemeris.AstronomicalUnit * Math.Cbrt( innerGm / (3 * starGm) );
        double moonRadii = Math.Clamp( Math.Min( Between( 30, 60 ), .35 * hill / innerRadius ), 3, 60 );
        double moonRadius = Between( 700, 1800 );
        double moonGm = Orbits.Ephemeris.Gravitation * 3.3e12 * 4.0 / 3 * Math.PI * Math.Pow( moonRadius, 3 );
        double moonAxisKm = moonRadii * innerRadius;
        double moonDays = Math.Tau * Math.Sqrt( Math.Pow( moonAxisKm, 3 ) / (innerGm + moonGm) ) / Orbits.Ephemeris.Day;

        // The belt lies past the giant, and the chart reaches half as far again.
        double beltAu = outerAu * Between( 1.6, 2.2 );
        double edgeAu = Math.Min( 190, beltAu * 1.5 );

        double phase = profile.Phase;
        double Wrap( double value ) => value - Math.Floor( value );
        var bodies = new JsonArray(
            Body( 0, slug, CelestialSystem.Name( system, 0 ), spectral, -1, starColor, "Star", .06, starHours, starRadius, starGm ),
            Body( 1, $"{slug}-b", CelestialSystem.Name( system, 1 ), innerKind, 0, innerColor, innerClass.ToString( ),
                innerClass == BodyClass.SuperEarth ? .065 : .05, locked ? innerDays * 24 : Between( 14, 44 ), innerRadius, innerGm,
                axisAu: innerAu, eccentricity: profile.Eccentricity, phase: phase, habitability: habitability ),
            Body( 2, $"{slug}-c", CelestialSystem.Name( system, 2 ), gas ? "GAS GIANT" : "ICE GIANT", 0,
                gas ? [.82, .7, .52] : [.5, .72, .82], outerClass.ToString( ), gas ? .09 : .075, Between( 9, 17 ), outerRadius, outerGm,
                axisAu: outerAu, eccentricity: Between( .02, .12 ), phase: Wrap( phase + .43 ) ),
            Body( 3, $"{slug}-b-i", CelestialSystem.Name( system, 3 ), "ROCKY MOON", 1, [.6, .58, .55], "Moon", .022, moonDays * 24,
                moonRadius, moonGm, planetRadii: moonRadii, eccentricity: .02, phase: phase, habitability: 14, periodDays: moonDays ),
            Body( 4, $"{slug}-belt", CelestialSystem.Name( system, 4 ), "PLANETESIMAL BELT", 0, [.6, .48, .4], "SmallBody", .028,
                Between( 6, 12 ), Between( 150, 500 ), null, axisAu: beltAu, eccentricity: .06, phase: phase ) );

        var root = new JsonObject {
            ["version"] = 1,
            ["system"] = new JsonArray( new JsonObject {
                ["id"] = slug, ["fixture"] = 1, ["retrieved"] = "generated", ["luminositySolar"] = luminosity,
                ["temperatureK"] = temperature, ["edgeAu"] = edgeAu, ["beltInnerAu"] = beltAu * .85, ["beltOuterAu"] = beltAu * 1.15
            } ),
            ["bodies"] = bodies
        };
        var buffer = new ArrayBufferWriter<byte>( );
        using ( var writer = new Utf8JsonWriter( buffer ) ) root.WriteTo( writer );
        return JsonDocument.Parse( buffer.WrittenMemory );

        JsonObject Body( int index, string id, string name, string kind, int parent, double[] color, string bodyClass, double boardRadius,
            double rotationHours, double radiusKm, double? gm, double axisAu = 0, double planetRadii = 0, double eccentricity = 0,
            double phase = 0, int habitability = 0, double periodDays = 0 ) {
            var row = new JsonObject {
                ["id"] = id, ["index"] = index, ["name"] = name, ["kind"] = kind, ["parent"] = parent,
                ["radius"] = boardRadius, ["color"] = new JsonArray( color.Select( c => (JsonNode?)JsonValue.Create( c ) ).ToArray( ) ),
                ["class"] = bodyClass, ["rotationHours"] = Math.Round( rotationHours, 2 ), ["radiusKm"] = Math.Round( radiusKm ),
                ["habitability"] = habitability
            };
            if ( gm is { } mu ) row["gm"] = mu;
            if ( index == 0 ) return row;
            if ( axisAu > 0 ) {
                row["axisAu"] = axisAu;
                // A degree or two out of the star's plane, as real systems are.
                row["inclination"] = Between( 0, 2 );
                row["ascendingNode"] = Between( 0, 360 );
            } else {
                // The catalogue paces a moon by its period; a planet's follows from its axis about the star.
                row["planetRadii"] = planetRadii;
                row["periodDays"] = periodDays;
            }
            row["eccentricity"] = eccentricity;
            row["phase"] = phase;
            return row;
        }
    }
}
