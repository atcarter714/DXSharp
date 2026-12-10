using System.Numerics;
using System.Runtime.InteropServices;

namespace DXSharp.Mathematics;

// Sequential, tightly packed IEEE 754 doubles; no implicit narrowing conversions.

/// <summary>A tightly packed 2-component double-precision vector.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vector2d( double X, double Y ) {
    /// <summary>The zero vector.</summary>
    public static Vector2d Zero => default;
    /// <summary>A vector with all components equal to one.</summary>
    public static Vector2d One => new( 1, 1 );
    /// <summary>Unit vector along X.</summary>
    public static Vector2d UnitX => new( 1, 0 );
    /// <summary>Unit vector along Y.</summary>
    public static Vector2d UnitY => new( 0, 1 );
    /// <summary>Componentwise addition.</summary>
    public static Vector2d operator +( Vector2d a, Vector2d b ) => new( a.X + b.X, a.Y + b.Y );
    /// <summary>Componentwise subtraction.</summary>
    public static Vector2d operator -( Vector2d a, Vector2d b ) => new( a.X - b.X, a.Y - b.Y );
    /// <summary>Negation.</summary>
    public static Vector2d operator -( Vector2d a ) => new( -a.X, -a.Y );
    /// <summary>Scalar multiplication.</summary>
    public static Vector2d operator *( Vector2d a, double s ) => new( a.X * s, a.Y * s );
    /// <summary>Scalar multiplication.</summary>
    public static Vector2d operator *( double s, Vector2d a ) => a * s;
    /// <summary>Scalar division.</summary>
    public static Vector2d operator /( Vector2d a, double s ) => new( a.X / s, a.Y / s );
    /// <summary>Componentwise multiplication.</summary>
    public static Vector2d operator *( Vector2d a, Vector2d b ) => new( a.X * b.X, a.Y * b.Y );
    /// <summary>Componentwise division.</summary>
    public static Vector2d operator /( Vector2d a, Vector2d b ) => new( a.X / b.X, a.Y / b.Y );
    /// <summary>Squared Euclidean length; may overflow for very large components.</summary>
    public double LengthSquared => X * X + Y * Y;
    /// <summary>Euclidean length, preserving the conventional arithmetic order.</summary>
    public double Length => Math.Sqrt( LengthSquared );
    /// <summary>Normalized vector; zero and nonfinite inputs follow IEEE floating-point arithmetic.</summary>
    public Vector2d Normalized => this / Length;
    /// <summary>Whether all components are finite.</summary>
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y);
    /// <summary>Normalizes a finite nonzero vector without intermediate overflow or underflow.</summary>
    public bool TryNormalize( out Vector2d result ) {
        double scale = Math.Max(Math.Abs(X), Math.Abs(Y));
        if (!IsFinite || scale == 0) { result = default; return false; }
        var scaled = this / scale;
        result = scaled / scaled.Length;
        return true;
    }
    /// <summary>Scalar product.</summary>
    public static double Dot( Vector2d a, Vector2d b ) => a.X * b.X + a.Y * b.Y;
    /// <summary>Euclidean distance.</summary>
    public static double Distance( Vector2d a, Vector2d b ) => (a - b).Length;
    /// <summary>Linear interpolation, including extrapolation.</summary>
    public static Vector2d Lerp( Vector2d a, Vector2d b, double amount ) => a + (b - a) * amount;
    /// <summary>Componentwise minimum.</summary>
    public static Vector2d Min( Vector2d a, Vector2d b ) => new( Math.Min(a.X, b.X), Math.Min(a.Y, b.Y) );
    /// <summary>Componentwise maximum.</summary>
    public static Vector2d Max( Vector2d a, Vector2d b ) => new( Math.Max(a.X, b.X), Math.Max(a.Y, b.Y) );
    /// <summary>Lossless conversion from single precision.</summary>
    public static implicit operator Vector2d( Vector2 v ) => new( v.X, v.Y );
    /// <summary>Explicit narrowing to single precision.</summary>
    public static explicit operator Vector2( Vector2d v ) => new( (float)v.X, (float)v.Y );
    /// <inheritdoc/>
    public override string ToString() => $"<{X:G6}, {Y:G6}>";
}

