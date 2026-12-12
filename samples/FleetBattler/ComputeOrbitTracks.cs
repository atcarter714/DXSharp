using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Shaders;
using FleetBattler.Orbits;

namespace FleetBattler;

// Coarse analytic arcs go to the GPU. Only arcs that can cross the viewport spend work on subdivisions.
internal sealed class ComputeOrbitTracks : IDisposable {
    private const int ArcsPerOrbit = 32, SegmentsPerArc = 16, GroupSize = 32;
    private const int ArcCount = (CelestialSystem.BodyCount - 1 + 4) * ArcsPerOrbit;
    private const ulong ArcBytes = ArcCount * 48;
    private const ulong OutputBytes = ArcCount * SegmentsPerArc * BattleDraw.EffectStride;
    internal const ulong QualificationBytes = 2 * OutputBytes;
    private readonly record struct Arc( Vector4 Pivot, Vector4 Radial, Vector4 Tangent );
    private readonly record struct Track( int Parent, Vector3d Center, Vector3d X, Vector3d Y );
    // Sol's tracks fill the buffer: its bodies, the main belt's edges and the Kuiper belt's. A smaller system's tracks
    // come first and the rest are left empty, which the shader emits as nothing.
    private Track[] _tracks = BuildTracks( SystemCatalog.Sol );
    private int _trackSystem;
    private readonly Arc[] _arcs = new Arc[ArcCount];
    private readonly GpuResource?[] _uploads;
    private PipelineState? _pipeline;
    private GpuResource? _input, _output;
    private readonly GpuResource[] _buffers;

