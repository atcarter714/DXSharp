using System.Numerics;

namespace FleetBattler;

// An absolute position in a star system: a ship, a body's centre, an order's target. The true-scale solar system puts
// ships tens of thousands of units from the Sun, where a float can only step a few thousandths of a unit at a time, so
// points are held in doubles. The simulation works with the offsets between points, which stay small and stay Vector2:
// velocities, headings and offsets are never WorldPoints.
//
// Subtracting two points gives a Vector2 offset; adding an offset to a point gives a point. ToVector2 narrows a point
// for drawing and for APIs that still take world floats.
//
// Doubles keep the replay deterministic: scalar double arithmetic is IEEE exact on every runtime and is never fused,
// so the JIT and NativeAOT builds agree bit for bit.
internal readonly struct WorldPoint : IEquatable<WorldPoint> {
    internal double X { get; }
    internal double Y { get; }

    internal WorldPoint( double x, double y ) {
        X = x;
        Y = y;
    }

    // Widening from a float position is exact, so a float world position (a click, a catalog point) converts freely.
    public static implicit operator WorldPoint( Vector2 value ) => new( value.X, value.Y );
    internal Vector2 ToVector2( ) => new( (float)X, (float)Y );

    public static Vector2 operator -( WorldPoint a, WorldPoint b ) => new( (float)(a.X - b.X), (float)(a.Y - b.Y) );
    public static WorldPoint operator +( WorldPoint point, Vector2 offset ) => new( point.X + offset.X, point.Y + offset.Y );
    public static WorldPoint operator -( WorldPoint point, Vector2 offset ) => new( point.X - offset.X, point.Y - offset.Y );

    // A point at a large offset that only doubles can carry, such as a planet's place on its orbit around the Sun.
    internal WorldPoint Offset( (double X, double Y) offset ) => new( X + offset.X, Y + offset.Y );

    // Each coordinate held to [-limit, limit].
    internal WorldPoint Clamp( float limit ) => new( Math.Clamp( X, -limit, limit ), Math.Clamp( Y, -limit, limit ) );

    internal static float DistanceSquared( WorldPoint a, WorldPoint b ) {
        double x = a.X - b.X, y = a.Y - b.Y;
        return (float)(x * x + y * y);
    }

    internal static float Distance( WorldPoint a, WorldPoint b ) {
        double x = a.X - b.X, y = a.Y - b.Y;
        return (float)Math.Sqrt( x * x + y * y );
    }

    internal static WorldPoint Mix( WorldPoint from, WorldPoint to, double amount ) =>
        new( from.X * (1 - amount) + to.X * amount, from.Y * (1 - amount) + to.Y * amount );

    public static bool operator ==( WorldPoint a, WorldPoint b ) => a.X == b.X && a.Y == b.Y;
    public static bool operator !=( WorldPoint a, WorldPoint b ) => !(a == b);
    public bool Equals( WorldPoint other ) => X.Equals( other.X ) && Y.Equals( other.Y );
    public override bool Equals( object? obj ) => obj is WorldPoint other && Equals( other );
    public override int GetHashCode( ) => HashCode.Combine( X, Y );
    public override string ToString( ) => $"<{X}, {Y}>";
}

// Sums world points and returns their mean, for squad centres.
internal struct WorldSum {
    private double _x, _y;

    internal void Add( WorldPoint point ) {
        _x += point.X;
        _y += point.Y;
    }

    internal readonly WorldPoint Mean( int count ) => new( _x / count, _y / count );
}
