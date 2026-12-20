using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace FleetBattler;

// The kind of procedural surface a body wears, which picks the branch of SpaceMaterials' ShadeSurface that paints it.
internal enum SurfacePattern {
    // Grey or tan rock under craters, with darker basins: Mercury, the Moon, Callisto, most asteroids.
    Cratered = 0,
    // Dusty plains with dark albedo features, a few craters and polar caps: Mars.
    Desert = 1,
    // Oceans, continents, ice caps, moving clouds and city lights on the night side: Earth.
    Ocean = 2,
    // Sulphur plains spotted with dark calderas and bright frost: Io.
    Volcanic = 3,
    // A smooth, thick cloud deck with faint bands: Venus, Titan.
    Hazy = 4,
    // Bright ice crossed by dark cracks: Europa, Enceladus, Triton.
    Icy = 5,
    // Latitude bands stirred by turbulence, with an optional storm oval: the giant planets.
    Banded = 6
}

// A planet's ring system as SpaceMaterials draws it, in planet radii.
internal readonly record struct SurfaceRings( float Opacity, float Inner, float Outer, float Banding, Vector3 Color ) {
    internal static readonly SurfaceRings None = new( 0, 1.24f, 2.05f, 0, Vector3.Zero );
}

// One procedural surface: a pattern and the numbers that tune it. Colors are display colors, 0 to 1.
// - Low, High: the two ends of the main color ramp (ocean and land, dark and light bands, low and high ground).
// - Accent: a third color the pattern uses for its features (dark albedo marks, storm ovals, cracks, deserts).
// - Haze, HazeStrength: the atmosphere's color at the limb and how thick it is; 0 for airless bodies.
// - Relief: how rough the ground looks; Craters: how cratered; Clouds: cloud cover; Caps: polar ice reach.
// - Bands: for giants, how many and how sharp the bands are; Storm: an oval's latitude, longitude and size.
// - Lights: how bright city lights glow on the night side.
// - AxialTilt: for an archetype, how far its worlds' poles lean, in radians (see BodyAxes). Sol bodies take theirs
//   from bodies.json.
internal readonly record struct SurfaceStyle( SurfacePattern Pattern, Vector3 Low, Vector3 High, Vector3 Accent,
    Vector3 Haze, float HazeStrength, float Relief, float Craters, float Clouds, float Caps, float Bands, float Seed,
    Vector3 Storm, float Lights, SurfaceRings Rings, float AxialTilt = 0 ) {

    // The style's eight float4 rows in the layout ShadeSurface reads from SurfaceTable.
    internal void Pack( Span<Vector4> rows ) {
        rows[0] = new( Low, (float)Pattern );
        rows[1] = new( High, Relief );
        rows[2] = new( Accent, Craters );
        rows[3] = new( Haze, HazeStrength );
        rows[4] = new( Clouds, Caps, Bands, Seed );
        rows[5] = new( Storm, Lights );
        rows[6] = new( Rings.Opacity, Rings.Inner, Rings.Outer, Rings.Banding );
        rows[7] = new( Rings.Color, 0 );
    }
}

// The procedural archetypes that dress bodies without a row of their own: exoplanets, skirmish boards, and any Sol body
// a content pack leaves out.
internal enum SurfaceArchetype {
    OceanWorld, DesertWorld, CrateredWorld, VolcanicWorld, HothouseWorld,
    GasGiant, RingedGasGiant, IceGiant, CrateredMoon, IcyMoon, Asteroid
}

// Content/surfaces.json: how every body without static artwork is painted. The renderers know nothing about particular
// planets: they read one table of styles indexed by a slot.
// - Slots 0 to BodyCount-1 are the Sol bodies by index, each with its own row or its class's archetype.
// - The archetypes follow, from ArchetypeSlot( OceanWorld ) on.
// The table is compiled into the shaders as a constant array, so a content pack restyles every planet without touching
// a shader.
internal sealed class SurfaceCatalog {
    internal const int RowsPerStyle = 8;
    internal const int SlotCount = 64;
    internal const int SlotBits = 6;
    private static readonly int ArchetypeCount = Enum.GetValues<SurfaceArchetype>( ).Length;

    private static readonly Lazy<SurfaceCatalog> Default = new( ( ) => {
        using var document = FleetContent.Read( "surfaces", "surfaces" );
        return Parse( document.RootElement, id => Array.FindIndex( SolarIds( ), body => body == id ) );
    } );

    private readonly SurfaceStyle[] _slots;
    private SurfaceCatalog( SurfaceStyle[] slots ) => _slots = slots;

    internal static SurfaceCatalog Current => Default.Value;

    internal int Count => _slots.Length;
    internal SurfaceStyle this[int slot] => _slots[slot];

