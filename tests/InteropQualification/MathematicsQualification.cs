using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DXSharp.Mathematics;

namespace InteropQualification;

internal static class MathematicsQualification {
    internal static void Run() {
        Require(Unsafe.SizeOf<Vector2d>() == 16 && Unsafe.SizeOf<Vector3d>() == 24 &&
            Unsafe.SizeOf<Vector4d>() == 32 && Unsafe.SizeOf<Quaterniond>() == 32 &&
            Unsafe.SizeOf<Matrix4x4d>() == 128, "FP64 ABI sizes");
        var value = new Vector3d(1, 2, 3);
        var packed = MemoryMarshal.Cast<Vector3d,double>(MemoryMarshal.CreateReadOnlySpan(ref value,1));
        Require(packed.SequenceEqual(new double[] { 1, 2, 3 }), "FP64 contiguous component order");
        Require(Vector3d.Cross(Vector3d.UnitX, Vector3d.UnitY) == Vector3d.UnitZ, "cross orientation");
        Require(Vector3d.Dot(value,value) == 14, "dot product");
        Require(new Vector3d(double.MaxValue,double.MaxValue,0).TryNormalize(out var large) && Near(large.Length,1), "large normalization");
        Require(new Vector3d(double.Epsilon,0,0).TryNormalize(out var tiny) && tiny == Vector3d.UnitX, "subnormal normalization");
        Require(!Vector3d.Zero.TryNormalize(out _) && !new Vector3d(double.NaN,0,0).TryNormalize(out _), "normalization rejection");
        var origin = new Vector3d(7.5e9, 0, 0);
        Require(new Vector3d(7.5e9+0.125,0,0).ToRelativeVector3(origin) == new Vector3(0.125f,0,0), "camera relative precision");
        var q = Quaterniond.CreateFromAxisAngle(Vector3d.UnitZ, Math.PI/2);
        var r = Matrix4x4d.CreateFromQuaternion(q);
        Require(NearVector(q.Transform(Vector3d.UnitX), Vector3d.UnitY), "quaternion rotation");
        Require(NearVector(r.TransformDirection(Vector3d.UnitX), Vector3d.UnitY), "matrix rotation");
        Require(NearVector(Quaterniond.Slerp(Quaterniond.Identity,q,0.5).Transform(Vector3d.UnitX),
            new(Math.Sqrt(0.5),Math.Sqrt(0.5),0)), "slerp");
        Require(NearVector(Quaterniond.Slerp(q,-q,0.5).Transform(Vector3d.UnitX),Vector3d.UnitY), "shortest arc");
        var transform = Matrix4x4d.CreateScale(new(2,3,4))*r*Matrix4x4d.CreateTranslation(new(5,6,7));
        Require(NearVector(transform.TransformPoint(Vector3d.UnitX),new(5,8,7)), "row vector composition");
        Require(transform.TryInvert(out var inv) && NearVector(inv.TransformPoint(transform.TransformPoint(value)),value), "affine inverse");
        Require(!default(Matrix4x4d).TryInvert(out _), "singular inverse rejection");
        Require(!Matrix4x4d.CreateScale(new(double.NaN,1,1)).TryInvert(out _), "nonfinite inverse rejection");
        var random = new Random(713);
        for (int i=0;i<256;i++) {
            Vector3 axis = new((float)random.NextDouble(),(float)random.NextDouble(),(float)random.NextDouble());
            axis = Vector3.Normalize(axis);
            float angle=(float)(random.NextDouble()*6-3);
            var single=Matrix4x4.CreateFromAxisAngle(axis,angle)*Matrix4x4.CreateTranslation(5,6,7);
            Matrix4x4d wide=single;
            var actual=wide.TransformPoint(value);
            Require(NearVector(actual,Vector3.Transform((Vector3)value,single),2e-6),"System.Numerics convention");
            Require(wide.TryInvert(out var inverse),"random inverse");
            var identity=wide*inverse;
            for(int row=0;row<4;row++) for(int col=0;col<4;col++)
                Require(Near(identity[row,col],row==col?1:0),"inverse residual");
        }
        Console.WriteLine("PASS: FP64 layouts, precision, transforms and inversion.");
    }
    private static bool Near(double a,double b,double epsilon=1e-12) => Math.Abs(a-b)<=epsilon;
    private static bool NearVector(Vector3d a,Vector3d b,double epsilon=1e-12) =>
        Near(a.X,b.X,epsilon)&&Near(a.Y,b.Y,epsilon)&&Near(a.Z,b.Z,epsilon);
    private static void Require(bool condition,string name) {
        if(!condition) throw new InvalidOperationException("Mathematics qualification: "+name);
    }
}
