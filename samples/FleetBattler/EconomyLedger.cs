namespace FleetBattler;

// The colony overview's books: what every world, structure and draw adds to or takes from each stockpile in a week, and
// how the stockpiles have moved over the last half year. Income lines are this week's rates, after the campaign's
// production share, so the lines of a resource add up to the week's net that settles into its store.
internal enum Stockpile : byte { Ore, Energy, Science, Food, Count }

internal enum LedgerSource : byte {
    World, HomeworldGrid, EarthSurplus, Charter, BeltMining, Royalty,
    Structures, Fleet, Research, Construction, Farms, Savings,
    FleetParts, SiteParts, Funding, ReserveMatch, Burn, Rations, Overflow, Settlers
}

// One line of the books: a source, the world and structure it belongs to where it has one, how many structures it counts,
// and its weekly amount, positive for income.
internal readonly record struct LedgerLine( LedgerSource Source, int Body, PlanetFacility? Facility, int Count, decimal Amount );

// The stockpiles at each of the last weeks' settlements, oldest first, and how much each moved over its week.
internal sealed class EconomyHistory {
    internal const int Weeks = 26;
    private const int Kinds = (int)Stockpile.Count;
    private readonly int[] _stock = new int[Kinds * Weeks], _net = new int[Kinds * Weeks], _last = new int[Kinds];
    private int _head;

    internal int Count { get; private set; }

    internal void Record( ReadOnlySpan<int> stock ) {
        for ( int kind = 0; kind < Kinds; ++kind ) {
            _stock[kind * Weeks + _head] = stock[kind];
            _net[kind * Weeks + _head] = Count == 0 ? 0 : stock[kind] - _last[kind];
            _last[kind] = stock[kind];
        }
        _head = (_head + 1) % Weeks;
        Count = Math.Min( Weeks, Count + 1 );
    }

    // Week i of the recorded ones, 0 the oldest.
    internal int Stock( Stockpile kind, int week ) => _stock[(int)kind * Weeks + Slot( week )];
    internal int Net( Stockpile kind, int week ) => _net[(int)kind * Weeks + Slot( week )];
    private int Slot( int week ) => (_head - Count + week + Weeks) % Weeks;
}

internal sealed partial class FleetSimulation {
    internal const int LedgerLimit = 96;
    internal EconomyHistory History { get; } = new();
    // Ore the system's prospectors brought in from the belt at the last settlement.
    private int _lastBeltOre;

    private void RecordHistory( ) {
        Span<int> stock = stackalloc int[(int)Stockpile.Count];
        for ( int kind = 0; kind < stock.Length; ++kind ) stock[kind] = StockOf( (Stockpile)kind );
        History.Record( stock );
    }

    internal int StockOf( Stockpile kind ) => kind switch {
        Stockpile.Ore => Ore, Stockpile.Energy => Energy, Stockpile.Science => Science, Stockpile.Food => FoodHeld, _ => 0
    };

    internal int CapacityOf( Stockpile kind ) {
        switch ( kind ) {
            case Stockpile.Ore: return ResourceCapacity.Ore;
            case Stockpile.Energy: return ResourceCapacity.Energy;
            case Stockpile.Science: return ResourceCapacity.Science;
            case Stockpile.Food:
                int capacity = 0;
                for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
                    if ( FoodAccount( body ) ) capacity += FoodCapacity( body );
                return capacity;
            default: return 0;
        }
    }

    // How a week's science is spent on the running project, in the order the weekly settlement spends it: the project's
    // funding from new science, reserves matching it, then a share of what is left over burned into the work.
    private readonly record struct ScienceUse( int Applied, int Matched, int Burn, int BurnFromIncome );

    private static ScienceUse SplitScience( int science, int store, int needed, int work ) {
        int applied = Math.Min( science, needed );
        int matched = Math.Min( store, Math.Min( applied * Economy.ReserveMatchPercent / 100, needed - applied ) );
        int left = science - applied;
        store -= matched;
        int spare = store + left - (needed - applied - matched);
        int burn = work > 0 ? Math.Min( Math.Max( 0, spare ) * Economy.BurnPercent / 100, work / Math.Max( 1, Economy.BurnWork ) ) : 0;
        return new( applied, matched, burn, Math.Min( burn, left ) );
    }

    // Fills lines with one stockpile's weekly books, income first, and returns how many there are.
    internal int Ledger( Stockpile kind, Span<LedgerLine> lines ) {
        var books = new LedgerWriter( lines );
        if ( !Frontier ) return 0;
        switch ( kind ) {
            case Stockpile.Ore: OreBooks( ref books ); break;
            case Stockpile.Energy: EnergyBooks( ref books ); break;
            case Stockpile.Science: ScienceBooks( ref books ); break;
            case Stockpile.Food: FoodBooks( ref books ); break;
        }
        // A store already full, or filling past its cap this week, throws the excess away.
        if ( kind != Stockpile.Food ) {
            decimal net = 0;
            for ( int i = 0; i < books.Count; ++i ) net += lines[i].Amount;
            decimal excess = StockOf( kind ) + net - CapacityOf( kind );
            if ( net > 0 && excess > 0 ) books.Add( LedgerSource.Overflow, 0, null, 0, -Math.Min( excess, net ) );
        }
        return books.Count;
    }

    private ref struct LedgerWriter( Span<LedgerLine> lines ) {
        private readonly Span<LedgerLine> _lines = lines;
        internal int Count;
        internal void Add( LedgerSource source, int body, PlanetFacility? facility, int structures, decimal amount ) {
            if ( amount != 0 && Count < _lines.Length ) _lines[Count++] = new( source, body, facility, structures, amount );
        }
    }

