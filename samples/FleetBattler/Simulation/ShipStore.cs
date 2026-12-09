using System.Numerics;

namespace FleetBattler;

// Per-ship data as structure-of-arrays: one array per field, all indexed by ship slot. A squad owns a contiguous run of
// slots. Navigation writes the motion columns, combat writes the damage and weapon columns, and everything else reads them.
// The store holds data only; the rules that change it live in the simulation's systems.
internal sealed class ShipStore {
    // Motion. The previous columns hold last tick's values so frames can interpolate between ticks.
    internal readonly WorldPoint[] Positions, PreviousPositions;
    internal readonly Vector2[] Velocities, Headings, PreviousHeadings;
    // Each ship's slot in its squad's formation, relative to the squad anchor.
    internal readonly Vector2[] Offsets;
    internal readonly float[] Thrust;
    // How fast each ship is turning, in radians a second, so a campaign hull eases into and out of turns.
    internal readonly float[] Spins;
    // A ship's own order when it leaves formation (detached, rejoining, servicing).
    internal readonly FleetSimulation.Order[] Orders;
    internal readonly int[] SquadOf;
    // Bumped when a slot is reused, so a stale reference to an old ship can be detected.
    internal readonly int[] Generation;

    // Damage and weapons.
    internal readonly byte[] Hull, Shield, Armor, Incoming;
    internal readonly ushort[] RailIncoming;
    internal readonly int[] LastHit, NextShot;
    // Designs waiting to be fitted at a yard. Empty outside the frontier campaign.
    internal readonly ShipDesign[] RefitDesigns;

    internal ShipStore( int capacity, bool refits ) {
        Positions = new WorldPoint[capacity];
        PreviousPositions = new WorldPoint[capacity];
        Velocities = new Vector2[capacity];
        Headings = new Vector2[capacity];
        PreviousHeadings = new Vector2[capacity];
        Offsets = new Vector2[capacity];
        Thrust = new float[capacity];
        Spins = new float[capacity];
        Orders = new FleetSimulation.Order[capacity];
        SquadOf = new int[capacity];
        Generation = new int[capacity];
        Hull = new byte[capacity];
        Shield = new byte[capacity];
        Armor = new byte[capacity];
        Incoming = new byte[capacity];
        RailIncoming = new ushort[capacity];
        LastHit = new int[capacity];
        NextShot = new int[capacity];
        RefitDesigns = refits ? new ShipDesign[capacity] : [];
    }

    internal int Capacity => Positions.Length;
}
