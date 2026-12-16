using System.Numerics;
using System.Runtime.InteropServices;

namespace FleetBattler;

// Segment holds the two ends in the plane (x, y of the start, then of the end) and Lift their heights above the frame's
// origin (x at the start, y at the end), so an effect in Sol stands where its ends really are, above or below the ecliptic.
// Boards that play in the plane leave Lift zero.
[StructLayout( LayoutKind.Sequential )]
internal readonly record struct BattleEffect( Vector4 Segment, Vector4 Style, Vector4 Lift = default ) {
    // An effect from one world point to another, drawn relative to origin.
    internal static BattleEffect Between( WorldPoint from, WorldPoint to, WorldPoint origin, Vector4 style ) {
        Vector2 a = from - origin, b = to - origin;
        return new( new( a.X, a.Y, b.X, b.Y ), style, new( (float)(from.Z - origin.Z), (float)(to.Z - origin.Z), 0, 0 ) );
    }
}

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
        var order = new Order { Enemy = target + 1, Target = _ships.Positions[target], Detached = selection.IsShip };
        if ( LongChase( Center( selection ), target, out int host ) ) {
            order = PlotTransfer( selection, host, false );
            order.Pursuit = target + 1;
        }
        SetOrder( selection, order );
        return true;
    }

    // Beyond this a chase is flown as a planned transfer instead of a straight intercept. It is where InterceptPace
    // starts to stretch the chase, so a straight pursuit would cross interplanetary space as one long sprint.
    private float ChaseReach => 2 * BoardRadius;

    // A contact counts as a long chase when it is at another planet beyond ChaseReach. The chaser then plots a transfer
    // to that planet like any other trip, departing with the velocity it already carries around the Sun, and only
    // closes in once it arrives (see FollowPursuit). A contact in open space is chased straight at the stretched pace.
    private bool LongChase( WorldPoint from, int target, out int host ) {
        host = 0;
        // Sol's pilots meet a contact anywhere in the system by their own transfer, so only boards chase this way.
        if ( !Frontier || TrueScale ) return false;
        var position = _ships.Positions[target];
        if ( WorldPoint.DistanceSquared( from, position ) <= ChaseReach * ChaseReach ) return false;
        host = LocalHost( position );
        return host > 0 && host != LocalHost( from );
    }

    // A pursuit flies its transfer until the contact is within reach or the transfer ends, then turns into an attack. If
    // the contact has moved on to another planet by then, the chaser plots a new transfer after it. When the contact is
    // gone, a player's squad takes up orbit where it is, as after any attack (see ResumeOrbit).
    private Order FollowPursuit( FleetSelection unit, Order order, WorldPoint from ) {
        int target = order.Pursuit - 1;
        if ( !Alive( target ) || !IsHostile( _squads[unit.Squad].Faction, SideOf( target ) ) ) return EndPursuit( unit, order, from );
        var position = _ships.Positions[target];
        bool arrived = order.Transfer.End <= Tick;
        if ( !arrived && WorldPoint.DistanceSquared( from, position ) > ChaseReach * ChaseReach ) return order;
        if ( arrived && LongChase( from, target, out int host ) && host != order.Body - 1 ) {
            var next = PlotTransfer( unit, host, false );
            next.Pursuit = order.Pursuit;
            return next;
        }
        return new Order { Enemy = order.Pursuit, Target = position, Detached = unit.IsShip };
    }

    // Where a chaser aims: the contact's position a little ahead, at stand-off. The lead uses the contact's velocity relative
    // to the chaser, since the chaser already moves with the contact (see ShipMotionSystem.Intercept): leading by the
    // contact's whole velocity around the Sun would keep it aiming far ahead of a contact orbiting a planet.
    private WorldPoint InterceptPoint( WorldPoint from, Vector2 chaserVelocity, WorldPoint target, Vector2 velocity, float speed, float standOff ) {
        float seconds = Math.Clamp( (WorldPoint.Distance( from, target ) - standOff) / speed, 0, 1.5f );
        var forecast = target + (velocity - chaserVelocity) * seconds;
        var delta = forecast - from;
        return delta.LengthSquared( ) > standOff * standOff ? forecast - Vector2.Normalize( delta ) * standOff : from;
    }

    private WorldPoint Chase( ref Order order, WorldPoint from, Vector2 velocity, int squad, out Vector2 facing ) {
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
        order.Target = Frontier ? InterceptPoint( from, velocity, _ships.Positions[target], _ships.Velocities[target], Flight( squad ).Cruise, standOff )
            : _ships.Positions[target] - facing * standOff;
        return order.Target;
    }

    // The combat phase of Step. Weapons only fire while both sides have ships; frontier shields recharge regardless.
    private void ResolveVolley( ) {
        if ( _battle && CyanCount > 0 ) _weapons.Resolve( fire: AmberCount > 0 );
    }

    internal void ApplyHullDamage( int ship, int damage ) => _weapons.ApplyHullDamage( ship, damage );

    // The weapon each ship carries this tick, with the player's research bonuses folded in.
    internal float WeaponRangeScale => TrueScale ? SolarCatalog.Scale.TrueScaleWeaponRange : 1;

    private WeaponProfile Weapon( int ship ) {
        int side = SideOf( ship );
        if ( !Frontier ) {
            bool upgraded = side == 0 && WeaponUpgrade;
            return new( WeaponKind.Pulse, upgraded ? 19 : 16, side == 0 ? upgraded ? 17 : 13 : 11, 38, EffectStyle.Pulse );
        }
        var design = Loadout( ship );
        float range = design.Range + (side == 0 ? FireControlRange : 0);
        range *= WeaponRangeScale;
        int damage = design.Damage + (side == 0 ? FireControlDamage : 0) + (Math.Max( 0, NavalWeight( Role( SquadronOf( ship ) ) ) - 1 ) * 7);
        var effect = design.ShotEffect;
        if ( side == (int)FactionId.Sol && effect == EffectStyle.Pulse && PlayerFaction.PulseEffect is { } researched ) effect = researched;
        return new( design.Weapon, range, damage, design.Reload, effect, design.Family );
    }

    bool ICombatRules.TrueScale => TrueScale;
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
                if ( SiteWorker( body, facility )?.Squad == squad ) PauseSite( body, facility );
        for ( int i = 0; i < SquadCount; ++i ) {
            ref var unit = ref _squads[i];
            if ( Retired( unit.Order.Pursuit ) ) unit.Order = EndPursuit( new( i ), unit.Order, unit.Center );
            if ( !Targets( unit.Order ) ) continue;
            // A player's squad goes back into orbit, as it does when Chase finds the target gone (see ResumeOrbit).
            if ( Frontier && unit.Faction == 0 && unit.Alive > 0 ) unit.Order = ResumeOrbit( new( i ), unit.Center );
            else ClearTarget( ref unit.Order, unit.Center );
        }
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( Retired( _ships.Orders[ship].Pursuit ) )
                _ships.Orders[ship] = EndPursuit( new( SquadronOf( ship ), ship ), _ships.Orders[ship], _ships.Positions[ship] );
            if ( Targets( _ships.Orders[ship] ) ) {
                if ( Frontier && Alive( ship ) && SideOf( ship ) == 0 )
                    _ships.Orders[ship] = ResumeOrbit( new( SquadronOf( ship ), ship ), _ships.Positions[ship] );
                else ClearTarget( ref _ships.Orders[ship], _ships.Positions[ship] );
            }
        }

        bool Retired( int contact ) => (uint)(contact - 1 - first) < (uint)count;
        bool Targets( in Order order ) => Retired( order.Enemy );

        static void ClearTarget( ref Order order, WorldPoint position ) {
            order.Enemy = 0;
            order.Target = position;
        }
    }

    private Order EndPursuit( FleetSelection unit, Order order, WorldPoint position ) {
        if ( _squads[unit.Squad].Faction == 0 ) return ResumeOrbit( unit, position );
        order.Pursuit = 0;
        return order;
    }

    private int ClosestHostile( int ship, int side, float range, bool combatOnly = false ) =>
        _weapons.ClosestHostile( ship, side, range, combatOnly );

    private void Emit( WorldPoint from, WorldPoint to, int faction, bool burst, EffectStyle effect = EffectStyle.Pulse ) =>
        _effects.Add( from, to, Tick, faction, burst, effect );

    internal int FillEffects( Span<BattleEffect> output, WorldPoint origin = default ) => _effects.Fill( output, Tick, origin );
}