/// <summary>A tightly packed 3-component double-precision vector.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vector3d( double X, double Y, double Z ) {
    /// <summary>The zero vector.</summary>
    public static Vector3d Zero => default;
    /// <summary>A vector with all components equal to one.</summary>
    public static Vector3d One => new( 1, 1, 1 );
    /// <summary>Unit vector along X.</summary>
    public static Vector3d UnitX => new( 1, 0, 0 );
    /// <summary>Unit vector along Y.</summary>
    public static Vector3d UnitY => new( 0, 1, 0 );
    /// <summary>Unit vector along Z.</summary>
    public static Vector3d UnitZ => new( 0, 0, 1 );
    /// <summary>Componentwise addition.</summary>
    public static Vector3d operator +( Vector3d a, Vector3d b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z );
    /// <summary>Componentwise subtraction.</summary>
    public static Vector3d operator -( Vector3d a, Vector3d b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z );
    /// <summary>Negation.</summary>
    public static Vector3d operator -( Vector3d a ) => new( -a.X, -a.Y, -a.Z );
    /// <summary>Scalar multiplication.</summary>
    public static Vector3d operator *( Vector3d a, double s ) => new( a.X * s, a.Y * s, a.Z * s );
    /// <summary>Scalar multiplication.</summary>
    public static Vector3d operator *( double s, Vector3d a ) => a * s;
    /// <summary>Scalar division.</summary>
    public static Vector3d operator /( Vector3d a, double s ) => new( a.X / s, a.Y / s, a.Z / s );
    /// <summary>Componentwise multiplication.</summary>
    public static Vector3d operator *( Vector3d a, Vector3d b ) => new( a.X * b.X, a.Y * b.Y, a.Z * b.Z );
    /// <summary>Componentwise division.</summary>
    public static Vector3d operator /( Vector3d a, Vector3d b ) => new( a.X / b.X, a.Y / b.Y, a.Z / b.Z );
    /// <summary>Squared Euclidean length; may overflow for very large components.</summary>
    public double LengthSquared => X * X + Y * Y + Z * Z;
    /// <summary>Euclidean length, preserving the conventional arithmetic order.</summary>
    public double Length => Math.Sqrt( LengthSquared );
    /// <summary>Normalized vector; zero and nonfinite inputs follow IEEE floating-point arithmetic.</summary>
    public Vector3d Normalized => this / Length;
    /// <summary>Whether all components are finite.</summary>
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
    /// <summary>Normalizes a finite nonzero vector without intermediate overflow or underflow.</summary>
    public bool TryNormalize( out Vector3d result ) {
        double scale = Math.Max(Math.Max(Math.Abs(X), Math.Abs(Y)), Math.Abs(Z));
        if (!IsFinite || scale == 0) { result = default; return false; }
        var scaled = this / scale;
        result = scaled / scaled.Length;
        return true;
    }
    /// <summary>Scalar product.</summary>
    public static double Dot( Vector3d a, Vector3d b ) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    /// <summary>Euclidean distance.</summary>
    public static double Distance( Vector3d a, Vector3d b ) => (a - b).Length;
    /// <summary>Linear interpolation, including extrapolation.</summary>
    public static Vector3d Lerp( Vector3d a, Vector3d b, double amount ) => a + (b - a) * amount;
    /// <summary>Componentwise minimum.</summary>
    public static Vector3d Min( Vector3d a, Vector3d b ) => new( Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z) );
    /// <summary>Componentwise maximum.</summary>
    public static Vector3d Max( Vector3d a, Vector3d b ) => new( Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z) );
    /// <summary>Lossless conversion from single precision.</summary>
    public static implicit operator Vector3d( Vector3 v ) => new( v.X, v.Y, v.Z );
    /// <summary>Explicit narrowing to single precision.</summary>
    public static explicit operator Vector3( Vector3d v ) => new( (float)v.X, (float)v.Y, (float)v.Z );
    /// <summary>Right-handed cross product.</summary>
    public static Vector3d Cross( Vector3d a, Vector3d b ) =>
        new( a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X );
    /// <summary>Rotates about a unit axis, using Rodrigues' formula.</summary>
    public static Vector3d Rotate( Vector3d v, Vector3d axis, double angle ) {
        var (sin, cos) = Math.SinCos( angle );
        return v * cos + Cross( axis, v ) * sin + axis * (Dot( axis, v ) * (1 - cos));
    }
    /// <summary>Subtracts a double-precision origin before narrowing to single precision.</summary>
    public Vector3 ToRelativeVector3( Vector3d origin ) => (Vector3)(this - origin);
    /// <inheritdoc/>
    public override string ToString() => $"<{X:G6}, {Y:G6}, {Z:G6}>";
}

