using System.Numerics;

namespace FleetBattler;

// An absolute position in a star system: a ship, a body's centre, an order's target. Positions far from the Sun need
// more precision than a float, so the simulation keeps them in this type and works with the offsets between them,
// which stay small and stay Vector2. Velocities, headings and offsets are never WorldPoints.
//
// Subtracting two points gives a Vector2 offset; adding an offset to a point gives a point. ToVector2 narrows a point
// for drawing and for APIs that still take world floats.
internal readonly struct WorldPoint : IEquatable<WorldPoint> {
    private readonly Vector2 _value;

    internal WorldPoint( float x, float y ) => _value = new( x, y );
    private WorldPoint( Vector2 value ) => _value = value;

    internal float X => _value.X;
    internal float Y => _value.Y;

    // Widening from a float position is exact, so a float world position (a click, a catalog point) converts freely.
    public static implicit operator WorldPoint( Vector2 value ) => new( value );
    internal Vector2 ToVector2( ) => _value;

    public static Vector2 operator -( WorldPoint a, WorldPoint b ) => a._value - b._value;
    public static WorldPoint operator +( WorldPoint point, Vector2 offset ) => new( point._value + offset );
    public static WorldPoint operator -( WorldPoint point, Vector2 offset ) => new( point._value - offset );

    // Each coordinate held to [-limit, limit].
    internal WorldPoint Clamp( float limit ) => new( Vector2.Clamp( _value, new( -limit ), new( limit ) ) );
    internal static float DistanceSquared( WorldPoint a, WorldPoint b ) => Vector2.DistanceSquared( a._value, b._value );
    internal static float Distance( WorldPoint a, WorldPoint b ) => Vector2.Distance( a._value, b._value );
    // Unfused blend, for the same reason as Steering.Mix.
    internal static WorldPoint Mix( WorldPoint from, WorldPoint to, float amount ) => new( from._value * (1 - amount) + to._value * amount );

    public static bool operator ==( WorldPoint a, WorldPoint b ) => a._value == b._value;
    public static bool operator !=( WorldPoint a, WorldPoint b ) => a._value != b._value;
    public bool Equals( WorldPoint other ) => _value.Equals( other._value );
    public override bool Equals( object? obj ) => obj is WorldPoint other && Equals( other );
    public override int GetHashCode( ) => _value.GetHashCode( );
    public override string ToString( ) => _value.ToString( );
}

// Sums world points and returns their mean, for squad centres.
internal struct WorldSum {
    private Vector2 _sum;
    internal void Add( WorldPoint point ) => _sum += point.ToVector2( );
    internal readonly WorldPoint Mean( int count ) => _sum / count;
}
