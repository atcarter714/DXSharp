using System.Numerics;
using System.Text.Json;

namespace FleetBattler;

// How campaign hulls turn, from Content/attitude.json. Rates are stored in radians per second for a hull with turn 1.
internal sealed record AttitudeTuning( float SpinRate, float SpinAcceleration, float FaceBurnStart, float FaceBurnFull, float FormationSpin,
    float DrawnWarpBoost = 3, float ExhaustAlignStart = .82f, float ExhaustAlignFull = .985f, float BurnPulseSeconds = .65f ) {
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
        // The drawn attitude rows are optional, so older content files still load.
        float Optional( string id, string key, float min, float max, float fallback ) =>
            rows.TryGetValue( id, out var row ) ? CatalogJson.Number( row, key, min, max, fallback ) : fallback;
        float alignStart = Optional( "exhaust-align-start", "cosine", -1, 1, .82f ), alignFull = Optional( "exhaust-align-full", "cosine", -1, 1, .985f );
        if ( alignFull <= alignStart ) throw new InvalidDataException( "attitude.json needs exhaust-align-start < exhaust-align-full." );
        return new( Value( "spin-rate", "degreesPerSecond", 1, 720 ) * Radians,
            Value( "spin-acceleration", "degreesPerSecondSquared", 1, 3600 ) * Radians, start, full,
            Value( "formation-spin", "factor", .05f, 1 ), Optional( "drawn-warp-boost", "factor", 1, 16, 3 ), alignStart, alignFull,
            Optional( "burn-pulse", "seconds", .05f, 5, .65f ) );
    }

    // How much of a burn's exhaust shows for a drawn nose this far off the simulated burn line, given as the cosine of
    // the angle between them: none until the nose comes within exhaust-align-start, all of it once within -full.
    internal float ExhaustShare( float cosine ) {
        float t = Math.Clamp( (cosine - ExhaustAlignStart) / (ExhaustAlignFull - ExhaustAlignStart), 0, 1 );
        return t * t * (3 - 2 * t);
    }

    // The heading a ship aims for: its resting heading under a light burn, the burn's direction under a hard one, and
    // part way between in the window, so the target turns smoothly as the burn grows instead of flipping at a threshold.
    internal Vector2 Aim( Vector2 rest, Vector2 burnDirection, float share ) {
        float t = Math.Clamp( (share - FaceBurnStart) / (FaceBurnFull - FaceBurnStart), 0, 1 );
        return Steering.Toward( rest, burnDirection, t * t * (3 - 2 * t) );
    }
}
