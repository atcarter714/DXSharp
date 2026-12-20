using FleetBattler.Orbits;

namespace FleetBattler;

// Whether a selection's work hulls are automated: none of them can be, all on, all off, or some of each.
internal enum AutomationState : byte { None, On, Off, Mixed }

// Automated civilian work. A prospector squad on AUTO keeps itself at the nearest asteroid belt it can reach, a freighter
// squad takes a food route to the colony whose stores run out soonest, and a tanker flies propellant to ships that run
// low away from port and goes back to port to reload when nobody needs it. Yard-launched work hulls start on AUTO; any
// order the player gives one of their ships takes that squad off it.
internal sealed partial class FleetSimulation {
    // How often automated squads look for work, in ticks: half a day at day warp.
    internal const int AutomationInterval = 30;
    // A colony within this many weeks of empty stores, on its own farms, gets an automated freighter.
    internal const int AutoFoodWeeks = 26;

    // Orders given inside the simulation step, or by automation itself, are not the player's and leave AUTO alone.
    private bool _stepping, _dutyOrder;

    internal static bool Automatable( HullRole role ) => role is HullRole.Prospector or HullRole.Freighter or HullRole.Tanker;

    internal bool CanAutomate( int squad ) => (uint)squad < (uint)SquadCount && IsPlayerSquad( squad ) &&
        _squads[squad].Alive > 0 && Automatable( _squads[squad].Role );

    internal bool Automated( int squad ) => CanAutomate( squad ) && _squads[squad].Automated;

    internal AutomationState SelectionAutomation( ReadOnlySpan<bool> selected ) {
        bool on = false, off = false;
        for ( int ship = 0; ship < Math.Min( Count, selected.Length ); ++ship ) {
            if ( !selected[ship] || !Alive( ship ) || !CanAutomate( SquadronOf( ship ) ) ) continue;
            if ( _squads[SquadronOf( ship )].Automated ) on = true;
            else off = true;
        }
        return on && off ? AutomationState.Mixed : on ? AutomationState.On : off ? AutomationState.Off : AutomationState.None;
    }

    // Turns AUTO on or off for every work squad with a selected ship. Returns how many squads changed.
    internal int SetAutomation( ReadOnlySpan<bool> selected, bool on ) {
        int changed = 0;
        for ( int ship = 0; ship < Math.Min( Count, selected.Length ); ++ship ) {
            if ( !selected[ship] || !Alive( ship ) ) continue;
            int squad = SquadronOf( ship );
            if ( CanAutomate( squad ) && _squads[squad].Automated != on ) {
                _squads[squad].Automated = on;
                ++changed;
            }
        }
        if ( on && changed > 0 ) AdvanceAutomation( force: true );
        return changed;
    }

    internal bool SetAutomation( int squad, bool on ) {
        if ( !CanAutomate( squad ) ) return false;
        _squads[squad].Automated = on;
        if ( on ) AdvanceAutomation( force: true );
        return true;
    }

    // What an automated squad is doing, for the selection card; null when the squad is not on AUTO.
    internal string? DutyText( int squad ) {
        if ( !Automated( squad ) ) return null;
        switch ( Role( squad ) ) {
            case HullRole.Prospector: {
                int body = _squads[squad].Order.Body - 1;
                if ( !MiningBelt( SystemIndex, body ) ) return "AUTO / NO BELT IN RANGE";
                return _squads[squad].Order.Transfer.End <= Tick ? $"AUTO / MINING {BodyName( body )}" : $"AUTO / HEADING FOR {BodyName( body )}";
            }
            case HullRole.Freighter: {
                int route = FoodRouteOf( squad );
                if ( route >= 0 ) return $"AUTO / FOOD {BodyName( _food.Routes[route].Origin )} TO {BodyName( _food.Routes[route].Destination )}";
                if ( !FoodActive ) return "AUTO / FOOD ROUTES NEED THE CAMPAIGN";
                return Colonists > 0 ? "AUTO / WAITING FOR SUPPLY ORDER" : "AUTO / NO SETTLED DESTINATION";
            }
            case HullRole.Tanker: {
                if ( !TrueScale ) return "AUTO / RESCUES NEED THE SOLAR FLIGHT MODEL";
                ref var squadState = ref _squads[squad];
                for ( int ship = squadState.First; ship < squadState.First + squadState.Count; ++ship ) {
                    int target = Alive( ship ) ? FuelRecipient( new( squad, ship ) ) : -1;
                    if ( target >= 0 ) return $"AUTO / FUEL RUN TO {UnitLabel( target )}";
                }
                for ( int ship = squadState.First; ship < squadState.First + squadState.Count; ++ship )
                    if ( Alive( ship ) && !AtPort( ship ) && _flight!.CargoTons[ship] < _flight.CargoCapacity[ship] ) return "AUTO / RETURNING TO RELOAD";
                return "AUTO / STANDING BY FOR RESCUES";
            }
        }
        return null;
    }

