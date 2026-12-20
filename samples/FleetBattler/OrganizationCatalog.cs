using System.Text.Json;

namespace FleetBattler;

// The commodities the belt exchange trades: food, and ore as its industrial commodity.
internal enum Commodity : byte { Food, Ore }

// One belt organization's charter from Content/organizations.json: its faction, the Sol bodies it works and claims, what
// its home body yields and its people use each week (indexed by Commodity), its storage and its opening stores.
internal sealed record OrganizationCharter( FactionId Faction, int Home, int Claim, string Exchange, string ClaimName, int[] Output, int[] Use,
    int[] Storage, int[] Opening, int Energy, int EnergyIncome, int EnergyStorage, int Science ) {
    // The bodies it sends claim ships to, in the order it wants them, and what each outpost it holds adds to its week
    // (food and ore by Commodity, then science).
    internal int[] Prospects { get; init; } = [];
    internal int[] OutpostOutput { get; init; } = [0, 0];
    internal int OutpostScience { get; init; }
}

// How the organizations spread out (the "expansion" row; without it they stay at home): from StartWeek an organization
// with ClaimCost energy to spare past ReserveEnergy may send a claim ship to its next free prospect, at most MaxOutposts
// held and one ship out at a time. The ship arrives on its transfer arc; Sol's colony, works or warships there first turn
// it back. Sol takes an outpost by buying it out (BuyoutCost energy, at BuyoutStanding or better) or by holding the body
// with more than OutpostGuard naval weight for SeizeWeeks campaign weeks, which costs SeizeLoss standing and any pact,
// or at BuyoutStanding by chartering it: the owner keeps the outpost and pays Sol CharterIncome energy a week for it.
internal sealed record ExpansionTable( int StartWeek, int Weight, int ClaimCost, int ReserveEnergy, int MaxOutposts, int BuyoutCost,
    int BuyoutStanding, int OutpostGuard, int SeizeWeeks, int SeizeLoss, int CharterIncome = 3 ) {
    internal static readonly ExpansionTable None = new( int.MaxValue, 0, 0, 0, 0, 0, 0, 0, 1, 0 );
}

// The contracts an organization puts to Sol once it has met it (the "contracts" row; without it there are none), from
// StartWeek: a surplus lot of SurplusShare percent of its storage at SurplusPrice percent of the exchange's mid price when
// a store sits at SurplusPercent of its room; a shortfall request for ShortfallWeeks of its use at ShortfallPrice percent,
// plus ShortfallStanding, while its people go hungry or a store runs under half its reserve; and, while its accounts sit
// at BountyPercent of their room, a bounty of BountyEnergy energy and BountyStanding standing for a Sol survey of a world on
// its prospects list. Lots and requests stand for OfferWeeks and bounties for BountyWeeks.
internal sealed record ContractTable( int StartWeek, int SurplusPercent, int SurplusShare, int SurplusPrice, int ShortfallWeeks, int ShortfallPrice,
    int ShortfallStanding, int BountyPercent, int BountyEnergy, int BountyStanding, int OfferWeeks, int BountyWeeks ) {
    internal static readonly ContractTable None = new( int.MaxValue, 100, 0, 100, 0, 100, 0, 100, 0, 0, 1, 1 );
}