    internal static int ArchetypeSlot( SurfaceArchetype archetype ) => CelestialSystem.BodyCount + (int)archetype;

    internal static string ArchetypeId( SurfaceArchetype archetype ) => archetype switch {
        SurfaceArchetype.OceanWorld => "ocean-world", SurfaceArchetype.DesertWorld => "desert-world",
        SurfaceArchetype.CrateredWorld => "cratered-world", SurfaceArchetype.VolcanicWorld => "volcanic-world",
        SurfaceArchetype.HothouseWorld => "hothouse-world", SurfaceArchetype.GasGiant => "gas-giant",
        SurfaceArchetype.RingedGasGiant => "ringed-gas-giant", SurfaceArchetype.IceGiant => "ice-giant",
        SurfaceArchetype.CrateredMoon => "cratered-moon", SurfaceArchetype.IcyMoon => "icy-moon",
        _ => "asteroid"
    };

    // The archetype a body of this class wears when no row names it.
    internal static SurfaceArchetype ClassArchetype( BodyClass bodyClass ) => bodyClass switch {
        BodyClass.Terrestrial => SurfaceArchetype.CrateredWorld,
        BodyClass.SuperEarth => SurfaceArchetype.DesertWorld,
        BodyClass.GasGiant => SurfaceArchetype.GasGiant,
        BodyClass.IceGiant => SurfaceArchetype.IceGiant,
        BodyClass.Moon => SurfaceArchetype.CrateredMoon,
        _ => SurfaceArchetype.Asteroid
    };

    // The four background bodies a system view paints (inner planet, outer planet, moon, belt or site), as slots.
    internal readonly record struct SystemSlots( int Rocky, int Giant, int Moon, int Site ) {
        // The slots packed six bits each, low slot first, as the system shader decodes them. It fits a float exactly.
        internal uint Packed => (uint)Rocky | (uint)Giant << SlotBits | (uint)Moon << 2 * SlotBits | (uint)Site << 3 * SlotBits;
    }

    // Sol paints its own bodies: Earth, Jupiter, the Moon and the outer belt's marker body.
    internal static SystemSlots Solar => new( 1, 2, 3, CelestialSystem.OuterBelt );

    // Proxima at true scale paints its measured worlds: the Receiver World keeps its ocean world look, the candidate
    // planet c is an ice giant, Ember (Proxima d) a desert world and the belt an asteroid.
    internal static SystemSlots Proxima => new( ArchetypeSlot( SurfaceArchetype.OceanWorld ), ArchetypeSlot( SurfaceArchetype.IceGiant ),
        ArchetypeSlot( SurfaceArchetype.DesertWorld ), ArchetypeSlot( SurfaceArchetype.Asteroid ) );

    // Skirmish boards and the other authored frontier systems keep the look they always had: a blue world, a ringed giant.
    internal static SystemSlots Classic => new( ArchetypeSlot( SurfaceArchetype.OceanWorld ), ArchetypeSlot( SurfaceArchetype.RingedGasGiant ),
        ArchetypeSlot( SurfaceArchetype.CrateredMoon ), ArchetypeSlot( SurfaceArchetype.Asteroid ) );

    // A generated system's look follows its profile: a habitable inner world has oceans; otherwise its star and a
    // per-system roll pick desert, crater, volcano or hothouse. Ice giants get icy moons.
    // The style a body beyond the backdrop's four is painted with: a Sol body has its own slot, any other true-scale body
    // its class's archetype.
    internal static int BodySlot( FleetSimulation fleet, int body ) =>
        !fleet.TrueScale || fleet.IsSol ? body : ArchetypeSlot( ClassArchetype( fleet.CatalogBody( body ).Class ) );

    internal static SystemSlots ForSystem( int system ) {
        if ( system < CelestialSystem.AuthoredCount ) return system switch { 0 => Solar, FleetSimulation.Proxima => Proxima, _ => Classic };
        ref readonly var profile = ref Exoplanets.Get( system );
        uint roll = Mix( (uint)system );
        SurfaceArchetype rocky = profile.Habitability >= 70 ? SurfaceArchetype.OceanWorld
            : profile.InnerClass == BodyClass.SuperEarth
                ? (roll & 1) == 0 ? SurfaceArchetype.HothouseWorld : SurfaceArchetype.DesertWorld
                : (roll % 4) switch {
                    0 => SurfaceArchetype.CrateredWorld, 1 => SurfaceArchetype.DesertWorld,
                    2 => SurfaceArchetype.VolcanicWorld, _ => SurfaceArchetype.HothouseWorld
                };
        bool ice = profile.OuterClass == BodyClass.IceGiant;
        SurfaceArchetype giant = ice ? SurfaceArchetype.IceGiant
            : (roll >> 3 & 1) == 0 ? SurfaceArchetype.RingedGasGiant : SurfaceArchetype.GasGiant;
        return new( ArchetypeSlot( rocky ), ArchetypeSlot( giant ),
            ArchetypeSlot( ice ? SurfaceArchetype.IcyMoon : SurfaceArchetype.CrateredMoon ), ArchetypeSlot( SurfaceArchetype.Asteroid ) );
    }

