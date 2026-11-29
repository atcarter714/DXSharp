using System.Numerics;

namespace FleetBattler;

// Keeps ships out of the Sun, the planets and their moons. Each obstacle has two radii:
// - Keep, a little wider than the body, which steering ships bend their course around before they reach it. Only motion
//   toward the body bends, so a ship holding station near one stays put. Keep stays inside the narrowest orbital
//   berth, so a ship parked in orbit never feels it.
// - Hull, the body's own surface with a sliver of margin, which no ship may cross whatever its course: a ship that ends
//   a tick inside is moved back onto the surface and loses its inward speed, so it slides around the body.
//
// The obstacles are laid out once, the star and the planets first and each planet's moons after them, and only their
// poses change from tick to tick. A ship only looks at a planet's moons while it is near enough to that planet for one
// of them to matter, so a check costs about a dozen distances wherever the ship is.
//
// Rebuild runs once per tick before ships move; Deflect and Constrain only read, so ship batches on any thread agree.
internal sealed class BodyClearance {
    // Ships start turning away this many keep radii from a body's centre, and turn hardest at the keep radius itself.
    internal const float Horizon = 2.2f;

    private struct Obstacle {
        internal WorldPoint Center;
        internal Vector2 Velocity;
        internal float Hull, Keep;
        // For a star or planet: how near a ship must be before it or its moons are checked, and where the moons sit in
        // the table.
        internal float Zone;
        internal int FirstMoon, MoonCount;
    }

    private readonly int[] _bodies;
    private readonly Obstacle[] _obstacles;
    private readonly int _primaries;

    // Small bodies are left out: asteroids and comets are drawn as points, so there is nothing to fly around.
    internal BodyClearance( int bodyCount, Func<int, BodyClass> classOf, Func<int, int> parentOf ) {
        var primaries = new List<int>( );
        var moons = new List<int>[bodyCount];
        for ( int body = 0; body < bodyCount; ++body ) {
            if ( classOf( body ) == BodyClass.SmallBody ) continue;
            int parent = body == 0 ? 0 : parentOf( body );
            if ( body == 0 || parent == 0 ) primaries.Add( body );
            else (moons[parent] ??= [ ]).Add( body );
        }
        _primaries = primaries.Count;
        var order = new List<int>( primaries );
        var layout = new Obstacle[bodyCount];
        for ( int i = 0; i < _primaries; ++i ) {
            int body = primaries[i];
            var children = moons[body];
            layout[i] = new Obstacle { FirstMoon = order.Count, MoonCount = children?.Count ?? 0 };
            if ( children is not null ) order.AddRange( children );
        }
        _bodies = order.ToArray( );
        _obstacles = new Obstacle[_bodies.Length];
        for ( int i = 0; i < _primaries; ++i ) _obstacles[i] = layout[i];
    }

    internal int Count => _bodies.Length;

    // Reads this tick's poses. A body's velocity comes from its last two poses.
    internal void Rebuild( BodyStore store, float dt ) {
        for ( int i = 0; i < _bodies.Length; ++i ) {
            ref var obstacle = ref _obstacles[i];
            var pose = store.Poses[_bodies[i]];
            obstacle.Center = pose.Center;
            obstacle.Velocity = (pose.Center - store.PreviousPoses[_bodies[i]].Center) / dt;
            obstacle.Hull = HullRadius( pose.Radius );
            obstacle.Keep = KeepRadius( pose.Radius );
        }
        for ( int i = 0; i < _primaries; ++i ) {
            ref var primary = ref _obstacles[i];
            float zone = primary.Keep * Horizon;
            for ( int moon = primary.FirstMoon; moon < primary.FirstMoon + primary.MoonCount; ++moon ) {
                ref readonly var satellite = ref _obstacles[moon];
                zone = MathF.Max( zone, WorldPoint.Distance( satellite.Center, primary.Center ) + satellite.Keep * Horizon );
            }
            primary.Zone = zone;
        }
    }

    internal static float HullRadius( float radius ) => radius * 1.03f + .5f;
    internal static float KeepRadius( float radius ) => radius * 1.22f + 3;

