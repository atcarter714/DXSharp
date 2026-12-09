namespace FleetBattler.Orbits;

// A position or velocity in double precision, in kilometres or kilometres a second. The solar system spans about
// 7.5 billion km to Pluto's aphelion, and doubles keep it to under a millimetre there; Vector3 floats would lose a
// low orbit's shape a few AU from the Sun. x points to the vernal equinox, z to the ecliptic north pole.
internal readonly record struct Vector3d( double X, double Y, double Z ) {
    internal static Vector3d Zero => default;
    internal static Vector3d UnitX => new( 1, 0, 0 );
    internal static Vector3d UnitY => new( 0, 1, 0 );
    internal static Vector3d UnitZ => new( 0, 0, 1 );

    public static Vector3d operator +( Vector3d a, Vector3d b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
    public static Vector3d operator -( Vector3d a, Vector3d b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
    public static Vector3d operator -( Vector3d a ) => new( -a.X, -a.Y, -a.Z );
    public static Vector3d operator *( Vector3d a, double s ) => new( a.X * s, a.Y * s, a.Z * s );
    public static Vector3d operator *( double s, Vector3d a ) => new( a.X * s, a.Y * s, a.Z * s );
    public static Vector3d operator /( Vector3d a, double s ) => new( a.X / s, a.Y / s, a.Z / s );

    internal double LengthSquared => X * X + Y * Y + Z * Z;
    internal double Length => Math.Sqrt( LengthSquared );
    internal Vector3d Normalized => this / Length;

    internal static double Dot( Vector3d a, Vector3d b ) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    internal static Vector3d Cross( Vector3d a, Vector3d b ) =>
        new( a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X );
    internal static double Distance( Vector3d a, Vector3d b ) => (a - b).Length;

    // Turns v about a unit axis by angle radians (Rodrigues).
    internal static Vector3d Rotate( Vector3d v, Vector3d axis, double angle ) {
        var (sin, cos) = Math.SinCos( angle );
        return v * cos + Cross( axis, v ) * sin + axis * (Dot( axis, v ) * (1 - cos));
    }

    public override string ToString( ) => $"<{X:G6}, {Y:G6}, {Z:G6}>";
}
