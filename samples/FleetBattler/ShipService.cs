using System.Numerics;

namespace FleetBattler;

internal enum FleetStance { Normal, Aggressive, Passive, Mixed }
internal enum ServiceOrder : byte { None, Repair, Refit, Retreat }

internal sealed partial class FleetSimulation {
    // The shipyard blueprint that builds a hull role, civilian or military.
    private static HullBlueprint FindBlueprint( HullRole role ) {
        for ( var hull = (HullBlueprint)0; hull < HullBlueprint.Count; ++hull )
            if ( BlueprintRole( hull ) == role ) return hull;
        return HullBlueprint.Corvette;
    }

    internal const int FrontierRepairCapacity = FrontierCapacity;
    internal int CompletedServices { get; private set; }

    internal bool RepairingAtYard( int ship ) => Alive( ship ) &&
        _ships.Orders[ship] is { Service: ServiceOrder.Repair, Transfer.End: 0 };

    internal ServiceOrder Service( FleetSelection unit ) => EffectiveOrder( unit ).Service;

    internal FleetStance SelectionStance( ReadOnlySpan<bool> selected ) {
        FleetStance? stance = null;
        for ( int ship = 0; ship < Math.Min( selected.Length, Count ); ++ship ) {
            if ( !selected[ship] || !Alive( ship ) || FactionOf( ship ) != FactionId.Sol ) continue;
            var current = _squads[SquadronOf( ship )].Stance;
            if ( stance is not null && stance != current ) return FleetStance.Mixed;
            stance = current;
        }
        return stance ?? FleetStance.Normal;
    }

    internal void SetStance( ReadOnlySpan<bool> selected, FleetStance stance ) {
        for ( int ship = 0; ship < Math.Min( selected.Length, Count ); ++ship ) {
            if ( !selected[ship] || !Alive( ship ) || FactionOf( ship ) != FactionId.Sol ) continue;
            _squads[SquadronOf( ship )].Stance = stance;
        }
    }

    internal bool NeedsRepair( int ship ) {
        var design = Loadout( ship );
        var role = Role( SquadronOf( ship ) );
        return _ships.Hull[ship] < MaxHull( role ) || IsWarship( role ) && _ships.Armor[ship] < design.Armor;
    }

