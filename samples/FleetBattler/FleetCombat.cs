using System.Numerics;
using System.Runtime.InteropServices;

namespace FleetBattler;

[StructLayout( LayoutKind.Sequential )]
internal readonly record struct BattleEffect( Vector4 Segment, Vector4 Style );

internal sealed partial class FleetSimulation : ICombatRules {
    internal const int HullCapacity = 72, EffectCapacity = 512;
    private readonly bool _battle;
    private readonly EffectLog _effects = new( EffectCapacity );
    private readonly WeaponSystem _weapons;

    internal int ActiveCount => CyanCount + AmberCount + MerchantCount;
    internal int CyanCount => _squads.ShipsOf( 0 );
    internal int AmberCount => _squads.ShipsOf( (int)FactionId.Raiders ) + _squads.ShipsOf( (int)FactionId.Rival ) + _squads.ShipsOf( (int)FactionId.Veyran );
    internal int MerchantCount => _squads.ShipsOf( (int)FactionId.Merchants ) + _squads.ShipsOf( (int)FactionId.Compact ) +
        _squads.ShipsOf( (int)FactionId.Consortium ) + _squads.ShipsOf( (int)FactionId.Asteri );
    internal int FactionCount( FactionId faction ) => _squads.ShipsOf( (int)faction );
    internal FactionId FactionOf( int ship ) => (FactionId)SideOf( ship );
    internal bool IsHostile( int from, int toward ) => Relationship( (FactionId)from, (FactionId)toward ) == Disposition.Hostile;
    internal int ShotsFired => _weapons.ShotsFired;
    internal int ShipsLost => _weapons.ShipsLost;
    internal int LastEngagementTick => _weapons.LastEngagementTick;
    internal bool InBattle => Tick - LastEngagementTick < 150;
    internal bool MusicContact() {
        if ( !Frontier ) return Contested || InBattle;
        if ( BlockadedSites > 0 ) return true;
        if ( !CanSeeContacts || CyanCount == 0 || AmberCount == 0 ) return false;
        const float contactRadius = 58;
        for ( int hostile = 0; hostile < Count; ++hostile ) {
            if ( !Alive( hostile ) || !IsHostile( (int)FactionId.Sol, SideOf( hostile ) ) ) continue;
            for ( int ship = 0; ship < Count; ++ship )
                if ( Alive( ship ) && SideOf( ship ) == 0 && WorldPoint.DistanceSquared( _ships.Positions[ship], _ships.Positions[hostile] ) < contactRadius * contactRadius )
                    return true;
        }
        return false;
    }
    internal bool Won => Frontier ? _secured : WingsBuilt == WingGoal || AmberCount == 0 && CyanCount > 0;
    internal bool Lost => !Frontier && CyanCount == 0 && !Won;

    internal bool Alive( int ship ) => (uint)ship < (uint)Count && _ships.Hull[ship] > 0;
    internal int SquadronOf( int ship ) => _ships.SquadOf[ship];
    internal int SideOf( int ship ) => _squads[_ships.SquadOf[ship]].Faction;
    internal int Hull( int ship ) => _ships.Hull[ship];
    internal int Shield( int ship ) => _ships.Shield[ship];
    internal int Armor( int ship ) => _ships.Armor[ship];

    internal bool Attack( FleetSelection selection, int target ) {
        if ( Frontier && !IsWarship( Role( selection.Squad ) ) ) return false;
        if ( !Alive( target ) || !IsHostile( _squads[selection.Squad].Faction, SideOf( target ) ) ) return false;
        SetOrder( selection, new Order {
            Enemy = target + 1, Target = _ships.Positions[target], Detached = selection.IsShip
        } );
        return true;
    }

    private WorldPoint InterceptPoint( WorldPoint from, WorldPoint target, Vector2 velocity, float speed, float standOff ) {
        float seconds = Math.Clamp( (WorldPoint.Distance( from, target ) - standOff) / speed, 0, 1.5f );
        var forecast = target + velocity * seconds;
        var delta = forecast - from;
        return delta.LengthSquared( ) > standOff * standOff ? forecast - Vector2.Normalize( delta ) * standOff : from;
    }

    private WorldPoint Chase( ref Order order, WorldPoint from, int squad, out Vector2 facing ) {
        int faction = _squads[squad].Faction;
        int target = order.Enemy - 1;
        if ( !Alive( target ) || !IsHostile( faction, SideOf( target ) ) ) {
            int targetSquad = _ships.SquadOf[target];
            var unit = _squads[targetSquad];
            target = -1;
            for ( int i = unit.First; i < unit.First + unit.Count; ++i ) {
                if ( !Alive( i ) || !IsHostile( faction, SideOf( i ) ) ) continue;
                target = i;
                break;
            }
            order.Enemy = target + 1;
            if ( target < 0 ) {
                order.Target = from;
                facing = Vector2.UnitX;
                return from;
            }
        }
        Vector2 delta = _ships.Positions[target] - from;
        float distance = delta.Length( );
        facing = distance > 0.01f ? delta / distance : Vector2.UnitX;
        float standOff = faction == 0 && WeaponUpgrade ? 12 : 10;
        order.Target = Frontier ? InterceptPoint( from, _ships.Positions[target], _ships.Velocities[target], Flight( squad ).Cruise, standOff )
            : _ships.Positions[target] - facing * standOff;
        return order.Target;
    }

