namespace FleetBattler;

internal enum ArrivalStatus { Parked, Scheduled, Estimated, Planning, Stranded, Mixed, Leaving, Braking, Settling, OutOfRange, Approach }
internal readonly record struct FleetArrival( ArrivalStatus Status, int Body = -1, int Ticks = 0 );
// What a fleet or ship is doing right now, for the outliner's order line.
internal enum FleetDuty { Holding, Orbiting, Transfer, Survey, Attack, Repair, Refit, Return, FuelRun, Auto, Stranded, Voyage, Construct }
// The outliner's gauges: the fleet's share of hull left, and the propellant share of its limiting ship, which sets the
// whole fleet's range. Fuelled is false for hulls that fly without the solar flight model's propellant.
internal readonly record struct FleetReadiness( float Hull, float Propellant, bool Fuelled, int LimitingShip );

internal sealed partial class FleetSimulation {
    private int _nextFleetId;
    internal int FleetId( int squad ) => _squads[squad].FleetId;
    internal FleetStance Stance( int squad ) => _squads[squad].Stance;
    internal bool IsFleetLeader( int squad ) {
        if ( !Frontier ) return true;
        if ( ShipCount( squad ) == 0 ) return false;
        int id = FleetId( squad );
        for ( int i = 0; i < squad; ++i )
            if ( ShipCount( i ) > 0 && FleetId( i ) == id ) return false;
        return true;
    }

    internal int FleetStrength( int squad ) {
        int id = FleetId( squad ), count = 0;
        for ( int i = 0; i < SquadCount; ++i )
            if ( FleetId( i ) == id ) count += ShipCount( i );
        return count;
    }

    internal FleetArrival ArrivalForSelection( ReadOnlySpan<bool> selected ) => FleetArrivalFor( 0, selected );

    internal FleetArrival ArrivalForFleet( int squad ) => FleetArrivalFor( FleetId( squad ), default );

    internal FleetArrival ArrivalForShip( int ship ) {
        // A ship climbing out to another star, or braking in from one, shows how long that leg has left.
        if ( VoyageOf( ship ) is { } voyage )
            return voyage.Leg == VoyageLeg.Outbound ? new( ArrivalStatus.Leaving, -1, Math.Max( 0, voyage.End - Tick ) )
                : new( ArrivalStatus.Braking, voyage.Body, Math.Max( 0, voyage.End - Tick ) );
        var unit = new FleetSelection( SquadronOf( ship ), ship );
        var phase = RoutePhase( unit );
        int body = Plan( unit ).Body;
        if ( phase == NavigationPhase.Parked ) return new( ArrivalStatus.Parked, TrueScale ? SolBody( ship ) : body );
        if ( phase == NavigationPhase.Stranded ) return new( RouteExceedsRange( unit ) ? ArrivalStatus.OutOfRange : ArrivalStatus.Stranded, body );
        int scheduled = ScheduledArrivalTicks( unit );
        if ( scheduled > 0 ) return new( ArrivalStatus.Scheduled, body, scheduled );
        if ( phase == NavigationPhase.Approach ) return new( ArrivalStatus.Approach, body, CaptureBurnTicks( unit ) );
        if ( phase is NavigationPhase.Brake or NavigationPhase.Settling ) return new( ArrivalStatus.Settling, body );
        int forecast = RouteTicks( unit );
        return body >= 0 && forecast > 1 && phase is not (NavigationPhase.Brake or NavigationPhase.Settling)
            ? new( ArrivalStatus.Estimated, body, forecast ) : new( ArrivalStatus.Planning, body );
    }

    private FleetArrival FleetArrivalFor( int fleetId, ReadOnlySpan<bool> selected ) {
        int body = -1, latest = 0;
        int? parkedAt = null;
        bool parksApart = false;
        bool active = false, estimated = false, waiting = false, stranded = false, settling = false, outOfRange = false;
        int approaching = 0, moving = 0;
        int limit = selected.IsEmpty ? Count : Math.Min( Count, selected.Length );
        for ( int ship = 0; ship < limit; ++ship ) {
            if ( !Alive( ship ) || !(selected.IsEmpty ? fleetId != 0 && FleetId( SquadronOf( ship ) ) == fleetId : selected[ship]) ) continue;
            var arrival = ArrivalForShip( ship );
            if ( arrival.Status is ArrivalStatus.Leaving or ArrivalStatus.Braking ) return arrival;
            if ( arrival.Status == ArrivalStatus.Parked ) {
                parksApart |= parkedAt.HasValue && parkedAt.Value != arrival.Body;
                parkedAt ??= arrival.Body;
                continue;
            }
            if ( active && (arrival.Body != body || body < 0) ) return new( ArrivalStatus.Mixed );
            active = true;
            body = arrival.Body;
            latest = Math.Max( latest, arrival.Ticks );
            estimated |= arrival.Status == ArrivalStatus.Estimated;
            waiting |= arrival.Status == ArrivalStatus.Planning;
            stranded |= arrival.Status == ArrivalStatus.Stranded;
            settling |= arrival.Status == ArrivalStatus.Settling;
            outOfRange |= arrival.Status == ArrivalStatus.OutOfRange;
            approaching += arrival.Status == ArrivalStatus.Approach ? 1 : 0;
            ++moving;
        }
        if ( !active ) return parksApart ? new( ArrivalStatus.Mixed ) : new( ArrivalStatus.Parked, parkedAt ?? -1 );
        if ( parksApart || parkedAt.HasValue && parkedAt.Value != body ) return new( ArrivalStatus.Mixed );
        if ( stranded ) return new( ArrivalStatus.Stranded, body );
        if ( outOfRange ) return new( ArrivalStatus.OutOfRange, body );
        if ( waiting ) return new( ArrivalStatus.Planning, body );
        if ( settling && latest == 0 ) return new( ArrivalStatus.Settling, body );
        if ( approaching == moving ) return new( ArrivalStatus.Approach, body, latest );
        return new( estimated ? ArrivalStatus.Estimated : ArrivalStatus.Scheduled, body, latest );
    }

