using System.Text.Json;

namespace FleetBattler;

// The map's overlays, which the player switches on and off from the strip in the top bar. All are on to begin with.
[Flags]
internal enum HudLayers {
    None = 0,
    Names = 1, Output = 2, Links = 4, Contacts = 8, Routes = 16,
    Traffic = 32,
    All = Names | Output | Links | Contacts | Routes | Traffic
}

internal sealed record MapOverlay( HudLayers Layer, string Label, string Hint, HudIcon Icon );

// The overlays' names, hints and icons, from Content/overlays.json in the order the strip shows them. Every overlay
// appears once, so the strip always offers all of them.
internal static class MapOverlays {
    private static MapOverlay[]? _entries;
    internal static IReadOnlyList<MapOverlay> All => _entries ??= Load( );

    internal static MapOverlay[] Parse( JsonElement root ) {
        var entries = new List<MapOverlay>( );
        var seen = HudLayers.None;
        foreach ( var row in root.GetProperty( "overlays" ).EnumerateArray( ) ) {
            var layer = CatalogJson.EnumId<HudLayers>( row.GetProperty( "id" ) );
            if ( layer is HudLayers.None or HudLayers.All || ((int)layer & ((int)layer - 1)) != 0 || (seen & layer) != 0 )
                throw new InvalidDataException( $"Overlay {layer} must be one layer, listed once." );
            seen |= layer;
            entries.Add( new( layer, CatalogJson.Text( row, "label", 10 ), CatalogJson.Text( row, "hint", 28 ),
                CatalogJson.EnumId<HudIcon>( row.GetProperty( "icon" ) ) ) );
        }
        // Older overlay packs may only define the original five controls.
        if ( (seen & HudLayers.Traffic) == 0 ) {
            entries.Add( new( HudLayers.Traffic, "TRAFFIC", "CIVILIAN TRAFFIC", HudIcon.Ship ) );
            seen |= HudLayers.Traffic;
        }
        if ( seen != HudLayers.All ) throw new InvalidDataException( $"Overlays are missing {HudLayers.All & ~seen}." );
        return entries.ToArray( );
    }

    private static MapOverlay[] Load( ) {
        using var data = FleetContent.Read( "overlays", "overlays" );
        return Parse( data.RootElement );
    }
}
