using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Samples;
using DXSharp.Shaders;

namespace FleetBattler;

internal sealed class ComputeTraffic : IDisposable {
    internal const int DefaultDebris = 36;
    internal const int MaxAgents = 65_536, MaxDebris = 16_384;
    private const uint GroupSize = 64, DetailedFreighterLimit = 1024;
    // Steering needs the primary worlds only. Keep the root constants within the D3D12 limit.
    internal const int PrimaryBodies = 11;
    private const int OrbitParameters = 12;
    private readonly PipelineState? _orbits, _steering, _debrisPipeline, _freighters;
    private readonly GpuResource? _agents, _instances, _bodies;
    private readonly int _bodyCount;
    private readonly GpuResource[] _jobBuffers;
    private readonly PipelineState? _summarize;
    private readonly GpuResource? _totals;
    private readonly GpuResource?[] _readbacks;
    private readonly int[] _pendingSystem;
    private readonly Vector4[] _partials;
    private int _lastSample;
    internal float? MeanSpeed { get; private set; }
    internal Vector2 TrafficCenter { get; private set; }
    private int _lastSystem = -1;

    private const string DebrisShader = """
        cbuffer Scene : register(b0) { row_major float4x4 ViewProjection; float4 Viewport; };
        StructuredBuffer<float4> Bodies : register(t0);
        struct Output { float4 position : SV_Position; float2 uv : TEXCOORD; float shade : COLOR; };
        Output VS(uint id : SV_VertexID, uint instance : SV_InstanceID) {
            const float2 corners[6] = {float2(-1,-1),float2(1,-1),float2(-1,1),float2(-1,1),float2(1,-1),float2(1,1)};
            float4 rock = Bodies[instance+11];
            Output output;
            output.uv = corners[id];
            output.position = mul(float4(rock.x,-0.8,rock.y,1),ViewProjection);
            output.position.xy += output.uv * max(1.1,rock.z*Viewport.z) * (2 / Viewport.xy);
            output.shade = rock.w;
            return output;
        }
        float4 PS(Output input) : SV_Target {
            float a = atan2(input.uv.y,input.uv.x);
            float edge = 0.69 + 0.10*sin(a*3 + input.shade*13) + 0.08*cos(a*5 - input.shade*11);
            clip(edge-length(input.uv));
            float facet = 0.45 + 0.48 * saturate(0.55 - input.uv.x*0.57 + input.uv.y*0.31)
                        + 0.15 * sin(floor(a*2.2)*4.7 + input.shade*5);
            float3 tint = lerp(float3(0.18,0.20,0.26),float3(0.53,0.45,0.35),input.shade);
            return float4(tint * facet,1);
        }
        """;