    internal bool CanMergeFleets( ReadOnlySpan<bool> selected ) {
        int first = 0;
        for ( int i = 0; i < SquadCount; ++i ) {
            if ( !SelectedCombatSquad( i, selected ) ) continue;
            int id = FleetId( i );
            if ( first != 0 && first != id ) return true;
            first = id;
        }
        return false;
    }

    internal bool MergeFleets( ReadOnlySpan<bool> selected ) {
        if ( !Frontier || !CanMergeFleets( selected ) ) return false;
        Span<int> groups = stackalloc int[SquadCount];
        int count = 0;
        for ( int i = 0; i < SquadCount; ++i )
            if ( SelectedCombatSquad( i, selected ) ) groups[count++] = FleetId( i );
        int target = groups[0];
        for ( int i = 0; i < SquadCount; ++i )
            if ( ShipCount( i ) > 0 && groups[..count].Contains( FleetId( i ) ) ) _squads[i].FleetId = target;
        for ( int i = 0; i < count; ++i )
            if ( groups[i] != target ) _fleetNames.Remove( groups[i] );
        return true;
    }

    internal bool CanSplitFleets( ReadOnlySpan<bool> selected ) {
        for ( int i = 0; i < SquadCount; ++i )
            if ( SelectedCombatSquad( i, selected ) && FleetStrength( i ) > ShipCount( i ) ) return true;
        return false;
    }

    internal bool SplitFleets( ReadOnlySpan<bool> selected ) {
        if ( !Frontier || !CanSplitFleets( selected ) ) return false;
        for ( int i = 0; i < SquadCount; ++i )
            if ( SelectedCombatSquad( i, selected ) && FleetStrength( i ) > ShipCount( i ) )
                _squads[i].FleetId = ++_nextFleetId;
        return true;
    }

    private bool SelectedCombatSquad( int squad, ReadOnlySpan<bool> selected ) =>
        selected.Length >= Count && IsPlayerSquad( squad ) && ShipCount( squad ) > 0 &&
        IsWarship( Role( squad ) ) && AnySelectedInSquad( squad, selected );

    // Readiness of the whole fleet squad leads, or of one ship.
    internal FleetReadiness Readiness( int squad, int only = -1 ) {
        int id = FleetId( squad ), limiting = -1;
        long hull = 0, maximum = 0;
        float fuel = 1;
        bool fuelled = false;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( !Alive( ship ) ) continue;
            int member = SquadronOf( ship );
            if ( only >= 0 ? ship != only : Frontier ? FleetId( member ) != id || SideOf( ship ) != SideOf( FirstShip( squad ) ) : member != squad ) continue;
            hull += Hull( ship );
            maximum += MaxHull( Role( member ) );
            if ( Propellant( new( member, ship ) ) is not { } tank ) continue;
            if ( !fuelled || tank.Fraction < fuel ) { fuel = tank.Fraction; limiting = ship; }
            fuelled = true;
        }
        return new( maximum == 0 ? 0 : Math.Clamp( (float)hull / maximum, 0, 1 ), fuelled ? fuel : 1, fuelled, limiting );
    }

    // The order a unit flies. A squad reads as its first living ship for a voyage between the stars.
    internal FleetDuty Duty( FleetSelection unit ) {
        int ship = unit.IsShip ? unit.Ship : -1;
        if ( ship < 0 )
            for ( int i = FirstShip( unit.Squad ); i < FirstShip( unit.Squad ) + _squads[unit.Squad].Count; ++i )
                if ( Alive( i ) ) { ship = i; break; }
        if ( ship >= 0 && VoyageOf( ship ) is not null ) return FleetDuty.Voyage;
        if ( RoutePhase( unit ) == NavigationPhase.Stranded ) return FleetDuty.Stranded;
        // A single-ship fleet can be flying its detached member's rescue. Use that order in the outliner.
        if ( !unit.IsShip && ship >= 0 && ShipCount( unit.Squad ) == 1 ) unit = new( unit.Squad, ship );
        if ( FuelRecipient( unit ) >= 0 ) return FleetDuty.FuelRun;
        if ( Automated( unit.Squad ) ) return FleetDuty.Auto;
        switch ( Service( unit ) ) {
            case ServiceOrder.Repair: return FleetDuty.Repair;
            case ServiceOrder.Refit: return FleetDuty.Refit;
            case ServiceOrder.Retreat: return FleetDuty.Return;
        }
        if ( AssignedSite( unit.Squad ) is not null ) return FleetDuty.Construct;
        var plan = Plan( unit );
        return plan.Order switch {
            FlightOrder.Attack => FleetDuty.Attack,
            FlightOrder.Survey => FleetDuty.Survey,
            FlightOrder.Move => FleetDuty.Transfer,
            FlightOrder.Orbit => RoutePhase( unit ) == NavigationPhase.Parked ? FleetDuty.Orbiting : FleetDuty.Transfer,
            _ => FleetDuty.Holding
        };
    }
}