    // The velocity a steering ship should fly instead of wanted, on its way to goal: the part of wanted that would carry
    // it into a body's keep radius before it reaches goal is turned along the body's edge, more strongly the nearer the
    // ship is. Speed is kept, so a chase that has to go around a planet loses no time to braking. A body beyond the goal
    // is ignored, and a goal inside a keep radius, such as a low berth, may be approached down to the surface.
    internal Vector2 Deflect( WorldPoint position, WorldPoint goal, Vector2 wanted ) {
        // A ship holding station does not dodge; if a body drifts onto it, Constrain moves it aside.
        if ( wanted.LengthSquared( ) < .01f ) return wanted;
        for ( int i = 0; i < _primaries; ++i ) {
            ref readonly var primary = ref _obstacles[i];
            var offset = position - primary.Center;
            if ( offset.LengthSquared( ) >= primary.Zone * primary.Zone ) continue;
            wanted = Slide( primary, offset, goal - primary.Center, wanted );
            for ( int moon = primary.FirstMoon; moon < primary.FirstMoon + primary.MoonCount; ++moon )
                wanted = Slide( _obstacles[moon], position - _obstacles[moon].Center, goal - _obstacles[moon].Center, wanted );
        }
        return wanted;
    }

    private static Vector2 Slide( in Obstacle obstacle, Vector2 offset, Vector2 goalOffset, Vector2 wanted ) {
        float horizon = obstacle.Keep * Horizon;
        float distanceSquared = offset.LengthSquared( );
        if ( distanceSquared >= horizon * horizon ) return wanted;
        float distance = MathF.Sqrt( distanceSquared );
        if ( distance < 1e-4f ) return wanted;
        var relative = wanted - obstacle.Velocity;
        float speed = relative.Length( );
        if ( speed < 1e-4f ) return wanted;
        var outward = offset / distance;
        float inward = -Vector2.Dot( relative, outward );
        if ( inward <= 0 ) return wanted;
        // Where the course passes the body, and whether that comes before the goal.
        float ahead = inward * distance / speed;
        var toGoal = goalOffset - offset;
        if ( ahead > toGoal.Length( ) ) return wanted;
        float keep = goalOffset.LengthSquared( ) < obstacle.Keep * obstacle.Keep ? obstacle.Hull : obstacle.Keep;
        float miss = MathF.Abs( offset.X * relative.Y - offset.Y * relative.X ) / speed;
        if ( miss >= keep || distance <= keep * .5f ) return wanted;
        float weight = Math.Clamp( (horizon - distance) / (horizon - keep), 0, 1 );
        var tangent = new Vector2( -outward.Y, outward.X );
        if ( Vector2.Dot( tangent, relative ) < 0 ) tangent = -tangent;
        relative += (outward + tangent) * (inward * weight);
        float bent = relative.Length( );
        if ( bent > 1e-4f ) relative *= speed / bent;
        return relative + obstacle.Velocity;
    }

    // Moves a ship that ended its tick inside a body back onto the body's surface and removes the speed that carried it
    // in. Returns whether it had to.
    internal bool Constrain( ref WorldPoint position, ref Vector2 velocity ) {
        bool moved = false;
        for ( int i = 0; i < _primaries; ++i ) {
            ref readonly var primary = ref _obstacles[i];
            var offset = position - primary.Center;
            if ( offset.LengthSquared( ) >= primary.Zone * primary.Zone ) continue;
            moved |= Surface( primary, ref position, ref velocity );
            for ( int moon = primary.FirstMoon; moon < primary.FirstMoon + primary.MoonCount; ++moon )
                moved |= Surface( _obstacles[moon], ref position, ref velocity );
        }
        return moved;
    }

    private static bool Surface( in Obstacle obstacle, ref WorldPoint position, ref Vector2 velocity ) {
        var offset = position - obstacle.Center;
        float distanceSquared = offset.LengthSquared( );
        if ( distanceSquared >= obstacle.Hull * obstacle.Hull ) return false;
        float distance = MathF.Sqrt( distanceSquared );
        var outward = distance > 1e-4f ? offset / distance : Vector2.UnitX;
        position = obstacle.Center + outward * obstacle.Hull;
        float inward = -Vector2.Dot( velocity - obstacle.Velocity, outward );
        if ( inward > 0 ) velocity += outward * inward;
        return true;
    }
}
