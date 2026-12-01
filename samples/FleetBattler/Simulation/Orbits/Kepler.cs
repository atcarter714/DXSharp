namespace FleetBattler.Orbits;

// A conic orbit about one body. Lengths are km, angles radians, times seconds since J2000 (2000-01-01 12:00 TT).
// SemiMajorAxis is negative for a hyperbola, and MeanAnomaly is the mean anomaly at Epoch (hyperbolic for a hyperbola).
// Node, Inclination and Periapsis are measured in the reference frame the orbit is given in (see Ephemeris).
internal readonly record struct OrbitalElements( double SemiMajorAxis, double Eccentricity, double Inclination,
    double Node, double Periapsis, double MeanAnomaly, double Epoch ) {
    internal bool Bound => Eccentricity < 1;
    internal double Periapse => SemiMajorAxis * (1 - Eccentricity);
    internal double Apoapse => Bound ? SemiMajorAxis * (1 + Eccentricity) : double.PositiveInfinity;
    internal double MeanMotion( double mu ) => Math.Sqrt( mu / Math.Abs( SemiMajorAxis * SemiMajorAxis * SemiMajorAxis ) );
    internal double Period( double mu ) => Bound ? Math.Tau / MeanMotion( mu ) : double.PositiveInfinity;
}

// Two-body motion. Everything here is exact for one point mass: a ship coasting in one body's sphere of influence
// follows these conics at any time warp, with no integration error building up.
internal static class Kepler {
    // Eccentric anomaly E for mean anomaly M on an ellipse: M = E - e sin E.
    internal static double EccentricAnomaly( double mean, double e ) {
        mean = Math.IEEERemainder( mean, Math.Tau );
        double anomaly = e < 0.8 ? mean : Math.PI * Math.Sign( mean == 0 ? 1 : mean );
        for ( int i = 0; i < 50; ++i ) {
            double step = (anomaly - e * Math.Sin( anomaly ) - mean) / (1 - e * Math.Cos( anomaly ));
            anomaly -= step;
            if ( Math.Abs( step ) < 1e-14 ) break;
        }
        return anomaly;
    }

    // Hyperbolic anomaly H for mean anomaly M on a hyperbola: M = e sinh H - H.
    internal static double HyperbolicAnomaly( double mean, double e ) {
        double anomaly = Math.Asinh( mean / e );
        for ( int i = 0; i < 80; ++i ) {
            double step = (e * Math.Sinh( anomaly ) - anomaly - mean) / (e * Math.Cosh( anomaly ) - 1);
            anomaly -= step;
            if ( Math.Abs( step ) < 1e-14 * Math.Max( 1, Math.Abs( anomaly ) ) ) break;
        }
        return anomaly;
    }

    // The orbit's perifocal axes in its reference frame: P toward periapsis, Q a quarter turn ahead in the direction of motion.
    internal static (Vector3d P, Vector3d Q) Axes( in OrbitalElements orbit ) {
        var (sinNode, cosNode) = Math.SinCos( orbit.Node );
        var (sinArg, cosArg) = Math.SinCos( orbit.Periapsis );
        var (sinTilt, cosTilt) = Math.SinCos( orbit.Inclination );
        var p = new Vector3d( cosNode * cosArg - sinNode * sinArg * cosTilt, sinNode * cosArg + cosNode * sinArg * cosTilt, sinArg * sinTilt );
        var q = new Vector3d( -cosNode * sinArg - sinNode * cosArg * cosTilt, -sinNode * sinArg + cosNode * cosArg * cosTilt, cosArg * sinTilt );
        return (p, q);
    }

