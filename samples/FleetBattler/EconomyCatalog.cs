using System.Text.Json;

namespace FleetBattler;

// The campaign economy tunables from Content/economy.json: what campaign prices are scaled by, how lab output turns
// into research work, how much stored science can join it, how much science the faction can hold and what share of
// event and survey science it receives. Scenarios without frontier progression ignore the table.
internal sealed record EconomyTable( int PricePercent, int ResearchPricePercent, int RateDivisor, int RateMax, int ReserveMatchPercent,
    int ScienceBase, int LabStore, int ObservatoryStore, int UpgradeStore, int GrantPercent ) {

    internal static EconomyTable Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "economy" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        JsonElement Row( string id ) => rows.TryGetValue( id, out var row ) ? row
            : throw new InvalidDataException( $"economy.json is missing the '{id}' row." );
        int Int( string id, string key, int min, int max ) {
            try { return CatalogJson.Int( Row( id ), key, min, max ); }
            catch ( Exception error ) when ( error is KeyNotFoundException || error is InvalidDataException && rows.ContainsKey( id ) ) {
                throw new InvalidDataException( $"economy.json row '{id}': {key} requires an integer from {min} to {max}." );
            }
        }
        return new( Int( "prices", "percent", 10, 1000 ), Int( "research-prices", "percent", 10, 1000 ),
            Int( "research-rate", "divisor", 1, 1000 ), Int( "research-rate", "max", 1, 100 ), Int( "reserve-match", "percent", 0, 1000 ),
            Int( "science-store", "base", 0, 100_000 ), Int( "science-store", "lab", 0, 10_000 ), Int( "science-store", "observatory", 0, 10_000 ),
            Int( "science-store", "upgrade", 0, 10_000 ), Int( "science-grants", "percent", 0, 1000 ) );
    }

    // Rounds up, so a price never drops to zero and never comes out lower than the catalogue's.
    internal static int Percent( int value, int percent ) => value <= 0 ? value : checked((value * percent + 99) / 100);
    internal static ResourceCost Percent( ResourceCost cost, int percent ) =>
        new( Percent( cost.Ore, percent ), Percent( cost.Energy, percent ), Percent( cost.Science, percent ) );
}

internal static class EconomyCatalog {
    private static readonly Lazy<EconomyTable> Loaded = new( Load );
    internal static EconomyTable Table => Loaded.Value;

    private static EconomyTable Load( ) {
        using var document = FleetContent.Read( "economy", "economy" );
        return EconomyTable.Parse( document.RootElement );
    }
}