    internal ComputeTraffic( GraphicsDevice device, ShaderCompiler compiler, int ships, int debris, int frameSlots = 2 ) {
        if ( ships is < 0 or > MaxAgents ) throw new ArgumentOutOfRangeException( nameof(ships) );
        if ( debris is < 0 or > MaxDebris ) throw new ArgumentOutOfRangeException( nameof(debris) );
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero( frameSlots );
        _readbacks = new GpuResource?[frameSlots];
        _pendingSystem = new int[frameSlots];
        Array.Fill( _pendingSystem, -1 );
        ShipCount = (uint)ships;
        DebrisCount = (uint)debris;
        _bodyCount = PrimaryBodies + debris;
        _partials = new Vector4[Math.Max( 1, (ships + 63) / 64 )];
        try {
            string compute = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "Traffic.hlsl" ) );
            using var computeRoot = device.CreateRootSignature( 4, OrbitParameters + 4 * PrimaryBodies );
            _orbits = device.CreateComputePipeline( computeRoot, compiler.Compile( compute, "OrbitField", "cs_6_0" ) );
            _steering = device.CreateComputePipeline( computeRoot, compiler.Compile( compute, "Steering", "cs_6_0" ) );
            using var debrisRoot = device.CreateGraphicsBufferRootSignature( 20 );
            _debrisPipeline = device.CreateGraphicsPipeline( debrisRoot, compiler.Compile( DebrisShader, "VS", "vs_6_0" ),
                compiler.Compile( DebrisShader, "PS", "ps_6_0" ), PixelFormat.Rgba8Unorm, depthEnabled: true );
            string freighter = File.ReadAllText( Path.Combine( AppContext.BaseDirectory, "Shaders", "Freighter.hlsl" ) );
            using var freighterRoot = device.CreateGraphicsConstantsRootSignature( 16 );
            _freighters = device.CreateGraphicsPipeline( freighterRoot, compiler.Compile( freighter, "VS", "vs_6_0" ),
                compiler.Compile( freighter, "PS", "ps_6_0" ), [
                    new( "TEXCOORD", VertexFormat.Float2, 0, 0, 1, 1 ),
                    new( "TEXCOORD", VertexFormat.Float2, 8, 1, 1, 1 ),
                    new( "TEXCOORD", VertexFormat.Float4, 32, 3, 1, 1 )
                ], depthEnabled: true );
            _agents = device.CreateBuffer( (ulong)Math.Max( ships, 1 ) * 16, unorderedAccess: true );
            _instances = device.CreateBuffer( (ulong)Math.Max( ships, 1 ) * FleetDraw.InstanceStride, unorderedAccess: true );
            _bodies = device.CreateBuffer( (ulong)_bodyCount * 16, unorderedAccess: true );
            _summarize = device.CreateComputePipeline( computeRoot, compiler.Compile( compute, "Summarize", "cs_6_0" ) );
            ulong bytes = (ulong)_partials.Length * 16;
            _totals = device.CreateBuffer( bytes, unorderedAccess: true );
            for ( int i = 0; i < _readbacks.Length; ++i ) _readbacks[i] = device.CreateBuffer( bytes, BufferMemory.Readback );
            _jobBuffers = [_agents, _instances, _bodies, _totals];
        } catch {
            Dispose( );
            throw;
        }
    }

    internal uint ShipCount { get; }
    internal uint DebrisCount { get; }
    internal GpuResource Instances => _instances!;
    internal GpuResource Bodies => _bodies!;

    internal void RecordCompute( GraphicsCommandList commands, FleetSimulation fleet, float elapsed, float interpolation = 1, int retiredSlot = -1, bool graphOwnsOutputs = false ) {
        Span<uint> constants = stackalloc uint[OrbitParameters + 4 * PrimaryBodies];
        constants[0] = ShipCount;
        constants[1] = (uint)_bodyCount;
        constants[2] = _lastSystem == fleet.SystemIndex ? 0u : 1u;
        constants[3] = BitConverter.SingleToUInt32Bits( Math.Clamp( elapsed, 0, 0.05f ) );
        constants[4] = BitConverter.SingleToUInt32Bits( RenderTime( fleet.WorldTick, interpolation ) );
        constants[5] = BitConverter.SingleToUInt32Bits( fleet.BoardRadius );
        constants[6] = (uint)fleet.SystemIndex;
        int count = Math.Min( PrimaryBodies, fleet.Bodies.Length );
        constants[7] = (uint)count;
        var (inner, outer) = Belt( fleet );
        constants[8] = BitConverter.SingleToUInt32Bits( inner );
        constants[9] = BitConverter.SingleToUInt32Bits( outer );
        constants[10] = BitConverter.SingleToUInt32Bits( fleet.TrueScale ? SolarCatalog.Scale.EarthOrbit : 0 );
        constants[11] = BitConverter.SingleToUInt32Bits( fleet.TrueScale ? SolarCatalog.Scale.DistanceExponent : 0 );
        var bodyConstants = MemoryMarshal.Cast<uint, Vector4>( constants[OrbitParameters..] );
        bodyConstants.Clear( );
        for ( int i = 0; i < count; ++i ) {
            var body = fleet.VisualBody( i, interpolation );
            bodyConstants[i] = new( (float)body.Center.X, (float)body.Center.Y, body.Radius, 0 );
        }

        commands.Transition( _agents!, ResourceState.Common, ResourceState.UnorderedAccess );
        if ( !graphOwnsOutputs ) commands.Transition( Instances, ResourceState.Common, ResourceState.UnorderedAccess );
        if ( !graphOwnsOutputs ) commands.Transition( Bodies, ResourceState.Common, ResourceState.UnorderedAccess );
        commands.Transition( _totals!, ResourceState.Common, ResourceState.UnorderedAccess );
        var jobs = new ComputeJobBatch( commands, _jobBuffers );
        const uint agents = 1 << 0, instances = 1 << 1, bodies = 1 << 2;
        jobs.DispatchGroups( _orbits!, DispatchGrid.ForElements( (uint)_bodyCount, 1, 1, GroupSize ), 0, bodies, constants );
        if ( ShipCount > 0 ) jobs.DispatchGroups( _steering!, DispatchGrid.ForElements( ShipCount, 1, 1, GroupSize ),
            agents | bodies, agents | instances, constants );
        if ( _lastSystem != fleet.SystemIndex ) MeanSpeed = null;
        if ( retiredSlot >= 0 && ShipCount > 0 ) {
            var staging = _readbacks[retiredSlot]!;
            if ( _pendingSystem[retiredSlot] == fleet.SystemIndex ) {
                staging.Read<Vector4>( _partials );
                Vector4 sum = default;
                foreach ( var partial in _partials ) sum += partial;
                if ( sum.W == ShipCount ) {
                    MeanSpeed = sum.Z / sum.W;
                    TrafficCenter = new Vector2( sum.X, sum.Y ) / sum.W;
                }
            }
            _pendingSystem[retiredSlot] = -1;
            if ( _lastSystem != fleet.SystemIndex || fleet.Tick - _lastSample >= 30 ) {
                jobs.DispatchGroups( _summarize!, DispatchGrid.ForElements( ShipCount, 1, 1, GroupSize ), agents, 8, constants );
                commands.Transition( _totals!, ResourceState.UnorderedAccess, ResourceState.CopySource );
                commands.CopyBuffer( _totals!, staging, staging.SizeInBytes );
                commands.Transition( _totals!, ResourceState.CopySource, ResourceState.UnorderedAccess );
                _pendingSystem[retiredSlot] = fleet.SystemIndex;
                _lastSample = fleet.Tick;
            }
        }
        commands.Transition( _totals!, ResourceState.UnorderedAccess, ResourceState.Common );
        commands.Transition( _agents!, ResourceState.UnorderedAccess, ResourceState.Common );
        if ( !graphOwnsOutputs ) commands.Transition( Instances, ResourceState.UnorderedAccess, ResourceState.VertexAndConstantBuffer );
        if ( !graphOwnsOutputs ) commands.Transition( Bodies, ResourceState.UnorderedAccess, ResourceState.NonPixelShaderResource );
        _lastSystem = fleet.SystemIndex;
    }

    internal void Reset() {
        _lastSystem = -1;
        Array.Fill( _pendingSystem, -1 );
        MeanSpeed = null;
        TrafficCenter = default;
    }

    internal static float RenderTime( int tick, float interpolation ) =>
        (float)(Math.Max( 0, tick - 1 + (double)interpolation ) * FleetSimulation.StepSeconds);

    // The belt the particles fill, in board radii: a true-scale system's own (Sol's main belt, Proxima's Cinder Belt),
    // or the classic board's ring.
    internal static (float Inner, float Outer) Belt( FleetSimulation fleet ) => fleet.TrueScale ? Belt( fleet.Physical ) : (0.59f, 0.74f);
    internal static (float Inner, float Outer) Belt( SystemCatalog system ) =>
        (SolarCatalog.Axis( system.BeltAu.Inner ), SolarCatalog.Axis( system.BeltAu.Outer ));

    internal void RecordDebris( GraphicsCommandList commands, Matrix4x4 viewProjection, int width, int height, float halfHeight ) {
        if ( DebrisCount == 0 ) return;
        Span<Vector4> constants = stackalloc Vector4[5];
        MemoryMarshal.Write( MemoryMarshal.AsBytes( constants[..4] ), in viewProjection );
        constants[4] = new( width, height, height / (2 * halfHeight), 0 );
        commands.SetGraphicsPipeline( _debrisPipeline! );
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( constants ) );
        commands.SetGraphicsShaderBuffer( Bodies );
        commands.Draw( 6, DebrisCount );
    }

    internal void RecordFreighters( GraphicsCommandList commands, PipelineState materialPipeline, StaticMeshSet mesh,
        Matrix4x4 viewProjection, float pixelsPerUnit, Vector3? star = null, Vector3? viewToward = null ) {
        if ( ShipCount == 0 ) return;
        if ( ShipCount <= DetailedFreighterLimit && pixelsPerUnit >= 2.2f ) {
            FleetDraw.Record( commands, materialPipeline, mesh, Instances, ShipCount, viewProjection, star: star, viewToward: viewToward );
            return;
        }
        ReadOnlySpan<Matrix4x4> constants = [viewProjection];
        commands.SetGraphicsPipeline( _freighters! );
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Matrix4x4, uint>( constants ) );
        commands.SetVertexBuffer( 1, Instances, FleetDraw.InstanceStride );
        commands.Draw( 24, ShipCount );
    }

    internal void Finish( GraphicsCommandList commands ) {
        commands.Transition( Instances, ResourceState.VertexAndConstantBuffer, ResourceState.Common );
        commands.Transition( Bodies, ResourceState.NonPixelShaderResource, ResourceState.Common );
    }

    public void Dispose( ) {
        foreach ( var buffer in _readbacks ) buffer?.Dispose( );
        _totals?.Dispose( );
        _summarize?.Dispose( );
        _bodies?.Dispose( );
        _instances?.Dispose( );
        _agents?.Dispose( );
        _debrisPipeline?.Dispose( );
        _freighters?.Dispose( );
        _steering?.Dispose( );
        _orbits?.Dispose( );
    }
}
