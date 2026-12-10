using System.Numerics;
using System.Runtime.InteropServices;

namespace DXSharp.Mathematics;

/// <summary>Double-precision quaternion, using System.Numerics component and Hamilton-product conventions.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Quaterniond(double X, double Y, double Z, double W) {
    /// <summary>Identity rotation.</summary>
    public static Quaterniond Identity => new(0, 0, 0, 1);
    /// <summary>Squared norm.</summary>
    public double LengthSquared => X*X + Y*Y + Z*Z + W*W;
    /// <summary>Norm.</summary>
    public double Length => Math.Sqrt(LengthSquared);
    /// <summary>Conjugate.</summary>
    public Quaterniond Conjugate => new(-X, -Y, -Z, W);
    /// <summary>Normalized quaternion; zero inputs follow IEEE arithmetic.</summary>
    public Quaterniond Normalized => this / Length;
    /// <summary>Normalizes without intermediate overflow or underflow.</summary>
    public bool TryNormalize(out Quaterniond result) {
        if (new Vector4d(X, Y, Z, W).TryNormalize(out var v)) { result = new(v.X, v.Y, v.Z, v.W); return true; }
        result = default; return false;
    }
    /// <summary>Multiplicative inverse.</summary>
    public Quaterniond Inverse => Conjugate / LengthSquared;
    /// <summary>Hamilton product; right rotation is applied first.</summary>
    public static Quaterniond operator *(Quaterniond a, Quaterniond b) => new(
        a.W*b.X + a.X*b.W + a.Y*b.Z - a.Z*b.Y,
        a.W*b.Y - a.X*b.Z + a.Y*b.W + a.Z*b.X,
        a.W*b.Z + a.X*b.Y - a.Y*b.X + a.Z*b.W,
        a.W*b.W - a.X*b.X - a.Y*b.Y - a.Z*b.Z);
    /// <summary>Scalar division.</summary>
    public static Quaterniond operator /(Quaterniond q, double s) => new(q.X/s,q.Y/s,q.Z/s,q.W/s);
    /// <summary>Scalar multiplication.</summary>
    public static Quaterniond operator *(Quaterniond q, double s) => new(q.X*s,q.Y*s,q.Z*s,q.W*s);
    /// <summary>Adds components.</summary>
    public static Quaterniond operator +(Quaterniond a, Quaterniond b) => new(a.X+b.X,a.Y+b.Y,a.Z+b.Z,a.W+b.W);
    /// <summary>Negates components.</summary>
    public static Quaterniond operator -(Quaterniond q) => new(-q.X,-q.Y,-q.Z,-q.W);
    /// <summary>Component dot product.</summary>
    public static double Dot(Quaterniond a, Quaterniond b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z+a.W*b.W;
    /// <summary>Creates a rotation around a finite nonzero axis.</summary>
    public static Quaterniond CreateFromAxisAngle(Vector3d axis, double radians) {
        if (!axis.TryNormalize(out axis) || !double.IsFinite(radians)) throw new ArgumentException("Finite nonzero axis and angle required.");
        var (s,c) = Math.SinCos(radians*0.5);
        return new(axis.X*s,axis.Y*s,axis.Z*s,c);
    }
    /// <summary>Transforms a vector using a unit quaternion.</summary>
    public Vector3d Transform(Vector3d v) {
        var u = new Vector3d(X,Y,Z);
        var t = 2*Vector3d.Cross(u,v);
        return v + W*t + Vector3d.Cross(u,t);
    }
    /// <summary>Shortest-arc spherical interpolation of unit quaternions.</summary>
    public static Quaterniond Slerp(Quaterniond a, Quaterniond b, double amount) {
        double dot = Dot(a,b);
        if (dot < 0) { b = -b; dot = -dot; }
        dot = Math.Clamp(dot,0,1);
        if (dot > 0.9995) return (a*(1-amount)+b*amount).Normalized;
        double angle = Math.Acos(dot), denominator = Math.Sin(angle);
        return a*(Math.Sin((1-amount)*angle)/denominator)+b*(Math.Sin(amount*angle)/denominator);
    }
    /// <summary>Widens a single-precision quaternion.</summary>
    public static implicit operator Quaterniond(Quaternion q) => new(q.X,q.Y,q.Z,q.W);
    /// <summary>Narrows to single precision.</summary>
    public static explicit operator Quaternion(Quaterniond q) => new((float)q.X,(float)q.Y,(float)q.Z,(float)q.W);
}