    // Position and velocity relative to the central body at time t.
    internal static (Vector3d Position, Vector3d Velocity) State( in OrbitalElements orbit, double mu, double t ) {
        double e = orbit.Eccentricity, a = Math.Abs( orbit.SemiMajorAxis ), n = orbit.MeanMotion( mu );
        double mean = orbit.MeanAnomaly + n * (t - orbit.Epoch);
        double x, y, vx, vy;
        if ( e < 1 ) {
            var (sin, cos) = Math.SinCos( EccentricAnomaly( mean, e ) );
            double minor = Math.Sqrt( 1 - e * e ), rate = n / (1 - e * cos);
            (x, y, vx, vy) = (a * (cos - e), a * minor * sin, -a * sin * rate, a * minor * cos * rate);
        } else {
            double h = HyperbolicAnomaly( mean, e ), sinh = Math.Sinh( h ), cosh = Math.Cosh( h );
            double minor = Math.Sqrt( e * e - 1 ), rate = n / (e * cosh - 1);
            (x, y, vx, vy) = (a * (e - cosh), a * minor * sinh, -a * sinh * rate, a * minor * cosh * rate);
        }
        var (p, q) = Axes( orbit );
        return (p * x + q * y, p * vx + q * vy);
    }

    // The conic through a state relative to a body of gravitational parameter mu, with its epoch at t.
    internal static OrbitalElements Elements( Vector3d position, Vector3d velocity, double mu, double t ) {
        double r = position.Length, speedSquared = velocity.LengthSquared;
        var momentum = Vector3d.Cross( position, velocity );
        double h = momentum.Length;
        var normal = momentum / h;
        var eccentricity = (position * (speedSquared - mu / r) - velocity * Vector3d.Dot( position, velocity )) / mu;
        double e = eccentricity.Length;
        double energy = speedSquared / 2 - mu / r;
        double a = -mu / (2 * energy);
        double inclination = Math.Acos( Math.Clamp( normal.Z, -1, 1 ) );
        var line = Vector3d.Cross( Vector3d.UnitZ, momentum );
        bool equatorial = line.Length < 1e-11 * h;
        var node = equatorial ? Vector3d.UnitX : line.Normalized;
        double ascending = equatorial ? 0 : Math.Atan2( node.Y, node.X );
        // Angles in the orbit plane are measured about its normal, so prograde and retrograde orbits read the same way.
        double Angle( Vector3d from, Vector3d to ) => Math.Atan2( Vector3d.Dot( normal, Vector3d.Cross( from, to ) ), Vector3d.Dot( from, to ) );
        bool circular = e < 1e-11;
        var periapsisDirection = circular ? node : eccentricity / e;
        double argument = circular ? 0 : Angle( node, eccentricity );
        double trueAnomaly = Angle( periapsisDirection, position );
        if ( circular ) e = 0;
        double mean;
        var (sinNu, cosNu) = Math.SinCos( trueAnomaly );
        if ( e < 1 ) {
            double anomaly = Math.Atan2( Math.Sqrt( 1 - e * e ) * sinNu, e + cosNu );
            mean = anomaly - e * Math.Sin( anomaly );
        } else {
            double anomaly = 2 * Math.Atanh( Math.Sqrt( (e - 1) / (e + 1) ) * Math.Tan( trueAnomaly / 2 ) );
            mean = e * Math.Sinh( anomaly ) - anomaly;
        }
        return new( a, e, inclination, ascending, argument, mean, t );
    }

    // Stumpff functions C(z) and S(z) of the universal-variable formulation, by series near zero. 1 - cos s is written
    // as 2 sin²(s/2), which keeps its precision as s nears a full turn, where Lambert's bracket ends.
    internal static (double C, double S) Stumpff( double z ) {
        if ( z > 1e-6 ) {
            double s = Math.Sqrt( z ), half = Math.Sin( s / 2 );
            return (2 * half * half / z, (s - Math.Sin( s )) / (s * z));
        }
        if ( z < -1e-6 ) {
            double s = Math.Sqrt( -z ), half = Math.Sinh( s / 2 );
            return (2 * half * half / -z, (Math.Sinh( s ) - s) / (s * -z));
        }
        return (0.5 - z / 24 + z * z / 720, 1.0 / 6 - z / 120 + z * z / 5040);
    }

