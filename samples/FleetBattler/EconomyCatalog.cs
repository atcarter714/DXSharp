using System.Text.Json;

namespace FleetBattler;

// The campaign economy tunables from Content/economy.json: what campaign prices are scaled by, how lab output turns
// into research work, how much stored science can join it, how much science the faction can hold and what share of
// event and survey science it receives, and what power costs: each structure's and warship's weekly energy upkeep, the
// homeworld's own output, the share of their rating that solar arrays deliver and how much brighter sunlight can raise it,
// what a running research project and work in progress draw each week, how much dearer each finished project makes
// the next, how many settlers of an off-world colony draw one unit of power, and how much a powered datacenter speeds up
// shipyards and construction, and the ore warships and off-world structures consume each week. Scenarios without frontier progression ignore the table.
internal sealed record EconomyTable( int PricePercent, int ResearchPricePercent, int RateDivisor, int RateMax, int ReserveMatchPercent,
    int ScienceBase, int LabStore, int ObservatoryStore, int UpgradeStore, int GrantPercent,
    int[] StructureUpkeep, int UpgradeUpkeep, int FleetUpkeep, int HomeworldEnergy, int SolarYieldPercent,
    int ManufacturingPercent, int ManufacturingMax, int ResearchDrawPercent, int SiteDraw, int HullDraw, int SunlightMaxPercent,
    int OreFleetUpkeep, int OreSiteUpkeep, int HomeworldFloor, int HomeworldTaperDays, int BurnPercent, int BurnWork, int EscalationPercent, int SettlersPerPower ) {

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
            Int( "science-store", "upgrade", 0, 10_000 ), Int( "science-grants", "percent", 0, 1000 ),
            Upkeep( ), Int( "structure-upkeep", "upgrade", 0, 100 ), Int( "fleet-upkeep", "naval", 0, 100 ),
            Int( "homeworld-energy", "value", 0, 1000 ), Int( "solar-yield", "percent", 10, 1000 ),
            Int( "datacenter", "manufacturingPercent", 0, 100 ), Int( "datacenter", "manufacturingMax", 0, 90 ),
            Int( "research-power", "percent", 0, 1000 ), Int( "construction-power", "site", 0, 100 ), Int( "construction-power", "hull", 0, 100 ),
            Int( "solar-yield", "maxSunlight", 100, 1000 ),
            Int( "ore-upkeep", "naval", 0, 100 ), Int( "ore-upkeep", "offworld", 0, 100 ),
            Int( "homeworld-energy", "floor", 0, 1000 ), Int( "homeworld-energy", "taperDays", 0, 100_000 ),
            Int( "science-burn", "percent", 0, 100 ), Int( "science-burn", "work", 0, 10_000 ),
            Int( "research-escalation", "percent", 0, 100 ), Int( "colony-power", "settlers", 0, 1000 ) ) {
            Desk = new( Int( "commodity-desk", "lot", 1, 1000 ), Int( "commodity-desk", "percent", 1, 100 ),
                Int( "commodity-desk", "pressure", 0, 1000 ), Int( "commodity-desk", "recovery", 0, 1000 ),
                [Int( "commodity-desk", "ore", 1, 100 ), Int( "commodity-desk", "energy", 1, 100 ),
                 Int( "commodity-desk", "science", 1, 100 ), Int( "commodity-desk", "food", 1, 100 )] )
        };

        // Weekly energy each online structure draws, by structure id. A structure the row leaves out draws nothing; farms
        // draw what food.json gives them on top.
        int[] Upkeep( ) {
            var upkeep = new int[SiteStore.FacilityCount];
            var row = Row( "structure-upkeep" );
            foreach ( var property in row.EnumerateObject( ) ) {
                if ( property.Name is "id" or "upgrade" or "note" ) continue;
                if ( !Enum.TryParse<PlanetFacility>( property.Name, false, out var facility ) || !Enum.IsDefined( facility ) )
                    throw new InvalidDataException( $"economy.json row 'structure-upkeep' names unknown structure '{property.Name}'." );
                upkeep[(int)facility] = Int( "structure-upkeep", property.Name, 0, 100 );
            }
            return upkeep;
        }
    }

    // Earth's commodity desk, from the commodity-desk row.
    internal DeskTerms Desk { get; init; } = new( 10, 50, 15, 5, [2, 3, 3, 2] );

    // Earth's weekly grid share on a campaign day: the starting value, falling evenly to the floor over the taper.
    internal int HomeworldEnergyOn( double day ) =>
        HomeworldTaperDays <= 0 || day >= HomeworldTaperDays ? Math.Min( HomeworldEnergy, HomeworldFloor )
            : HomeworldEnergy - (int)((HomeworldEnergy - Math.Min( HomeworldEnergy, HomeworldFloor )) * Math.Max( 0, day ) / HomeworldTaperDays);

    // Rounds up, so a price never drops to zero and never comes out lower than the catalogue's.
    internal static int Percent( int value, int percent ) => value <= 0 ? value : checked((value * percent + 99) / 100);
    internal static ResourceCost Percent( ResourceCost cost, int percent ) =>
        new( Percent( cost.Ore, percent ), Percent( cost.Energy, percent ), Percent( cost.Science, percent ) );
}

// What Earth's commodity desk charges: the lot it trades in, the share of a lot's worth it pays out, how much dearer each
// lot bought makes that resource and how fast that eases, and each stockpile's worth, indexed by Stockpile.
internal sealed record DeskTerms( int Lot, int Percent, int Pressure, int Recovery, int[] Worth );

internal static class EconomyCatalog {
    private static readonly Lazy<EconomyTable> Loaded = new( Load );
    internal static EconomyTable Table => Loaded.Value;

    private static EconomyTable Load( ) {
        using var document = FleetContent.Read( "economy", "economy" );
        return EconomyTable.Parse( document.RootElement );
    }
}
