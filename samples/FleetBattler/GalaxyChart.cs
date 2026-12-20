using System.Numerics;
using System.Text.Json;

namespace FleetBattler;

// The galaxy map in three dimensions, from Content/galaxy.json. Each star sits on the chart's plane at its map position
// and some way above or below it, as the stars round Sol do; the chart is seen from a camera that can turn about the
// plane's centre and tilt from nearly edge-on to straight down. A star row in galaxy.json can place any system by its
// slug (such as "proxima"), so measured positions can replace the generated ones without code changes.
internal sealed record GalaxyChart( float TiltDegrees, float MinTiltDegrees, float MaxTiltDegrees, float CameraDistance,
    float HeightSpread, float RingSpacing, Vector3[] Stars ) {
    private static GalaxyChart? _current;
    internal static GalaxyChart Current => _current ??= Load( );

    private static GalaxyChart Load( ) {
        using var chart = FleetContent.Read( "galaxy", "chart" );
        using var stars = FleetContent.Read( "galaxy", "stars", optional: true );
        return Parse( chart.RootElement, stars.RootElement );
    }

    internal static GalaxyChart Parse( JsonElement chart, JsonElement stars ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in chart.GetProperty( "chart" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        float Value( string id, float min, float max ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"galaxy.json is missing the '{id}' row." );
            float value = CatalogJson.Number( row, "value", min, max, float.NaN );
            return float.IsNaN( value ) ? throw new InvalidDataException( $"galaxy.json row '{id}' requires a 'value' from {min} to {max}." ) : value;
        }
        float tilt = Value( "tilt", 10, 90 ), low = Value( "tilt-min", 10, 90 ), high = Value( "tilt-max", 10, 90 );
        if ( low > tilt || tilt > high ) throw new InvalidDataException( "galaxy.json needs tilt-min <= tilt <= tilt-max." );
        float spread = Value( "height-spread", 0, .2f );

        // Generated heights: most stars near the plane, a few well off it, from their own stream so the map's layout
        // and every system's profile stay as they were.
        var placed = new Vector3[CelestialSystem.SystemCount];
        var random = new Random( 2185 );
        for ( int system = 0; system < placed.Length; ++system ) {
            float height = (random.NextSingle( ) + random.NextSingle( ) + random.NextSingle( ) - 1.5f) / 1.5f * spread;
            var at = CelestialSystem.MapPositions[system];
            placed[system] = new( at.X, system == 0 ? 0 : height, at.Y );
        }
        if ( stars.TryGetProperty( "stars", out var starRows ) )
            foreach ( var row in starRows.EnumerateArray( ) ) {
                string id = row.GetProperty( "id" ).GetString( ) ?? "";
                int system = -1;
                for ( int i = 0; i < placed.Length && system < 0; ++i ) if ( StarSystemGenerator.Slug( i ) == id ) system = i;
                if ( system < 0 ) throw new InvalidDataException( $"galaxy.json star '{id}' names no system." );
                float Coordinate( string name, float min, float max ) {
                    float value = CatalogJson.Number( row, name, min, max, float.NaN );
                    return float.IsNaN( value ) ? throw new InvalidDataException( $"galaxy.json star '{id}' requires '{name}' from {min} to {max}." ) : value;
                }
                placed[system] = new( Coordinate( "x", 0, 1 ), Coordinate( "height", -.5f, .5f ), Coordinate( "y", 0, 1 ) );
            }
        return new( tilt, low, high, Value( "camera-distance", 1.2f, 20 ), spread, Value( "ring-spacing", .02f, .5f ), placed );
    }

    // Where a point of the chart lands, as an offset from the chart's centre in map units (y down the screen), and how
    // much nearer or farther than the centre it sits, as a scale for its marker. The point is in map units: x and z
    // across the plane (0 to 1, as the flat map was), y its height above it.
    internal (Vector2 Offset, float Scale) Project( Vector3 point, GalaxyView view ) {
        float yaw = view.Yaw, pitch = Pitch( view );
        var (ys, yc) = MathF.SinCos( yaw );
        var (ps, pc) = MathF.SinCos( pitch );
        float a = point.X - .5f, b = point.Z - .5f, h = point.Y;
        float across = a * yc - b * ys, down = a * ys + b * yc;
        // Points low on the screen at a tilt lie nearer the camera, which looks down from the chart's near edge.
        float nearer = down * pc + h * ps;
        float scale = CameraDistance / MathF.Max( CameraDistance * .25f, CameraDistance - nearer );
        return (new Vector2( across, down * ps - h * pc ) * scale, scale);
    }

    internal (Vector2 Offset, float Scale) Project( int system, GalaxyView view ) => Project( Stars[system], view );

    // The foot of a star on the chart's plane, where its drop line meets it.
    internal Vector3 Foot( int system ) => Stars[system] with { Y = 0 };

    // The camera's angle above the plane: galaxy.json's tilt, turned by the view and kept within its limits.
    internal float Pitch( GalaxyView view ) =>
        Math.Clamp( TiltDegrees + view.Tilt, MinTiltDegrees, MaxTiltDegrees ) * MathF.PI / 180;
}
