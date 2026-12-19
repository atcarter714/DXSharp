using FleetBattler.Orbits;

namespace FleetBattler;

internal sealed partial class FleetSimulation {
    internal int FuelRecipient( FleetSelection unit ) {
        int ship = RouteShip( unit );
        if ( ship < 0 ) return -1;
        var order = EffectiveOrder( new( SquadronOf( ship ), ship ) );
        int target = order.FuelTarget - 1;
        return Alive( target ) && ShipGeneration( target ) == order.FuelGeneration ? target : -1;
    }

    // The Sol flight state, for qualification checks that need a ship's tanks.
    internal FlightStore? SolFlight => _flight;

    internal double FuelCargo( int ship ) => _flight is { } flight && Alive( ship ) ? flight.CargoTons[ship] : 0;

    // Transfer from the delivery hold to the drive tanks without adding or dropping mass.
    private void DrawFromFuelHold( int ship ) {
        var flight = _flight!;
        if ( flight.CargoTons[ship] <= 0 || flight.Mode[ship] != FlightMode.Coast ) return;
        var pilots = _pilots!;
        double capacity = ShipDrive( ship ).PropellantTons;
        double driveFuel = Math.Max( 0, flight.Tons[ship] - flight.InertTons( ship ) );
        var phase = pilots.Phase[ship];
        bool stranded = phase == PilotPhase.Stranded;
        bool closing = phase is PilotPhase.Closing or PilotPhase.Capturing;
        if ( !stranded && driveFuel >= capacity * (closing ? .45 : LowPropellantFraction) ) return;
        double reserve = 0;
        if ( FuelRecipient( new( SquadronOf( ship ), ship ) ) is >= 0 and var recipient ) {
            double targetFull = ShipDrive( recipient ).FullTons + flight.CargoTons[recipient];
            reserve = Math.Max( 0, targetFull - flight.Tons[recipient] );
        }
        double refillTarget = stranded ? capacity : capacity * (closing ? .70 : .45);
        if ( FeedDriveFromHold( flight, ship, refillTarget, reserve ) > 0 && stranded )
            pilots.Assign( flight, ship, pilots.Goal[ship] );
    }

    internal static double FeedDriveFromHold( FlightStore flight, int ship, double capacity, double reserve ) {
        double available = Math.Max( 0, flight.CargoTons[ship] - reserve );
        double tankSpace = capacity - (flight.Tons[ship] - flight.InertTons( ship ));
        double amount = Math.Clamp( tankSpace, 0, available );
        flight.CargoTons[ship] -= amount;
        return amount;
    }

    internal int CompletedFuelDeliveries { get; private set; }
    internal double DeliveredPropellantTons { get; private set; }
    internal int AbandonedFuelDeliveries { get; private set; }
    internal int LastAbandonedRecipient { get; private set; } = -1;

    // Early recovery capability: ordinary ships can donate compatible drive propellant.
    // Dedicated cargo tankers can later use the same rendezvous protocol.
    internal bool OrderFuelRendezvous( int donor, int recipient ) {
        if ( !TrueScale || donor == recipient || !Alive( donor ) || !Alive( recipient ) ||
             SideOf( donor ) != 0 || SideOf( recipient ) != 0 ) return false;
        var flight = _flight!;
        if ( FuelRecipient( new( SquadronOf( donor ), donor ) ) == recipient ) return true;
        if ( (flight.CargoCapacity[donor] > 0 ? flight.CargoTons[donor] <= 0 : flight.Tons[donor] <= flight.InertTons( donor )) ||
             flight.Tons[recipient] >= ShipDrive( recipient ).FullTons + flight.CargoTons[recipient] )
            return false;
        SetOrder( new( SquadronOf( donor ), donor ), new Order {
            Detached = true, FuelTarget = recipient + 1, FuelGeneration = ShipGeneration( recipient ),
            Body = (byte)(flight.Body[recipient] + 1), Target = _ships.Positions[recipient],
            Transfer = InTransit( _ships.Positions[donor], _ships.Positions[recipient] )
        } );
        LoadForDelivery( donor, recipient );
        return true;
    }

    // Share of the recipient's shortfall a tanker loads on top, for what its own drive and the recipient's drift use up.
    internal const double DeliveryMargin = 1.25, DeliveryReturnShare = .12;

    // A tanker leaving port unloads excess propellant to improve its range and leave room for its own reserve.
    private void LoadForDelivery( int donor, int recipient ) {
        var flight = _flight!;
        var pilots = _pilots!;
        if ( flight.CargoCapacity[donor] <= 0 || flight.Mode[donor] != FlightMode.Coast || !RefuelsAt( flight.Body[donor] ) ||
             pilots.Phase[donor] is not (PilotPhase.Planning or PilotPhase.Arrived or PilotPhase.Trimming) ) return;
        double full = ShipDrive( recipient ).FullTons + flight.CargoTons[recipient];
        double reserve = RefuelsAt( flight.Body[recipient] ) ? 0 : ShipDrive( donor ).PropellantTons * DeliveryReturnShare;
        double load = Math.Min( flight.CargoCapacity[donor], Math.Max( 0, full - flight.Tons[recipient] ) * DeliveryMargin + reserve );
        double unload = flight.CargoTons[donor] - load;
        if ( unload <= 0 ) return;
        flight.CargoTons[donor] = load;
        flight.Tons[donor] -= unload;
    }

