namespace FleetBattler.Orbits;

// Runs the same first-leg planner against one scratch row. Subsequent legs are planned in flight as usual.
sealed class OrbitOrderPreview {
    readonly FlightStore _flight = new( 1 );
    readonly PilotStore _pilot = new( 1 );

    internal bool CanStart( Ephemeris system, FlightStore source, int ship, in PilotGoal goal, double now, double turnSeconds ) =>
        Check( system, source, ship, goal, now, turnSeconds ) == OrbitPreviewBlock.None;

    // Why the first leg can't start now, so a refused order can say so.
    internal OrbitPreviewBlock Check( Ephemeris system, FlightStore source, int ship, in PilotGoal goal, double now, double turnSeconds ) {
        // The integrator must finish the current finite burn before a new trajectory can be evaluated.
        if ( source.Mode[ship] != FlightMode.Coast ) return OrbitPreviewBlock.Burning;
        _flight.Clear( );
        int row = _flight.AddCopy( source, ship );
        _pilot.TurnSeconds = turnSeconds;
        _pilot.Assign( _flight, row, goal );
        Pilot.Update( system, _flight, _pilot, row, now );
        if ( _pilot.Phase[row] == PilotPhase.Stranded ) return OrbitPreviewBlock.NoRoute;
        return !_flight.Planned[row] || _flight.Plan[row].DeltaV.Length <= _flight.DeltaVLeft( row ) ? OrbitPreviewBlock.None : OrbitPreviewBlock.Propellant;
    }
}

enum OrbitPreviewBlock : byte { None, Burning, NoRoute, Propellant }
