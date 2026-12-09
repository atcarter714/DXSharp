namespace FleetBattler;

// Every squad, alive or retired, plus how many living ships each faction has. A squad owns a contiguous run of ship slots
// in ShipStore. A retired squad (no ships left) keeps its slots so a new squad of the same size can reuse them.
// Ships only enter through Place and only leave through LoseShip, so the faction totals always match the squads.
internal sealed class SquadStore {
    private readonly FleetSimulation.Squad[] _items;
    private readonly int[] _factionShips = new int[(int)FactionId.Count];

    internal SquadStore( int capacity ) => _items = new FleetSimulation.Squad[capacity];

    internal int Count { get; private set; }
    internal int Capacity => _items.Length;
    internal ref FleetSimulation.Squad this[ int index ] => ref _items[index];

    // Living ships in a faction across all its squads.
    internal int ShipsOf( int faction ) => _factionShips[faction];

    // Writes a new squad into a slot: the next free one appends, a retired one is reused.
    internal void Place( int index, in FleetSimulation.Squad squad ) {
        _items[index] = squad;
        if ( index == Count ) ++Count;
        _factionShips[squad.Faction] += squad.Alive;
    }

    // One of the squad's ships was destroyed or left the system. The caller clears the ship's own hull.
    internal void LoseShip( int index ) {
        ref var squad = ref _items[index];
        --squad.Alive;
        --_factionShips[squad.Faction];
    }
}
