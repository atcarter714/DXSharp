using System.Numerics;

namespace FleetBattler;

// What a ship's guns do this tick: the kind of round, its reach and damage, how long it reloads, and how the shot looks.
internal readonly record struct WeaponProfile( WeaponKind Kind, float Range, int Damage, int Reload, EffectStyle Effect,
    WeaponFamily Family = WeaponFamily.Energy );

// The campaign rules weapons need but don't own: diplomacy, research, crew orders and fleet bookkeeping.
internal interface ICombatRules {
    int Tick { get; }
    bool TrueScale => false;
    // Ship slots in use. Slots past this have never held a ship.
    int SlotsInUse { get; }
    bool IsHostile( int faction, int toward );
    // Whether a ship may pick its own target, as opposed to only firing on the one it was ordered to attack.
    bool CanAutoFire( int ship );
    WeaponProfile Weapon( int ship );
    // A frontier squad lost its last ship.
    void SquadDestroyed( int squad );
}

// Weapons fire and damage. Each tick, every armed ship whose reload is done picks its ordered target or, firing on its
// own, the hostile in range with the least fight left after the damage already headed its way, and adds damage to that
// target's incoming column. Then incoming damage drains shields, armor and hull, in ship
// order, so the result doesn't depend on who fired first. The system reads positions and squads; it writes only the damage
// and weapon columns, the squad store's losses and the effect log.
internal sealed class WeaponSystem( ShipStore ships, SquadStore squads, SpatialGrid grid, EffectLog effects, ICombatRules rules, bool frontier ) {
    private const int ShieldRecharge = 180;

    internal int ShotsFired { get; private set; }
    internal int ShipsLost { get; private set; }
    internal int LastEngagementTick { get; private set; } = -10_000;

    internal bool Alive( int ship ) => (uint)ship < (uint)rules.SlotsInUse && ships.Hull[ship] > 0;
    private int SideOf( int ship ) => squads[ships.SquadOf[ship]].Faction;
    private bool IsArmed( int ship ) => FleetSimulation.IsWarship( squads[ships.SquadOf[ship]].Role );

    internal void NoteEngagement( int tick ) => LastEngagementTick = tick;

    // One combat phase. Recharges frontier shields, then fires and applies damage when there is anyone to shoot at.
    internal void Resolve( bool fire ) {
        int tick = rules.Tick, count = rules.SlotsInUse;
        if ( frontier && tick % 15 == 0 ) {
            for ( int ship = 0; ship < count; ++ship )
                if ( Alive( ship ) && IsArmed( ship ) && tick - ships.LastHit[ship] >= ShieldRecharge )
                    ships.Shield[ship] = (byte)Math.Min( squads[ships.SquadOf[ship]].Design.Shield, ships.Shield[ship] + 2 );
        }
        if ( !fire ) return;
        _inVolley = rules.TrueScale;
        for ( int ship = 0; ship < count; ++ship ) {
            if ( !Alive( ship ) || tick < ships.NextShot[ship] || (tick + ship) % 4 != 0 ) continue;
            if ( frontier && !IsArmed( ship ) ) continue;
            int side = SideOf( ship );
            var weapon = rules.Weapon( ship );
            int preferred = (ships.Orders[ship].Detached ? ships.Orders[ship].Enemy : squads[ships.SquadOf[ship]].Order.Enemy) - 1;
            bool canAutoFire = !frontier || rules.CanAutoFire( ship );
            int target = Alive( preferred ) && rules.IsHostile( side, SideOf( preferred ) ) &&
                RangeSquared( ships.Positions[preferred], ships.Positions[ship] ) <= weapon.Range * weapon.Range
                ? preferred : canAutoFire ? FocusTarget( ship, side, weapon.Range, combatOnly: frontier && side == (int)FactionId.Raiders ) : -1;
            if ( target < 0 ) continue;
            // Kinetic rounds skip the shields; a missile's warhead puts half its damage past them.
            int past = weapon.Family switch { WeaponFamily.Kinetic => weapon.Damage, WeaponFamily.Missile => weapon.Damage / 2, _ => 0 };
            if ( past > 0 ) ships.RailIncoming[target] = (ushort)Math.Min( 512, ships.RailIncoming[target] + past );
            if ( weapon.Damage > past )
                ships.Incoming[target] = (byte)Math.Min( frontier ? 255 : FleetSimulation.HullCapacity, ships.Incoming[target] + weapon.Damage - past );
            ships.NextShot[ship] = tick + weapon.Reload + ship % 9;
            ++ShotsFired;
            LastEngagementTick = tick;
            effects.Add( ships.Positions[ship], ships.Positions[target], tick, side, burst: false, weapon.Effect );
        }
        _inVolley = _sidesSorted = false;

        for ( int ship = 0; ship < count; ++ship ) {
            int damage = ships.Incoming[ship];
            int rail = ships.RailIncoming[ship];
            if ( damage == 0 && rail == 0 ) continue;
            ships.Incoming[ship] = 0;
            ships.RailIncoming[ship] = 0;
            if ( frontier ) {
                ships.LastHit[ship] = tick;
                int shield = Math.Min( ships.Shield[ship], damage );
                ships.Shield[ship] -= (byte)shield;
                damage -= shield;
                // Kinetic damage bypasses shields. Armor absorbs it and what the shields let through before hull.
                damage += rail;
                int armor = Math.Min( ships.Armor[ship], damage );
                ships.Armor[ship] -= (byte)armor;
                damage -= armor;
            }
            ApplyHullDamage( ship, damage );
        }
    }

