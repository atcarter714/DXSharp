using System.Numerics;

namespace FleetBattler;

// An absolute position in a star system: a ship, a body's centre, an order's target. The true-scale solar system puts
// ships billions of kilometres from the Sun, where a float can only step a few hundred metres at a time, so points are
// held in doubles. The simulation works with the offsets between points, which stay small: velocities, headings and
// offsets are never WorldPoints.
//
// X and Y lie in the system's plane (the ecliptic in Sol) and Z is height above it, toward the system's north. Boards
// that play in the plane, such as a skirmish, never leave Z = 0, so every sum and distance they take is the same as it
// was in two dimensions, bit for bit. Subtracting two points gives a Vector2 offset in the plane; Delta gives the whole
// offset with its height. Adding an offset to a point gives a point at the same height. ToVector2 narrows a point for
// drawing and for APIs that still take world floats.
//
// Doubles keep the replay deterministic: scalar double arithmetic is IEEE exact on every runtime and is never fused,
// so the JIT and NativeAOT builds agree bit for bit.
internal readonly struct WorldPoint : IEquatable<WorldPoint> {
    internal double X { get; }
    internal double Y { get; }
    internal double Z { get; }

    internal WorldPoint( double x, double y, double z = 0 ) {
        X = x;
        Y = y;
        Z = z;
    }

    // Widening from a float position is exact, so a float world position (a click, a catalog point) converts freely.
    public static implicit operator WorldPoint( Vector2 value ) => new( value.X, value.Y );
    internal Vector2 ToVector2( ) => new( (float)X, (float)Y );

    public static Vector2 operator -( WorldPoint a, WorldPoint b ) => new( (float)(a.X - b.X), (float)(a.Y - b.Y) );
    public static WorldPoint operator +( WorldPoint point, Vector2 offset ) => new( point.X + offset.X, point.Y + offset.Y, point.Z );
    public static WorldPoint operator -( WorldPoint point, Vector2 offset ) => new( point.X - offset.X, point.Y - offset.Y, point.Z );
    public static WorldPoint operator +( WorldPoint point, Vector3 offset ) => new( point.X + offset.X, point.Y + offset.Y, point.Z + offset.Z );

    // The whole offset from b to a, height included.
    internal static Vector3 Delta( WorldPoint a, WorldPoint b ) => new( (float)(a.X - b.X), (float)(a.Y - b.Y), (float)(a.Z - b.Z) );

    // A point at a large offset that only doubles can carry, such as a planet's place on its orbit around the Sun.
    internal WorldPoint Offset( (double X, double Y) offset ) => new( X + offset.X, Y + offset.Y, Z );
    internal WorldPoint Offset( double x, double y, double z ) => new( X + x, Y + y, Z + z );

    // Each coordinate held to [-limit, limit].
    internal WorldPoint Clamp( float limit ) => new( Math.Clamp( X, -limit, limit ), Math.Clamp( Y, -limit, limit ), Math.Clamp( Z, -limit, limit ) );

    // The same point moved to height z, such as a point picked on the plane under a ship.
    internal WorldPoint At( double z ) => new( X, Y, z );

    internal static float DistanceSquared( WorldPoint a, WorldPoint b ) {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return (float)(x * x + y * y + z * z);
    }

    internal static float Distance( WorldPoint a, WorldPoint b ) {
        double x = a.X - b.X, y = a.Y - b.Y, z = a.Z - b.Z;
        return (float)Math.Sqrt( x * x + y * y + z * z );
    }

    internal static WorldPoint Mix( WorldPoint from, WorldPoint to, double amount ) =>
        new( from.X * (1 - amount) + to.X * amount, from.Y * (1 - amount) + to.Y * amount, from.Z * (1 - amount) + to.Z * amount );

    public static bool operator ==( WorldPoint a, WorldPoint b ) => a.X == b.X && a.Y == b.Y && a.Z == b.Z;
    public static bool operator !=( WorldPoint a, WorldPoint b ) => !(a == b);
    public bool Equals( WorldPoint other ) => X.Equals( other.X ) && Y.Equals( other.Y ) && Z.Equals( other.Z );
    public override bool Equals( object? obj ) => obj is WorldPoint other && Equals( other );
    public override int GetHashCode( ) => HashCode.Combine( X, Y, Z );
    public override string ToString( ) => Z == 0 ? $"<{X}, {Y}>" : $"<{X}, {Y}, {Z}>";
}

// Sums world points and returns their mean, for squad centres.
internal struct WorldSum {
    private double _x, _y, _z;

    internal void Add( WorldPoint point ) {
        _x += point.X;
        _y += point.Y;
        _z += point.Z;
    }

    internal readonly WorldPoint Mean( int count ) => new( _x / count, _y / count, _z / count );
}
