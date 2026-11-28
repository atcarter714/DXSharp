using System.Numerics;
using System.Runtime.InteropServices;

namespace FleetBattler;

[StructLayout( LayoutKind.Sequential )]
internal readonly record struct BattleEffect( Vector4 Segment, Vector4 Style );

internal sealed partial class FleetSimulation {
    internal const int HullCapacity = 72, EffectCapacity = 512;
    private const int ShotDuration = 9, BurstDuration = 23;
    private readonly bool _battle;
    private readonly int[] _factionCount = new int[(int)FactionId.Count];
    private readonly CombatEvent[] _events = new CombatEvent[EffectCapacity];
    private int _eventCursor, _eventCount;

    private readonly record struct CombatEvent( Vector2 From, Vector2 To, int Tick, int Faction, bool Burst, EffectStyle Effect );

    internal int ActiveCount => CyanCount + AmberCount + MerchantCount;
    internal int CyanCount => _factionCount[0];
    internal int AmberCount => _factionCount[(int)FactionId.Raiders] + _factionCount[(int)FactionId.Rival] + _factionCount[(int)FactionId.Veyran];
    internal int MerchantCount => _factionCount[(int)FactionId.Merchants] + _factionCount[(int)FactionId.Compact] +
        _factionCount[(int)FactionId.Consortium] + _factionCount[(int)FactionId.Asteri];
    internal int FactionCount( FactionId faction ) => _factionCount[(int)faction];
    internal FactionId FactionOf( int ship ) => (FactionId)SideOf( ship );
    internal bool IsHostile( int from, int toward ) => Relationship( (FactionId)from, (FactionId)toward ) == Disposition.Hostile;
    internal int ShotsFired { get; private set; }
    internal int ShipsLost { get; private set; }
    internal int LastEngagementTick { get; private set; } = -10_000;
    internal bool InBattle => Tick - LastEngagementTick < 150;
    internal bool MusicContact() {
        if ( !Frontier ) return Contested || InBattle;
        if ( BlockadedSites > 0 ) return true;
        if ( !CanSeeContacts || CyanCount == 0 || AmberCount == 0 ) return false;
        const float contactRadius = 58;
        for ( int hostile = 0; hostile < Count; ++hostile ) {
            if ( !Alive( hostile ) || !IsHostile( (int)FactionId.Sol, SideOf( hostile ) ) ) continue;
            for ( int ship = 0; ship < Count; ++ship )
                if ( Alive( ship ) && SideOf( ship ) == 0 && Vector2.DistanceSquared( _ships.Positions[ship], _ships.Positions[hostile] ) < contactRadius * contactRadius )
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

    private Vector2 InterceptPoint( Vector2 from, Vector2 target, Vector2 velocity, float speed, float standOff ) {
        float seconds = Math.Clamp( (Vector2.Distance( from, target ) - standOff) / speed, 0, 1.5f );
        var forecast = target + velocity * seconds;
        var delta = forecast - from;
        return delta.LengthSquared( ) > standOff * standOff ? forecast - Vector2.Normalize( delta ) * standOff : from;
    }

    private Vector2 Chase( ref Order order, Vector2 from, int squad, out Vector2 facing ) {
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

    private void FlyCombatIntercept( int ship, int target, Vector2 destination, FlightStats flight ) {
        const float dt = (float)StepSeconds;
        var displacement = destination - _ships.Positions[ship];
        float distance = displacement.Length();
        // A chase across interplanetary space gets the same time compression as a paced transfer (see PaceRatio), easing
        // back to true speed and thrust within a couple of board radii of the contact, where the fight happens.
        float pace = Solar ? Math.Clamp( distance / (2 * BoardRadius), 1, 1 / PaceRatio ) : 1;
        float cruise = flight.Cruise * pace;
        // Match the contact's velocity at stand-off. The closing speed falls with remaining braking distance.
        float acceleration = flight.Acceleration * .42f * pace;
        float speed = MathF.Min( cruise * .72f, MathF.Sqrt( 2 * acceleration * distance ) );
        var closing = distance > .05f ? displacement * (speed / distance) : Vector2.Zero;
        _ships.Velocities[ship] += GravityAt( _ships.Positions[ship] ) * dt;
        // Two ships intercepting each other would otherwise keep matching each other's velocity and race off the chart.
        var wanted = _ships.Velocities[target] + closing;
        float wantedSpeed = wanted.Length();
        if ( wantedSpeed > cruise ) wanted *= cruise / wantedSpeed;
        var relative = wanted - _ships.Velocities[ship];
        float correction = relative.Length();
        if ( correction < .03f ) {
            _ships.Positions[ship] += _ships.Velocities[ship] * dt;
            _ships.Thrust[ship] = float.Lerp( _ships.Thrust[ship], 0, .18f );
            return;
        }
        var burn = relative / correction;
        _ships.Headings[ship] = TurnToward( _ships.Headings[ship], burn, OrbitalTurnStep * flight.TurnRate );
        float alignment = Math.Clamp( (Vector2.Dot( _ships.Headings[ship], burn ) - .86f) / .14f, 0, 1 );
        float impulse = MathF.Min( correction, acceleration * dt * alignment );
        _ships.Velocities[ship] += burn * impulse;
        _ships.Positions[ship] += _ships.Velocities[ship] * dt;
        _ships.Thrust[ship] = float.Lerp( _ships.Thrust[ship], impulse / (acceleration * dt), .18f );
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
                float threat = Vector2.DistanceSquared( _ships.Positions[enemy], Site );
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

    private void ResolveVolley( ) {
        if ( !_battle || CyanCount == 0 ) return;
        if ( Frontier && Tick % 15 == 0 ) {
            for ( int ship = 0; ship < Count; ++ship )
                if ( Alive( ship ) && IsWarship( Role( SquadronOf( ship ) ) ) && Tick - _ships.LastHit[ship] >= 180 )
                    _ships.Shield[ship] = (byte)Math.Min( Loadout( ship ).Shield, _ships.Shield[ship] + 2 );
        }
        if ( AmberCount == 0 ) return;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) || Tick < _ships.NextShot[ship] || (Tick + ship) % 4 != 0 ) continue;
            if ( Frontier && !IsWarship( Role( SquadronOf( ship ) ) ) ) continue;
            int side = SideOf( ship );
            var design = Loadout( ship );
            var weapon = Frontier ? design.Weapon : WeaponKind.Pulse;
            float range = Frontier ? design.Range + (side == 0 ? FireControlRange : 0) : side == 0 && WeaponUpgrade ? 19 : 16;
            int preferred = (_ships.Orders[ship].Detached ? _ships.Orders[ship].Enemy : _squads[_ships.SquadOf[ship]].Order.Enemy) - 1;
            bool canAutoFire = !Frontier || _squads[SquadronOf( ship )].Stance != FleetStance.Passive &&
                EffectiveOrder( new( SquadronOf( ship ), ship ) ).Service == ServiceOrder.None;
            int target = Alive( preferred ) && IsHostile( side, SideOf( preferred ) ) && Vector2.DistanceSquared( _ships.Positions[preferred], _ships.Positions[ship] ) <= range * range
                ? preferred : canAutoFire ? ClosestHostile( ship, side, range, combatOnly: Frontier && side == (int)FactionId.Raiders ) : -1;
            if ( target < 0 ) continue;
            int damage = Frontier ? design.Damage + (side == 0 ? FireControlDamage : 0) + (Math.Max( 0, NavalWeight( Role( SquadronOf( ship ) ) ) - 1 ) * 7) : side == 0 ? WeaponUpgrade ? 17 : 13 : 11;
            if ( weapon == WeaponKind.Rail ) _ships.RailIncoming[target] = (ushort)Math.Min( 512, _ships.RailIncoming[target] + damage );
            else _ships.Incoming[target] = (byte)Math.Min( Frontier ? 255 : HullCapacity, _ships.Incoming[target] + damage );
            _ships.NextShot[ship] = Tick + (Frontier ? design.Reload : 38) + ship % 9;
            ++ShotsFired;
            LastEngagementTick = Tick;
            var effect = Frontier ? design.ShotEffect : EffectStyle.Pulse;
            if ( Frontier && side == (int)FactionId.Sol && effect == EffectStyle.Pulse && PlayerFaction.PulseEffect is { } researched )
                effect = researched;
            Emit( _ships.Positions[ship], _ships.Positions[target], side, burst: false, effect );
        }

        for ( int ship = 0; ship < Count; ++ship ) {
            int damage = _ships.Incoming[ship];
            int rail = _ships.RailIncoming[ship];
            if ( damage == 0 && rail == 0 ) continue;
            _ships.Incoming[ship] = 0;
            _ships.RailIncoming[ship] = 0;
            if ( Frontier ) {
                _ships.LastHit[ship] = Tick;
                int shield = Math.Min( _ships.Shield[ship], damage );
                _ships.Shield[ship] -= (byte)shield;
                damage -= shield;
                // Rail rounds bypass shields. Armor absorbs rail and residual pulse damage before hull.
                damage += rail;
                int armor = Math.Min( _ships.Armor[ship], damage );
                _ships.Armor[ship] -= (byte)armor;
                damage -= armor;
            }
            ApplyHullDamage( ship, damage );
        }
    }

    internal void ApplyHullDamage( int ship, int damage ) {
        if ( !Alive( ship ) || damage <= 0 ) return;
        _ships.Hull[ship] = (byte)Math.Max( 0, _ships.Hull[ship] - damage );
        if ( Alive( ship ) ) return;
        ref var squad = ref _squads[_ships.SquadOf[ship]];
        --squad.Alive;
        --_factionCount[squad.Faction];
        ++ShipsLost;
        if ( Frontier && squad.Alive == 0 ) ReleaseFleetName( SquadronOf( ship ) );
        Emit( _ships.Positions[ship], _ships.Positions[ship], squad.Faction, burst: true );
    }

    private void ClearRetiredOrders( int squad, int first, int count ) {
        RefreshSurveys( );
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body )
            foreach ( var facility in Facilities )
                if ( SiteWorker( body, facility )?.Squad == squad ) CancelSite( body, facility );
        for ( int i = 0; i < SquadCount; ++i ) ClearTarget( ref _squads[i].Order, _squads[i].Center );
        for ( int ship = 0; ship < Count; ++ship ) ClearTarget( ref _ships.Orders[ship], _ships.Positions[ship] );

        void ClearTarget( ref Order order, Vector2 position ) {
            if ( (uint)(order.Enemy - 1 - first) >= (uint)count ) return;
            order.Enemy = 0;
            order.Target = position;
        }
    }

