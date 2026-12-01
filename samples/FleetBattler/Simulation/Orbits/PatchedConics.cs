namespace FleetBattler.Orbits;

// A coasting ship: its position and velocity relative to the body whose sphere of influence holds it, at a time.
internal readonly record struct CoastState( int Body, Vector3d Position, Vector3d Velocity, double Time );

internal enum CoastEvent : byte { None, Entered, Left, Impact }

// One change on a coast: the time, the kind, the body the ship was about and the one it is about now, and the state
// relative to the new body.
internal readonly record struct SphereChange( double Time, CoastEvent Event, int From, int To, Vector3d Position, Vector3d Velocity );

// Patched conics: a coasting ship follows an exact conic about one body until it crosses into a moon's or planet's
// sphere of influence, or out of its own body's, and then continues on a conic about the new body. This is how real
// missions are first planned, and it is what makes gravity assists happen by themselves: a ship that falls through a
// planet's sphere leaves it with the same speed relative to the planet but turned, and so with a different speed
// about the Sun. Being exact between crossings, it holds at any time warp; the only work is finding the crossings.
internal static class PatchedConics {
    // How many steps a coast may take, so a pathological orbit cannot stall a tick.
    internal const int MaxSteps = 4096;

    // The deepest body whose sphere of influence holds a point given relative to the star, at time t.
    internal static int Dominant( Ephemeris system, Vector3d point, double t ) {
        int body = 0;
        for ( bool deeper = true; deeper; ) {
            deeper = false;
            var center = system.PositionOf( body, t );
            for ( int child = body + 1; child < system.Count; ++child ) {
                if ( system.Parent[child] != body || system.SphereOfInfluence[child] <= 0 ) continue;
                if ( Vector3d.Distance( center + system.Local( child, t ).Position, point ) < system.SphereOfInfluence[child] ) {
                    body = child;
                    deeper = true;
                    break;
                }
            }
        }
        return body;
    }

    // A state given relative to the star, expressed about the body whose sphere holds it.
    internal static CoastState Capture( Ephemeris system, Vector3d position, Vector3d velocity, double t ) {
        int body = Dominant( system, position, t );
        var (center, motion) = system.StateOf( body, t );
        return new( body, position - center, velocity - motion, t );
    }

    // The same state relative to the star.
    internal static (Vector3d Position, Vector3d Velocity) Heliocentric( Ephemeris system, in CoastState state ) {
        var (center, motion) = system.StateOf( state.Body, state.Time );
        return (center + state.Position, motion + state.Velocity);
    }

    // Coasts a ship for seconds, crossing spheres of influence as it meets them, and writes each crossing to changes
    // (as many as fit; count says how many happened). The coast stops early at an impact.
    internal static CoastState Coast( Ephemeris system, CoastState state, double seconds, Span<SphereChange> changes, out int count ) {
        count = 0;
        double end = state.Time + seconds;
        for ( int step = 0; step < MaxSteps && state.Time < end; ++step ) {
            double h = Math.Min( SafeStep( system, state ), end - state.Time );
            var next = Advance( system, state, h );
            var change = Crossing( system, state, next );
            if ( change == CoastEvent.None ) { state = next; continue; }
            // Bisect for the moment of the crossing; the step was short enough that only one boundary lies inside it.
            double low = 0, high = h;
            for ( int i = 0; i < 60 && high - low > 1e-3; ++i ) {
                double mid = (low + high) / 2;
                if ( Crossing( system, state, Advance( system, state, mid ) ) == CoastEvent.None ) low = mid; else high = mid;
            }
            var at = Advance( system, state, high );
            int from = state.Body;
            if ( change == CoastEvent.Impact ) {
                if ( count < changes.Length ) changes[count] = new( at.Time, change, from, from, at.Position, at.Velocity );
                ++count;
                return at;
            }
            var (position, velocity) = Heliocentric( system, at );
            int to = change == CoastEvent.Left ? system.Parent[from] : Entered( system, at );
            var (center, motion) = system.StateOf( to, at.Time );
            state = new( to, position - center, velocity - motion, at.Time );
            if ( count < changes.Length ) changes[count] = new( at.Time, change, from, to, state.Position, state.Velocity );
            ++count;
        }
        return state;
    }

