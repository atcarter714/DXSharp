namespace FleetBattler.Orbits;

// A heliocentric transfer between two planets: when to leave and arrive, and the hyperbolic excess velocity (km/s,
// relative to each planet) the ship needs leaving one and has arriving at the other.
internal readonly record struct TransferWindow( double Departure, double Arrival, Vector3d DepartureExcess, Vector3d ArrivalExcess ) {
    internal bool Valid => Arrival > Departure;
    internal double Cost => DepartureExcess.Length + ArrivalExcess.Length;
}

// A burn out of a circular parking orbit onto a departure hyperbola, and the parking orbit it is made from.
internal readonly record struct DepartureBurn( Maneuver Burn, Vector3d Periapsis, Vector3d Normal, double CircularSpeed ) {
    // Where a ship on the parking orbit is at time t, so it reaches the periapsis at the burn's centre.
    internal (Vector3d Position, Vector3d Velocity) ParkingState( double t ) {
        double radius = Periapsis.Length, angle = CircularSpeed / radius * (t - Burn.Time);
        var along = Vector3d.Cross( Normal, Periapsis ).Normalized;
        return (Vector3d.Rotate( Periapsis, Normal, angle ), Vector3d.Rotate( along, Normal, angle ) * CircularSpeed);
    }
}

// Planning real transfers, the way mission designers do with patched conics:
//
// 1. Search for a launch window: Lambert's problem for every pairing of departure date and flight time, keeping the one
//    with the least hyperbolic excess at both ends. Windows come round once a synodic period (26 months for Mars), so
//    the date matters as much as the ship.
// 2. Leave the parking orbit at the right point: a burn at periapsis of the departure hyperbola, placed so the
//    hyperbola's outgoing asymptote points along the excess velocity. Burning deep in the planet's gravity well gets
//    the Oberth effect for free. The burn follows the velocity, since a ship's thrust takes half an hour or so to give
//    it escape speed.
// 3. Correct on the way: a finite burn and the planet's pull leave the ship a little off, so a Lambert solve from where
//    it really is to where the target will be fixes the course. Real missions fly two or three of these.
// 4. Capture at the far end: a retrograde burn at periapsis that leaves the ship bound.
//
// Every result is a Maneuver for the FlightSystem to fly, so the plan and the flight use the same physics.
internal static class TransferPlanner {
    // The cheapest window between two planets (bodies about the star) departing in [earliest, earliest + span] every
    // step seconds, with flight times from shortest to longest every flightStep seconds.
    internal static TransferWindow Search( Ephemeris system, int from, int to, double earliest, double span, double step,
        double shortest, double longest, double flightStep ) {
        TransferWindow best = default;
        double bestCost = double.PositiveInfinity, sun = system.Mu[0];
        for ( double departure = earliest; departure <= earliest + span; departure += step ) {
            var (r1, v1) = system.StateOf( from, departure );
            for ( double flight = shortest; flight <= longest; flight += flightStep ) {
                var (r2, v2) = system.StateOf( to, departure + flight );
                var solution = Lambert.Solve( r1, r2, flight, sun, Vector3d.UnitZ );
                if ( !solution.Valid ) continue;
                var leaving = solution.Departure - v1;
                var arriving = solution.Arrival - v2;
                double cost = leaving.Length + arriving.Length;
                if ( cost < bestCost ) {
                    bestCost = cost;
                    best = new( departure, departure + flight, leaving, arriving );
                }
            }
        }
        return best;
    }

    // The departure burn from a circular parking orbit of radius parkingRadius about a body of gravitational parameter mu,
    // centred at time node, onto the hyperbola that leaves with excess velocity excess. The parking orbit is the one in
    // the plane of the excess velocity that runs prograde about the ecliptic pole.
    internal static DepartureBurn Departure( double mu, double parkingRadius, Vector3d excess, double node ) {
        double speed = excess.Length;
        var away = excess / speed;
        var normal = Vector3d.UnitZ - away * away.Z;
        normal = normal.LengthSquared > 1e-12 ? normal.Normalized : Vector3d.Cross( away, Vector3d.UnitX ).Normalized;
        // The asymptote lies a turn of acos(-1/e) past periapsis; rotate the excess direction back by that much.
        double eccentricity = 1 + parkingRadius * speed * speed / mu, turn = Math.Acos( -1 / eccentricity );
        var periapsis = Vector3d.Rotate( away, normal, -turn );
        var along = Vector3d.Cross( normal, periapsis );
        double circular = Kepler.CircularSpeed( mu, parkingRadius );
        double burn = Math.Sqrt( speed * speed + 2 * mu / parkingRadius ) - circular;
        return new( new( node, along * burn, Steering.Prograde ), periapsis * parkingRadius, normal, circular );
    }

