using System.Text.Json;

namespace FleetBattler;

// Camera limits from Content/camera.json. Angles are stored in radians. A negative tilt is below the orbital plane.
internal sealed record CameraLimits( float TiltMin, float TiltMax, float TiltDefault, float TiltPerPixel ) {
    private static CameraLimits? _current;
    internal static CameraLimits Current => _current ??= Load( );

    private static CameraLimits Load( ) {
        using var document = FleetContent.Read( "camera", "camera" );
        return Parse( document.RootElement );
    }

    internal static CameraLimits Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "camera" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        float Value( string id, string key, float min, float max ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"camera.json is missing the '{id}' row." );
            float value = CatalogJson.Number( row, key, min, max, float.NaN );
            return float.IsNaN( value ) ? throw new InvalidDataException( $"camera.json row '{id}' requires '{key}'." ) : value;
        }
        float low = Value( "tilt-min", "degrees", -89.5f, 89 ), high = Value( "tilt-max", "degrees", -89, 89.5f );
        float start = Value( "tilt-default", "degrees", -89.5f, 89.5f ), speed = Value( "tilt-speed", "degreesPerPixel", .01f, 5 );
        if ( low > high || start < low || start > high )
            throw new InvalidDataException( "camera.json needs tilt-min <= tilt-default <= tilt-max." );
        const float Radians = MathF.PI / 180;
        return new( low * Radians, high * Radians, start * Radians, speed * Radians );
    }
}
