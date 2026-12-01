using System.Numerics;
using System.Text.Json;

namespace FleetBattler;

// How campaign hulls turn, from Content/attitude.json. Rates are stored in radians per second for a hull with turn 1.
internal sealed record AttitudeTuning( float SpinRate, float SpinAcceleration, float FaceBurnStart, float FaceBurnFull, float FormationSpin ) {
    private static AttitudeTuning? _current;
    internal static AttitudeTuning Current => _current ??= Load( );

    private static AttitudeTuning Load( ) {
        using var document = FleetContent.Read( "attitude", "attitude" );
        return Parse( document.RootElement );
    }

    internal static AttitudeTuning Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "attitude" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        float Value( string id, string key, float min, float max ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"attitude.json is missing the '{id}' row." );
            float value = CatalogJson.Number( row, key, min, max, float.NaN );
            return float.IsNaN( value ) ? throw new InvalidDataException( $"attitude.json row '{id}' requires '{key}'." ) : value;
        }
        const float Radians = MathF.PI / 180;
        float start = Value( "face-burn-start", "share", 0, 1 ), full = Value( "face-burn-full", "share", 0, 1 );
        if ( full <= start ) throw new InvalidDataException( "attitude.json needs face-burn-start < face-burn-full." );
        return new( Value( "spin-rate", "degreesPerSecond", 1, 720 ) * Radians,
            Value( "spin-acceleration", "degreesPerSecondSquared", 1, 3600 ) * Radians, start, full,
            Value( "formation-spin", "factor", .05f, 1 ) );
    }

    // The heading a ship aims for: its resting heading under a light burn, the burn's direction under a hard one, and
    // part way between in the window, so the target turns smoothly as the burn grows instead of flipping at a threshold.
    internal Vector2 Aim( Vector2 rest, Vector2 burnDirection, float share ) {
        float t = Math.Clamp( (share - FaceBurnStart) / (FaceBurnFull - FaceBurnStart), 0, 1 );
        return Steering.Toward( rest, burnDirection, t * t * (3 - 2 * t) );
    }
}
