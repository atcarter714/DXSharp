namespace FleetBattler;

// Weekly production, consumption and freight for one body. Scenario setup, market trades and founding provisions
// adjust stock separately. Shortfall records demand that the available stock could not meet.
internal record struct FoodLedger( int Produced, int Delivered, int Returned, int Consumed, int Exported, int Overflow, int Shortfall, int Demand );

// Where a food route's freighter is in its loop. Loading waits at the origin for food; Outbound and Inbound are the
// two legs; Held means the player gave the freighter another order, so it keeps its cargo until the route is set again;
// Returning brings cargo home after a cancel, and the route ends when it is unloaded.
internal enum RouteLeg : byte { None, Loading, Outbound, Inbound, Held, Returning }

// A player food route: one freighter squad carrying food from Origin to Destination and back. Aboard is food in its
// holds, already taken from the origin's stock and not yet credited anywhere; Ships is how many hulls carried it, so a
// lost hull loses its share exactly once.
internal record struct FoodRoute( int Squad, int Origin, int Destination, int Aboard, int Ships, RouteLeg Leg, int Delivered, int Trips ) {
    internal readonly bool Active => Leg != RouteLeg.None;
}

// Owns colony food, the weekly ledgers, and cargo in transit. The campaign supplies production, demand and storage
// limits and chooses when to dispatch each route.
internal sealed class FoodStore {
    // Dependants are kept in this many cohorts, newest first; the oldest joins the workforce as each cohort comes of age.
    internal const int CohortBuckets = 4, RouteLimit = 4;

    readonly int[] _stock;
    readonly FoodLedger[] _week, _last;
    internal readonly int[] Shortage, CohortWeeks;
    internal readonly bool[] Rationing;
    // Whether the last settlement left the colony under a food warning, so a new warning is announced once.
    internal readonly bool[] Warned;
    // CohortBuckets entries per body, at body * CohortBuckets.
    internal readonly int[] Dependants;
    internal readonly FoodRoute[] Routes = new FoodRoute[RouteLimit];
    // Food that left the books in transit, on a freighter that was lost.
    internal int Lost { get; private set; }

    internal FoodStore( int bodies ) {
        _stock = new int[bodies];
        Shortage = new int[bodies];
        CohortWeeks = new int[bodies];
        Rationing = new bool[bodies];
        Warned = new bool[bodies];
        Dependants = new int[bodies * CohortBuckets];
        _week = new FoodLedger[bodies];
        _last = new FoodLedger[bodies];
    }

    internal int StockAt( int body ) => _stock[body];
    internal FoodLedger LastWeek( int body ) => _last[body];
    internal int FreeSpace( int body, int capacity ) => Math.Max( 0, capacity - _stock[body] );

    internal void InitializeStock( int body, int amount ) => _stock[body] = amount;

    // Callers validate trades and founding provisions against their own budgets before settling.
    internal void AdjustStock( int body, int change ) {
        int stock = checked(_stock[body] + change);
        if ( stock < 0 ) throw new InvalidOperationException( "Food debit exceeds colony stock." );
        _stock[body] = stock;
    }

    internal void SettleWeek( int body, int demand, int production, int capacity ) {
        int stock = _stock[body] + production;
        int consumed = Math.Min( stock, demand );
        int overflow = Math.Max( 0, stock - consumed - capacity );
        var closed = _week[body] with {
            Produced = production, Consumed = consumed, Overflow = _week[body].Overflow + overflow, Demand = demand, Shortfall = demand - consumed
        };
        _stock[body] = stock - consumed - overflow;
        _last[body] = closed;
        _week[body] = default;
        Shortage[body] = closed.Shortfall > 0 ? Shortage[body] + 1 : 0;
    }

    internal void LoadCargo( ref FoodRoute route, int cargoCapacity, int reserve ) {
        int surplus = Math.Max( 0, _stock[route.Origin] - reserve );
        int amount = Math.Min( cargoCapacity - route.Aboard, surplus );
        if ( amount <= 0 ) return;
        _stock[route.Origin] -= amount;
        _week[route.Origin].Exported += amount;
        route.Aboard += amount;
    }

    internal void DeliverCargo( ref FoodRoute route, int capacity ) {
        int amount = UnloadCargo( ref route, route.Destination, capacity );
        _week[route.Destination].Delivered += amount;
        route.Delivered += amount;
        ++route.Trips;
    }

    internal void ReturnCargo( ref FoodRoute route, int capacity, bool settleWeek = false ) {
        ref var ledger = ref _week[route.Origin];
        ledger.Returned += UnloadCargo( ref route, route.Origin, capacity );
        if ( !settleWeek || route.Leg != RouteLeg.Returning ) return;
        // A canceled route clears the hold in port by the next weekly settlement.
        ledger.Returned += route.Aboard;
        ledger.Overflow += route.Aboard;
        route.Aboard = 0;
    }

    int UnloadCargo( ref FoodRoute route, int body, int capacity ) {
        int amount = Math.Min( route.Aboard, FreeSpace( body, capacity ) );
        _stock[body] += amount;
        route.Aboard -= amount;
        return amount;
    }

    internal void AdjustCargoForFleetSize( ref FoodRoute route, int ships ) {
        if ( ships < route.Ships ) {
            int kept = route.Aboard * ships / route.Ships;
            Lost += route.Aboard - kept;
            route.Aboard = kept;
        }
        route.Ships = ships;
    }

    internal void LoseRoute( ref FoodRoute route ) {
        Lost += route.Aboard;
        route = default;
    }

    internal Span<int> Cohorts( int body ) => Dependants.AsSpan( body * CohortBuckets, CohortBuckets );

    internal int DependantsAt( int body ) {
        int sum = 0;
        foreach ( int count in Cohorts( body ) ) sum += count;
        return sum;
    }
}
