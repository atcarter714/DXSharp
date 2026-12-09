namespace FleetBattler.Orbits;

// Lambert's problem: the conic that carries a ship from r1 to r2 in a given time about one body. This is how a real
// transfer is planned. Pick a departure date and an arrival date, solve for the departure and arrival velocities, and
// the burns are the differences from the velocities the ship already has and the one it must match. Universal variables
// (Curtis, Orbital Mechanics for Engineering Students, algorithm 5.2), solved by bisection on z, which is slower than
// Newton but cannot diverge. A transfer may also go round the body whole times first, the way one ship catches another
// in the same orbit: each extra revolution is its own band of z, with a shortest flight time in the middle and two
// transfers, a lower-energy and a higher-energy one, for any time longer than that.
internal static class Lambert {
    internal readonly record struct Solution( Vector3d Departure, Vector3d Arrival, bool Valid );

    // normal is the side the transfer goes round on: a prograde transfer about the Sun passes r1 to r2 counter-clockwise
    // seen from +z, so normal = UnitZ for a prograde transfer and -UnitZ for a retrograde one.
    internal static Solution Solve( Vector3d r1, Vector3d r2, double seconds, double mu, Vector3d normal, int revolutions = 0, bool upper = false ) {
        double d1 = r1.Length, d2 = r2.Length;
        if ( seconds <= 0 || d1 <= 0 || d2 <= 0 ) return default;
        double cos = Math.Clamp( Vector3d.Dot( r1, r2 ) / (d1 * d2), -1, 1 );
        double sweep = Math.Acos( cos );
        if ( Vector3d.Dot( Vector3d.Cross( r1, r2 ), normal ) < 0 ) sweep = Math.Tau - sweep;
        double sin = Math.Sin( sweep );
        // Exactly opposite points leave the plane of the transfer undefined.
        if ( Math.Abs( sin ) < 1e-9 || 1 - cos < 1e-12 ) return default;
        double a = sin * Math.Sqrt( d1 * d2 / (1 - cos) );
        double rootMu = Math.Sqrt( mu );
        if ( revolutions > 0 ) return Around( r1, r2, d1, d2, a, seconds, mu, revolutions, upper );

        double Y( double z ) {
            var (c, s) = Kepler.Stumpff( z );
            return d1 + d2 + a * (z * s - 1) / Math.Sqrt( c );
        }
        double F( double z ) {
            var (c, s) = Kepler.Stumpff( z );
            double y = d1 + d2 + a * (z * s - 1) / Math.Sqrt( c );
            return Math.Pow( y / c, 1.5 ) * s + a * Math.Sqrt( y ) - rootMu * seconds;
        }

        double high = 4 * Math.PI * Math.PI * (1 - 1e-9);
        double low = -4 * Math.PI * Math.PI;
        // Below some z, y turns negative and the transfer is impossible; move the lower bound up past it.
        if ( a > 0 && Y( low ) < 0 ) {
            double bad = low, good = high;
            for ( int i = 0; i < 200; ++i ) {
                double mid = (bad + good) / 2;
                if ( Y( mid ) < 0 ) bad = mid; else good = mid;
            }
            low = good;
        }
        // A short flight time needs a strongly hyperbolic transfer; widen the bracket until it holds the answer.
        for ( int i = 0; i < 60 && F( low ) > 0; ++i ) {
            double next = low * 2 - 1;
            if ( a > 0 && Y( next ) < 0 ) break;
            low = next;
        }
        if ( !(F( low ) <= 0 && F( high ) >= 0) ) return default;
        for ( int i = 0; i < 300; ++i ) {
            double mid = (low + high) / 2;
            if ( F( mid ) < 0 ) low = mid; else high = mid;
            if ( high - low < 1e-13 * Math.Max( 1, Math.Abs( mid ) ) ) break;
        }
        return Velocities( r1, r2, d1, d2, a, mu, Y( (low + high) / 2 ) );
    }

    private static Solution Velocities( Vector3d r1, Vector3d r2, double d1, double d2, double a, double mu, double y ) {
        double f = 1 - y / d1, g = a * Math.Sqrt( y / mu ), gDot = 1 - y / d2;
        return new( (r2 - r1 * f) / g, (r2 * gDot - r1) / g, true );
    }

    private const int Samples = 256;

