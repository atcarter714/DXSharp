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

    internal double FuelCargo( int ship ) => _flight is { } flight && Alive( ship ) ? flight.CargoTons[ship] : 0;

    internal int CompletedFuelDeliveries { get; private set; }
    internal double DeliveredPropellantTons { get; private set; }

    // Early recovery capability: ordinary ships can donate compatible drive propellant.
    // Dedicated cargo tankers can later use the same rendezvous protocol.
    internal bool OrderFuelRendezvous( int donor, int recipient ) {
        if ( !TrueScale || donor == recipient || !Alive( donor ) || !Alive( recipient ) ||
             SideOf( donor ) != 0 || SideOf( recipient ) != 0 ) return false;
        var flight = _flight!;
        if ( (flight.CargoCapacity[donor] > 0 ? flight.CargoTons[donor] <= 0 : flight.Tons[donor] <= flight.InertTons( donor )) ||
             flight.Tons[recipient] >= ShipDrive( Role( SquadronOf( recipient ) ), flight.Faction[recipient] ).FullTons + flight.CargoTons[recipient] )
            return false;
        SetOrder( new( SquadronOf( donor ), donor ), new Order {
            Detached = true, FuelTarget = recipient + 1, FuelGeneration = ShipGeneration( recipient ),
            Body = (byte)(flight.Body[recipient] + 1), Target = _ships.Positions[recipient],
            Transfer = InTransit( _ships.Positions[donor], _ships.Positions[recipient] )
        } );
        return true;
    }

    // Transfer only when both ships are coasting in the same reference frame, at a safe
    // rendezvous distance and matched velocity. Keep at least half the donor's current
    // propellant; this is a conservative sharing policy, not a guaranteed return budget.
    internal static double SharePropellant( FlightStore flight, int donor, int recipient, double recipientFullTons ) {
        if ( donor == recipient || (uint)donor >= (uint)flight.Count || (uint)recipient >= (uint)flight.Count ||
             flight.Mode[donor] != FlightMode.Coast || flight.Mode[recipient] != FlightMode.Coast ||
             flight.Body[donor] != flight.Body[recipient] ||
             (flight.Position[donor] - flight.Position[recipient]).Length > 15 ||
             (flight.Velocity[donor] - flight.Velocity[recipient]).Length > .020 ) return 0;
        double cargo = flight.CargoTons[donor];
        double available = flight.CargoCapacity[donor] > 0 ? cargo : Math.Max( 0, flight.Tons[donor] - flight.InertTons( donor ) ) * .5;
        double amount = Math.Min( available, Math.Max( 0, recipientFullTons + flight.CargoTons[recipient] - flight.Tons[recipient] ) );
        if ( amount <= 0 || !double.IsFinite( amount ) ) return 0;
        if ( flight.CargoCapacity[donor] > 0 ) flight.CargoTons[donor] -= amount;
        flight.Tons[donor] -= amount;
        flight.Tons[recipient] += amount;
        return amount;
    }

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
            if ( valid && pilots.Phase[donor] != PilotPhase.Arrived ) continue;
            if ( valid ) {
                double full = ShipDrive( Role( SquadronOf( recipient ) ), flight.Faction[recipient] ).FullTons;
                if ( flight.Tons[recipient] < full + flight.CargoTons[recipient] && (flight.CargoTons[donor] > 0 || flight.CargoCapacity[donor] == 0 && flight.Tons[donor] > flight.InertTons( donor )) ) {
                    double amount = SharePropellant( flight, donor, recipient, full );
                    if ( amount <= 0 ) {
                        // The pilot's normal arrival slack is wider than the transfer envelope.
                        // Replan rather than holding an unusable rendezvous indefinitely.
                        pilots.Assign( flight, donor, PilotGoal.Meet( recipient, 5 ) );
                        continue;
                    }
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