    internal ComputeOrbitTracks( GraphicsDevice device, ShaderCompiler compiler, int frameSlots ) {
        _uploads = new GpuResource[frameSlots];
        try {
            using var root = device.CreateRootSignature( 2, 20 );
            string source = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "OrbitVisibility.hlsl" ) );
            _pipeline = device.CreateComputePipeline( root, compiler.Compile( source, "ExpandOrbits", "cs_6_0" ) );
            _input = device.CreateBuffer( ArcBytes, unorderedAccess: true );
            _output = device.CreateBuffer( OutputBytes, unorderedAccess: true );
            _buffers = [_input, _output];
            for ( int slot = 0; slot < frameSlots; ++slot ) _uploads[slot] = device.CreateBuffer( ArcBytes, BufferMemory.Upload );
        } catch {
            Dispose( );
            throw;
        }
    }

    internal void Draw( GraphicsCommandList commands, PipelineState lines, FleetSimulation fleet, CameraFrame camera, int width, int height,
        float interpolation, int slot ) {
        Expand( commands, fleet, camera, width, height, interpolation, slot );
        commands.Transition( _output!, ResourceState.UnorderedAccess, ResourceState.VertexAndConstantBuffer );
        BattleDraw.Record( commands, lines, _output!, ArcCount * SegmentsPerArc, camera.ViewProjection,
            width, height, camera.HalfHeight, effects: true );
        commands.Transition( _output!, ResourceState.VertexAndConstantBuffer, ResourceState.Common );
    }

    private void Expand( GraphicsCommandList commands, FleetSimulation fleet, CameraFrame camera, int width, int height, float interpolation, int slot ) {
        int next = 0;
        const double halfArc = Math.PI / ArcsPerOrbit;
        if ( fleet.TrueScale && fleet.SystemIndex != _trackSystem ) {
            _tracks = BuildTracks( fleet.Physical );
            _trackSystem = fleet.SystemIndex;
        }
        foreach ( var track in _tracks ) {
            var parent = fleet.VisualBody( track.Parent, interpolation ).Center;
            var relative = new Vector3d( parent.X - camera.Origin.X, parent.Y - camera.Origin.Y, parent.Z - camera.Origin.Z ) + track.Center;
            // Center one patch on the camera's approximate anomaly. Its coordinates stay precise at ship-scale zoom.
            double facing = Math.Atan2( -Vector3d.Dot( relative, track.Y ) / track.Y.LengthSquared,
                -Vector3d.Dot( relative, track.X ) / track.X.LengthSquared );
            for ( int i = 0; i < ArcsPerOrbit; ++i ) {
                var (sin, cos) = Math.SinCos( facing + 2 * halfArc * i );
                var radial = track.X * cos + track.Y * sin;
                var tangent = track.Y * cos - track.X * sin;
                _arcs[next++] = new( Pack( relative + radial, (float)halfArc ), Pack( radial, 0 ), Pack( tangent, 0 ) );
            }
        }
        _arcs.AsSpan( next ).Clear( );
        var upload = _uploads[slot]!;
        upload.Write<Arc>( _arcs );
        commands.Transition( _input!, ResourceState.Common, ResourceState.CopyDestination );
        commands.CopyBuffer( upload, _input!, ArcBytes );
        commands.Transition( _input!, ResourceState.CopyDestination, ResourceState.UnorderedAccess );
        commands.Transition( _output!, ResourceState.Common, ResourceState.UnorderedAccess );
        ReadOnlySpan<Vector4> constants = [
            new( camera.ViewProjection.M11, camera.ViewProjection.M12, camera.ViewProjection.M13, camera.ViewProjection.M14 ),
            new( camera.ViewProjection.M21, camera.ViewProjection.M22, camera.ViewProjection.M23, camera.ViewProjection.M24 ),
            new( camera.ViewProjection.M31, camera.ViewProjection.M32, camera.ViewProjection.M33, camera.ViewProjection.M34 ),
            new( camera.ViewProjection.M41, camera.ViewProjection.M42, camera.ViewProjection.M43, camera.ViewProjection.M44 ),
            new( width, height, ArcCount, SegmentsPerArc )
        ];
        var jobs = new ComputeJobBatch( commands, _buffers );
        jobs.DispatchGroups( _pipeline!, DispatchGrid.ForElements( ArcCount, 1, 1, GroupSize ),
            readSlots: 0b01, writeSlots: 0b10, MemoryMarshal.Cast<Vector4, uint>( constants ) );
        commands.Transition( _input!, ResourceState.UnorderedAccess, ResourceState.Common );
    }

    // The scripted view test inspects the GPU's results using the initialization fence.
    internal void RecordQualification( GraphicsCommandList commands, FleetSimulation fleet, GpuResource readback ) {
        const int width = 1600, height = 900, moon = 3;
        var camera = new SystemCamera( fleet );
        Record( 0 );
        camera.LookAt( fleet, fleet.Bodies[moon].Center );
        camera.Zoom = 40_000 / fleet.BoardRadius;
        camera.Update( fleet, 1, 5 );
        Record( 1 );

        void Record( int slot ) {
            Expand( commands, fleet, camera.Frame( fleet.BoardRadius, (float)width / height, trueScale: true ), width, height, 1, slot );
            commands.Transition( _output!, ResourceState.UnorderedAccess, ResourceState.CopySource );
            commands.CopyBuffer( _output!, readback, OutputBytes, destinationOffset: (ulong)slot * OutputBytes );
            commands.Transition( _output!, ResourceState.CopySource, ResourceState.Common );
        }
    }

    internal static void VerifyQualification( GpuResource readback ) {
        var output = new BattleEffect[ArcCount * SegmentsPerArc];
        const int moonStart = 2 * ArcsPerOrbit;
        var wide = Measure( 0 );
        var local = Measure( 1 );
        if ( wide.Visible == 0 || local.Visible == 0 || local.Visible >= wide.Visible || local.LargestArc < 2 )
            throw new InvalidOperationException( $"Orbit visibility failed: wide {wide}, close {local}." );
        Console.WriteLine( $"PASS: GPU orbit visibility culled lunar segments from {wide.Visible} to {local.Visible} in the close view and subdivided visible arcs." );

        (int Visible, int LargestArc) Measure( int slot ) {
            readback.Read<BattleEffect>( output, (ulong)slot * OutputBytes );
            int visible = 0, largest = 0;
            for ( int arc = moonStart; arc < moonStart + ArcsPerOrbit; ++arc ) {
                int emitted = 0;
                for ( int segment = 0; segment < SegmentsPerArc; ++segment )
                    if ( output[arc * SegmentsPerArc + segment].Style.Z == 5 ) ++emitted;
                visible += emitted;
                largest = Math.Max( largest, emitted );
            }
            return (visible, largest);
        }
    }

    private static Vector4 Pack( Vector3d vector, float w ) => new( (float)vector.X, (float)vector.Y, (float)vector.Z, w );

    private static Track[] BuildTracks( SystemCatalog catalog ) {
        var system = catalog.Ephemeris;
        var tracks = new List<Track>( ArcCount / ArcsPerOrbit );
        for ( int body = 1; body < system.Count; ++body ) {
            var orbit = system.Orbits[body];
            var (p, q) = Kepler.Axes( orbit );
            double e = orbit.Eccentricity;
            var x = system.Frames[body].Apply( p * orbit.SemiMajorAxis );
            var y = system.Frames[body].Apply( q * (orbit.SemiMajorAxis * Math.Sqrt( 1 - e * e )) );
            tracks.Add( new( system.Parent[body], x * -e, x, y ) );
        }
        var (inner, outer) = ComputeTraffic.Belt( catalog );
        tracks.Add( Ring( inner ) );
        tracks.Add( Ring( outer ) );
        foreach ( float au in catalog.RingsAu ) tracks.Add( Ring( SolarCatalog.Axis( au ) ) );
        if ( tracks.Count * ArcsPerOrbit > ArcCount )
            throw new InvalidDataException( $"{catalog.File}.json has more orbits than the track buffer holds." );
        return [.. tracks];

        static Track Ring( float radius ) => new( 0, default, new( radius * FleetSimulation.AuKm, 0, 0 ), new( 0, radius * FleetSimulation.AuKm, 0 ) );
    }

    public void Dispose( ) {
        foreach ( var upload in _uploads ) upload?.Dispose( );
        _output?.Dispose( );
        _input?.Dispose( );
        _pipeline?.Dispose( );
    }
}