    private void UpdateRival( ) {
        if ( !_rivalPatrol || Tick < 240 || (Tick - 240) % 90 != 0 || CyanCount == 0 ) return;
        int reserves = Tick >= 1_140 ? 3 : Tick >= 600 ? 2 : 1;
        int dispatched = 0;
        for ( int i = _amberFirst; i < 2 * SquadsPerFaction && i < SquadCount && dispatched < reserves; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Faction != 1 || squad.Alive == 0 ) continue;
            ++dispatched;
            int target = -1;
            float nearest = MathF.Pow( SiteRadius + 20, 2 );
            for ( int enemy = 0; enemy < Count; ++enemy ) {
                if ( !Alive( enemy ) || SideOf( enemy ) != 0 ) continue;
                float threat = WorldPoint.DistanceSquared( _ships.Positions[enemy], Site );
                if ( threat >= nearest ) continue;
                nearest = threat;
                target = enemy;
            }
            if ( _battle && target >= 0 ) {
                if ( squad.Order.Enemy != target + 1 ) Attack( new( i ), target );
            } else if ( squad.Order.Enemy != 0 || squad.Order.Target != Site ) Move( i, Site );
        }

        for ( int i = _amberFirst; i < SquadCount; ++i ) {
            ref var squad = ref _squads[i];
            if ( squad.Faction != 1 || squad.Alive == 0 || squad.Order.Enemy != 0 || squad.Order.Target == Site ) continue;
            float direction = ((Tick / 360 + i) & 1) == 0 ? -1 : 1;
            Move( i, squad.Home + new Vector2( -5, direction * 6 ) );
        }
    }

    // The combat phase of Step. Weapons only fire while both sides have ships; frontier shields recharge regardless.
    private void ResolveVolley( ) {
        if ( _battle && CyanCount > 0 ) _weapons.Resolve( fire: AmberCount > 0 );
    }

    internal void ApplyHullDamage( int ship, int damage ) => _weapons.ApplyHullDamage( ship, damage );

    // The weapon each ship carries this tick, with the player's research bonuses folded in.
    private WeaponProfile Weapon( int ship ) {
        int side = SideOf( ship );
        if ( !Frontier ) {
            bool upgraded = side == 0 && WeaponUpgrade;
            return new( WeaponKind.Pulse, upgraded ? 19 : 16, side == 0 ? upgraded ? 17 : 13 : 11, 38, EffectStyle.Pulse );
        }
        var design = Loadout( ship );
        float range = design.Range + (side == 0 ? FireControlRange : 0);
        int damage = design.Damage + (side == 0 ? FireControlDamage : 0) + (Math.Max( 0, NavalWeight( Role( SquadronOf( ship ) ) ) - 1 ) * 7);
        var effect = design.ShotEffect;
        if ( side == (int)FactionId.Sol && effect == EffectStyle.Pulse && PlayerFaction.PulseEffect is { } researched ) effect = researched;
        return new( design.Weapon, range, damage, design.Reload, effect );
    }

    int ICombatRules.Tick => Tick;
    int ICombatRules.SlotsInUse => Count;
    bool ICombatRules.IsHostile( int faction, int toward ) => IsHostile( faction, toward );
    bool ICombatRules.CanAutoFire( int ship ) => _squads[SquadronOf( ship )].Stance != FleetStance.Passive &&
        EffectiveOrder( new( SquadronOf( ship ), ship ) ).Service == ServiceOrder.None;
    WeaponProfile ICombatRules.Weapon( int ship ) => Weapon( ship );
    void ICombatRules.SquadDestroyed( int squad ) => ReleaseFleetName( squad );

    private void ClearRetiredOrders( int squad, int first, int count ) {
        RefreshSurveys( );
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities )
                if ( SiteWorker( body, facility )?.Squad == squad ) CancelSite( body, facility );
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var unit = ref _squads[i];
            if ( !Targets( unit.Order ) ) continue;
            // A player's squad goes back into orbit, as it does when Chase finds the target gone (see ResumeOrbit).
            if ( Frontier && unit.Faction == 0 && unit.Alive > 0 ) unit.Order = ResumeOrbit( new( i ), unit.Center );
            else ClearTarget( ref unit.Order, unit.Center );
        }
        for ( int ship = 0; ship < Count; ++ship )
            if ( Targets( _ships.Orders[ship] ) ) ClearTarget( ref _ships.Orders[ship], _ships.Positions[ship] );

        bool Targets( in Order order ) => (uint)(order.Enemy - 1 - first) < (uint)count;

        static void ClearTarget( ref Order order, WorldPoint position ) {
            order.Enemy = 0;
            order.Target = position;
        }
    }

    private int ClosestHostile( int ship, int side, float range, bool combatOnly = false ) =>
        _weapons.ClosestHostile( ship, side, range, combatOnly );

    private void Emit( WorldPoint from, WorldPoint to, int faction, bool burst, EffectStyle effect = EffectStyle.Pulse ) =>
        _effects.Add( from, to, Tick, faction, burst, effect );

    internal int FillEffects( Span<BattleEffect> output, WorldPoint origin = default ) => _effects.Fill( output, Tick, origin );
}