    internal void ApplyHullDamage( int ship, int damage ) {
        if ( !Alive( ship ) || damage <= 0 ) return;
        ships.Hull[ship] = (byte)Math.Max( 0, ships.Hull[ship] - damage );
        if ( Alive( ship ) ) return;
        int index = ships.SquadOf[ship];
        squads.LoseShip( index );
        ++ShipsLost;
        ref readonly var squad = ref squads[index];
        if ( frontier && squad.Alive == 0 ) rules.SquadDestroyed( index );
        effects.Add( ships.Positions[ship], ships.Positions[ship], rules.Tick, squad.Faction, burst: true, EffectStyle.Pulse );
    }

    // The hostile in range to fire on: the one with the least hull, shield and armor left once this tick's incoming damage
    // lands, nearest first among equals. Gunners hold fire rather than shoot at a ship already doomed this tick, so a
    // squad's volleys finish one ship and move to the next instead of spreading damage or wasting rounds. combatOnly skips
    // unarmed hulls. Searched cell by cell through the spatial grid, like ClosestHostile.
    internal int FocusTarget( int ship, int side, float range, bool combatOnly = false ) {
        if ( rules.TrueScale ) return FocusInSystem( ship, side, range, combatOnly );
        var origin = ships.Positions[ship];
        var cell = grid.Cell( origin );
        int reach = (int)MathF.Ceiling( range / grid.CellSize ) + 1;
        float limit = range * range, best = limit;
        int target = -1, least = int.MaxValue;
        for ( long y = Math.Max( grid.Low, cell.Y - reach ); y <= Math.Min( grid.High, cell.Y + reach ); ++y ) {
            for ( long x = Math.Max( grid.Low, cell.X - reach ); x <= Math.Min( grid.High, cell.X + reach ); ++x ) {
                int other = grid.First( x, y );
                for ( int visited = 0; other >= 0 && visited < 8; ++visited, other = grid.Next( other ) ) {
                    if ( !rules.IsHostile( side, SideOf( other ) ) || combatOnly && !IsArmed( other ) ) continue;
                    float d = WorldPoint.DistanceSquared( origin, ships.Positions[other] );
                    if ( d >= limit ) continue;
                    int left = ships.Hull[other] + (frontier ? ships.Shield[other] + ships.Armor[other] : 0) -
                        ships.Incoming[other] - ships.RailIncoming[other];
                    if ( left <= 0 || left > least || left == least && d >= best ) continue;
                    least = left;
                    best = d;
                    target = other;
                }
            }
        }
        return target;
    }

    private float RangeSquared( WorldPoint a, WorldPoint b ) =>
        rules.TrueScale ? WorldPoint.Delta( a, b ).LengthSquared( ) : WorldPoint.DistanceSquared( a, b );