    // ----- Rescue: the orders panel's one-button tanker dispatch -----

    // Share of a full tank below which the HUD offers a rescue, as well as for any ship its pilot has stranded.
    internal const float LowPropellantFraction = .2f;

    // Whether a friendly ship is stranded or running low and could take on propellant.
    internal bool NeedsPropellant( int ship ) {
        if ( !TrueScale || !Alive( ship ) || SideOf( ship ) != 0 ) return false;
        var flight = _flight!;
        var drive = ShipDrive( ship );
        if ( flight.Tons[ship] >= drive.FullTons + flight.CargoTons[ship] ) return false;
        if ( _pilots!.Phase[ship] == PilotPhase.Stranded ) return true;
        double left = flight.Tons[ship] - flight.InertTons( ship );
        return drive.PropellantTons > 0 && left < drive.PropellantTons * LowPropellantFraction;
    }

    // A friendly tanker with fuel in its hold and no delivery already under way.
    internal bool AvailableTanker( int ship ) => TrueScale && Alive( ship ) && SideOf( ship ) == 0 &&
        Role( SquadronOf( ship ) ) == HullRole.Tanker && _flight!.CargoTons[ship] > 0 && _ships.Orders[ship].FuelTarget == 0;

    // Whether some tanker is already flying fuel to this ship.
    internal bool RescueUnderWay( int ship ) {
        for ( int donor = 0; donor < Count; ++donor )
            if ( Alive( donor ) && FuelRecipient( new( SquadronOf( donor ), donor ) ) == ship ) return true;
        return false;
    }

