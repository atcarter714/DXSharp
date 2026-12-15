using System.Text.Json;

namespace FleetBattler;

// The commodities the belt exchange trades: food, and ore as its industrial commodity.
internal enum Commodity : byte { Food, Ore }

// One belt organization's charter from Content/organizations.json: its faction, the Sol bodies it works and claims, what
// its home body yields and its people use each week (indexed by Commodity), its storage and its opening stores.
internal sealed record OrganizationCharter( FactionId Faction, int Home, int Claim, string Exchange, string ClaimName, int[] Output, int[] Use,
    int[] Storage, int[] Opening, int Energy, int EnergyIncome, int EnergyStorage, int Science );

// The exchange, standing and decision tunables, and the two charters, in Organization order.
internal sealed record OrganizationTable( int[] BasePrice, int MinPercent, int MaxPercent, int SpreadPercent, int PactSpreadPercent,
    int ImpactPercent, int DriftPercent, int Lot, int TargetWeeks, int StartStanding, int PactStanding, int TradeGain, int BackGain, int MediateCost,
    int MediateGain, int DisputeLoss, int TensionStep, int TensionLimit, int MaxActions, uint Salt, int ResearchCost, int LevelBonusPercent,
    int MaxLevel, int ReserveWeeks, OrganizationCharter[] Charters ) {

    internal const int CommodityCount = 2;
    // Weeks an open dispute runs before the side with the deeper accounts takes the claim without the player.
    internal int SettleWeeks { get; init; } = 8;
    // The organizations, in Charters order.
    internal static readonly FactionId[] Members = [FactionId.Compact, FactionId.Consortium];

    internal static OrganizationTable Parse( JsonElement root ) {
        var rows = new Dictionary<string, JsonElement>( StringComparer.OrdinalIgnoreCase );
        foreach ( var row in root.GetProperty( "organizations" ).EnumerateArray( ) ) rows[row.GetProperty( "id" ).GetString( ) ?? ""] = row;
        JsonElement Row( string id ) => rows.TryGetValue( id, out var row ) ? row
            : throw new InvalidDataException( $"organizations.json is missing the '{id}' row." );
        int Int( JsonElement row, string key, int min, int max ) {
            try { return CatalogJson.Int( row, key, min, max ); }
            catch ( Exception error ) when ( error is InvalidDataException or KeyNotFoundException ) {
                throw new InvalidDataException( $"organizations.json row '{row.GetProperty( "id" ).GetString( )}': {key} requires an integer from {min} to {max}." );
            }
        }
        var market = Row( "market" );
        var standing = Row( "standing" );
        var decisions = Row( "decisions" );
        int min = Int( market, "minPercent", 10, 100 ), max = Int( market, "maxPercent", 100, 1000 );
        int limit = Int( standing, "tensionLimit", 1, 1000 );
        var sol = SystemCatalog.Sol;
        int Body( JsonElement row, string key ) {
            string id = row.TryGetProperty( key, out var node ) ? node.GetString( ) ?? "" : "";
            int body = sol.Find( id );
            return body > FleetSimulation.Homeworld ? body
                : throw new InvalidDataException( $"organizations.json row '{row.GetProperty( "id" ).GetString( )}' names unknown Sol body '{id}' for {key}." );
        }
        OrganizationCharter Charter( FactionId faction ) {
            var row = Row( faction.ToString( ) );
            int[] Pair( string food, string ore, int ceiling ) => [Int( row, food, 0, ceiling ), Int( row, ore, 0, ceiling )];
            var storage = Pair( "foodStorage", "oreStorage", 100_000 );
            var opening = Pair( "food", "ore", 100_000 );
            if ( opening[0] > storage[0] || opening[1] > storage[1] )
                throw new InvalidDataException( $"organizations.json row '{faction}' opens with more than it can store." );
            int energyStorage = Int( row, "energyStorage", 1, 100_000 );
            return new( faction, Body( row, "home" ), Body( row, "claim" ), CatalogJson.Text( row, "exchange", 32 ), CatalogJson.Text( row, "claimName", 32 ),
                Pair( "foodOutput", "oreOutput", 10_000 ), Pair( "foodUse", "oreUse", 10_000 ), storage, opening,
                Int( row, "energy", 0, energyStorage ), Int( row, "energyIncome", 0, 10_000 ), energyStorage, Int( row, "science", 0, 1000 ) );
        }
        var charters = Members.Select( Charter ).ToArray( );
        if ( charters[0].Home == charters[1].Home ) throw new InvalidDataException( "organizations.json gives both organizations the same home." );
        return new( [Int( market, "foodBase", 1, 1000 ), Int( market, "oreBase", 1, 1000 )], min, max, Int( market, "spreadPercent", 0, 90 ),
            Int( market, "pactSpreadPercent", 0, 90 ), Int( market, "impactPercent", 0, 50 ), Int( market, "driftPercent", 1, 100 ),
            Int( market, "lot", 1, 1000 ), Int( market, "targetWeeks", 1, 104 ), Int( standing, "start", 0, 100 ), Int( standing, "pact", 0, 100 ), Int( standing, "tradeGain", 0, 100 ),
            Int( standing, "backGain", 0, 100 ), Int( standing, "mediateCost", 0, 10_000 ), Int( standing, "mediateGain", 0, 100 ),
            Int( standing, "disputeLoss", 0, 100 ), Int( standing, "tensionStep", 1, limit ), limit, Int( decisions, "maxActions", 1, 4 ),
            (uint)Int( decisions, "salt", 0, int.MaxValue ), Int( decisions, "researchCost", 1, 10_000 ), Int( decisions, "levelBonusPercent", 0, 100 ),
            Int( decisions, "maxLevel", 0, 10 ), Int( decisions, "reserveWeeks", 0, 52 ), charters ) {
            SettleWeeks = CatalogJson.Int( standing, "settleWeeks", 1, 104, 8 )
        };
    }
}

internal static class OrganizationCatalog {
    private static readonly Lazy<OrganizationTable> Loaded = new( Load );
    internal static OrganizationTable Table => Loaded.Value;

    private static OrganizationTable Load( ) {
        using var document = FleetContent.Read( "organizations", "organizations" );
        return OrganizationTable.Parse( document.RootElement );
    }
}