// The exchange, standing and decision tunables, and the two charters, in Organization order.
internal sealed record OrganizationTable( int[] BasePrice, int MinPercent, int MaxPercent, int SpreadPercent, int PactSpreadPercent,
    int ImpactPercent, int DriftPercent, int Lot, int TargetWeeks, int StartStanding, int PactStanding, int TradeGain, int BackGain, int MediateCost,
    int MediateGain, int DisputeLoss, int TensionStep, int TensionLimit, int MaxActions, uint Salt, int ResearchCost, int LevelBonusPercent,
    int MaxLevel, int ReserveWeeks, OrganizationCharter[] Charters ) {

    internal const int CommodityCount = 2;
    // Weeks an open dispute runs before the side with the deeper accounts takes the claim without the player.
    internal int SettleWeeks { get; init; } = 8;
    internal ExpansionTable Expansion { get; init; } = ExpansionTable.None;
    internal ContractTable Contracts { get; init; } = ContractTable.None;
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
            var prospects = new List<int>( );
            if ( row.TryGetProperty( "prospects", out var list ) ) {
                foreach ( var entry in list.EnumerateArray( ) ) {
                    int body = sol.Find( entry.GetString( ) ?? "" );
                    if ( body <= FleetSimulation.Homeworld || body >= 64 || prospects.Contains( body ) )
                        throw new InvalidDataException( $"organizations.json row '{faction}' lists unknown, home or repeated prospect '{entry.GetString( )}'." );
                    prospects.Add( body );
                }
            }
            return new( faction, Body( row, "home" ), Body( row, "claim" ), CatalogJson.Text( row, "exchange", 32 ), CatalogJson.Text( row, "claimName", 32 ),
                Pair( "foodOutput", "oreOutput", 10_000 ), Pair( "foodUse", "oreUse", 10_000 ), storage, opening,
                Int( row, "energy", 0, energyStorage ), Int( row, "energyIncome", 0, 10_000 ), energyStorage, Int( row, "science", 0, 1000 ) ) {
                Prospects = [.. prospects],
                OutpostOutput = [CatalogJson.Int( row, "outpostFood", 0, 10_000, 0 ), CatalogJson.Int( row, "outpostOre", 0, 10_000, 0 )],
                OutpostScience = CatalogJson.Int( row, "outpostScience", 0, 1000, 0 )
            };
        }
        var charters = Members.Select( Charter ).ToArray( );
        if ( charters[0].Home == charters[1].Home ) throw new InvalidDataException( "organizations.json gives both organizations the same home." );
        foreach ( var charter in charters )
            foreach ( int body in charter.Prospects )
                if ( charters.Any( other => other.Home == body ) || body == charters[0].Claim )
                    throw new InvalidDataException( $"organizations.json row '{charter.Faction}' lists a home or the contested claim as a prospect." );
        var expansion = ExpansionTable.None;
        if ( rows.TryGetValue( "expansion", out var grow ) ) {
            int energyCap = charters.Max( charter => charter.EnergyStorage );
            expansion = new( Int( grow, "startWeek", 0, 1000 ), Int( grow, "weight", 0, 1000 ), Int( grow, "claimCost", 0, energyCap ),
                Int( grow, "reserveEnergy", 0, energyCap ), Int( grow, "maxOutposts", 0, 16 ), Int( grow, "buyoutCost", 0, 100_000 ),
                Int( grow, "buyoutStanding", 0, 100 ), Int( grow, "outpostGuard", 0, 1000 ), Int( grow, "seizeWeeks", 1, 104 ), Int( grow, "seizeLoss", 0, 100 ),
                grow.TryGetProperty( "charterIncome", out _ ) ? Int( grow, "charterIncome", 0, 100 ) : 3 );
        }
        var contracts = ContractTable.None;
        if ( rows.TryGetValue( "contracts", out var deal ) )
            contracts = new( Int( deal, "startWeek", 0, 1000 ), Int( deal, "surplusPercent", 50, 100 ), Int( deal, "surplusShare", 1, 50 ),
                Int( deal, "surplusPrice", 10, 100 ), Int( deal, "shortfallWeeks", 1, 26 ), Int( deal, "shortfallPrice", 100, 400 ),
                Int( deal, "shortfallStanding", 0, 50 ), Int( deal, "bountyPercent", 10, 100 ), Int( deal, "bountyEnergy", 1, 10_000 ),
                Int( deal, "bountyStanding", 0, 50 ), Int( deal, "offerWeeks", 1, 26 ), Int( deal, "bountyWeeks", 1, 208 ) );
        return new( [Int( market, "foodBase", 1, 1000 ), Int( market, "oreBase", 1, 1000 )], min, max, Int( market, "spreadPercent", 0, 90 ),
            Int( market, "pactSpreadPercent", 0, 90 ), Int( market, "impactPercent", 0, 50 ), Int( market, "driftPercent", 1, 100 ),
            Int( market, "lot", 1, 1000 ), Int( market, "targetWeeks", 1, 104 ), Int( standing, "start", 0, 100 ), Int( standing, "pact", 0, 100 ), Int( standing, "tradeGain", 0, 100 ),
            Int( standing, "backGain", 0, 100 ), Int( standing, "mediateCost", 0, 10_000 ), Int( standing, "mediateGain", 0, 100 ),
            Int( standing, "disputeLoss", 0, 100 ), Int( standing, "tensionStep", 1, limit ), limit, Int( decisions, "maxActions", 1, 4 ),
            (uint)Int( decisions, "salt", 0, int.MaxValue ), Int( decisions, "researchCost", 1, 10_000 ), Int( decisions, "levelBonusPercent", 0, 100 ),
            Int( decisions, "maxLevel", 0, 10 ), Int( decisions, "reserveWeeks", 0, 52 ), charters ) {
            SettleWeeks = CatalogJson.Int( standing, "settleWeeks", 1, 104, 8 ),
            Expansion = expansion,
            Contracts = contracts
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
