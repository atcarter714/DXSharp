namespace FleetBattler;

// One body's food account for one campaign week. Stock moves only through these columns, so at every settlement
// closing = opening + Produced + Delivered + Returned - Consumed - Exported - Overflow, and Shortfall is the demand
// no food was left to meet.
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

// Per-body colony food as structure-of-arrays: stock, consecutive shortage weeks, rationing, the dependants' cohorts
// and the running and last settled weekly ledgers, plus the bounded table of food routes. Data only; ColonyFood
// changes it.
internal sealed class FoodStore {
    // Dependants are kept in this many cohorts, newest first; the oldest joins the workforce as each cohort comes of age.
    internal const int CohortBuckets = 4, RouteLimit = 4;

    internal readonly int[] Stock, Shortage, CohortWeeks;
    internal readonly bool[] Rationing;
    // Whether the last settlement left the colony under a food warning, so a new warning is announced once.
    internal readonly bool[] Warned;
    // CohortBuckets entries per body, at body * CohortBuckets.
    internal readonly int[] Dependants;
    internal readonly FoodLedger[] Week, Last;
    internal readonly FoodRoute[] Routes = new FoodRoute[RouteLimit];
    // Food that left the books in transit, on a freighter that was lost.
    internal int Lost;

    internal FoodStore( int bodies ) {
        Stock = new int[bodies];
        Shortage = new int[bodies];
        CohortWeeks = new int[bodies];
        Rationing = new bool[bodies];
        Warned = new bool[bodies];
        Dependants = new int[bodies * CohortBuckets];
        Week = new FoodLedger[bodies];
        Last = new FoodLedger[bodies];
    }

    internal Span<int> Cohorts( int body ) => Dependants.AsSpan( body * CohortBuckets, CohortBuckets );

    internal int DependantsAt( int body ) {
        int sum = 0;
        foreach ( int count in Cohorts( body ) ) sum += count;
        return sum;
    }
}
