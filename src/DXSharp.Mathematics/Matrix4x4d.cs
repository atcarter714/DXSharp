using System.Numerics;
using System.Runtime.InteropServices;

namespace DXSharp.Mathematics;

/// <summary>Row-major FP64 matrix with row-vector transformation conventions matching System.Numerics.</summary>
[StructLayout(LayoutKind.Sequential)]
public readonly record struct Matrix4x4d(double M11, double M12, double M13, double M14, double M21, double M22, double M23, double M24, double M31, double M32, double M33, double M34, double M41, double M42, double M43, double M44) {
    /// <summary>Identity transformation.</summary>
    public static Matrix4x4d Identity => new(1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1);
    /// <summary>Matrix element at zero-based row and column.</summary>
    public double this[int row,int column] {
        get {
            if ((uint)row >= 4 || (uint)column >= 4) throw new ArgumentOutOfRangeException();
            return (row*4+column) switch { 0 => M11, 1 => M12, 2 => M13, 3 => M14, 4 => M21, 5 => M22, 6 => M23, 7 => M24, 8 => M31, 9 => M32, 10 => M33, 11 => M34, 12 => M41, 13 => M42, 14 => M43, 15 => M44, _ => throw new ArgumentOutOfRangeException() };
        }
    }
    /// <summary>Translation in the final row.</summary>
    public Vector3d Translation => new(M41,M42,M43);
    /// <summary>Creates a translation.</summary>
    public static Matrix4x4d CreateTranslation(Vector3d t) => Identity with { M41=t.X,M42=t.Y,M43=t.Z };
    /// <summary>Creates an axis-aligned scale.</summary>
    public static Matrix4x4d CreateScale(Vector3d s) => Identity with { M11=s.X,M22=s.Y,M33=s.Z };
    /// <summary>Creates a rotation from a unit quaternion.</summary>
    public static Matrix4x4d CreateFromQuaternion(Quaterniond q) {
        double x=q.X,y=q.Y,z=q.Z,w=q.W;
        return new(1-2*(y*y+z*z),2*(x*y+w*z),2*(x*z-w*y),0,
            2*(x*y-w*z),1-2*(x*x+z*z),2*(y*z+w*x),0,
            2*(x*z+w*y),2*(y*z-w*x),1-2*(x*x+y*y),0,0,0,0,1);
    }
    /// <summary>Matrix product; left transformation is applied first.</summary>
    public static Matrix4x4d operator *(Matrix4x4d a, Matrix4x4d b) => new(
        a.M11*b.M11+a.M12*b.M21+a.M13*b.M31+a.M14*b.M41,
        a.M11*b.M12+a.M12*b.M22+a.M13*b.M32+a.M14*b.M42,
        a.M11*b.M13+a.M12*b.M23+a.M13*b.M33+a.M14*b.M43,
        a.M11*b.M14+a.M12*b.M24+a.M13*b.M34+a.M14*b.M44,
        a.M21*b.M11+a.M22*b.M21+a.M23*b.M31+a.M24*b.M41,
        a.M21*b.M12+a.M22*b.M22+a.M23*b.M32+a.M24*b.M42,
        a.M21*b.M13+a.M22*b.M23+a.M23*b.M33+a.M24*b.M43,
        a.M21*b.M14+a.M22*b.M24+a.M23*b.M34+a.M24*b.M44,
        a.M31*b.M11+a.M32*b.M21+a.M33*b.M31+a.M34*b.M41,
        a.M31*b.M12+a.M32*b.M22+a.M33*b.M32+a.M34*b.M42,
        a.M31*b.M13+a.M32*b.M23+a.M33*b.M33+a.M34*b.M43,
        a.M31*b.M14+a.M32*b.M24+a.M33*b.M34+a.M34*b.M44,
        a.M41*b.M11+a.M42*b.M21+a.M43*b.M31+a.M44*b.M41,
        a.M41*b.M12+a.M42*b.M22+a.M43*b.M32+a.M44*b.M42,
        a.M41*b.M13+a.M42*b.M23+a.M43*b.M33+a.M44*b.M43,
        a.M41*b.M14+a.M42*b.M24+a.M43*b.M34+a.M44*b.M44);
    /// <summary>Transposes rows and columns.</summary>
    public Matrix4x4d Transposed => new(M11,M21,M31,M41,M12,M22,M32,M42,M13,M23,M33,M43,M14,M24,M34,M44);
    /// <summary>Transforms a homogeneous row vector.</summary>
    public Vector4d Transform(Vector4d v) => new(
        v.X*M11+v.Y*M21+v.Z*M31+v.W*M41,
        v.X*M12+v.Y*M22+v.Z*M32+v.W*M42,
        v.X*M13+v.Y*M23+v.Z*M33+v.W*M43,
        v.X*M14+v.Y*M24+v.Z*M34+v.W*M44);
    /// <summary>Transforms a position, performing the homogeneous divide.</summary>
    public Vector3d TransformPoint(Vector3d v) {
        var p=Transform(new(v.X,v.Y,v.Z,1)); return new(p.X/p.W,p.Y/p.W,p.Z/p.W);
    }
    /// <summary>Transforms a direction with homogeneous W=0.</summary>
    public Vector3d TransformDirection(Vector3d v) {
        var p=Transform(new(v.X,v.Y,v.Z,0)); return new(p.X,p.Y,p.Z);
    }
    /// <summary>Attempts inversion using scaled partial pivoting; rejects singular or nonfinite results.</summary>
    public bool TryInvert(out Matrix4x4d inverse) {
        Span<double> a=stackalloc double[32];
        Span<double> scales=stackalloc double[4];
        a.Clear();
        for(int r=0;r<4;r++) {
            double scale=0;
            for(int c=0;c<4;c++) {
                double value=this[r,c];
                if(!double.IsFinite(value)) { inverse=default; return false; }
                a[r*8+c]=value; scale=Math.Max(scale,Math.Abs(value));
            }
            if(scale==0) { inverse=default; return false; }
            scales[r]=scale; a[r*8+4+r]=1;
        }
        for(int c=0;c<4;c++) {
            int pivot=c;
            for(int r=c+1;r<4;r++) if(Math.Abs(a[r*8+c])/scales[r]>Math.Abs(a[pivot*8+c])/scales[pivot]) pivot=r;
            if(a[pivot*8+c]==0) { inverse=default; return false; }
            if(pivot!=c) {
                for(int k=0;k<8;k++) (a[c*8+k],a[pivot*8+k])=(a[pivot*8+k],a[c*8+k]);
                (scales[c],scales[pivot])=(scales[pivot],scales[c]);
            }
            double divisor=a[c*8+c];
            for(int k=0;k<8;k++) a[c*8+k]/=divisor;
            for(int r=0;r<4;r++) if(r!=c) {
                double factor=a[r*8+c];
                for(int k=0;k<8;k++) a[r*8+k]-=factor*a[c*8+k];
            }
        }
        for(int r=0;r<4;r++) for(int c=4;c<8;c++) if(!double.IsFinite(a[r*8+c])) { inverse=default; return false; }
        inverse=new(a[4],a[5],a[6],a[7],a[12],a[13],a[14],a[15],a[20],a[21],a[22],a[23],a[28],a[29],a[30],a[31]);
        return true;
    }
    /// <summary>Widens a single-precision matrix.</summary>
    public static implicit operator Matrix4x4d(Matrix4x4 m) => new(m.M11,m.M12,m.M13,m.M14,m.M21,m.M22,m.M23,m.M24,m.M31,m.M32,m.M33,m.M34,m.M41,m.M42,m.M43,m.M44);
    /// <summary>Narrows a matrix explicitly.</summary>
    public static explicit operator Matrix4x4(Matrix4x4d m) => new((float)m.M11,(float)m.M12,(float)m.M13,(float)m.M14,(float)m.M21,(float)m.M22,(float)m.M23,(float)m.M24,(float)m.M31,(float)m.M32,(float)m.M33,(float)m.M34,(float)m.M41,(float)m.M42,(float)m.M43,(float)m.M44);
}