    // A per-system offset in [0, 1) that moves an archetype's noise and nudges its colors, so no two generated worlds
    // of the same archetype look alike. Sol and the authored systems keep 0.
    internal static float SystemSeed( int system ) =>
        system < CelestialSystem.AuthoredCount ? 0 : (Mix( (uint)system * 0x9E37u ) >> 8) / 16777216f;

    private static uint Mix( uint value ) {
        value ^= value >> 16;
        value *= 0x7FEB352Du;
        value ^= value >> 15;
        value *= 0x846CA68Bu;
        return value ^ value >> 16;
    }

    private static string[] SolarIds( ) {
        var ids = new string[CelestialSystem.BodyCount];
        for ( int i = 0; i < ids.Length; ++i ) ids[i] = SolarCatalog.Get( i ).Id.ToLowerInvariant( );
        return ids;
    }

    private static (BodyClass Class, Vector3 Color) DescribeSolar( int body ) => (SolarCatalog.Get( body ).Class, SolarCatalog.Get( body ).Color);

    // Reads the catalog. bodyIndex maps a row id to a Sol body index, or -1 when the id names no body.
    internal static SurfaceCatalog Parse( JsonElement root, Func<string, int> bodyIndex ) =>
        Parse( root, bodyIndex, DescribeSolar );

    // describe gives a Sol body's class and catalog color, which dress a body that has no row of its own.
    internal static SurfaceCatalog Parse( JsonElement root, Func<string, int> bodyIndex, Func<int, (BodyClass Class, Vector3 Color)> describe ) {
        var archetypes = new SurfaceStyle?[ArchetypeCount];
        var bodies = new SurfaceStyle?[CelestialSystem.BodyCount];
        var archetypeIds = Enum.GetValues<SurfaceArchetype>( ).ToDictionary( ArchetypeId, archetype => archetype );
        foreach ( var row in root.GetProperty( "surfaces" ).EnumerateArray( ) ) {
            string id = (row.GetProperty( "id" ).GetString( ) ?? "").Trim( ).ToLowerInvariant( );
            var style = Style( row, id );
            if ( archetypeIds.TryGetValue( id, out var archetype ) ) {
                if ( archetypes[(int)archetype] is not null ) throw new InvalidDataException( $"surfaces.json repeats '{id}'." );
                archetypes[(int)archetype] = style;
                continue;
            }
            int body = bodyIndex( id );
            if ( body < 0 ) throw new InvalidDataException( $"surfaces.json row '{id}' names no archetype and no Sol body." );
            if ( row.TryGetProperty( "axialTilt", out _ ) )
                throw new InvalidDataException( $"surfaces.json row '{id}' is a Sol body, which takes its axial tilt from bodies.json." );
            if ( body == 0 ) throw new InvalidDataException( "surfaces.json cannot restyle the Sun; its surface is drawn as a star." );
            if ( bodies[body] is not null ) throw new InvalidDataException( $"surfaces.json repeats '{id}'." );
            bodies[body] = style;
        }
        for ( int i = 0; i < archetypes.Length; ++i )
            if ( archetypes[i] is null ) throw new InvalidDataException( $"surfaces.json is missing the '{ArchetypeId( (SurfaceArchetype)i )}' archetype." );
        var slots = new SurfaceStyle[CelestialSystem.BodyCount + ArchetypeCount];
        for ( int body = 1; body < bodies.Length; ++body )
            slots[body] = bodies[body] ?? Fallback( archetypes[(int)ClassArchetype( describe( body ).Class )]!.Value, body, describe( body ).Color );
        // Slot 0 is the Sun, which the star shader paints; it keeps a plain style so the table has no hole.
        slots[0] = archetypes[(int)SurfaceArchetype.Asteroid]!.Value;
        for ( int i = 0; i < archetypes.Length; ++i ) slots[CelestialSystem.BodyCount + i] = archetypes[i]!.Value;
        if ( slots.Length > SlotCount ) throw new InvalidDataException( "Too many surface slots for the shaders." );
        return new( slots );
    }

    // A body without a row wears its class's archetype in its own catalog color and with its own noise, so a dozen
    // small moons don't look like copies of one another.
    internal static SurfaceStyle Fallback( SurfaceStyle archetype, int body, Vector3 color ) =>
        archetype with { Low = color * .42f, High = Vector3.Min( color * 1.08f, Vector3.One ), Seed = archetype.Seed + body * 1.37f };