    private int FindServiceYard( FleetSelection unit, WorldPoint from ) {
        int result = -1;
        float distance = float.PositiveInfinity;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( YardAt( body ) != 0 || SiteIntegrity( body, PlanetFacility.Yard ) < 50 || !CanReach( unit, body ) ) continue;
            float candidate = WorldPoint.DistanceSquared( from, YardAtPosition( body ) );
            if ( candidate >= distance ) continue;
            result = body;
            distance = candidate;
        }
        return result;
    }

    internal bool OrderService( int ship, ServiceOrder service ) {
        if ( !Frontier || service == ServiceOrder.None || !Alive( ship ) || FactionOf( ship ) != FactionId.Sol ) return false;
        int squad = SquadronOf( ship );
        if ( service == ServiceOrder.Repair && !NeedsRepair( ship ) ) return false;
        var blueprint = Blueprint( FindBlueprint( Role( squad ) ) );
        // Warships refit to their saved modules and fittings, civilian hulls to their saved fittings.
        if ( service == ServiceOrder.Refit && (_squads[squad].Count != 1 || IsWarship( Role( squad ) ) && !blueprint.Valid ||
                (IsWarship( Role( squad ) ) ? blueprint == Loadout( ship ) : blueprint.Fit == Loadout( ship ).Fit)) )
            return false;
        var unit = new FleetSelection( squad, ship );
        int yard = FindServiceYard( unit, _ships.Positions[ship] );
        if ( service == ServiceOrder.Retreat ) {
            if ( yard < 0 && !Established ) return false;
            int host = yard < 0 ? Homeworld : yard;
            var retreat = PlotTransfer( unit, host, false );
            retreat.Construction = 0;
            retreat.Service = ServiceOrder.Retreat;
            retreat.Settlement = false;
            retreat.ServiceTicks = 0;
            SetOrder( unit, retreat );
            _squads[squad].Stance = FleetStance.Passive;
            return true;
        }
        if ( yard < 0 ) return false;
        var orbit = FacilityOrbit( yard, PlanetFacility.Yard );
        var order = PlotTransfer( unit, yard, false, fixedBerth: new( orbit.X, orbit.Y + 0.14f ) );
        order.Service = service;
        order.ServiceTicks = 0;
        if ( service == ServiceOrder.Refit ) _ships.RefitDesigns[ship] = blueprint;
        SetOrder( unit, order );
        return true;
    }

    // True when a selected ship still flies an older loadout than its class's saved blueprint, so a refit would
    // bring it up to date. The fleet orders panel lights the FIT button then.
    internal bool RefitWanted( ReadOnlySpan<bool> selection ) {
        if ( !Frontier ) return false;
        for ( int ship = 0; ship < Math.Min( selection.Length, Count ); ++ship ) {
            if ( !selection[ship] || !Alive( ship ) || FactionOf( ship ) != FactionId.Sol ) continue;
            var role = Role( SquadronOf( ship ) );
            var blueprint = Blueprint( FindBlueprint( role ) );
            var current = Loadout( ship );
            if ( IsWarship( role ) ? blueprint.Valid && blueprint != current : blueprint.Fit != current.Fit ) return true;
        }
        return false;
    }

    private void AdvanceShipService( ) {
        if ( !Frontier ) return;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) ) continue;
            ref var order = ref _ships.Orders[ship];
            if ( order.Service == ServiceOrder.None || order.Transfer.End != 0 ) continue;
            if ( order.Service == ServiceOrder.Retreat ) { order.Service = ServiceOrder.None; continue; }
            if ( Tick - _ships.LastHit[ship] < 60 || YardAt( order.Body - 1 ) != 0 || SiteIntegrity( order.Body - 1, PlanetFacility.Yard ) < 50 ) continue;
            int period = order.Service == ServiceOrder.Refit ? 180 : 60;
            if ( order.ServiceTicks < period ) ++order.ServiceTicks;
            if ( order.ServiceTicks < period ) continue;
            if ( order.Service == ServiceOrder.Refit ) {
                var design = _ships.RefitDesigns[ship];
                var cost = new ResourceCost( 10 + design.ExtraOre, 4 + design.ExtraEnergy );
                if ( !CanAfford( cost ) ) continue;
                Spend( cost );
                ref var squad = ref _squads[SquadronOf( ship )];
                bool warship = IsWarship( squad.Role );
                if ( warship && (design.Plates != squad.Design.Plates || design.Mounts != squad.Design.Mounts) ) _ships.Armor[ship] = (byte)design.Armor;
                bool refitted = design.Fit != squad.Design.Fit;
                squad.Design = warship ? design : squad.Design with { Fit = design.Fit };
                if ( warship ) _ships.Shield[ship] = (byte)Math.Min( _ships.Shield[ship], design.Shield );
                if ( refitted && TrueScale ) RefitSolShip( ship );
            } else {
                if ( Energy == 0 ) continue;
                --Energy;
                var design = Loadout( ship );
                _ships.Hull[ship] = (byte)Math.Min( MaxHull( Role( SquadronOf( ship ) ) ), _ships.Hull[ship] + 12 );
                if ( IsWarship( Role( SquadronOf( ship ) ) ) )
                    _ships.Armor[ship] = (byte)Math.Min( design.Armor, _ships.Armor[ship] + 8 );
                order.ServiceTicks = 0;
                if ( NeedsRepair( ship ) ) continue;
            }
            order.Service = ServiceOrder.None;
            ++CompletedServices;
        }
    }

    private void AdvanceAggressiveOrders( ) {
        if ( !Frontier || !_battle || AmberCount == 0 || Tick % 30 != 0 ) return;
        if ( TrueScale ) { PatrolSol( ); return; }
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) ) continue;
            int squad = SquadronOf( ship );
            ref readonly var group = ref _squads[squad];
            if ( group.Faction != (int)FactionId.Sol || !IsWarship( group.Role ) || group.Stance != FleetStance.Aggressive ) continue;
            var unit = new FleetSelection( squad, ship );
            var order = EffectiveOrder( unit );
            if ( order.Enemy != 0 || order.Service != ServiceOrder.None || order.Transfer.End != 0 ) continue;
            int target = ClosestHostile( ship, group.Faction, 30 );
            if ( target >= 0 ) Attack( unit, target );
        }
    }

    private void PatrolSol( ) {
        if ( !CanSeeContacts ) return;
        var flight = _flight!;
        // Tally armed strength once per patrol decision, then choose one objective per squad.
        Span<int> resistance = stackalloc int[_bodyStore.Poses.Length];
        Span<bool> stakes = stackalloc bool[resistance.Length];
        resistance.Clear( );
        stakes.Clear( );
        for ( int body = 1; body < stakes.Length; ++body ) {
            if ( body != Homeworld && Colony( body ).Population == 0 && RaidTarget( body ) is null ) continue;
            stakes[body] = true;
            if ( SolSystem.SphereOfInfluence[body] <= 0 && SolSystem.Parent[body] > 0 )
                stakes[SolSystem.Parent[body]] = true;
        }
        for ( int target = 0; target < Count; ++target )
            if ( Alive( target ) && IsHostile( 0, SideOf( target ) ) && IsWarship( Role( SquadronOf( target ) ) ) )
                resistance[flight.Body[target]] += Hull( target ) + Armor( target ) + Shield( target );
        for ( int squad = 0; squad < SquadCount; ++squad ) {
            ref readonly var group = ref _squads[squad];
            if ( group.Faction != 0 || group.Alive == 0 || !IsWarship( group.Role ) || group.Stance == FleetStance.Passive ) continue;
            int lead = -1, strength = 0;
            for ( int ship = group.First; ship < group.First + group.Count; ++ship ) {
                if ( !Alive( ship ) || NeedsPropellant( ship ) || _ships.Orders[ship].Detached ) continue;
                if ( lead < 0 ) lead = ship;
                strength += Hull( ship ) + Armor( ship ) + Shield( ship );
            }
            if ( lead < 0 || group.Order.Enemy != 0 || group.Order.Service != ServiceOrder.None || group.Order.Transfer.End != 0 ) continue;
            int best = -1;
            double nearest = double.PositiveInfinity;
            for ( int target = 0; target < Count; ++target ) {
                if ( !Alive( target ) || !IsHostile( 0, SideOf( target ) ) ) continue;
                int body = flight.Body[target];
                if ( group.Stance == FleetStance.Normal && (!stakes[body] || flight.Body[lead] != body) ) continue;
                // An aggressive squad roams only after fights it can win, but like any squad it stands and fights raiders
                // at a world it is guarding, however many there are.
                bool guarding = stakes[body] && flight.Body[lead] == body;
                if ( group.Stance == FleetStance.Aggressive && !guarding && resistance[body] > strength * 1.25 ) continue;
                double distance = WorldPoint.DistanceSquared( _ships.Positions[lead], _ships.Positions[target] );
                if ( distance < nearest ) { nearest = distance; best = target; }
            }
            if ( best >= 0 ) Attack( new( squad ), best );
        }
    }
}
