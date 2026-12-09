using System.Numerics;

namespace FleetBattler;

// Pure steering math shared by the simulation and its systems. Nothing here touches state, so any thread may call it.
internal static class Steering {
    // Turns a unit facing toward a unit goal by at most limit radians and returns the new unit facing.
    internal static Vector2 TurnToward( Vector2 facing, Vector2 goal, float limit ) {
        float cross = facing.X * goal.Y - facing.Y * goal.X;
        float dot = Vector2.Dot( facing, goal );
        float angle = dot < -0.999f && MathF.Abs( cross ) < 0.002f ? MathF.PI : MathF.Atan2( cross, dot );
        var (sin, cos) = MathF.SinCos( Math.Clamp( angle, -limit, limit ) );
        return Vector2.Normalize( new Vector2( facing.X * cos - facing.Y * sin, facing.X * sin + facing.Y * cos ) );
    }

    // The signed angle from one unit facing to another, counterclockwise positive; a half turn either way reads as +pi.
    internal static float SignedAngle( Vector2 facing, Vector2 goal ) {
        float cross = facing.X * goal.Y - facing.Y * goal.X;
        float dot = Vector2.Dot( facing, goal );
        return dot < -0.999f && MathF.Abs( cross ) < 0.002f ? MathF.PI : MathF.Atan2( cross, dot );
    }

    // A unit facing the given share of the way from one unit facing to another, turning the short way round.
    internal static Vector2 Toward( Vector2 from, Vector2 to, float share ) {
        if ( share <= 0 ) return from;
        if ( share >= 1 ) return to;
        var (sin, cos) = MathF.SinCos( SignedAngle( from, to ) * share );
        return Vector2.Normalize( new Vector2( from.X * cos - from.Y * sin, from.X * sin + from.Y * cos ) );
    }

    // Turns a unit facing toward a unit goal the way a hull with a top spin rate and a spin acceleration does: it spins up,
    // holds the rate, and spins down in time to stop on the goal, so a turn eases in and out and a goal that moves a little
    // never sets the hull shaking. spin is the hull's spin in radians a second, kept between ticks; rate and acceleration
    // are in radians a second and a second squared, and dt is the tick in seconds. Returns the new unit facing.
    internal static Vector2 Rotate( Vector2 facing, ref float spin, Vector2 goal, float rate, float acceleration, float dt ) {
        float angle = SignedAngle( facing, goal );
        float left = MathF.Abs( angle );
        // Spin down as a staircase of whole ticks: n more ticks, each turning one step less than the last, cover the
        // angle exactly, so the final tick is the smallest and the spin never drops faster than the hull can brake it.
        float step = acceleration * dt * dt, stopping = 0;
        if ( step > 0 && left > 0 ) {
            float n = MathF.Max( 1, MathF.Ceiling( (MathF.Sqrt( 1 + 8 * left / step ) - 1) / 2 - 1e-4f ) );
            stopping = 2 * left / (n + 1) / dt;
        }
        float wanted = MathF.CopySign( MathF.Min( rate, stopping ), angle );
        float change = acceleration * dt;
        spin = Math.Clamp( wanted, spin - change, spin + change );
        float turn = spin * dt;
        // The tick that reaches the goal ends on it.
        if ( angle != 0 && turn / angle >= 1 - 1e-4f ) {
            spin = 0;
            return goal;
        }
        var (sin, cos) = MathF.SinCos( turn );
        return Vector2.Normalize( new Vector2( facing.X * cos - facing.Y * sin, facing.X * sin + facing.Y * cos ) );
    }

    // How long a hull with this spin rate and spin acceleration takes to turn half round from rest and stop.
    internal static float HalfTurnSeconds( float rate, float acceleration ) {
        if ( rate <= 0 || acceleration <= 0 ) return float.PositiveInfinity;
        return MathF.PI <= rate * rate / acceleration ? 2 * MathF.Sqrt( MathF.PI / acceleration ) : MathF.PI / rate + rate / acceleration;
    }

    // Vector2.Lerp may fuse its multiply and add when the CPU has FMA, so the JIT and NativeAOT builds round
    // differently and the same replay drifts apart. Simulation state blends with this unfused form instead.
    internal static Vector2 Mix( Vector2 from, Vector2 to, float amount ) => from * (1 - amount) + to * amount;
}