    private void OreBooks( ref LedgerWriter books ) {
        int gross = 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            int yield = ExtractionIncome( body, Tick );
            if ( yield == 0 ) continue;
            gross += yield;
            bool rig = SiteActive( body, PlanetFacility.Mine );
            books.Add( LedgerSource.World, body, rig ? PlanetFacility.Mine : PlanetFacility.Skimmer, 1, ProductionRate( yield ) );
        }
        books.Add( LedgerSource.BeltMining, 0, null, 0, ProductionRate( _lastBeltOre ) );
        books.Add( LedgerSource.Royalty, 0, null, 0, -ProductionRate( gross - AfterRoyalty( gross ) ) );
        int fleet = FrontierProgression ? NavalUsed * Economy.OreFleetUpkeep : 0;
        books.Add( LedgerSource.FleetParts, 0, null, NavalUsed, -ProductionRate( fleet ) );
        books.Add( LedgerSource.SiteParts, 0, null, 0, -ProductionRate( OreUpkeep - fleet ) );
    }

    private void EnergyBooks( ref LedgerWriter books ) {
        if ( Established )
            books.Add( LedgerSource.HomeworldGrid, Homeworld, null, 0, ProductionRate( FrontierProgression ? HomeworldGrid : EarthOutput ) );
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            int solar = SiteRemaining( body, PlanetFacility.Solar ) == 0 ? SiteOutput( body, PlanetFacility.Solar ) : 0;
            int soletta = SiteRemaining( body, PlanetFacility.Soletta ) == 0 ? SiteOutput( body, PlanetFacility.Soletta ) : 0;
            if ( solar + soletta > 0 )
                books.Add( LedgerSource.World, body, solar > 0 ? PlanetFacility.Solar : PlanetFacility.Soletta, 1, ProductionRate( SolarYield( solar + soletta, body ) ) );
            int reactor = ReactorOutput( body );
            if ( reactor > 0 ) books.Add( LedgerSource.World, body, PlanetFacility.SurfaceReactor, 1, ProductionRate( reactor ) );
        }
        if ( CharterEconomy == EconomicCharter.Power ) books.Add( LedgerSource.Charter, 0, null, 0, ProductionRate( 1 ) );
        int listed = 0;
        if ( FrontierProgression ) {
            var table = Economy;
            foreach ( var facility in Facilities ) {
                int upkeep = StructureUpkeep( facility ), draw = 0, online = 0;
                if ( upkeep == 0 ) continue;
                for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                    if ( !SiteActive( body, facility ) ) continue;
                    ++online;
                    draw += upkeep + SiteUpgradeLevel( body, facility ) * table.UpgradeUpkeep;
                }
                listed += draw;
                books.Add( LedgerSource.Structures, 0, facility, online, -ProductionRate( draw ) );
            }
            for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
                int settlers = ColonyPower( body );
                if ( settlers == 0 ) continue;
                listed += settlers;
                books.Add( LedgerSource.Settlers, body, null, _population[body], -ProductionRate( settlers ) );
            }
            int fleet = NavalUsed * table.FleetUpkeep;
            listed += fleet + ResearchDraw + ConstructionDraw;
            books.Add( LedgerSource.Fleet, 0, null, NavalUsed, -ProductionRate( fleet ) );
            books.Add( LedgerSource.Research, 0, null, 0, -ProductionRate( ResearchDraw ) );
            books.Add( LedgerSource.Construction, 0, null, 0, -ProductionRate( ConstructionDraw ) );
        } else {
            int fleet = (NavalUsed + 1) / 2, upkeep = EnergyUpkeep;
            listed += fleet;
            books.Add( LedgerSource.Fleet, 0, null, NavalUsed, -ProductionRate( fleet ) );
            books.Add( LedgerSource.Structures, 0, null, 0, -ProductionRate( Math.Max( 0, upkeep - fleet - FarmEnergy( ) ) ) );
            listed += Math.Max( 0, upkeep - fleet - FarmEnergy( ) );
        }
        int farms = FarmEnergy( );
        listed += farms;
        books.Add( LedgerSource.Farms, 0, null, 0, -ProductionRate( farms ) );
        // Logistics research, the faction's own upkeep terms and a grid that cannot draw below nothing.
        books.Add( LedgerSource.Savings, 0, null, 0, ProductionRate( listed - EnergyUpkeep ) );
    }

    private void ScienceBooks( ref LedgerWriter books ) {
        int income = 0;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in (ReadOnlySpan<PlanetFacility>)[PlanetFacility.Lab, PlanetFacility.Observatory] ) {
                if ( !SiteActive( body, facility ) ) continue;
                int output = SiteOutput( body, facility );
                income += output;
                books.Add( LedgerSource.World, body, facility, 1, ProductionRate( output ) );
            }
        if ( PlayerFaction.ResearchSystem is not { ResearchSuppliedByLabs: true } lab ) return;
        var use = SplitScience( (int)ProductionRate( income ), Science, lab.ResearchScienceRequired - lab._researchScience, lab._researchWork );
        books.Add( LedgerSource.Funding, 0, null, 0, -use.Applied );
        books.Add( LedgerSource.ReserveMatch, 0, null, 0, -use.Matched );
        books.Add( LedgerSource.Burn, 0, null, 0, -use.Burn );
    }

    private void FoodBooks( ref LedgerWriter books ) {
        if ( !FoodActive ) return;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( !FoodAccount( body ) ) continue;
            int grown = FoodProduction( body ), eaten = FoodDemand( body );
            books.Add( HomeworldExports( body ) ? LedgerSource.EarthSurplus : LedgerSource.World, body, null, 0, grown );
            books.Add( LedgerSource.Rations, body, null, _population[body], -eaten );
        }
    }
}
