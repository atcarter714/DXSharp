namespace FleetBattler;

// What an organization did with one of its weekly decisions.
internal enum OrganizationAction : byte { None, Idle, Trade, Press, Research, Expand }

// The belt organizations' books as structure-of-arrays, indexed by organization (OrganizationTable.Members order) and,
// for stores, by organization * CommodityCount + commodity. Each organization's food, ore, energy and science are its
// own: nothing here is shared with the player's faction. Data only; Organizations changes it.
internal sealed class OrganizationStore {
    internal const int Count = 2;

    internal readonly int[] Stock = new int[Count * OrganizationTable.CommodityCount];
    internal readonly int[] Energy = new int[Count], Science = new int[Count], Level = new int[Count];
    // Consecutive weeks an organization could not feed its people from its own store.
    internal readonly int[] Hungry = new int[Count];
    // The player's standing with each organization, 0 to 100, and whether they have signed a trade pact.
    internal readonly int[] Standing = new int[Count];
    internal readonly bool[] Pact = new bool[Count];
    // Each organization's decisions last week, MaxActions slots each.
    internal readonly OrganizationAction[] Last = new OrganizationAction[Count * 4];
    // The exchange price of each commodity as a percent of its base.
    internal readonly int[] PricePercent = new int[OrganizationTable.CommodityCount];
    // Tension over the contested claim, the weeks an open dispute has run (zero when none is open), and the
    // organization the claim was awarded to, or -1 while it is unsettled.
    internal int Tension, Dispute, ClaimOwner = -1;
    // Trades counts the player's lots; Exchanges the trades the organizations made with each other.
    internal int Week, Decisions, Trades, Exchanges, Disputes, Settlements, Seized;
    // The bodies each organization holds as outposts, a bit per body; the claim ship each has out (-1 for none), and the
    // weeks Sol's warships have held each outpost body in a row.
    internal ulong LicensedOutposts;
    internal readonly ulong[] Outposts = new ulong[Count];
    internal readonly int[] ClaimShip = [-1, -1];
    internal readonly int[] Siege = new int[64];
    // Claim ships sent, outposts founded, ships Sol turned back, outposts bought out and outposts taken.
    internal int ClaimsSent, Founded, Rebuffed, BoughtOut, Taken;
    internal bool Open;
    // The contracts each organization has open with Sol, one slot per kind (OrganizationStore.ContractSlot), the serial
    // that names the next one, and the contracts Sol took, finished and let lapse.
    internal readonly OrganizationContract[] Contracts = new OrganizationContract[Count * 3];
    internal int ContractSerial, ContractsTaken, ContractsPaid, ContractsLapsed;

    internal static int ContractSlot( int org, ContractKind kind ) => org * 3 + (int)kind - 1;
}

internal enum ContractKind : byte { None, Surplus, Shortfall, Bounty }

// One open contract: what the organization sells or wants (Units of Commodity, or a survey of Body), the energy it changes
// hands for, the standing it earns, the tick it lapses at, and its serial. A surplus lot's units and a request's or
// bounty's energy leave the organization's books while it stands, so nothing is spent twice, and go back if it lapses.
// A bounty is Accepted once Sol takes the job; it pays when the survey is done.
internal record struct OrganizationContract( ContractKind Kind, Commodity Commodity, int Units, int Energy, int Standing, int Body,
    int Expires, int Serial, bool Accepted = false );