    // A ship-scale spatial grid is sparse at system scale, so true-scale targeting probes actual ships instead of hundreds
    // of thousands of largely empty cells for a long-range weapon. The first gunner in a volley sorts the living ships by
    // side, and each gunner then probes only the sides hostile to it: in Sol a handful of raiders, not every hull and station.
    private int[] _bySide = [];
    private int[] _sideStart = [];
    private bool _sidesSorted, _inVolley;

    private void SortTargetsBySide( int count ) {
        int sides = 0;
        for ( int ship = 0; ship < count; ++ship )
            if ( Alive( ship ) ) sides = Math.Max( sides, SideOf( ship ) + 1 );
        if ( _sideStart.Length < sides + 1 ) _sideStart = new int[sides + 1];
        else Array.Clear( _sideStart );
        if ( _bySide.Length < count ) _bySide = new int[count];
        for ( int ship = 0; ship < count; ++ship )
            if ( Alive( ship ) ) ++_sideStart[SideOf( ship ) + 1];
        for ( int side = 1; side < _sideStart.Length; ++side ) _sideStart[side] += _sideStart[side - 1];
        Span<int> fill = stackalloc int[_sideStart.Length];
        _sideStart.CopyTo( fill );
        for ( int ship = 0; ship < count; ++ship )
            if ( Alive( ship ) ) _bySide[fill[SideOf( ship )]++] = ship;
        _sidesSorted = true;
    }

    private int FocusInSystem( int ship, int side, float range, bool combatOnly ) {
        var origin = ships.Positions[ship];
        float limit = range * range, best = limit;
        int target = -1, least = int.MaxValue;
        void Probe( int other ) {
            if ( !Alive( other ) || !rules.IsHostile( side, SideOf( other ) ) || combatOnly && !IsArmed( other ) ) return;
            float distance = RangeSquared( origin, ships.Positions[other] );
            if ( distance >= limit ) return;
            int left = ships.Hull[other] + ships.Shield[other] + ships.Armor[other] - ships.Incoming[other] - ships.RailIncoming[other];
            // Least fight left, then nearest, then the lowest slot, so the pick never depends on probing order.
            if ( left <= 0 || left > least || left == least && (distance > best || distance == best && other > target) ) return;
            (target, least, best) = (other, left, distance);
        }
        if ( _inVolley && !_sidesSorted ) SortTargetsBySide( rules.SlotsInUse );
        if ( !_sidesSorted ) {
            for ( int other = 0; other < rules.SlotsInUse; ++other ) Probe( other );
            return target;
        }
        for ( int enemy = 0; enemy + 1 < _sideStart.Length; ++enemy ) {
            if ( !rules.IsHostile( side, enemy ) ) continue;
            for ( int i = _sideStart[enemy]; i < _sideStart[enemy + 1]; ++i ) Probe( _bySide[i] );
        }
        return target;
    }

    // The nearest living hostile within range, searched cell by cell through the spatial grid. combatOnly skips unarmed hulls.
    internal int ClosestHostile( int ship, int side, float range, bool combatOnly = false ) {
        var origin = ships.Positions[ship];
        var cell = grid.Cell( origin );
        int reach = (int)MathF.Ceiling( range / grid.CellSize ) + 1;
        float best = range * range;
        int target = -1;
        for ( long y = Math.Max( grid.Low, cell.Y - reach ); y <= Math.Min( grid.High, cell.Y + reach ); ++y ) {
            for ( long x = Math.Max( grid.Low, cell.X - reach ); x <= Math.Min( grid.High, cell.X + reach ); ++x ) {
                int other = grid.First( x, y );
                for ( int visited = 0; other >= 0 && visited < 8; ++visited, other = grid.Next( other ) ) {
                    if ( !rules.IsHostile( side, SideOf( other ) ) || combatOnly && !IsArmed( other ) ) continue;
                    float d = WorldPoint.DistanceSquared( origin, ships.Positions[other] );
                    if ( d >= best ) continue;
                    best = d;
                    target = other;
                }
            }
        }
        return target;
    }
}
