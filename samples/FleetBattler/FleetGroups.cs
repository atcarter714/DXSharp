namespace FleetBattler;

internal enum ArrivalStatus { Parked, Scheduled, Estimated, Planning, Stranded, Mixed, Leaving, Braking, Settling, OutOfRange }
internal readonly record struct FleetArrival( ArrivalStatus Status, int Body = -1, int Ticks = 0 );

internal sealed partial class FleetSimulation {
    private int _nextFleetId;
    internal int FleetId( int squad ) => _squads[squad].FleetId;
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
        }
        if ( !active ) return parksApart ? new( ArrivalStatus.Mixed ) : new( ArrivalStatus.Parked, parkedAt ?? -1 );
        if ( parksApart || parkedAt.HasValue && parkedAt.Value != body ) return new( ArrivalStatus.Mixed );
        if ( stranded ) return new( ArrivalStatus.Stranded, body );
        if ( outOfRange ) return new( ArrivalStatus.OutOfRange, body );
        if ( waiting ) return new( ArrivalStatus.Planning, body );
        if ( settling && latest == 0 ) return new( ArrivalStatus.Settling, body );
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
}