/// <summary>A tightly packed 4-component double-precision vector.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Vector4d( double X, double Y, double Z, double W ) {
    /// <summary>The zero vector.</summary>
    public static Vector4d Zero => default;
    /// <summary>A vector with all components equal to one.</summary>
    public static Vector4d One => new( 1, 1, 1, 1 );
    /// <summary>Unit vector along X.</summary>
    public static Vector4d UnitX => new( 1, 0, 0, 0 );
    /// <summary>Unit vector along Y.</summary>
    public static Vector4d UnitY => new( 0, 1, 0, 0 );
    /// <summary>Unit vector along Z.</summary>
    public static Vector4d UnitZ => new( 0, 0, 1, 0 );
    /// <summary>Unit vector along W.</summary>
    public static Vector4d UnitW => new( 0, 0, 0, 1 );
    /// <summary>Componentwise addition.</summary>
    public static Vector4d operator +( Vector4d a, Vector4d b ) => new( a.X + b.X, a.Y + b.Y, a.Z + b.Z, a.W + b.W );
    /// <summary>Componentwise subtraction.</summary>
    public static Vector4d operator -( Vector4d a, Vector4d b ) => new( a.X - b.X, a.Y - b.Y, a.Z - b.Z, a.W - b.W );
    /// <summary>Negation.</summary>
    public static Vector4d operator -( Vector4d a ) => new( -a.X, -a.Y, -a.Z, -a.W );
    /// <summary>Scalar multiplication.</summary>
    public static Vector4d operator *( Vector4d a, double s ) => new( a.X * s, a.Y * s, a.Z * s, a.W * s );
    /// <summary>Scalar multiplication.</summary>
    public static Vector4d operator *( double s, Vector4d a ) => a * s;
    /// <summary>Scalar division.</summary>
    public static Vector4d operator /( Vector4d a, double s ) => new( a.X / s, a.Y / s, a.Z / s, a.W / s );
    /// <summary>Componentwise multiplication.</summary>
    public static Vector4d operator *( Vector4d a, Vector4d b ) => new( a.X * b.X, a.Y * b.Y, a.Z * b.Z, a.W * b.W );
    /// <summary>Componentwise division.</summary>
    public static Vector4d operator /( Vector4d a, Vector4d b ) => new( a.X / b.X, a.Y / b.Y, a.Z / b.Z, a.W / b.W );
    /// <summary>Squared Euclidean length; may overflow for very large components.</summary>
    public double LengthSquared => X * X + Y * Y + Z * Z + W * W;
    /// <summary>Euclidean length, preserving the conventional arithmetic order.</summary>
    public double Length => Math.Sqrt( LengthSquared );
    /// <summary>Normalized vector; zero and nonfinite inputs follow IEEE floating-point arithmetic.</summary>
    public Vector4d Normalized => this / Length;
    /// <summary>Whether all components are finite.</summary>
    public bool IsFinite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z) && double.IsFinite(W);
    /// <summary>Normalizes a finite nonzero vector without intermediate overflow or underflow.</summary>
    public bool TryNormalize( out Vector4d result ) {
        double scale = Math.Max(Math.Max(Math.Max(Math.Abs(X), Math.Abs(Y)), Math.Abs(Z)), Math.Abs(W));
        if (!IsFinite || scale == 0) { result = default; return false; }
        var scaled = this / scale;
        result = scaled / scaled.Length;
        return true;
    }
    /// <summary>Scalar product.</summary>
    public static double Dot( Vector4d a, Vector4d b ) => a.X * b.X + a.Y * b.Y + a.Z * b.Z + a.W * b.W;
    /// <summary>Euclidean distance.</summary>
    public static double Distance( Vector4d a, Vector4d b ) => (a - b).Length;
    /// <summary>Linear interpolation, including extrapolation.</summary>
    public static Vector4d Lerp( Vector4d a, Vector4d b, double amount ) => a + (b - a) * amount;
    /// <summary>Componentwise minimum.</summary>
    public static Vector4d Min( Vector4d a, Vector4d b ) => new( Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z), Math.Min(a.W, b.W) );
    /// <summary>Componentwise maximum.</summary>
    public static Vector4d Max( Vector4d a, Vector4d b ) => new( Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z), Math.Max(a.W, b.W) );
    /// <summary>Lossless conversion from single precision.</summary>
    public static implicit operator Vector4d( Vector4 v ) => new( v.X, v.Y, v.Z, v.W );
    /// <summary>Explicit narrowing to single precision.</summary>
    public static explicit operator Vector4( Vector4d v ) => new( (float)v.X, (float)v.Y, (float)v.Z, (float)v.W );
    /// <inheritdoc/>
    public override string ToString() => $"<{X:G6}, {Y:G6}, {Z:G6}, {W:G6}>";
}
