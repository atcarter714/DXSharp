using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Audio;
using Windows.Win32.Media.Audio.X3DAudio;

namespace InteropQualification;

internal static unsafe class X3DAudioQualification {
    internal static void Run() {
        Check(sizeof(X3DAUDIO_HANDLE)==20 && sizeof(X3DAUDIO_VECTOR)==12 && sizeof(X3DAUDIO_CONE)==32 &&
              sizeof(X3DAUDIO_DISTANCE_CURVE_POINT)==8 && sizeof(X3DAUDIO_DISTANCE_CURVE)==12 &&
              sizeof(X3DAUDIO_LISTENER)==56 && sizeof(X3DAUDIO_EMITTER)==128 && sizeof(X3DAUDIO_DSP_SETTINGS)==56,
              "x64 packed structure sizes");
        Check(Marshal.OffsetOf<X3DAUDIO_LISTENER>(nameof(X3DAUDIO_LISTENER.pCone)).ToInt32()==48 &&
              Marshal.OffsetOf<X3DAUDIO_EMITTER>(nameof(X3DAUDIO_EMITTER.pChannelAzimuths)).ToInt32()==72 &&
              Marshal.OffsetOf<X3DAUDIO_EMITTER>(nameof(X3DAUDIO_EMITTER.CurveDistanceScaler)).ToInt32()==120 &&
              Marshal.OffsetOf<X3DAUDIO_DSP_SETTINGS>(nameof(X3DAUDIO_DSP_SETTINGS.DopplerFactor)).ToInt32()==36,
              "native field offsets");
        var mixer = new SpatialAudioMixer(3);
        var listener = new SpatialAudioPose(Vector3.Zero,Vector3.Zero,Vector3.UnitZ,Vector3.UnitY);
        var emitter = listener with { Position = new(-4,0,4) };
        float[] left = new float[2], right = new float[2];
        var l = mixer.CalculateMono(listener,emitter,left);
        var r = mixer.CalculateMono(listener,emitter with { Position = new(4,0,4) },right);
        Check(left[0]>left[1] && right[1]>right[0],"left/right speaker panning");
        Check(MathF.Abs(left[0]-right[1])<1e-4f && MathF.Abs(left[1]-right[0])<1e-4f,"mirrored pan");
        Check(MathF.Abs(l.Distance-MathF.Sqrt(32))<1e-4f && MathF.Abs(l.Distance-r.Distance)<1e-4f &&
              MathF.Abs(l.DopplerFactor-1)<1e-4f,"distance and stationary doppler");
        var approaching = mixer.CalculateMono(listener,emitter with { Position=new(0,0,10), Velocity=new(0,0,-20) },right);
        Check(approaching.DopplerFactor>1,"approaching emitter raises pitch");
        Invalid(()=>mixer.CalculateMono(listener,emitter,new float[1]));
        Invalid(()=>mixer.CalculateMono(listener,emitter with { Position=new(float.NaN,0,0) },right));
        Invalid(()=>mixer.CalculateMono(listener,emitter with { Up=Vector3.UnitZ },right));
        Console.WriteLine("PASS: X3DAudio x64 packed ABI, stereo matrix symmetry, distance, doppler and input guards.");
    }
    static void Check(bool condition,string message) { if(!condition) throw new InvalidOperationException("X3DAudio: "+message); }
    static void Invalid(Action action) {
        try { action(); } catch(ArgumentException) { return; }
        throw new InvalidOperationException("X3DAudio accepted invalid input");
    }
}