    // Carries a state forward (or back) by dt seconds on its conic about mu: ellipse, parabola or hyperbola alike.
    internal static (Vector3d Position, Vector3d Velocity) Propagate( Vector3d position, Vector3d velocity, double mu, double dt ) {
        if ( dt == 0 ) return (position, velocity);
        double r0 = position.Length, radialSpeed = Vector3d.Dot( position, velocity ) / r0;
        double alpha = 2 / r0 - velocity.LengthSquared / mu;
        // Whole revolutions of an ellipse change nothing, so only the remainder is solved, which keeps the anomaly small.
        if ( alpha > 1e-12 ) {
            double period = Math.Tau * Math.Sqrt( 1 / (alpha * alpha * alpha * mu) );
            dt = Math.IEEERemainder( dt, period );
            if ( dt == 0 ) return (position, velocity);
        }
        double rootMu = Math.Sqrt( mu ), target = rootMu * dt;
        // The universal Kepler equation F(chi) = sqrt(mu) dt rises steadily with chi (its slope is the radius), so its
        // root can be bracketed and Newton's method kept inside the bracket. Unguarded, Newton can leap from a poor
        // first guess on a hyperbola into overflowing hyperbolic functions and return a mirror-image state.
        double F( double x ) {
            var (cx, sx) = Stumpff( alpha * x * x );
            return r0 * radialSpeed / rootMu * x * x * cx + (1 - alpha * r0) * x * x * x * sx + r0 * x;
        }
        // NaN and infinity both mean the trial went too far.
        bool Beyond( double x ) {
            double value = F( x );
            return !(value < target);
        }
        double low = 0, high = 0;
        double reach = Math.Max( Math.Abs( Guess( ) ), r0 * 1e-6 + 1e-9 ) * Math.Sign( dt );
        if ( dt > 0 ) {
            high = reach;
            for ( int i = 0; i < 200 && !Beyond( high ); ++i ) { low = high; high *= 2; }
        } else {
            low = reach;
            for ( int i = 0; i < 200 && Beyond( low ); ++i ) { high = low; low *= 2; }
        }
        double chi = Guess( );
        if ( !(chi > low && chi < high) ) chi = (low + high) / 2;
        double c = 0, s = 0, z = 0;
        for ( int i = 0; i < 200; ++i ) {
            z = alpha * chi * chi;
            (c, s) = Stumpff( z );
            double chi2 = chi * chi, chi3 = chi2 * chi;
            double f = r0 * radialSpeed / rootMu * chi2 * c + (1 - alpha * r0) * chi3 * s + r0 * chi - target;
            if ( f < 0 ) low = chi; else high = chi;
            double slope = r0 * radialSpeed / rootMu * chi * (1 - z * s) + (1 - alpha * r0) * chi2 * c + r0;
            double trial = chi - f / slope;
            if ( !(trial > low && trial < high) ) trial = (low + high) / 2;
            double step = trial - chi;
            chi = trial;
            if ( Math.Abs( step ) <= 1e-12 * Math.Max( 1, Math.Abs( chi ) ) || high - low <= 1e-13 * Math.Max( 1, Math.Abs( chi ) ) ) break;
        }
        z = alpha * chi * chi;
        (c, s) = Stumpff( z );
        double x2 = chi * chi, x3 = x2 * chi;
        double fLag = 1 - x2 / r0 * c, gLag = dt - x3 / rootMu * s;
        var next = position * fLag + velocity * gLag;
        double r = next.Length;
        double fDot = rootMu / (r * r0) * (alpha * x3 * s - chi), gDot = 1 - x2 / r * c;
        return (next, position * fDot + velocity * gDot);

        double Guess( ) {
            if ( alpha > 1e-12 ) return rootMu * alpha * dt;
            if ( alpha < -1e-12 ) {
                double a = 1 / alpha, sign = Math.Sign( dt );
                double inside = -2 * mu * alpha * dt / (Vector3d.Dot( position, velocity ) + sign * Math.Sqrt( -mu * a ) * (1 - r0 * alpha));
                return sign * Math.Sqrt( -a ) * Math.Log( Math.Max( inside, 1e-12 ) );
            }
            return rootMu * Math.Abs( dt ) / r0 * Math.Sign( dt );
        }
    }

    // The speed of a circular orbit, and the escape speed, at radius r about mu.
    internal static double CircularSpeed( double mu, double r ) => Math.Sqrt( mu / r );
    internal static double EscapeSpeed( double mu, double r ) => Math.Sqrt( 2 * mu / r );
}
