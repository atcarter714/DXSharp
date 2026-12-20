using System.Runtime.InteropServices;

namespace Windows.Win32.Media.Audio.X3DAudio;

// x3daudio.h uses one-byte packing and an opaque 20-byte instance.
// Keep these separate from Win32Metadata's general XAudio2 projection.
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct X3DAUDIO_HANDLE {
    public fixed byte Bytes[20];
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct X3DAUDIO_VECTOR {
    public float x, y, z;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct X3DAUDIO_DISTANCE_CURVE_POINT {
    public float Distance, DSPSetting;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct X3DAUDIO_DISTANCE_CURVE {
    public X3DAUDIO_DISTANCE_CURVE_POINT* pPoints;
    public uint PointCount;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public struct X3DAUDIO_CONE {
    public float InnerAngle, OuterAngle, InnerVolume, OuterVolume,
        InnerLPF, OuterLPF, InnerReverb, OuterReverb;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct X3DAUDIO_LISTENER {
    public X3DAUDIO_VECTOR OrientFront, OrientTop, Position, Velocity;
    public X3DAUDIO_CONE* pCone;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct X3DAUDIO_EMITTER {
    public X3DAUDIO_CONE* pCone;
    public X3DAUDIO_VECTOR OrientFront, OrientTop, Position, Velocity;
    public float InnerRadius, InnerRadiusAngle;
    public uint ChannelCount;
    public float ChannelRadius;
    public float* pChannelAzimuths;
    public X3DAUDIO_DISTANCE_CURVE* pVolumeCurve, pLFECurve, pLPFDirectCurve, pLPFReverbCurve, pReverbCurve;
    public float CurveDistanceScaler, DopplerScaler;
}
[StructLayout(LayoutKind.Sequential, Pack = 1)]
public unsafe struct X3DAUDIO_DSP_SETTINGS {
    public float* pMatrixCoefficients, pDelayTimes;
    public uint SrcChannelCount, DstChannelCount;
    public float LPFDirectCoefficient, LPFReverbCoefficient, ReverbLevel, DopplerFactor, EmitterToListenerAngle,
        EmitterToListenerDistance, EmitterVelocityComponent, ListenerVelocityComponent;
}
[Flags]
public enum X3DAUDIO_CALCULATE_FLAGS : uint {
    Matrix = 1, Delay = 2, LpfDirect = 4, LpfReverb = 8, Reverb = 16, Doppler = 32, EmitterAngle = 64,
    ZeroCenter = 0x10000, RedirectToLfe = 0x20000
}

/// <summary>Windows XAudio2.9 spatial math exports. No legacy DirectX redistributable is required on Windows 10/11.</summary>
public static unsafe partial class X3DAudioNative {
    [LibraryImport("xaudio2_9.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial int X3DAudioInitialize(uint speakerChannelMask, float speedOfSound, X3DAUDIO_HANDLE* instance);

    [LibraryImport("xaudio2_9.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static partial void X3DAudioCalculate(X3DAUDIO_HANDLE* instance, X3DAUDIO_LISTENER* listener,
        X3DAUDIO_EMITTER* emitter, X3DAUDIO_CALCULATE_FLAGS flags, X3DAUDIO_DSP_SETTINGS* settings);
}
