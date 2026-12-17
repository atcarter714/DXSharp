using System;
using System.Numerics;
using System.Runtime.InteropServices;
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct TemplateProject {
    public Vector4 Position;
    public Vector4 Velocity;
    public static void VerifyLayout() { if (Marshal.SizeOf<TemplateProject>() != 32 || Marshal.OffsetOf<TemplateProject>(nameof(Velocity)).ToInt64() != 16) throw new InvalidOperationException("GPU layout mismatch."); }
}
