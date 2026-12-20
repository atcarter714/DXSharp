using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp;
using DXSharp.Assets;
using DXSharp.Graphics;
using DXSharp.Interop;
using DXSharp.Samples;
using DXSharp.Shaders;
using FleetBattler;
using DXSharp.Framework.Workloads;
using Windows.Win32.Graphics.Direct3D12;
using Windows.Win32.Graphics.Dxgi.Common;

namespace InteropQualification;

internal static unsafe class MeshQualification {
    private const uint Width = 61, Height = 47;
    private const string Shader = """
        struct Input {
            float2 position : POSITION;
            float2 offset : TEXCOORD;
            float4 color : COLOR;
        };
        struct Output { float4 position : SV_Position; float4 color : COLOR; };
        Output VS(Input input) {
            Output value;
            value.position = float4(input.position + input.offset, 0, 1);
            value.color = input.color;
            return value;
        }
        float4 PS(Output input) : SV_Target { return input.color; }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct Instance( Vector2 Offset, Vector4 Color );

    internal static void Run( ) {
#if DEBUG
        const bool debug = true;
#else
        const bool debug = false;
#endif
        using var device = GraphicsDevice.Create( new( ) { UseWarp = true, EnableDebugLayer = debug } );
        using var compiler = new ShaderCompiler( );
        var vertex = compiler.Compile( Shader, "VS", "vs_6_0" );
        var pixel = compiler.Compile( Shader, "PS", "ps_6_0" );
        ValidateArguments( device, vertex, pixel );
        VerifyNativePipelineDescriptions( device, compiler );
        ValidateRecordingOwnership( device );
        GpuAllocationQualification.Run( device );
        GpuWorkQualification.Run( device, compiler );
        TextureTransferQualification.Run( device );
        CharacterQualification.RunGpu(device);
        Render( device, vertex, pixel, instanceStepRate: 1, splitIndexFormats: true );
        Render( device, vertex, pixel, instanceStepRate: 1, splitIndexFormats: false );
        Render( device, vertex, pixel, instanceStepRate: 2, splitIndexFormats: false );
        RenderSampledTexture( device, compiler );
        RenderFleet( device, compiler );
        VerifyComputeTraffic( device, compiler );
        VerifyComputeTactics( device, compiler );
        RenderSystem( device, compiler );
        RenderSolarLighting( device, compiler );
        RenderReceiver( device, compiler );
        RenderScannerCone( device, compiler );
        var diagnostics = device.GetDiagnostics( );
        if ( diagnostics.DeviceRemovedReason < 0 || diagnostics.Messages.Any(
            message => message.Contains( "SEVERITY_ERROR" ) || message.Contains( "SEVERITY_CORRUPTION" ) ||
                message.Contains( "CheckFeatureSupport is superseded", StringComparison.Ordinal ) ) )
            throw new InvalidOperationException( $"Mesh validation failed: {string.Join( Environment.NewLine, diagnostics.Messages )}" );
        Console.WriteLine( "PASS: indexed mesh pixels, UInt16/UInt32, instance streams, and early owner disposal." );
    }

    private static void VerifyNativePipelineDescriptions( GraphicsDevice device, ShaderCompiler compiler ) {
        const string source = """
            float4 VS(uint id : SV_VertexID) : SV_Position {
                return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
            }
            float4 PS() : SV_Target { return float4(1, 0, 0, 1); }
            [numthreads(1,1,1)] void CS() {}
            """;
        var vs = compiler.Compile( source, "VS", "vs_6_0" );
        var ps = compiler.Compile( source, "PS", "ps_6_0" );
        var cs = compiler.Compile( source, "CS", "cs_6_0" );
        vs.RequireSuccess( ); ps.RequireSuccess( ); cs.RequireSuccess( );
        using var root = device.CreateRootSignature( );
        fixed ( byte* vertex = vs.Bytecode.Span, pixel = ps.Bytecode.Span, compute = cs.Bytecode.Span ) {
            D3D12_GRAPHICS_PIPELINE_STATE_DESC graphics = default;
            graphics.VS = new( ) { pShaderBytecode = vertex, BytecodeLength = (nuint)vs.Bytecode.Length };
            graphics.PS = new( ) { pShaderBytecode = pixel, BytecodeLength = (nuint)ps.Bytecode.Length };
            graphics.SampleMask = uint.MaxValue;
            graphics.RasterizerState.FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID;
            graphics.RasterizerState.CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_BACK;
            graphics.RasterizerState.DepthClipEnable = true;
            graphics.BlendState.RenderTarget.AsSpan( )[0] = new( ) {
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE, DestBlend = D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE, DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP, RenderTargetWriteMask = 15
            };
            graphics.DepthStencilState = new DepthStencilState { DepthEnabled = false,
                DepthWriteEnabled = false, DepthComparison = ComparisonFunction.Always }.ToNative( );
            graphics.PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE;
            graphics.NumRenderTargets = 1;
            graphics.RTVFormats.AsSpan( )[0] = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            graphics.SampleDesc.Count = 1;
            D3D12_COMPUTE_PIPELINE_STATE_DESC dispatch = new( ) {
                CS = new( ) { pShaderBytecode = compute, BytecodeLength = (nuint)cs.Bytecode.Length }
            };
            using var drawPipeline = device.CreateGraphicsPipeline( root, graphics );
            using var computePipeline = device.CreateComputePipeline( root, dispatch );
            if ( graphics.pRootSignature != null || dispatch.pRootSignature != null ||
                 drawPipeline.IsCompute || !computePipeline.IsCompute )
                throw new InvalidOperationException( "Native pipeline creation mutated the input or returned the wrong pipeline kind." );
            root.Dispose( );
            using var drawRoot = drawPipeline.RootNative.Clone( );
            using var computeRoot = computePipeline.RootNative.Clone( );
            using var allocator = device.CreateCommandAllocator( );
            using var commands = device.CreateCommandList( allocator );
            commands.SetGraphicsPipeline( drawPipeline );
            commands.Close( );
            using var queue = device.CreateCommandQueue( );
            queue.Wait( queue.Submit( commands ) );
        }
        Console.WriteLine( "PASS: native graphics/compute descriptions, independent root ownership and caller description preservation." );
    }

    private static void Render( GraphicsDevice device, ShaderCompilation vertex, ShaderCompilation pixel,
        uint instanceStepRate, bool splitIndexFormats ) {
        using var queue = device.CreateCommandQueue( );
        using var uploadAllocator = device.CreateCommandAllocator( );
        using var uploads = device.CreateCommandList( uploadAllocator );
        Vector2[] vertices = [new(-0.3f,-0.6f), new(0.3f,-0.6f), new(0.3f,0.6f), new(-0.3f,0.6f)];
        using var small = device.CreateMesh<Vector2>( uploads, vertices, new ushort[] { 0, 1, 2, 0, 2, 3 } );
        var largeVertices = new Vector2[65_537];
        vertices.AsSpan( ).CopyTo( largeVertices.AsSpan( 65_533 ) );
        using var large = device.CreateMesh<Vector2>( uploads, largeVertices,
            new uint[] { 65_533, 65_534, 65_535, 65_533, 65_535, 65_536 } );
        uploads.Close( );
        using var root = device.CreateRootSignature( );
        using var pipeline = device.CreateGraphicsPipeline( root, vertex, pixel, [
            new( "POSITION", VertexFormat.Float2, 0 ),
            new( "TEXCOORD", VertexFormat.Float2, 0, Slot: 1, InstanceStepRate: instanceStepRate ),
            new( "COLOR", VertexFormat.Float4, 8, Slot: 1, InstanceStepRate: instanceStepRate )
        ] );
        using var instances = device.CreateBuffer( 3 * 24, BufferMemory.Upload );
        instances.Write<Instance>( [
            new( new(99,99), new(0,0,1,1) ),
            new( new(-0.45f,0), new(1,0,0,1) ), new( new(0.45f,0), new(0,1,0,1) )
        ] );
        using var target = CreateTarget( device );
        using var heap = device.CreateRenderTargetHeap( 1 );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        D3D12_RESOURCE_DESC description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong readbackBytes;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &readbackBytes );
        using var readback = device.CreateBuffer( readbackBytes, BufferMemory.Readback );
        using var drawAllocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( drawAllocator );
        commands.SetViewport( Width, Height );
        commands.Clear( view, 0, 0, 0 );
        commands.SetRenderTarget( view );
        commands.SetGraphicsPipeline( pipeline );
        commands.SetVertexBuffer( 1, instances, 24, byteOffset: 24, sizeInBytes: 48 );
        if ( splitIndexFormats ) {
            commands.DrawMesh( small );
            commands.DrawMesh( large, startInstance: 1 );
        } else commands.DrawMesh( small, instanceCount: 2 * instanceStepRate );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );

        // Both recordings must retain their resources independently before either submission.
        small.Dispose( );
        large.Dispose( );
        instances.Dispose( );
        root.Dispose( );
        pipeline.Dispose( );
        target.Dispose( );
        heap.Dispose( );
        GC.Collect( );
        GC.WaitForPendingFinalizers( );
        _ = queue.Submit( uploads );
        queue.Wait( queue.Submit( commands ) );
        var bytes = new byte[checked((int)readbackBytes)];
        readback.Read<byte>( bytes );
        ValidatePixels( bytes, footprint );
    }

    private static void RenderSampledTexture( GraphicsDevice device, ShaderCompiler compiler ) {
        const string shader = """
            cbuffer Options : register(b0) { float Left; };
            Texture2D Plate : register(t0);
            SamplerState SurfaceSampler : register(s0);
            float4 VS(uint id : SV_VertexID) : SV_Position {
                const float2 vertices[6] = {float2(0,-1),float2(1,-1),float2(0,1),float2(0,1),float2(1,-1),float2(1,1)};
                return float4(vertices[id] + float2(Left,0),0,1);
            }
            float4 PS(float4 pixel : SV_Position) : SV_Target {
                return Plate.Sample(SurfaceSampler,float2(0.5,pixel.y < 23 ? 0.25 : 0.75));
            }
            """;
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        ReadOnlySpan<byte> pixels = [
            0, 0, 0, 255, 128, 0, 0, 255, 0, 0, 0, 255,
            0, 0, 0, 255, 0, 128, 0, 255, 0, 0, 0, 255
        ];
        using var descriptors = device.CreateDescriptorPool( 2 );
        using var uploadRing = device.CreateUploadRing( 2048 );
        using var srgb = device.CreateSampledTexture2D( commands, descriptors, uploadRing, 3, 2, pixels, srgb: true );
        using var linear = device.CreateSampledTexture2D( commands, descriptors, uploadRing, 3, 2, pixels );
        if ( descriptors.AvailableCount != 0 ) throw new InvalidOperationException( "Texture descriptors were not suballocated." );
        using var root = device.CreateTextureRootSignature( 1, linearWrap: true );
        using var pipeline = device.CreateGraphicsPipeline( root, compiler.Compile( shader, "VS", "vs_6_0" ),
            compiler.Compile( shader, "PS", "ps_6_0" ) );
        using var target = CreateTarget( device );
        using var heap = device.CreateRenderTargetHeap( 1 );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        var description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong size;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &size );
        using var readback = device.CreateBuffer( size, BufferMemory.Readback );
        commands.SetViewport( Width, Height );
        commands.Clear( view, 0, 0, 0 );
        commands.SetRenderTarget( view );
        commands.SetGraphicsPipeline( pipeline );
        Draw( srgb, -1 );
        Draw( linear, 0 );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );
        srgb.Dispose( );
        linear.Dispose( );
        if ( descriptors.AvailableCount != 0 ) throw new InvalidOperationException( "Recorded descriptors were reclaimed before submission." );
        queue.Wait( queue.Submit( commands ) );
        if ( descriptors.AvailableCount != 2 || uploadRing.AvailableBytes != uploadRing.Capacity )
            throw new InvalidOperationException( "Texture allocation ranges did not retire after GPU completion." );
        var bytes = new byte[checked((int)size)];
        readback.Read<byte>( bytes );
        ulong offsetBytes = footprint.Offset;
        uint rowPitch = footprint.Footprint.RowPitch;
        Check( 12, 12, 55, 0 );
        Check( 12, 32, 0, 55 );
        Check( 48, 12, 128, 0 );
        Check( 48, 32, 0, 128 );
        Console.WriteLine( "PASS: batched RGBA uploads preserved row alignment, sRGB sampling, descriptor switches, and early disposal." );

        void Draw( SampledTexture2D texture, float left ) {
            commands.SetGraphicsConstants( [BitConverter.SingleToUInt32Bits( left )] );
            commands.SetGraphicsTexture( texture, 1 );
            commands.Draw( 6 );
        }

        void Check( uint x, uint y, int red, int green ) {
            int offset = checked((int)(offsetBytes + y * rowPitch + x * 4));
            if ( Math.Abs( bytes[offset] - red ) > 1 || Math.Abs( bytes[offset + 1] - green ) > 1 ||
                 bytes[offset + 2] != 0 || bytes[offset + 3] != 255 )
                throw new InvalidOperationException( $"Sampled texture at ({x},{y}) was {bytes[offset]},{bytes[offset + 1]},{bytes[offset + 2]},{bytes[offset + 3]}." );
        }
    }

    private static void RenderFleet( GraphicsDevice device, ShaderCompiler compiler ) {
        var model = GltfModel.Load( Path.Combine( AppContext.BaseDirectory, "Models", "Patrol.gltf" ) );
        using var queue = device.CreateCommandQueue( );
        using var uploadAllocator = device.CreateCommandAllocator( );
        using var uploads = device.CreateCommandList( uploadAllocator );
        using var meshes = new StaticMeshSet( device, uploads, model );
        uploads.Close( );
        using var root = device.CreateTextureRootSignature( FleetDraw.MaterialConstants, linearWrap: true );
        using var pipeline = FleetDraw.CreatePipeline( device, root, compiler, depthEnabled: true );
        using var instances = device.CreateBuffer( 2 * FleetDraw.InstanceStride, BufferMemory.Upload );
        instances.Write<ShipInstance>( [
            new( new( -5, 0 ), Vector2.UnitX, new( 0.2f, 0.55f, 2.15f, 1 ) ),
            new( new( 5, 0 ), -Vector2.UnitX, new( 2.55f, 0.55f, 0.18f, 1 ) )
        ] );
        using var target = CreateTarget( device );
        using var heap = device.CreateRenderTargetHeap( 1 );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        using var depth = device.CreateDepthTarget( Width, Height );
        var description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong readbackBytes;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &readbackBytes );
        using var readback = device.CreateBuffer( readbackBytes, BufferMemory.Readback );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        commands.SetViewport( Width, Height );
        commands.Clear( view, 0, 0, 0 );
        commands.SetRenderTarget( view, depth, clearDepth: true );
        var camera = Matrix4x4.CreateLookAt( new( 0, 20, 0 ), Vector3.Zero, -Vector3.UnitZ );
        var projection = Matrix4x4.CreateOrthographic( 18, 12, 0.1f, 40 );
        FleetDraw.Record( commands, pipeline, meshes, instances, 2, camera * projection );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );
        meshes.Dispose( );
        GC.Collect( );
        GC.WaitForPendingFinalizers( );
        queue.Submit( uploads );
        queue.Wait( queue.Submit( commands ) );
        var bytes = new byte[checked((int)readbackBytes)];
        readback.Read<byte>( bytes );

        int cyan = 0, amber = 0;
        for ( uint y = 0; y < Height; ++y ) {
            for ( uint x = 0; x < Width; ++x ) {
                int offset = checked((int)(footprint.Offset + y * footprint.Footprint.RowPitch + x * 4));
                byte r = bytes[offset], g = bytes[offset + 1], b = bytes[offset + 2];
                if ( (r | g | b) == 0 ) continue;
                if ( x < Width / 2 - 4 && b > r + 24 ) ++cyan;
                if ( x > Width / 2 + 4 && r > b + 24 ) ++amber;
                if ( x >= Width / 2 - 4 && x <= Width / 2 + 4 )
                    throw new InvalidOperationException( "Fleet pixels crossed the clear gap between instances." );
            }
        }
        if ( cyan < 24 || amber < 24 )
            throw new InvalidOperationException( $"Missing tinted fleet geometry: {cyan} cyan, {amber} amber pixels." );
        Console.WriteLine( $"PASS: patrol fleet indexed instancing read back {cyan} cyan and {amber} amber pixels." );
    }

    private static void VerifyComputeTraffic( GraphicsDevice device, ShaderCompiler compiler ) {
        const int ships = 8_193, debris = 2_049;
        var fleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, frontier: true );
        using var traffic = new ComputeTraffic( device, compiler, ships, debris );
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        ulong strideBytes = ships * FleetDraw.InstanceStride;
        using var shipResults = device.CreateBuffer( 2 * strideBytes, BufferMemory.Readback );
        using var bodyResults = device.CreateBuffer( (debris + ComputeTraffic.PrimaryBodies) * 16, BufferMemory.Readback );
        traffic.RecordCompute( commands, fleet, 1f / 60 );
        traffic.Finish( commands );
        Copy( traffic.Instances, shipResults, strideBytes );
        for ( int i = 0; i < 30; ++i ) fleet.Step( );
        using var priorRock = device.CreateBuffer( 16, BufferMemory.Readback );
        traffic.RecordCompute( commands, fleet, 0, interpolation: 0.25f );
        traffic.Finish( commands );
        commands.Transition( traffic.Bodies, ResourceState.Common, ResourceState.CopySource );
        commands.CopyBuffer( traffic.Bodies, priorRock, 16, sourceOffset: ComputeTraffic.PrimaryBodies * 16 );
        commands.Transition( traffic.Bodies, ResourceState.CopySource, ResourceState.Common );
        traffic.RecordCompute( commands, fleet, 1f / 60, interpolation: 0.75f );
        traffic.Finish( commands );
        Copy( traffic.Instances, shipResults, strideBytes, strideBytes );
        Copy( traffic.Bodies, bodyResults, bodyResults.SizeInBytes );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        var a = new ShipInstance[ships];
        var b = new ShipInstance[ships];
        var bodies = new Vector4[debris + ComputeTraffic.PrimaryBodies];
        shipResults.Read<ShipInstance>( a );
        shipResults.Read<ShipInstance>( b, strideBytes );
        bodyResults.Read<Vector4>( bodies );
        for ( int i = 0; i < ComputeTraffic.PrimaryBodies; ++i ) {
            var body = fleet.VisualBody( i, 0.75f );
            if ( bodies[i] != new Vector4( (float)body.Center.X, (float)body.Center.Y, body.Radius, 0 ) )
                throw new InvalidOperationException( $"Compute body {i} disagrees with the tactical body catalog." );
        }
        for ( int i = 0; i < b.Length; ++i ) {
            var agent = b[i];
            if ( !float.IsFinite( agent.Center.X + agent.Center.Y ) ||
                MathF.Abs( agent.Heading.LengthSquared( ) - 1 ) > 0.0001f || agent.Motion.Z != 0.28f )
                throw new InvalidOperationException( $"Invalid compute steering output for ship {i}." );
        }
        var (inner, outer) = ComputeTraffic.Belt( SystemCatalog.Sol );
        for ( int i = ComputeTraffic.PrimaryBodies; i < bodies.Length; ++i ) {
            var rock = bodies[i];
            float lane = new Vector2( rock.X, rock.Y ).Length( ) / fleet.BoardRadius;
            if ( rock.Z is < 0.05f or > 0.31f || !float.IsFinite( lane ) || lane < inner - 1e-5f || lane > outer + 1e-5f )
                throw new InvalidOperationException( $"Debris {i} has radius {rock.Z} and belt distance {lane} outside the configured ranges." );
        }
        Span<Vector4> earlier = stackalloc Vector4[1];
        priorRock.Read<Vector4>( earlier );
        if ( earlier[0] == bodies[ComputeTraffic.PrimaryBodies] )
            throw new InvalidOperationException( "Debris did not advance between renders on the same simulation tick." );
        // Traffic is steered in the board systems, where the game runs it. Sol is at true scale in km and has no traffic:
        // a freighter's fraction of a kilometre a frame would vanish in float positions about the Sun, a hundred and
        // fifty million kilometres out.
        var board = new FleetSimulation( FleetSimulation.DefaultShips, 37 );
        using var steered = new ComputeTraffic( device, compiler, ships, debris );
        using var steeringAllocator = device.CreateCommandAllocator( );
        using var steering = device.CreateCommandList( steeringAllocator );
        steered.RecordCompute( steering, board, 1f / 60 );
        steered.Finish( steering );
        CopyFrom( steering, steered.Instances, shipResults, strideBytes, 0 );
        for ( int i = 0; i < 30; ++i ) board.Step( );
        steered.RecordCompute( steering, board, 1f / 60, interpolation: 0.75f );
        steered.Finish( steering );
        CopyFrom( steering, steered.Instances, shipResults, strideBytes, strideBytes );
        steering.Close( );
        queue.Wait( queue.Submit( steering ) );
        shipResults.Read<ShipInstance>( a );
        shipResults.Read<ShipInstance>( b, strideBytes );
        int moving = 0;
        for ( int i = 0; i < b.Length; ++i ) {
            var agent = b[i];
            if ( !float.IsFinite( agent.Center.X + agent.Center.Y ) ||
                MathF.Abs( agent.Heading.LengthSquared( ) - 1 ) > 0.0001f || agent.Motion.Z != 0.28f )
                throw new InvalidOperationException( $"Invalid compute steering output for ship {i}." );
            if ( Vector2.DistanceSquared( a[i].Center, agent.Center ) > 1e-7f ) ++moving;
        }
        if ( moving < ships * 0.98 || a[^1].Center == b[^1].Center )
            throw new InvalidOperationException( $"Compute steering moved only {moving} ships." );
        Console.WriteLine( $"PASS: compute orbit field and steering moved {moving} of {ships} ships around {debris} debris bodies." );

        static void CopyFrom( GraphicsCommandList list, GpuResource source, GpuResource destination, ulong size, ulong offset ) {
            list.Transition( source, ResourceState.Common, ResourceState.CopySource );
            list.CopyBuffer( source, destination, size, destinationOffset: offset );
            list.Transition( source, ResourceState.CopySource, ResourceState.Common );
        }

        void Copy( GpuResource source, GpuResource destination, ulong size, ulong offset = 0 ) {
            commands.Transition( source, ResourceState.Common, ResourceState.CopySource );
            commands.CopyBuffer( source, destination, size, destinationOffset: offset );
            commands.Transition( source, ResourceState.CopySource, ResourceState.Common );
        }
    }

    // The GPU tactical solver must give exactly the CPU's counts: the AI reads whichever answers first.
    internal static void RunTacticsProfile( ) {
        using var device = GraphicsDevice.Create( new( ) );
        using var compiler = new ShaderCompiler( );
        VerifyComputeTactics( device, compiler, profile: true );
    }

    private static void VerifyComputeTactics( GraphicsDevice device, ShaderCompiler compiler, bool profile = false ) {
        const int contacts = 3_001, probes = 257;
        var random = new Random( 5 );
        var gpu = new TacticalRequest( contacts, probes );
        var cpu = new TacticalRequest( contacts, probes );
        for ( int i = 0; i < probes; ++i )
            gpu.Probes[i] = new( ) { X = random.Next( -4_000, 4_000 ), Y = random.Next( -4_000, 4_000 ), Reach = i % 9 == 0 ? 0 : random.Next( 1, TacticalFrame.MaxReach ) };
        for ( int i = 0; i < contacts; ++i ) {
            // Every fourth contact sits exactly on, or one step past, the edge of a probe's reach.
            ref readonly var probe = ref gpu.Probes[i % probes];
            gpu.Contacts[i] = (i & 3) == 0
                ? new( ) { X = probe.X + probe.Reach + (i >> 2 & 1), Y = probe.Y, Faction = i % 8, Power = 1 + i % 500 }
                : new( ) { X = random.Next( -6_000, 6_000 ), Y = random.Next( -6_000, 6_000 ), Faction = random.Next( 8 ), Power = random.Next( 1, 2_000 ) };
        }
        gpu.ContactCount = cpu.ContactCount = contacts;
        gpu.ProbeCount = cpu.ProbeCount = probes;
        gpu.Contacts.CopyTo( cpu.Contacts, 0 );
        gpu.Probes.CopyTo( cpu.Probes, 0 );
        CpuTacticalSolver.Solve( cpu, InlineWorkScheduler.Instance );

        using var tactics = new ComputeTactics( device, compiler );
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        gpu.Generation = 1;
        tactics.Submit( gpu );
        tactics.Record( commands, 0 );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        if ( gpu.Solved ) throw new InvalidOperationException( "The GPU tactical picture was marked solved before its frame slot came back." );
        // Coming back to the slot reads the result; nothing new is queued, so nothing is recorded.
        using var nextAllocator = device.CreateCommandAllocator( );
        using var next = device.CreateCommandList( nextAllocator );
        tactics.Record( next, 0 );
        next.Close( );
        if ( !gpu.Solved || tactics.Solved != 1 ) throw new InvalidOperationException( "The GPU tactical picture never came back." );
        var expected = MemoryMarshal.Cast<ForceReading, int>( cpu.Readings.AsSpan( 0, probes ) );
        var actual = MemoryMarshal.Cast<ForceReading, int>( gpu.Readings.AsSpan( 0, probes ) );
        for ( int i = 0; i < expected.Length; ++i )
            if ( actual[i] != expected[i] )
                throw new InvalidOperationException( $"GPU tactical reading {i / 8} faction {i % 8} is {actual[i]}, the CPU counts {expected[i]}." );
        long total = 0;
        foreach ( int power in expected ) total += power;
        if ( total == 0 ) throw new InvalidOperationException( "The tactical test request covered no contacts." );
        Console.WriteLine( $"PASS: GPU tactical picture matches the CPU across {probes} probes and {contacts} contacts." );
        if ( profile ) ProfileTacticalReadback( device, queue, allocator, commands, tactics, cpu, gpu );
    }

    static void ProfileTacticalReadback( GraphicsDevice device, CommandQueue queue, CommandAllocator allocator,
        GraphicsCommandList commands, ComputeTactics tactics, TacticalRequest cpu, TacticalRequest gpu ) {
        D3D12_QUERY_HEAP_DESC description = new( ) { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count = 2 };
        Guid id = typeof(ID3D12QueryHeap).GUID;
        nint pointer = 0;
        Results.Check( device.Native.Interface.CreateQueryHeap( &description, &id, (void**)&pointer ), "CreateQueryHeap(tactical profile)" );
        using var timestamps = ComOwner<ID3D12QueryHeap>.Adopt( pointer );
        using var readback = device.CreateBuffer( 2 * sizeof(ulong), BufferMemory.Readback );
        Results.Check( queue.Native.Interface.GetTimestampFrequency( out ulong frequency ), "GetTimestampFrequency(tactical profile)" );
        var scheduler = new ThreadPoolWorkScheduler( );
        Span<ulong> marks = stackalloc ulong[2];
        const int warmup = 8, samples = 40;
        double cpuMicros = 0, gpuMicros = 0, wallMicros = 0;
        for ( int sample = -warmup; sample < samples; ++sample ) {
            long start = Stopwatch.GetTimestamp( );
            CpuTacticalSolver.Solve( cpu, scheduler );
            double cpuTime = Stopwatch.GetElapsedTime( start ).TotalMicroseconds;
            allocator.Reset( );
            commands.Reset( allocator );
            gpu.Solved = false;
            ++gpu.Generation;
            start = Stopwatch.GetTimestamp( );
            tactics.Submit( gpu );
            const D3D12_QUERY_TYPE type = D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP;
            commands.Native.Interface.EndQuery( timestamps.Interface, type, 0 );
            tactics.Record( commands, 0 );
            commands.Native.Interface.EndQuery( timestamps.Interface, type, 1 );
            commands.Native.Interface.ResolveQueryData( timestamps.Interface, type, 0, 2, readback.Native.Interface, 0 );
            commands.Close( );
            queue.Wait( queue.Submit( commands ) );
            allocator.Reset( );
            commands.Reset( allocator );
            tactics.Record( commands, 0 );
            double wall = Stopwatch.GetElapsedTime( start ).TotalMicroseconds;
            commands.Close( );
            readback.Read<ulong>( marks );
            if ( !gpu.Solved || !MemoryMarshal.AsBytes( cpu.Readings.AsSpan( ) ).SequenceEqual( MemoryMarshal.AsBytes( gpu.Readings.AsSpan( ) ) ) )
                throw new InvalidOperationException( "The profiled tactical workload differed from the CPU fallback." );
            if ( sample < 0 ) continue;
            cpuMicros += cpuTime;
            gpuMicros += (marks[1] - marks[0]) * (1_000_000.0 / frequency);
            wallMicros += wall;
        }
        Console.WriteLine( $"{device.AdapterName}: seed 5, {gpu.ContactCount:N0} contacts, {gpu.ProbeCount} probes, {samples} samples." );
        Console.WriteLine( $"CPU scheduled solve {cpuMicros / samples:F2} µs, GPU copies and dispatch {gpuMicros / samples:F2} µs, serial GPU round trip {wallMicros / samples:F2} µs." );
    }

    private static void RenderSolarLighting( GraphicsDevice device, ShaderCompiler compiler ) {
        const int width = 960, height = 600;
        var fleet = new FleetSimulation( 3, 37, frontier: true );
        var sun = fleet.VisualBody( 0, 1 );
        var earth = fleet.VisualBody( FleetSimulation.Homeworld, 1 );
        var direction = WorldPoint.Delta( sun.Center, earth.Center );
        var towardSun = Vector3.Normalize( new( direction.X, direction.Z, direction.Y ) );
        using var queue = device.CreateCommandQueue( );
        using var spaceRoot = device.CreateTextureRootSignature( SpaceDraw.Constants, linearWrap: true );
        using var hudRoot = HudRenderer.CreateRoot( device );
        using var sky = SpaceDraw.CreatePipeline( device, spaceRoot, compiler );
        using var hud = HudRenderer.CreatePipeline( device, hudRoot, compiler );
        using var glyphs = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );

        var day = Render( earth, towardSun, 4 * earth.Radius );
        var night = Render( earth, -towardSun, 4 * earth.Radius );
        if ( day.X + day.Y + day.Z < night.X + night.Y + night.Z + .2f )
            throw new InvalidOperationException( $"Earth's sunward face must be brighter at a fixed simulation time. Day {day}, night {night}." );

        var toward = Vector3.Normalize( new( 0, 1, 1 ) );
        var foregroundSun = Render( sun, toward, 1.0001f * sun.Radius );
        var panel = Render( sun, toward, 1.0001f * sun.Radius, designer: true );
        if ( foregroundSun.X < .8f || panel.X > .2f || panel.Z <= panel.X )
            throw new InvalidOperationException( $"The designer must cover a foreground Sun. Sun {foregroundSun}, panel {panel}." );
        Console.WriteLine( "PASS: solar day/night follows the Sun and the ship designer covers a foreground star." );

        Vector3 Render( BodyPose body, Vector3 toward, float eyeDistance, bool designer = false ) {
            using var allocator = device.CreateCommandAllocator( );
            using var commands = device.CreateCommandList( allocator );
            using var hudTextures = new HudTextures( device );
            using var atlas = hudTextures.Upload( commands, 1, 1, [255, 255, 255, 255], srgb: true );
            using var icons = HudSprites.Load( hudTextures, commands );
            using var target = CreateTarget( device, width, height );
            using var heap = device.CreateRenderTargetHeap( 1 );
            var view = device.CreateRenderTargetView( target, heap, 0 );
            using var depth = device.CreateDepthTarget( width, height );
            var description = target.Native.Interface.GetDesc( );
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
            ulong readbackBytes;
            device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &readbackBytes );
            using var readback = device.CreateBuffer( readbackBytes, BufferMemory.Readback );
            commands.SetViewport( width, height );
            commands.SetRenderTarget( view, depth, clearDepth: true );
            float halfHeight = 2 * body.Radius;
            var matrix = Matrix4x4.CreateLookAt( toward * eyeDistance, Vector3.Zero, Vector3.UnitY ) *
                Matrix4x4.CreateOrthographic( 2 * halfHeight * width / height, 2 * halfHeight, 0, 2 * eyeDistance );
            Matrix4x4.Invert( matrix, out var inverse );
            SpaceDraw.Record( commands, sky, atlas, false, fleet, new( 0 ), matrix, inverse, width, height, halfHeight,
                showSelection: false, origin: body.Center );
            if ( designer )
                new FleetHud( atlas, icons ).Record( commands, hud, glyphs,
                    new FlightHudFrame { Fleet = fleet, Width = width, Height = height, Designer = new ShipDesigner( ) },
                    new HudPanels { CommandTab = CommandTab.Fleet }, depth );
            commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
            CopyPixels( commands, target, readback, footprint );
            commands.Close( );
            queue.Wait( queue.Submit( commands ) );
            var pixels = new byte[checked((int)readbackBytes)];
            readback.Read<byte>( pixels );
            Vector3 color = default;
            const int span = 3;
            for ( int y = height / 2 - span; y < height / 2 + span; ++y ) {
                for ( int x = width / 2 - span; x < width / 2 + span; ++x ) {
                    int offset = checked((int)(footprint.Offset + (ulong)y * footprint.Footprint.RowPitch + (ulong)x * 4));
                    color += new Vector3( pixels[offset], pixels[offset + 1], pixels[offset + 2] );
                }
            }
            return color / (255 * 4 * span * span);
        }
    }

    private static void RenderSystem( GraphicsDevice device, ShaderCompiler compiler ) {
        const uint width = 640, height = 400;
        var fleet = new FleetSimulation( FleetSimulation.DefaultShips, 37, battle: true );
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        using var traffic = new ComputeTraffic( device, compiler, 32, ComputeTraffic.DefaultDebris );
        using var corvettes = Upload( "Corvette.gltf", 0.05f );
        using var scouts = Upload( "SurveyScout.gltf", 0.083f );
        using var freighters = Upload( "Freighter.gltf", 0.05f );
        using var relay = Upload( "MiningRelay.gltf", 0.12f );
        using var fleetRoot = device.CreateTextureRootSignature( FleetDraw.MaterialConstants, linearWrap: true );
        using var thrustRoot = device.CreateGraphicsConstantsRootSignature( FleetDraw.ThrusterConstants );
        using var thrust = FleetDraw.CreateThrusters( device, thrustRoot, compiler );
        using var battleRoot = device.CreateGraphicsConstantsRootSignature( BattleDraw.ConstantCount );
        using var effects = BattleDraw.CreateEffects( device, battleRoot, compiler );
        using var markers = BattleDraw.CreateMarkers( device, battleRoot, compiler );
        using var effectData = device.CreateBuffer( FleetSimulation.EffectCapacity * BattleDraw.EffectStride, BufferMemory.Upload );
        using var spaceRoot = device.CreateTextureRootSignature( SpaceDraw.Constants, linearWrap: true );
        using var moon = device.CreateSampledTexture2D( commands, 2, 1, [180, 170, 155, 255, 135, 140, 160, 255], srgb: true );
        using var hudRoot = HudRenderer.CreateRoot( device );
        using var hudTextures = new HudTextures( device );
        using var atlas = FleetHud.LoadAtlas( hudTextures, commands );
        using var icons = HudSprites.Load( hudTextures, commands );
        using var fleetPipeline = FleetDraw.CreatePipeline( device, fleetRoot, compiler, depthEnabled: true );
        using var skyPipeline = SpaceDraw.CreatePipeline( device, spaceRoot, compiler );
        using var hudPipeline = HudRenderer.CreatePipeline( device, hudRoot, compiler );
        using var glyphs = device.CreateBuffer( HudRenderer.BufferBytes, BufferMemory.Upload );
        using var instances = device.CreateBuffer( (uint)(fleet.Count + 1) * FleetDraw.InstanceStride, BufferMemory.Upload );
        fleet.Move( 0, fleet.Site + new Vector2( -5, 0 ) );
        fleet.Move( 6, fleet.Site + new Vector2( 5, 0 ) );
        for ( int i = 0; i < 480 && fleet.ShotsFired < 6; ++i ) fleet.Step( );
        if ( !fleet.BeginSurvey( new( 1 ), 1 ) ) throw new InvalidOperationException( "Survey route fixture could not assign its squad." );
        var pulses = new BattleEffect[FleetSimulation.EffectCapacity];
        int pulseCount = fleet.FillEffects( pulses );
        if ( pulseCount == 0 ) throw new InvalidOperationException( "The WARP fixture did not produce a skirmish." );
        effectData.Write<BattleEffect>( pulses.AsSpan( 0, pulseCount ) );
        uint active = (uint)fleet.ActiveCount;
        var ships = new ShipInstance[active + 1];
        uint corvetteCount = (uint)fleet.FillInstances( ships.AsSpan( 0, (int)active ), new( 0 ), groupHulls: true );
        ships[active] = new( fleet.Site.ToVector2( ), Vector2.UnitX, Vector4.One );
        instances.Write<ShipInstance>( ships );
        using var target = CreateTarget( device, width, height );
        using var heap = device.CreateRenderTargetHeap( 1 );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        using var depth = device.CreateDepthTarget( width, height );
        var description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong readbackBytes;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &readbackBytes );
        using var readback = device.CreateBuffer( readbackBytes, BufferMemory.Readback );
        commands.SetViewport( width, height );
        commands.Clear( view, 0, 0, 0 );
        commands.SetRenderTarget( view, depth, clearDepth: true );
        float radius = fleet.BoardRadius, halfHeight = radius * 0.94f;
        var camera = Matrix4x4.CreateLookAt( new( 0, radius * 1.6f, radius * 0.88f ), Vector3.Zero, Vector3.UnitY );
        var projection = Matrix4x4.CreateOrthographic( 2 * halfHeight * width / height, 2 * halfHeight, 0.1f, 4 * radius );
        var matrix = camera * projection;
        Matrix4x4.Invert( matrix, out var inverse );
        traffic.RecordCompute( commands, fleet, 1f / 60 );
        SpaceDraw.Record( commands, skyPipeline, moon, true, fleet, new( 1 ), matrix, inverse, (int)width, (int)height, halfHeight );
        traffic.RecordDebris( commands, matrix, (int)width, (int)height, halfHeight );
        traffic.RecordFreighters( commands, fleetPipeline, freighters, matrix, height / (2 * halfHeight) );
        traffic.Finish( commands );
        FleetDraw.RecordThrusters( commands, thrust, instances, active, matrix, (float)(fleet.Tick * FleetSimulation.StepSeconds), 0, [new( new( .45f, 0, 1.2f ), Vector3.UnitZ, .12f )] );
        FleetDraw.Record( commands, fleetPipeline, relay, instances, 1, matrix, active );
        FleetDraw.Record( commands, fleetPipeline, corvettes, instances, corvetteCount, matrix );
        FleetDraw.Record( commands, fleetPipeline, scouts, instances, active - corvetteCount, matrix, corvetteCount );
        BattleDraw.Record( commands, markers, instances, active, matrix, (int)width, (int)height, halfHeight, effects: false );
        BattleDraw.Record( commands, effects, effectData, (uint)pulseCount, matrix, (int)width, (int)height, halfHeight, effects: true );
        Span<Vector4> bodyLabels = stackalloc Vector4[fleet.Bodies.Length];
        for ( int i = 0; i < bodyLabels.Length; ++i )
            bodyLabels[i] = CelestialSystem.Project( fleet.Bodies[i], default, radius, matrix, (int)width, (int)height, halfHeight );
        new FleetHud( atlas, icons ).Record( commands, hudPipeline, glyphs, new FlightHudFrame {
            Fleet = fleet, Selected = new( 1 ), Width = (int)width, Height = (int)height, Bodies = bodyLabels,
            SelectionCount = fleet.ShipCount( 1 ), Planet = 1, Beacon = CommandSelection.Project( fleet.Site, default, matrix, new( width, height ) ),
            SurveyUnit = new FleetSelection( 1 )
        }, new HudPanels { Menu = new BodyMenu( new( 287, 255 ), 1 ) } );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );
        var bytes = new byte[checked((int)readbackBytes)];
        readback.Read<byte>( bytes );
        var rgb = new byte[width * height * 3];
        int sun = 0, title = 0, sky = 0;
        for ( uint y = 0; y < height; ++y ) {
            for ( uint x = 0; x < width; ++x ) {
                int source = checked((int)(footprint.Offset + y * footprint.Footprint.RowPitch + x * 4));
                int destination = checked((int)((y * width + x) * 3));
                bytes.AsSpan( source, 3 ).CopyTo( rgb.AsSpan( destination, 3 ) );
                byte r = bytes[source], g = bytes[source + 1], b = bytes[source + 2];
                if ( x > 160 && x < width - 165 && y > 80 && y < height - 65 && r > 220 && g > 130 && b < r - 40 ) ++sun;
                if ( x is >= 18 and < 140 && y is >= 18 and < 29 && r > 225 && g > 235 && b > 245 ) ++title;
                if ( y > 100 && y < 320 && b > r + 5 && r is > 0 and < 50 ) ++sky;
            }
        }
        if ( sun < 500 || title < 55 || sky < 10_000 )
            throw new InvalidOperationException( $"Missing fleet scene pixels: {sun} stellar, {title} HUD, {sky} sky." );
        if ( Environment.GetEnvironmentVariable( "DXSHARP_FLEET_EVIDENCE" ) is { Length: > 0 } evidence ) {
            string path = Path.GetFullPath( evidence );
            Directory.CreateDirectory( Path.GetDirectoryName( path )! );
            using var file = File.Create( path );
            file.Write( "P6\n640 400\n255\n"u8 );
            file.Write( rgb );
        }
        Console.WriteLine( $"PASS: rendered fleet skirmish, freighters, and planet HUD ({pulseCount} pulses, {sun} stellar, {title} title, {sky} sky pixels)." );

        StaticMeshSet Upload( string file, float scale ) =>
            new( device, commands, GltfModel.Load( Path.Combine( AppContext.BaseDirectory, "Models", file ) ), scale );
    }

    private static void RenderReceiver( GraphicsDevice device, ShaderCompiler compiler ) {
        const uint width = 160, height = 120;
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        var model = GltfModel.Load( Path.Combine( AppContext.BaseDirectory, "Models", "ProximaReceiver.gltf" ) );
        using var receiver = new StaticMeshSet( device, commands, model, 0.16f );
        using var material = device.CreateTextureRootSignature( FleetDraw.MaterialConstants, linearWrap: true );
        using var pipeline = FleetDraw.CreatePipeline( device, material, compiler, depthEnabled: true );
        using var effectsRoot = device.CreateGraphicsConstantsRootSignature( BattleDraw.ConstantCount );
        using var effects = BattleDraw.CreateEffects( device, effectsRoot, compiler );
        using var instance = device.CreateBuffer( FleetDraw.InstanceStride, BufferMemory.Upload );
        using var pulse = device.CreateBuffer( BattleDraw.EffectStride, BufferMemory.Upload );
        using var target = CreateTarget( device, width, height );
        using var heap = device.CreateRenderTargetHeap( 1 );
        using var depth = device.CreateDepthTarget( width, height );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        var description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong bytes;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &bytes );
        using var readback = device.CreateBuffer( bytes, BufferMemory.Readback );

        instance.Write<ShipInstance>( [new( Vector2.Zero, Vector2.UnitY, Vector4.One )] );
        pulse.Write<BattleEffect>( [BattleDraw.ReceiverSignal( Vector2.Zero, 65, 1 )] );
        var matrix = Matrix4x4.CreateLookAt( new( 0, 4, 4 ), Vector3.Zero, Vector3.UnitY ) *
            Matrix4x4.CreateOrthographic( 5.6f, 4.2f, 0.1f, 14 );
        commands.SetViewport( width, height );
        commands.Clear( view, 0, 0, 0 );
        commands.SetRenderTarget( view, depth, clearDepth: true );
        FleetDraw.Record( commands, pipeline, receiver, instance, 1, matrix );
        BattleDraw.Record( commands, effects, pulse, 1, matrix, (int)width, (int)height, 2.1f, effects: true );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );

        var pixels = new byte[checked((int)bytes)];
        readback.Read<byte>( pixels );
        int ceramic = 0, signal = 0;
        for ( uint y = 0; y < height; ++y ) {
            for ( uint x = 0; x < width; ++x ) {
                int offset = checked((int)(footprint.Offset + y * footprint.Footprint.RowPitch + x * 4));
                byte r = pixels[offset], g = pixels[offset + 1], b = pixels[offset + 2];
                if ( r > 140 && g > 100 && r >= b ) ++ceramic;
                if ( r is > 35 and < 83 && g > 135 && b > 155 && b > g ) ++signal;
            }
        }
        if ( ceramic < 60 || signal < 15 )
            throw new InvalidOperationException( $"Receiver rendering is incomplete: {ceramic} reflector and {signal} signal pixels." );
        Console.WriteLine( $"PASS: Proxima receiver rendered {ceramic} reflector and {signal} signal pixels." );
    }

    // A survey's scanner cone through the additive glow pipeline: it must brighten a grey backdrop inside the cone, leave
    // it untouched outside, and draw from an instance offset, as the system view draws glows after the solid effects.
    private static void RenderScannerCone( GraphicsDevice device, ShaderCompiler compiler ) {
        const uint width = 160, height = 120;
        using var queue = device.CreateCommandQueue( );
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        using var root = device.CreateGraphicsConstantsRootSignature( BattleDraw.ConstantCount );
        using var glows = BattleDraw.CreateGlows( device, root, compiler );
        using var effects = device.CreateBuffer( 2 * BattleDraw.EffectStride, BufferMemory.Upload );
        using var target = CreateTarget( device, width, height );
        using var heap = device.CreateRenderTargetHeap( 1 );
        using var depth = device.CreateDepthTarget( width, height );
        var view = device.CreateRenderTargetView( target, heap, 0 );
        var description = target.Native.Interface.GetDesc( );
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
        ulong bytes;
        device.Native.Interface.GetCopyableFootprints( &description, 0, 1, 0, &footprint, null, null, &bytes );
        using var readback = device.CreateBuffer( bytes, BufferMemory.Readback );

        // The first slot stands in for the solid effects the glow draw must skip.
        effects.Write<BattleEffect>( [BattleDraw.ReceiverSignal( new( 2.2f, -1.4f ), 65, 1 ),
            BattleDraw.ScannerCone( new( -2, 0 ), new( 1.5f, 0 ), 0.8f, 0, 1 )] );
        var matrix = Matrix4x4.CreateLookAt( new( 0, 4, 4 ), Vector3.Zero, Vector3.UnitY ) *
            Matrix4x4.CreateOrthographic( 5.6f, 4.2f, 0.1f, 14 );
        commands.SetViewport( width, height );
        commands.Clear( view, 0.2f, 0.2f, 0.2f );
        commands.SetRenderTarget( view, depth, clearDepth: true );
        BattleDraw.Record( commands, glows, effects, 1, matrix, (int)width, (int)height, 2.1f, effects: true, first: 1 );
        commands.Transition( target, ResourceState.RenderTarget, ResourceState.CopySource );
        CopyPixels( commands, target, readback, footprint );
        commands.Close( );
        queue.Wait( queue.Submit( commands ) );

        var pixels = new byte[checked((int)bytes)];
        readback.Read<byte>( pixels );
        int lit = 0, darkened = 0;
        for ( uint y = 0; y < height; ++y ) {
            for ( uint x = 0; x < width; ++x ) {
                int offset = checked((int)(footprint.Offset + y * footprint.Footprint.RowPitch + x * 4));
                byte r = pixels[offset], g = pixels[offset + 1], b = pixels[offset + 2];
                if ( b > 51 + 25 && b > r ) ++lit;
                if ( r < 50 || g < 50 || b < 50 ) ++darkened;
            }
        }
        // The cone's axis at (0.5, 0) is lit; the corner and the skipped first slot's place at (2.2, -1.4) are not.
        ulong start = footprint.Offset, pitch = footprint.Footprint.RowPitch;
        int Blue( uint x, uint y ) => pixels[checked((int)(start + y * pitch + x * 4 + 2))];
        int axis = Blue( 94, 60 ), corner = Blue( 4, 4 ), skipped = Blue( 143, 32 );
        if ( lit < 150 || darkened != 0 || axis < 51 + 40 || Math.Abs( corner - 51 ) > 2 || Math.Abs( skipped - 51 ) > 2 )
            throw new InvalidOperationException( $"Scanner cone rendering is wrong: {lit} lit and {darkened} darkened pixels, blue {axis} on the axis, {corner} in the corner and {skipped} where the skipped slot sits." );
        Console.WriteLine( $"PASS: scanner cone added light to {lit} pixels and darkened none." );
    }

    private static GpuResource CreateTarget( GraphicsDevice device, uint width = Width, uint height = Height ) {
        D3D12_RESOURCE_DESC description = new( ) {
            Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D,
            Width = width, Height = height, DepthOrArraySize = 1, MipLevels = 1,
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, SampleDesc = new( ) { Count = 1 },
            Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET
        };
        D3D12_HEAP_PROPERTIES heap = new( ) {
            Type = D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, CreationNodeMask = 1, VisibleNodeMask = 1
        };
        Guid id = typeof(ID3D12Resource).GUID;
        nint pointer = 0;
        Results.Check( device.Native.Interface.CreateCommittedResource( &heap, 0, &description,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, null, &id, (void**)&pointer ), "Create mesh qualification target" );
        return new( ComOwner<ID3D12Resource>.Adopt( pointer ), 0, BufferMemory.Default ) { DeviceIdentity = device.DeviceIdentity };
    }

    private static void CopyPixels( GraphicsCommandList commands, GpuResource source, GpuResource destination,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint ) {
        commands.RetainDependency( destination );
        using var sourceLease = source.Native.Borrow( );
        using var destinationLease = destination.Native.Borrow( );
        D3D12_TEXTURE_COPY_LOCATION from = new( ) {
            pResource = (ID3D12Resource_unmanaged*)sourceLease.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX
        };
        D3D12_TEXTURE_COPY_LOCATION to = new( ) {
            pResource = (ID3D12Resource_unmanaged*)destinationLease.Pointer,
            Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT
        };
        to.Anonymous.PlacedFootprint = footprint;
        commands.Native.Interface.CopyTextureRegion( to, 0, 0, 0, from, null );
    }

    private static void ValidatePixels( byte[] bytes, D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint ) {
        int colored = 0;
        for ( uint y = 0; y < Height; ++y ) {
            for ( uint x = 0; x < Width; ++x ) {
                float px = 2 * (x + 0.5f) / Width - 1;
                float py = 1 - 2 * (y + 0.5f) / Height;
                // Ignore the rasterization boundary while checking every interior and exterior pixel.
                if ( MathF.Abs( MathF.Abs( py ) - 0.6f ) < 0.025f ||
                     MathF.Abs( MathF.Abs( px ) - 0.15f ) < 0.025f ||
                     MathF.Abs( MathF.Abs( px ) - 0.75f ) < 0.025f ) continue;
                bool inside = MathF.Abs( py ) < 0.6f && MathF.Abs( px ) > 0.15f && MathF.Abs( px ) < 0.75f;
                byte red = inside && px < 0 ? byte.MaxValue : (byte)0;
                byte green = inside && px > 0 ? byte.MaxValue : (byte)0;
                int offset = checked((int)(footprint.Offset + y * footprint.Footprint.RowPitch + x * 4));
                if ( bytes[offset] != red || bytes[offset + 1] != green || bytes[offset + 2] != 0 || bytes[offset + 3] != 255 )
                    throw new InvalidOperationException( $"Indexed mesh pixel ({x}, {y}) differs." );
                if ( inside ) ++colored;
            }
        }
        if ( colored < 700 ) throw new InvalidOperationException( "Mesh qualification checked too few colored pixels." );
    }

    private static void ValidateArguments( GraphicsDevice device, ShaderCompilation vertex, ShaderCompilation pixel ) {
        using var allocator = device.CreateCommandAllocator( );
        using var commands = device.CreateCommandList( allocator );
        using var root = device.CreateRootSignature( );
        Vector2[] vertices = [new(0,0), new(1,0), new(0,1)];
        Expect<ArgumentException>( ( ) => device.CreateMesh<Vector2>( commands, Array.Empty<Vector2>( ), new ushort[] { 0 } ) );
        Expect<ArgumentOutOfRangeException>( ( ) => device.CreateMesh<Vector2>( commands, vertices, new ushort[] { 3 } ) );
        Expect<ArgumentOutOfRangeException>( ( ) => device.CreateMesh<Vector2>( commands, vertices, new uint[] { uint.MaxValue } ) );
        Expect<ArgumentException>( ( ) => device.CreateGraphicsPipeline( root, vertex, pixel, [default(VertexElement)] ) );
        Expect<ArgumentException>( ( ) => device.CreateGraphicsPipeline( root, vertex, pixel, [new("POSITION", (VertexFormat)999, 0)] ) );
        Expect<ArgumentException>( ( ) => device.CreateGraphicsPipeline( root, vertex, pixel, [new("POSITION", VertexFormat.Float4, 2040)] ) );
        using var buffer = device.CreateBuffer( 64, BufferMemory.Upload );
        using var readback = device.CreateBuffer( 64, BufferMemory.Readback );
        Expect<ArgumentOutOfRangeException>( ( ) => commands.SetVertexBuffer( 32, buffer, 8 ) );
        Expect<ArgumentOutOfRangeException>( ( ) => commands.SetVertexBuffer( 0, buffer, 0 ) );
        Expect<ArgumentException>( ( ) => commands.SetVertexBuffer( 0, readback, 8 ) );
        Expect<ArgumentException>( ( ) => commands.SetIndexBuffer( buffer, IndexFormat.UInt16, byteOffset: 1 ) );
        Expect<ArgumentOutOfRangeException>( ( ) => commands.SetIndexBuffer( buffer, (IndexFormat)0 ) );
        using var mesh = device.CreateMesh<Vector2>( commands, vertices, new ushort[] { 0, 1, 2 } );
        mesh.Dispose( );
        Expect<ObjectDisposedException>( ( ) => commands.DrawMesh( mesh ) );
        commands.Close( );
        Expect<InvalidOperationException>( ( ) => device.CreateMesh<Vector2>( commands, vertices, new ushort[] { 0, 1, 2 } ) );
        using var computeAllocator = device.CreateCommandAllocator( QueueKind.Compute );
        using var compute = device.CreateCommandList( computeAllocator );
        Expect<InvalidOperationException>( ( ) => device.CreateMesh<Vector2>( compute, vertices, new ushort[] { 0, 1, 2 } ) );
        Expect<InvalidOperationException>( ( ) => compute.SetVertexBuffer( 0, buffer, 8 ) );
    }

    private static void ValidateRecordingOwnership( GraphicsDevice device ) {
        using var allocator = device.CreateCommandAllocator( );
        using var first = device.CreateCommandList( allocator );
        Expect<InvalidOperationException>( ( ) => device.CreateCommandList( allocator ) );
        Expect<InvalidOperationException>( ( ) => allocator.Reset( ) );
        Expect<InvalidOperationException>( ( ) => first.Reset( allocator ) );
        first.Close( );
        using ( var second = device.CreateCommandList( allocator ) ) {
            Expect<InvalidOperationException>( ( ) => first.Reset( allocator ) );
        }
        // Disposing an unsubmitted recording releases its allocator reservation.
        allocator.Reset( );
        first.Reset( allocator );
        first.Close( );
        using var queue = device.CreateCommandQueue( );
        queue.Wait( queue.Submit( first ) );
        allocator.Reset( );
        first.Reset( allocator );
        first.Close( );
        queue.Wait( queue.Submit( first ) );
        using ( var earlyAllocator = device.CreateCommandAllocator( ) ) {
            using var abandoned = device.CreateCommandList( earlyAllocator );
            earlyAllocator.Dispose( );
            // The list retains allocator memory until native list destruction.
        }
        Console.WriteLine( "PASS: allocator recording ownership, rejection rollback, disposal and fence-retired reuse." );
    }

    private static void Expect<T>( Action action ) where T : Exception {
        try { action( ); }
        catch ( T ) { return; }
        throw new InvalidOperationException( $"Expected {typeof(T).Name}." );
    }
}