    private static CoastState Advance( Ephemeris system, in CoastState state, double h ) {
        var (position, velocity) = Kepler.Propagate( state.Position, state.Velocity, system.Mu[state.Body], h );
        return new( state.Body, position, velocity, state.Time + h );
    }

    private static CoastEvent Crossing( Ephemeris system, in CoastState before, in CoastState after ) {
        int body = after.Body;
        if ( after.Position.Length < system.Radius[body] ) return CoastEvent.Impact;
        if ( body != 0 && after.Position.Length > system.SphereOfInfluence[body] ) return CoastEvent.Left;
        return Entered( system, after ) >= 0 ? CoastEvent.Entered : CoastEvent.None;
    }

    // The moon (or planet) whose sphere now holds the ship, or -1.
    private static int Entered( Ephemeris system, in CoastState state ) {
        for ( int child = state.Body + 1; child < system.Count; ++child ) {
            if ( system.Parent[child] != state.Body || system.SphereOfInfluence[child] <= 0 ) continue;
            if ( Vector3d.Distance( system.Local( child, state.Time ).Position, state.Position ) < system.SphereOfInfluence[child] ) return child;
        }
        return -1;
    }

    // A step short enough that the ship cannot cross a sphere boundary and come back out within it: half the time it
    // would take to close the gap to the nearest boundary at the pair's current closing speed, never below one second.
    // A bound orbit that stays inside its sphere and away from every moon can take a large step.
    private static double SafeStep( Ephemeris system, in CoastState state ) {
        int body = state.Body;
        double mu = system.Mu[body], r = state.Position.Length, speed = state.Velocity.Length;
        double step = double.PositiveInfinity;
        double alpha = 2 / r - speed * speed / mu;
        // Apsides from energy and angular momentum, which stay defined for a straight fall where the elements do not.
        double semiLatus = Vector3d.Cross( state.Position, state.Velocity ).LengthSquared / mu;
        double eccentricity = Math.Sqrt( Math.Max( 0, 1 - semiLatus * alpha ) );
        double periapsis = semiLatus / (1 + eccentricity);
        double apoapsis = alpha > 0 && eccentricity < 1 ? semiLatus / (1 - eccentricity) : alpha > 0 ? 2 / alpha : double.PositiveInfinity;
        if ( body != 0 && apoapsis >= system.SphereOfInfluence[body] )
            step = Math.Min( step, (system.SphereOfInfluence[body] - r) / Math.Max( speed, 1e-6 ) * .5 );
        // Sampling a curved path: a few dozen steps per orbit keep the bisection bracketing one crossing.
        if ( alpha > 0 ) step = Math.Min( step, Math.Tau / Math.Sqrt( mu * alpha * alpha * alpha ) / 48 );
        if ( periapsis < system.Radius[body] ) step = Math.Min( step, Math.Max( r - system.Radius[body], 1 ) / Math.Max( speed, 1e-6 ) * .5 );
        for ( int child = body + 1; child < system.Count; ++child ) {
            if ( system.Parent[child] != body || system.SphereOfInfluence[child] <= 0 ) continue;
            var (position, velocity) = system.Local( child, state.Time );
            double gap = Vector3d.Distance( position, state.Position ) - system.SphereOfInfluence[child];
            double closing = (velocity - state.Velocity).Length + Math.Sqrt( 2 * mu / Math.Max( r, system.Radius[body] ) ) * .1;
            step = Math.Min( step, Math.Max( gap, 0 ) / Math.Max( closing, 1e-6 ) * .5 );
        }
        return Math.Max( step, 1 );
    }
}