    private static SurfaceStyle Style( JsonElement row, string id ) {
        if ( id.Length is 0 or > 40 ) throw new InvalidDataException( "surfaces.json ids require 1 to 40 characters." );
        var pattern = CatalogJson.EnumId<SurfacePattern>( row.GetProperty( "pattern" ) );
        var rings = SurfaceRings.None;
        if ( row.TryGetProperty( "rings", out var ring ) ) {
            float inner = CatalogJson.Number( ring, "inner", 1.05f, 3, 1.24f ), outer = CatalogJson.Number( ring, "outer", 1.1f, 3, 2.05f );
            if ( outer <= inner + .05f ) throw new InvalidDataException( $"surfaces.json '{id}' rings need outer beyond inner." );
            rings = new( CatalogJson.Number( ring, "opacity", 0, 1, .8f ), inner, outer,
                CatalogJson.Number( ring, "banding", 0, 1, .6f ), Color( ring, "color", id, new( .76f, .66f, .48f ) ) );
        }
        var storm = Vector3.Zero;
        if ( row.TryGetProperty( "storm", out var oval ) ) {
            storm = new( CatalogJson.Number( oval, "latitude", -.9f, .9f, 0 ), CatalogJson.Number( oval, "longitude", -3.15f, 3.15f, 0 ),
                CatalogJson.Number( oval, "size", .01f, .4f, .08f ) );
        }
        return new( pattern, Color( row, "low", id ), Color( row, "high", id ), Color( row, "accent", id, Vector3.Zero ),
            Color( row, "haze", id, Vector3.Zero ), CatalogJson.Number( row, "hazeStrength", 0, 1, 0 ),
            CatalogJson.Number( row, "relief", 0, 1, .5f ), CatalogJson.Number( row, "craters", 0, 1, 0 ),
            CatalogJson.Number( row, "clouds", 0, 1, 0 ), CatalogJson.Number( row, "caps", 0, 1, 0 ),
            CatalogJson.Number( row, "bands", 0, 1, .5f ), CatalogJson.Number( row, "seed", 0, 100, 0 ),
            storm, CatalogJson.Number( row, "lights", 0, 1, 0 ), rings, CatalogJson.Number( row, "axialTilt", 0, 180, 0 ) * (MathF.PI / 180) );
    }

    private static Vector3 Color( JsonElement row, string key, string id, Vector3? fallback = null ) {
        if ( !row.TryGetProperty( key, out var node ) )
            return fallback ?? throw new InvalidDataException( $"surfaces.json '{id}' requires '{key}'." );
        if ( node.ValueKind != JsonValueKind.Array || node.GetArrayLength( ) != 3 )
            throw new InvalidDataException( $"surfaces.json '{id}' {key} requires three numbers from 0 to 1." );
        Span<float> rgb = stackalloc float[3];
        int i = 0;
        foreach ( var channel in node.EnumerateArray( ) ) {
            if ( channel.ValueKind != JsonValueKind.Number || !channel.TryGetSingle( out float value ) || !(value is >= 0 and <= 1) )
                throw new InvalidDataException( $"surfaces.json '{id}' {key} requires three numbers from 0 to 1." );
            rgb[i++] = value;
        }
        return new( rgb[0], rgb[1], rgb[2] );
    }

    // HLSL that declares the style table and the slot words, for the shaders that paint bodies. The array always holds
    // SlotCount styles so a slot read from six bits stays inside it.
    internal string Hlsl( ) {
        var text = new StringBuilder( 64 * 1024 );
        text.Append( "static const uint SurfaceRows = " ).Append( RowsPerStyle ).Append( ";\n" );
        text.Append( "static const uint SolarSlots = " ).Append( Solar.Packed ).Append( ";\n" );
        text.Append( "static const uint ClassicSlots = " ).Append( Classic.Packed ).Append( ";\n" );
        text.Append( "static const float4 SurfaceTable[" ).Append( SlotCount * RowsPerStyle ).Append( "] = {\n" );
        Span<Vector4> rows = stackalloc Vector4[RowsPerStyle];
        for ( int slot = 0; slot < SlotCount; ++slot ) {
            _slots[Math.Min( slot, _slots.Length - 1 )].Pack( rows );
            for ( int i = 0; i < rows.Length; ++i )
                text.Append( slot == 0 && i == 0 ? "    " : ",\n    " ).Append( "float4(" ).Append( Number( rows[i].X ) ).Append( ',' )
                    .Append( Number( rows[i].Y ) ).Append( ',' ).Append( Number( rows[i].Z ) ).Append( ',' ).Append( Number( rows[i].W ) ).Append( ')' );
        }
        text.Append( "\n};\n" );
        return text.ToString( );

        static string Number( float value ) => value.ToString( "0.0#####", CultureInfo.InvariantCulture );
    }
}