    private string UnitLabel( int ship ) => ShipName( ship ) ?? $"{RoleName( Role( SquadronOf( ship ) ) )} {SquadronOf( ship ) + 1:D2}";

    // A ship coasting where ports refill it: Earth, Luna, colonies, depots and skimmers.
    private bool AtPort( int ship ) => _flight is { } flight && flight.Mode[ship] == FlightMode.Coast && RefuelsAt( flight.Body[ship] );

    private void AdvanceAutomation( bool force = false ) {
        if ( !Frontier || !force && Tick % AutomationInterval != 0 ) return;
        bool duty = _dutyOrder;
        _dutyOrder = true;
        try {
            for ( int squad = 0; squad < SquadCount; ++squad ) {
                if ( !Automated( squad ) ) continue;
                switch ( Role( squad ) ) {
                    case HullRole.Prospector: ProspectorDuty( squad ); break;
                    case HullRole.Freighter: FreighterDuty( squad ); break;
                    case HullRole.Tanker: TankerDuty( squad ); break;
                }
            }
        } finally { _dutyOrder = duty; }
    }

    // Back to the nearest belt whenever the squad is anywhere else.
    private void ProspectorDuty( int squad ) {
        if ( !MiningBelt( SystemIndex, _squads[squad].Order.Body - 1 ) ) AssignBeltMiner( squad );
    }

    // An idle freighter takes the colony that runs out of food soonest and has no route feeding it yet.
    private void FreighterDuty( int squad ) {
        if ( !FoodActive || FoodRouteOf( squad ) >= 0 ) return;
        var unit = new FleetSelection( squad );
        Span<FoodFreightObservation> worlds = stackalloc FoodFreightObservation[_bodyStore.Poses.Length];
        for ( int body = 1; body < worlds.Length; ++body ) {
            bool needsRoute = _population[body] > 0 && !HomeworldExports( body ) && FoodRouteTo( body ) < 0 && CanReach( unit, body );
            worlds[body] = new( FoodStock( body ), needsRoute ? FoodRunway( body ) : int.MaxValue, FoodAccount( body ), needsRoute );
        }
        int exporter = HomeworldExports( Homeworld ) ? Homeworld : -1;
        // Dispatch is still sequential: validated execution claims the route before the next squad observes the world.
        if ( FreighterPolicy.Choose( worlds, exporter, AutoFoodWeeks ) is { } mission )
            SetFoodRoute( squad, mission.Origin, mission.Destination );
    }

    // Each tanker in the squad serves the nearest ship short of propellant away from port, or heads to the nearest port
    // to reload once it has delivered and nobody else needs it.
    private void TankerDuty( int squad ) {
        if ( !TrueScale ) return;
        var flight = _flight!;
        var pilots = _pilots!;
        ref var state = ref _squads[squad];
        for ( int ship = state.First; ship < state.First + state.Count; ++ship ) {
            if ( !Alive( ship ) || _ships.Orders[ship].FuelTarget != 0 ) continue;
            if ( AvailableTanker( ship ) && NearestStrandedAway( ship ) is >= 0 and var target && OrderFuelRendezvous( ship, target ) ) continue;
            if ( flight.CargoTons[ship] >= flight.CargoCapacity[ship] || AtPort( ship ) ||
                 pilots.Phase[ship] is not (PilotPhase.Arrived or PilotPhase.Trimming or PilotPhase.Idle) ) continue;
            int port = NearestPort( new( squad, ship ) );
            if ( port >= 0 ) Orbit( new( squad, ship ), port );
        }
    }

    // NearestStranded, leaving out ships that a port will refill by itself.
    private int NearestStrandedAway( int tanker ) {
        int best = -1;
        float distance = float.MaxValue;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( ship == tanker || !NeedsPropellant( ship ) || AtPort( ship ) || RescueUnderWay( ship ) ) continue;
            float d = WorldPoint.DistanceSquared( _ships.Positions[ship], _ships.Positions[tanker] );
            if ( d < distance ) { distance = d; best = ship; }
        }
        return best;
    }

    private int NearestPort( FleetSelection unit ) {
        int ship = RouteShip( unit ), best = -1;
        if ( ship < 0 ) return -1;
        float distance = float.MaxValue;
        for ( int body = 1; body < _bodyStore.Poses.Length; ++body ) {
            if ( !RefuelsAt( body ) || !CanReach( unit, body ) ) continue;
            float d = WorldPoint.DistanceSquared( _ships.Positions[ship], _bodyStore.Poses[body].Center );
            if ( d < distance ) { distance = d; best = body; }
        }
        return best;
    }
}