    // The transfer that goes round revolutions whole times first. Its band of z runs between (2πN)² and (2π(N+1))²,
    // where the flight time rises without bound at both ends; the shortest time is found by sampling and a golden-section
    // search, and the time wanted on the low (or high) side of it by bisection.
    private static Solution Around( Vector3d r1, Vector3d r2, double d1, double d2, double a, double seconds, double mu, int revolutions, bool high ) {
        double rootMu = Math.Sqrt( mu );
        double Y( double z ) {
            var (c, s) = Kepler.Stumpff( z );
            return d1 + d2 + a * (z * s - 1) / Math.Sqrt( c );
        }
        double T( double z ) {
            var (c, s) = Kepler.Stumpff( z );
            if ( !(c > 0) ) return double.PositiveInfinity;
            double y = d1 + d2 + a * (z * s - 1) / Math.Sqrt( c );
            if ( !(y > 0) ) return double.PositiveInfinity;
            double t = (Math.Pow( y / c, 1.5 ) * s + a * Math.Sqrt( y )) / rootMu;
            return double.IsFinite( t ) ? t : double.PositiveInfinity;
        }
        double from = Math.Pow( Math.Tau * revolutions, 2 ), to = Math.Pow( Math.Tau * (revolutions + 1), 2 );
        double step = (to - from) / Samples;
        int best = -1;
        double bestTime = double.PositiveInfinity;
        for ( int i = 1; i < Samples; ++i ) {
            double t = T( from + step * i );
            if ( t < bestTime ) (best, bestTime) = (i, t);
        }
        if ( best < 0 ) return default;
        double left = from + step * (best - 1), right = from + step * (best + 1);
        const double golden = 0.6180339887498949;
        for ( int i = 0; i < 100 && right - left > 1e-12 * right; ++i ) {
            double x1 = right - golden * (right - left), x2 = left + golden * (right - left);
            if ( T( x1 ) < T( x2 ) ) right = x2; else left = x1;
        }
        double bottom = (left + right) / 2;
        if ( !(T( bottom ) <= seconds) ) return default;
        // Walk out from the bottom to the first sample that takes longer than wanted, then bisect between.
        int direction = high ? 1 : -1;
        double inner = bottom, outer = double.NaN;
        for ( int i = best; i > 0 && i < Samples; i += direction ) {
            double z = from + step * i;
            if ( (z - bottom) * direction <= 0 ) continue;
            if ( T( z ) > seconds ) { outer = z; break; }
            inner = z;
        }
        if ( double.IsNaN( outer ) ) outer = high ? to - step * 1e-6 : from + step * 1e-6;
        if ( !(T( outer ) > seconds) ) return default;
        for ( int i = 0; i < 300; ++i ) {
            double mid = (inner + outer) / 2;
            if ( T( mid ) > seconds ) outer = mid; else inner = mid;
            if ( Math.Abs( outer - inner ) < 1e-13 * Math.Max( 1, Math.Abs( mid ) ) ) break;
        }
        return Velocities( r1, r2, d1, d2, a, mu, Y( (inner + outer) / 2 ) );
    }
}

// What a planet does to a ship that swings past it. Seen from the planet, the ship arrives and leaves at the same
// excess speed, only turned; seen from the Sun, adding the planet's own velocity to that turned excess velocity changes
// the ship's speed. That is a gravity assist. A closer pass turns the ship further.
internal static class Flyby {
    // The angle a hyperbolic pass turns the excess velocity through, for periapsis radius rp.
    internal static double TurnAngle( double mu, double excessSpeed, double periapsis ) =>
        2 * Math.Asin( 1 / (1 + periapsis * excessSpeed * excessSpeed / mu) );

    // The periapsis radius that turns the excess velocity through this angle.
    internal static double PeriapsisFor( double mu, double excessSpeed, double turn ) =>
        mu / (excessSpeed * excessSpeed) * (1 / Math.Sin( turn / 2 ) - 1);

    // The excess velocity leaving the planet: the arriving one turned about the plane normal of the pass. A normal along
    // momentum turns it the way the ship goes round the planet.
    internal static Vector3d Outgoing( Vector3d arriving, Vector3d normal, double mu, double periapsis ) =>
        Vector3d.Rotate( arriving, normal.Normalized, TurnAngle( mu, arriving.Length, periapsis ) );
}
