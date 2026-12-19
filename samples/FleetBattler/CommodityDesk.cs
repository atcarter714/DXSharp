namespace FleetBattler;

// Earth's commodity desk: a programme caught short can sell one stockpile for another at a loss. Each lot bought makes the
// next one of the same resource dearer, and the price eases back week by week, so the desk gets a grid out of a
// brownout or a yard out of an ore hole but never stands in for production. Prices are in economy.json's commodity-desk row.
internal sealed partial class FleetSimulation {
    private readonly int[] _deskPressure = new int[(int)Stockpile.Count];
    private readonly int[] _deskSupply = new int[(int)Stockpile.Count];
    internal int DeskTrades { get; private set; }

    // How much dearer the desk has made a resource, in percent, from what was bought lately.
    internal int DeskPressure( Stockpile buy ) => _deskPressure[(int)buy];

    internal static bool DeskBuys( Stockpile kind ) => kind is Stockpile.Ore or Stockpile.Energy or Stockpile.Food;

    // What one lot of sell buys of buy right now.
    internal int DeskYield( Stockpile sell, Stockpile buy ) {
        var desk = Economy.Desk;
        if ( sell == buy || !DeskBuys( buy ) || (uint)sell >= (uint)Stockpile.Count ) return 0;
        long value = (long)desk.Lot * desk.Worth[(int)sell] * desk.Percent * 100;
        long price = (long)desk.Worth[(int)buy] * (100 + _deskPressure[(int)buy]) * (100 + _deskSupply[(int)sell]);
        return (int)(value / price);
    }

    // Why the desk won't make this trade now, or null when it will.
    internal string? DeskBlock( Stockpile sell, Stockpile buy ) {
        if ( !FrontierProgression || !Established ) return "NO DESK IN THIS SYSTEM";
        if ( sell == buy || !DeskBuys( buy ) || (uint)sell >= (uint)Stockpile.Count ) return "NOT TRADED";
        if ( (sell == Stockpile.Food || buy == Stockpile.Food) && !(FoodActive && FoodAccount( Homeworld )) ) return "NO FOOD MARKET";
        int lot = Economy.Desk.Lot;
        if ( DeskHeld( sell ) < lot ) return $"NEED {lot} {DeskName( sell )}";
        int yield = DeskYield( sell, buy );
        if ( yield <= 0 ) return "NO BUYERS AT THIS PRICE";
        if ( DeskRoom( buy ) < yield ) return $"{DeskName( buy )} STORES FULL";
        return null;
    }

    // Sells one lot of sell for buy.
    internal bool DeskTrade( Stockpile sell, Stockpile buy ) {
        if ( DeskBlock( sell, buy ) is not null ) return false;
        int yield = DeskYield( sell, buy );
        Adjust( sell, -Economy.Desk.Lot );
        Adjust( buy, yield );
        _deskPressure[(int)buy] = Math.Min( 1000, _deskPressure[(int)buy] + Economy.Desk.Pressure );
        _deskSupply[(int)sell] = Math.Min( 1000, _deskSupply[(int)sell] + Economy.Desk.Pressure * 2 );
        ++DeskTrades;
        return true;
    }

    // Each week the desk's prices ease back toward its base.
    private void SettleDesk( ) {
        int recovery = Economy.Desk.Recovery;
        for ( int kind = 0; kind < _deskPressure.Length; ++kind ) {
            _deskPressure[kind] = Math.Max( 0, _deskPressure[kind] - recovery );
            _deskSupply[kind] = Math.Max( 0, _deskSupply[kind] - recovery * 2 );
        }
    }

    // The desk deals in Earth's own stores; food comes from and goes to Earth's export store.
    private int DeskHeld( Stockpile kind ) => kind == Stockpile.Food ? _food.StockAt( Homeworld ) : StockOf( kind );

    private int DeskRoom( Stockpile kind ) => kind == Stockpile.Food
        ? _food.FreeSpace( Homeworld, FoodCapacity( Homeworld ) ) : CapacityOf( kind ) - StockOf( kind );

    private void Adjust( Stockpile kind, int change ) {
        switch ( kind ) {
            case Stockpile.Ore: Ore += change; break;
            case Stockpile.Energy: Energy += change; break;
            case Stockpile.Science: Science += change; break;
            case Stockpile.Food: _food.AdjustStock( Homeworld, change ); break;
        }
    }

    internal static string DeskName( Stockpile kind ) => kind switch {
        Stockpile.Ore => "ORE", Stockpile.Energy => "ENERGY", Stockpile.Science => "SCIENCE", _ => "FOOD"
    };
}