    // Tunes a departure burn for the ship that will fly it. A ship that needs half an hour to reach escape speed loses
    // some of its burn to gravity and leaves along a turned asymptote, so the impulsive plan falls short. This flies copies
    // of the ship (store row ship, at time now) through the burn, reads the hyperbola each copy is left on, and adjusts:
    // more delta-v by Newton's rule on v∞² = v² - 2μ/r, and an earlier or later start to swing the asymptote round
    // onto the excess velocity wanted. Flight planners do this with their own simulators; here it is the game's own.
    internal static Maneuver Refine( Ephemeris system, FlightStore store, int ship, double now, Maneuver burn, Vector3d excess, int rounds = 5 ) {
        int body = store.Body[ship];
        double mu = system.Mu[body], wanted = excess.Length;
        var away = excess / wanted;
        double rate = store.Velocity[ship].Length / store.Position[ship].Length;
        var trial = new FlightStore( 1 );
        for ( int round = 0; round < rounds; ++round ) {
            trial.Clear( );
            trial.AddCopy( store, ship );
            trial.Schedule( 0, burn );
            double end = burn.Time + trial.BurnSeconds( 0, burn.DeltaV.Length ) + 60;
            if ( end <= now ) break;
            FlightSystem.Advance( system, trial, 0, now, end - now );
            if ( trial.Body[0] != body || trial.Mode[0] != FlightMode.Coast ) break;
            var orbit = Kepler.Elements( trial.Position[0], trial.Velocity[0], mu, end );
            if ( orbit.Bound ) {
                burn = burn with { DeltaV = burn.DeltaV * 1.1 };
                continue;
            }
            var (p, q) = Kepler.Axes( orbit );
            double turn = Math.Acos( -1 / orbit.Eccentricity ), speed = Math.Sqrt( -mu / orbit.SemiMajorAxis );
            var asymptote = p * Math.Cos( turn ) + q * Math.Sin( turn );
            var normal = Vector3d.Cross( p, q );
            double angle = Math.Atan2( Vector3d.Dot( normal, Vector3d.Cross( asymptote, away ) ), Vector3d.Dot( asymptote, away ) );
            double fast = Math.Sqrt( speed * speed + 2 * mu / orbit.Periapse ), size = burn.DeltaV.Length;
            double more = (wanted - speed) * speed / fast;
            burn = burn with { Time = burn.Time + angle / rate, DeltaV = burn.DeltaV * ((size + more) / size) };
        }
        return burn;
    }

    // A course correction for a ship at a heliocentric state at time now, to reach the point aim (relative to the star)
    // at time arrival. The delta-v is the same in any frame that moves without turning, so it applies about whatever body
    // the ship is coasting around.
    internal static Vector3d Correction( Ephemeris system, Vector3d position, Vector3d velocity, double now, Vector3d aim, double arrival ) {
        var solution = Lambert.Solve( position, aim, arrival - now, system.Mu[0], Vector3d.UnitZ );
        return solution.Valid ? solution.Departure - velocity : Vector3d.Zero;
    }

    // A capture burn for a ship arriving on a state about a body of gravitational parameter mu at time now: retrograde at
    // the coming periapsis, leaving an orbit with the given apoapsis (km from the body's centre). No burn if the ship is
    // already past periapsis or the apoapsis is inside it.
    internal static Maneuver Capture( double mu, Vector3d position, Vector3d velocity, double now, double apoapsis ) {
        var orbit = Kepler.Elements( position, velocity, mu, now );
        double toPeriapsis = -orbit.MeanAnomaly / orbit.MeanMotion( mu );
        if ( orbit.Bound ) toPeriapsis = Math.IEEERemainder( toPeriapsis, orbit.Period( mu ) );
        if ( toPeriapsis < 0 ) toPeriapsis += orbit.Bound ? orbit.Period( mu ) : double.NaN;
        double radius = orbit.Periapse;
        if ( !(toPeriapsis >= 0) || apoapsis <= radius ) return new( now, Vector3d.Zero );
        var (_, fast) = Kepler.State( orbit, mu, now + toPeriapsis );
        double speed = fast.Length, wanted = Math.Sqrt( mu * (2 / radius - 2 / (radius + apoapsis)) );
        return new( now + toPeriapsis, fast / speed * (wanted - speed) );
    }
}
