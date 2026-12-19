using System.Text.Json;

namespace FleetBattler;

// How strongly bright things glow, from Content/glow.json: the Sun's flare over the system view, the Sun, and drive plumes.
// Older packs may still carry a bloom-spill row from the screen-space bloom; it is read past and ignored.
internal sealed record GlowTuning( float BloomNear, float BloomWide, float BloomStar, float SunGain,
    float PlumeLength, float PlumeCore, float PlumeHalo, float PlumeSparks ) {
    private static GlowTuning? _current;
    internal static GlowTuning Current => _current ??= Load( );

    private static GlowTuning Load( ) {
        using var document = FleetContent.Read( "glow", "glow" );
        return Parse( document.RootElement );
    }

    internal static GlowTuning Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "glow" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        float Value( string id, float max = 4 ) {
            if ( !rows.TryGetValue( id, out var row ) ) throw new InvalidDataException( $"glow.json is missing the '{id}' row." );
            float value = CatalogJson.Number( row, "value", 0, max, float.NaN );
            return float.IsNaN( value ) ? throw new InvalidDataException( $"glow.json row '{id}' requires a 'value' from 0 to {max}." ) : value;
        }
        return new( Value( "bloom-near" ), Value( "bloom-wide" ), Value( "bloom-star" ), Value( "sun-gain" ),
            Value( "plume-length" ), Value( "plume-core" ), Value( "plume-halo" ), Value( "plume-sparks" ) );
    }
}
