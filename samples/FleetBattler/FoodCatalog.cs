using System.Text.Json;

namespace FleetBattler;

// Colony food and crew tunables from Content/food.json. One food unit feeds one colonist for one week. Storage, staffing
// and crews are per structure type, indexed by PlanetFacility; a type the table does not name stores no food, needs no
// staff or crew and, if it is a farm, draws no energy.
internal sealed record FoodTable( int Consumption, int RationPercent, int FoundingProvisions, int ReliableCover, int WarningWeeks,
    int GraceWeeks, int MaturityWeeks, int ExportReserve, int BaseStorage, int[] Storage, int HomeworldSurplus, int HomeworldStorage,
    int FreighterCargo, int[] Staff, int CrewBonus, int[] Energy, int GreenhouseMinLight, int HomeworldOpeningStock, int AbundanceWeeks,
    int AbundanceGrowthPercent, int[] Crew, int UncrewedPercent, int HomeworldCrewPerPopulation ) {

    internal static FoodTable Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        var storage = new int[FleetSimulation.FacilityCount];
        var staff = new int[FleetSimulation.FacilityCount];
        var energy = new int[FleetSimulation.FacilityCount];
        var crew = new int[FleetSimulation.FacilityCount];
        foreach ( var row in root.GetProperty( "food" ).EnumerateArray( ) ) {
            string id = row.GetProperty( "id" ).GetString( ) ?? "";
            if ( id.StartsWith( "storage.", StringComparison.OrdinalIgnoreCase ) )
                storage[(int)Structure( id["storage.".Length..] )] = Value( row, id, 0, 10_000 );
            else if ( id.StartsWith( "staff.", StringComparison.OrdinalIgnoreCase ) )
                staff[(int)Structure( id["staff.".Length..] )] = Value( row, id, 0, 100 );
            else if ( id.StartsWith( "crew.", StringComparison.OrdinalIgnoreCase ) )
                crew[(int)Structure( id["crew.".Length..] )] = Value( row, id, 0, 100 );
            else if ( id.StartsWith( "energy.", StringComparison.OrdinalIgnoreCase ) )
                energy[(int)Structure( id["energy.".Length..] )] = Value( row, id, 0, 100 );
            else rows[id] = row;
        }
        int Row( string id, int min, int max ) =>
            rows.TryGetValue( id, out var row ) ? Value( row, id, min, max ) : throw new InvalidDataException( $"food.json is missing the '{id}' row." );
        int cargo = rows.TryGetValue( "cargo.Freighter", out var freighter ) ? Value( freighter, "cargo.Freighter", 1, 10_000 )
            : throw new InvalidDataException( "food.json is missing the 'cargo.Freighter' row." );
        return new( Row( "consumption", 1, 100 ), Row( "ration-percent", 10, 100 ), Row( "founding-provisions", 0, 10_000 ),
            Row( "reliable-cover", 0, 104 ), Row( "warning-weeks", 0, 104 ), Row( "grace-weeks", 0, 104 ), Row( "maturity-weeks", 4, 520 ),
            Row( "export-reserve", 0, 104 ), Row( "base-storage", 0, 10_000 ), storage, Row( "homeworld-surplus", 0, 10_000 ),
            Row( "homeworld-storage", 0, 100_000 ), cargo, staff, Row( "crew-bonus", 0, 50 ), energy, Row( "greenhouse-min-light", 0, 100 ),
            Row( "homeworld-opening-stock", 0, 100_000 ), Row( "abundance-weeks", 1, 104 ), Row( "abundance-growth-percent", 10, 100 ),
            crew, Row( "uncrewed-percent", 0, 100 ), Row( "homeworld-crew-per-population", 0, 100 ) );
    }

    private static int Value( JsonElement row, string id, int min, int max ) =>
        row.TryGetProperty( "value", out var node ) && node.ValueKind == JsonValueKind.Number && node.TryGetInt32( out int value ) &&
        value >= min && value <= max ? value : throw new InvalidDataException( $"food.json row '{id}' requires an integer value from {min} to {max}." );

    private static PlanetFacility Structure( string name ) =>
        Enum.TryParse<PlanetFacility>( name, true, out var facility ) && Enum.IsDefined( facility ) && !int.TryParse( name, out _ ) ? facility
            : throw new InvalidDataException( $"food.json names unknown structure '{name}'." );
}

internal static class FoodCatalog {
    private static readonly Lazy<FoodTable> Loaded = new( Load );
    internal static FoodTable Table => Loaded.Value;

    private static FoodTable Load( ) {
        using var document = FleetContent.Read( "food", "food" );
        return FoodTable.Parse( document.RootElement );
    }
}
