using System.Numerics;
using DXSharp.Interop;
using Windows.Win32.Media.Audio.X3DAudio;

namespace DXSharp.Audio;

/// <summary>Pose and linear velocity in left-handed world coordinates, with unit front and up vectors.</summary>
public readonly record struct SpatialAudioPose(Vector3 Position, Vector3 Velocity, Vector3 Front, Vector3 Up);

/// <summary>Scalar DSP outputs accompanying a mono-to-output channel matrix.</summary>
/// <param name="DopplerFactor">Playback frequency scale.</param>
/// <param name="Distance">Emitter-to-listener distance in world units.</param>
/// <param name="DirectLowPass">Native normalized direct-path filter coefficient.</param>
/// <param name="ReverbLowPass">Native normalized reverb-path filter coefficient.</param>
/// <param name="ReverbLevel">Native reverb send level.</param>
public readonly record struct SpatialAudioResult(float DopplerFactor,float Distance,float DirectLowPass,float ReverbLowPass,float ReverbLevel);

/// <summary>X3DAudio coefficient calculator; does not create an audio device or own XAudio2 voices.</summary>
/// <remarks>Use the destination mastering voice's channel mask. Caller applies the returned coefficients and effects.</remarks>
public sealed unsafe class SpatialAudioMixer {
    readonly X3DAUDIO_HANDLE _instance;

    /// <summary>Creates a calculator for a standard Windows speaker mask and speed of sound in world units/second.</summary>
    public SpatialAudioMixer(uint speakerMask, float speedOfSound = 343.5f) {
        if (!OperatingSystem.IsWindows() || System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture !=
            System.Runtime.InteropServices.Architecture.X64) throw new PlatformNotSupportedException("X3DAudio requires Windows x64.");
        // Standard mono, stereo, 2.1, surround, quad, 4.1, 5.1 and 7.1 layouts.
        if (speakerMask is not (0x4 or 0x3 or 0xb or 0x107 or 0x33 or 0x3b or 0x3f or 0x60f or 0xff or 0x63f))
            throw new ArgumentOutOfRangeException(nameof(speakerMask));
        if (!float.IsFinite(speedOfSound) || speedOfSound < 1.17549435e-38f) throw new ArgumentOutOfRangeException(nameof(speedOfSound));
        X3DAUDIO_HANDLE instance = default;
        Results.Check(X3DAudioNative.X3DAudioInitialize(speakerMask,speedOfSound,&instance),"X3DAudioInitialize");
        _instance = instance;
        SpeakerMask = speakerMask;
        ChannelCount = BitOperations.PopCount(speakerMask);
    }

    /// <summary>Destination speaker mask.</summary>
    public uint SpeakerMask { get; }
    /// <summary>Number of destination channels in the returned matrix.</summary>
    public int ChannelCount { get; }

    /// <summary>Calculates spatial coefficients for a single-channel emitter without allocating a matrix.</summary>
    /// <remarks>The matrix's first ChannelCount elements receive coefficients in destination channel order.
    /// Positions and velocities use one coordinate system and scale. Orientation must be normalized and orthogonal.</remarks>
    public SpatialAudioResult CalculateMono(SpatialAudioPose listener, SpatialAudioPose emitter, Span<float> matrix,
                                            float distanceScale = 1f, float dopplerScale = 1f) {
        Validate(listener,nameof(listener)); Validate(emitter,nameof(emitter));
        if (matrix.Length < ChannelCount) throw new ArgumentException("Destination matrix is too short.",nameof(matrix));
        if (!float.IsFinite(distanceScale) || distanceScale < 1.17549435e-38f) throw new ArgumentOutOfRangeException(nameof(distanceScale));
        if (!float.IsFinite(dopplerScale) || dopplerScale < 0) throw new ArgumentOutOfRangeException(nameof(dopplerScale));
        // Reject coordinates whose differences or squared norm cannot be represented in native single precision.
        if (!float.IsFinite(Vector3.DistanceSquared(listener.Position,emitter.Position)))
            throw new ArgumentException("Emitter-to-listener displacement exceeds the float range.",nameof(emitter));
        X3DAUDIO_LISTENER nativeListener = new() {
            OrientFront = Vector(listener.Front), OrientTop = Vector(listener.Up),
            Position = Vector(listener.Position), Velocity = Vector(listener.Velocity)
        };
        X3DAUDIO_EMITTER nativeEmitter = new() {
            OrientFront = Vector(emitter.Front), OrientTop = Vector(emitter.Up),
            Position = Vector(emitter.Position), Velocity = Vector(emitter.Velocity),
            ChannelCount = 1, CurveDistanceScaler = distanceScale, DopplerScaler = dopplerScale
        };
        X3DAUDIO_HANDLE instance = _instance;
        fixed (float* coefficients = matrix) {
            X3DAUDIO_DSP_SETTINGS settings = new() {
                pMatrixCoefficients = coefficients, SrcChannelCount = 1, DstChannelCount = (uint)ChannelCount
            };
            X3DAudioNative.X3DAudioCalculate(&instance,&nativeListener,&nativeEmitter,
                X3DAUDIO_CALCULATE_FLAGS.Matrix | X3DAUDIO_CALCULATE_FLAGS.Doppler |
                X3DAUDIO_CALCULATE_FLAGS.LpfDirect | X3DAUDIO_CALCULATE_FLAGS.LpfReverb | X3DAUDIO_CALCULATE_FLAGS.Reverb,&settings);
            for (int i=0;i<ChannelCount;++i)
                if (!float.IsFinite(matrix[i])) throw new InvalidOperationException("X3DAudio produced a nonfinite matrix.");
            if (!float.IsFinite(settings.DopplerFactor) || !float.IsFinite(settings.EmitterToListenerDistance) ||
                !float.IsFinite(settings.LPFDirectCoefficient) || !float.IsFinite(settings.LPFReverbCoefficient) ||
                !float.IsFinite(settings.ReverbLevel)) throw new InvalidOperationException("X3DAudio produced nonfinite DSP coefficients.");
            return new(settings.DopplerFactor,settings.EmitterToListenerDistance,settings.LPFDirectCoefficient,
                settings.LPFReverbCoefficient,settings.ReverbLevel);
        }
    }

    static X3DAUDIO_VECTOR Vector(Vector3 value) => new() { x=value.X,y=value.Y,z=value.Z };
    static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    static void Validate(SpatialAudioPose pose,string name) {
        if (!Finite(pose.Position) || !Finite(pose.Velocity) || !Finite(pose.Front) || !Finite(pose.Up) ||
            !float.IsFinite(pose.Velocity.LengthSquared()) ||
            MathF.Abs(pose.Front.LengthSquared()-1)>1e-4f || MathF.Abs(pose.Up.LengthSquared()-1)>1e-4f ||
            MathF.Abs(Vector3.Dot(pose.Front,pose.Up))>1e-4f)
            throw new ArgumentException("Pose requires finite coordinates and orthonormal orientation.",name);
    }
}