    // The nearest available tanker to a ship, or -1.
    internal int NearestTanker( int recipient ) {
        int best = -1;
        float distance = float.MaxValue;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( ship == recipient || !AvailableTanker( ship ) ) continue;
            float d = WorldPoint.DistanceSquared( _ships.Positions[ship], _ships.Positions[recipient] );
            if ( d < distance ) { distance = d; best = ship; }
        }
        return best;
    }

    // The nearest ship short of propellant that no tanker is serving yet, or -1.
    internal int NearestStranded( int tanker ) {
        int best = -1;
        float distance = float.MaxValue;
        for ( int ship = 0; ship < Count; ++ship ) {
            if ( ship == tanker || !NeedsPropellant( ship ) || RescueUnderWay( ship ) ) continue;
            float d = WorldPoint.DistanceSquared( _ships.Positions[ship], _ships.Positions[tanker] );
            if ( d < distance ) { distance = d; best = ship; }
        }
        return best;
    }

    // Why the selection cannot start a rescue, or null when the RESCUE button would send a tanker.
    internal string? RescueBlock( ReadOnlySpan<bool> selected ) {
        if ( !TrueScale ) return "RESCUE NEEDS THE SOLAR FLIGHT MODEL";
        bool tanker = false, needy = false, served = false;
        for ( int ship = 0; ship < Math.Min( Count, selected.Length ); ++ship ) {
            if ( !selected[ship] ) continue;
            if ( AvailableTanker( ship ) ) {
                tanker = true;
                if ( NearestStranded( ship ) >= 0 ) return null;
            } else if ( NeedsPropellant( ship ) ) {
                needy = true;
                if ( RescueUnderWay( ship ) ) served = true;
                else if ( NearestTanker( ship ) >= 0 ) return null;
            }
        }
        return served ? "TANKER ALREADY ON THE WAY" : tanker ? "NO SHIP NEEDS PROPELLANT" : needy ? "NO LOADED TANKER AVAILABLE" : "SELECT A STRANDED SHIP OR A TANKER";
    }

    // Selected tankers fly to the nearest ships short of propellant; selected ships short of propellant call the nearest
    // free tanker. Returns how many deliveries started.
    internal int Rescue( ReadOnlySpan<bool> selected ) {
        if ( !TrueScale ) return 0;
        // A rescue keeps automated tankers on AUTO: it is the work they would pick themselves.
        bool duty = _dutyOrder;
        _dutyOrder = true;
        int sent = 0;
        for ( int ship = 0; ship < Math.Min( Count, selected.Length ); ++ship ) {
            if ( !selected[ship] ) continue;
            if ( AvailableTanker( ship ) ) {
                if ( NearestStranded( ship ) is >= 0 and var recipient && OrderFuelRendezvous( ship, recipient ) ) ++sent;
            } else if ( NeedsPropellant( ship ) && !RescueUnderWay( ship ) && NearestTanker( ship ) is >= 0 and var donor &&
                        OrderFuelRendezvous( donor, ship ) ) ++sent;
        }
        _dutyOrder = duty;
        return sent;
    }

    // Friendly ships short of propellant with no tanker on the way, for the alert.
    internal int AwaitingRescue {
        get {
            if ( !TrueScale ) return 0;
            int count = 0;
            for ( int ship = 0; ship < Count; ++ship )
                if ( NeedsPropellant( ship ) && _pilots!.Phase[ship] == PilotPhase.Stranded && !RescueUnderWay( ship ) ) ++count;
            return count;
        }
    }

    // Transfer only when both ships are coasting in the same reference frame, at a safe
    // rendezvous distance and matched velocity. Keep at least half the donor's current
    // propellant; this is a conservative sharing policy, not a guaranteed return budget.
    internal static double SharePropellant( FlightStore flight, int donor, int recipient, double recipientFullTons ) {
        if ( donor == recipient || (uint)donor >= (uint)flight.Count || (uint)recipient >= (uint)flight.Count ||
             !CanTransferFuel( flight, donor, recipient ) ) return 0;
        double cargo = flight.CargoTons[donor];
        double available = flight.CargoCapacity[donor] > 0 ? cargo : Math.Max( 0, flight.Tons[donor] - flight.InertTons( donor ) ) * .5;
        double amount = Math.Min( available, Math.Max( 0, recipientFullTons + flight.CargoTons[recipient] - flight.Tons[recipient] ) );
        if ( amount <= 0 || !double.IsFinite( amount ) ) return 0;
        if ( flight.CargoCapacity[donor] > 0 ) flight.CargoTons[donor] -= amount;
        flight.Tons[donor] -= amount;
        flight.Tons[recipient] += amount;
        return amount;
    }

    private static bool CanTransferFuel( FlightStore flight, int donor, int recipient ) =>
        flight.Mode[donor] == FlightMode.Coast && flight.Mode[recipient] == FlightMode.Coast &&
        flight.Body[donor] == flight.Body[recipient] &&
        (flight.Position[donor] - flight.Position[recipient]).LengthSquared <= 15 * 15 &&
        (flight.Velocity[donor] - flight.Velocity[recipient]).LengthSquared <= .020 * .020;

    private void AdvanceFuelRendezvous( ) {
        if ( !TrueScale ) return;
        var flight = _flight!;
        var pilots = _pilots!;
        for ( int donor = 0; donor < Count; ++donor ) {
            if ( !Alive( donor ) ) continue;
            ref var order = ref _ships.Orders[donor];
            if ( order.FuelTarget == 0 ) continue;
            int recipient = order.FuelTarget - 1;
            bool valid = Alive( recipient ) && ShipGeneration( recipient ) == order.FuelGeneration &&
                SideOf( donor ) == 0 && SideOf( recipient ) == 0;
            bool ready = valid && CanTransferFuel( flight, donor, recipient );
            if ( valid && !ready && pilots.Phase[donor] == PilotPhase.Stranded ) {
                // The donor can't make the trip (or ran its own tanks dry on the way): end the delivery so the ship it
                // was flying to can call another tanker, and so the donor shows up as a ship needing rescue itself.
                ++AbandonedFuelDeliveries;
                LastAbandonedRecipient = recipient;
                valid = false;
            } else if ( valid && !ready && pilots.Phase[donor] != PilotPhase.Arrived ) continue;
            if ( valid ) {
                double full = ShipDrive( recipient ).FullTons;
                if ( flight.Tons[recipient] < full + flight.CargoTons[recipient] && (flight.CargoTons[donor] > 0 || flight.CargoCapacity[donor] == 0 && flight.Tons[donor] > flight.InertTons( donor )) ) {
                    double amount = SharePropellant( flight, donor, recipient, full );
                    if ( amount <= 0 ) {
                        // The pilot's normal arrival slack is wider than the transfer envelope.
                        // Replan rather than holding an unusable rendezvous indefinitely.
                        pilots.Assign( flight, donor, PilotGoal.Meet( recipient, 5 ) );
                        continue;
                    }
                    // Move the remaining reserve into the drive before planning the next leg.
                    if ( flight.CargoCapacity[donor] > 0 )
                        FeedDriveFromHold( flight, donor, ShipDrive( donor ).PropellantTons, 0 );
                    ++CompletedFuelDeliveries;
                    DeliveredPropellantTons += amount;
                    if ( pilots.Phase[recipient] == PilotPhase.Stranded )
                        pilots.Assign( flight, recipient, pilots.Goal[recipient] );
                }
            }
            // Preserve actual position and velocity. End the delivery with an orbit order
            // at the donor's current radius rather than snapping back to its previous squad.
            int body = flight.Body[donor];
            order = default; // Clear the delivery before SolOrder can reuse an existing order.
            order = SolOrder( new( SquadronOf( donor ), donor ), body, false, null, (float)flight.Position[donor].Length );
            PlanSol( new( SquadronOf( donor ), donor ) );
        }
    }
}
