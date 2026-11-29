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

    // Vector2.Lerp may fuse its multiply and add when the CPU has FMA, so the JIT and NativeAOT builds round
    // differently and the same replay drifts apart. Simulation state blends with this unfused form instead.
    internal static Vector2 Mix( Vector2 from, Vector2 to, float amount ) => from * (1 - amount) + to * amount;
}