    private int ClosestHostile( int ship, int side, float range, bool combatOnly = false ) {
        var origin = _ships.Positions[ship];
        var cell = Cell( origin );
        int reach = (int)MathF.Ceiling( range / AvoidRadius ) + 1;
        float best = range * range;
        int target = -1;
        for ( int y = Math.Max( 1, cell.Y - reach ); y <= Math.Min( _gridSide - 2, cell.Y + reach ); ++y ) {
            for ( int x = Math.Max( 1, cell.X - reach ); x <= Math.Min( _gridSide - 2, cell.X + reach ); ++x ) {
                int other = _grid.GetValueOrDefault( (long)y * _gridSide + x, -1 );
                for ( int visited = 0; other >= 0 && visited < 8; ++visited, other = _ships.NextInCell[other] ) {
                    if ( !IsHostile( side, SideOf( other ) ) || combatOnly && !IsWarship( Role( SquadronOf( other ) ) ) ) continue;
                    float d = Vector2.DistanceSquared( origin, _ships.Positions[other] );
                    if ( d >= best ) continue;
                    best = d;
                    target = other;
                }
            }
        }
        return target;
    }

    private void Emit( Vector2 from, Vector2 to, int faction, bool burst, EffectStyle effect = EffectStyle.Pulse ) {
        _events[_eventCursor] = new( from, to, Tick, faction, burst, effect );
        _eventCursor = (_eventCursor + 1) % EffectCapacity;
        _eventCount = Math.Min( _eventCount + 1, EffectCapacity );
    }

    internal int FillEffects( Span<BattleEffect> output ) {
        int count = 0;
        for ( int i = 0; i < _eventCount && count < output.Length; ++i ) {
            var pulse = _events[i];
            int lifetime = pulse.Burst ? BurstDuration : ShotDuration;
            int age = Tick - pulse.Tick;
            if ( age >= lifetime ) continue;
            output[count++] = new( new Vector4( pulse.From.X, pulse.From.Y, pulse.To.X, pulse.To.Y ),
                new Vector4( (float)age / lifetime, pulse.Faction, pulse.Burst ? 1 : 0, (float)pulse.Effect ) );
        }
        return count;
    }
}
