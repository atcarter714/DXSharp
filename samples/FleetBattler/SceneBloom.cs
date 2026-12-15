using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Framework.Desktop;
using DXSharp.Framework.Rendering;
using DXSharp.Graphics;
using DXSharp.Shaders;
using Windows.Win32.Graphics.Dxgi.Common;

namespace FleetBattler;

internal sealed class SceneBloom : IDisposable {
    private readonly GraphicsDevice _device;
    private readonly DescriptorPool _descriptors;
    private readonly DescriptorHeap _targets;
    private readonly PipelineState _extract, _reduce, _blur, _composite;
    private readonly record struct Surface( Texture2D Texture, RenderTargetView Target );
    private readonly Surface[] _levels = new Surface[4];
    private Texture2D? _scene;
    readonly record struct BloomFrame( DesktopFrame Frame, Vector4 Star );
    readonly RenderResource _sceneHandle;
    readonly RenderResource[] _levelHandles = new RenderResource[4];
    readonly RenderBindings _bindings = new();
    readonly CompiledRenderGraph<BloomFrame> _graph;

    private const string Shader = """
        Texture2D Scene : register(t0);
        Texture2D NearGlow : register(t1);
        Texture2D WideGlow : register(t2);
        SamplerState LinearClamp : register(s0);
        // Strength: near and wide glow shares, the Sun's feed and the feed from anything else bright (glow.json).
        cbuffer Settings : register(b0) { float4 Strength; float4 Filter; float4 Emitter; };
        struct Surface { float4 position : SV_Position; float2 uv : TEXCOORD0; };
        Surface VS(uint vertex : SV_VertexID) {
            Surface result;
            result.uv = float2((vertex << 1) & 2, vertex & 2);
            result.position = float4(result.uv * float2(2,-2) + float2(-1,1), 0, 1);
            return result;
        }
        float3 ReadLinear(float2 uv) {
            return pow(max(Scene.SampleLevel(LinearClamp,uv,0).rgb,0),2.2);
        }
        float3 Highlight(float2 uv) {
            float3 color = ReadLinear(uv);
            float peak = max(color.r,max(color.g,color.b));
            float2 starOffset = (uv - Emitter.xy) * Emitter.zw;
            float star = 1 - smoothstep(.97,1.6,length(starOffset));
            float prominence = smoothstep(.18,.72,peak) * star * Strength.z;
            float spill = smoothstep(.42,.91,peak) * Strength.w * (1-star);
            return color * (prominence + spill);
        }
        float4 Extract(Surface input) : SV_Target {
            float2 offset = Filter.xy;
            float3 sum = Highlight(input.uv + offset) + Highlight(input.uv - offset) +
                Highlight(input.uv + offset*float2(1,-1)) + Highlight(input.uv + offset*float2(-1,1));
            return float4(sum*.25,1);
        }
        float4 Reduce(Surface input) : SV_Target {
            float2 d = Filter.xy;
            float4 sum = Scene.SampleLevel(LinearClamp,input.uv,0) * 4;
            sum += Scene.SampleLevel(LinearClamp,input.uv + d*float2(1,1),0);
            sum += Scene.SampleLevel(LinearClamp,input.uv + d*float2(-1,1),0);
            sum += Scene.SampleLevel(LinearClamp,input.uv + d*float2(1,-1),0);
            sum += Scene.SampleLevel(LinearClamp,input.uv - d,0);
            return sum*.125;
        }
        float4 Blur(Surface input) : SV_Target {
            float2 d = Filter.xy;
            float4 sum = Scene.SampleLevel(LinearClamp,input.uv,0) * .227027;
            sum += (Scene.SampleLevel(LinearClamp,input.uv + d*1.384615,0) +
                    Scene.SampleLevel(LinearClamp,input.uv - d*1.384615,0)) * .316216;
            sum += (Scene.SampleLevel(LinearClamp,input.uv + d*3.230769,0) +
                    Scene.SampleLevel(LinearClamp,input.uv - d*3.230769,0)) * .070270;
            return sum;
        }
        float4 Composite(Surface input) : SV_Target {
            float3 color = ReadLinear(input.uv);
            float3 near = NearGlow.SampleLevel(LinearClamp,input.uv,0).rgb;
            float3 wide = WideGlow.SampleLevel(LinearClamp,input.uv,0).rgb;
            float3 light = near*Strength.x + wide*Strength.y;
            color += light * (1-saturate(color));
            return float4(pow(max(color,0),1.0/2.2),1);
        }
        """;

    private static Vector4 Strength {
        get {
            var glow = GlowTuning.Current;
            return new( glow.BloomNear, glow.BloomWide, glow.BloomStar, glow.BloomSpill );
        }
    }

    internal SceneBloom( GraphicsDevice device, ShaderCompiler compiler ) {
        _device = device;
        var graph = new RenderGraph<BloomFrame>();
        _sceneHandle = graph.Import( "SceneCopy", ResourceState.CopyDestination, ResourceState.CopyDestination );
        for ( int i = 0; i < _levelHandles.Length; ++i )
            _levelHandles[i] = graph.Import( $"Bloom{i}", ResourceState.CopyDestination, ResourceState.CopyDestination );
        var l = _levelHandles;
        graph.AddPass( "Copy", c => c.Frame.Commands.CopyRenderTarget( c.Frame.Target, _scene! ) )
            .Write( _sceneHandle, ResourceState.CopyDestination );
        graph.AddPass( "Extract", Extract ).Read( _sceneHandle, ResourceState.PixelShaderResource )
            .Write( l[0], ResourceState.RenderTarget );
        graph.AddPass( "Near.Horizontal", c => Blur( c, 0, 1, true ) )
            .Read( l[0], ResourceState.PixelShaderResource ).Write( l[1], ResourceState.RenderTarget );
        graph.AddPass( "Near.Vertical", c => Blur( c, 1, 0, false ) )
            .Read( l[1], ResourceState.PixelShaderResource ).Write( l[0], ResourceState.RenderTarget );
        graph.AddPass( "Reduce", Reduce ).Read( l[0], ResourceState.PixelShaderResource )
            .Write( l[2], ResourceState.RenderTarget );
        graph.AddPass( "Wide.Horizontal", c => Blur( c, 2, 3, true ) )
            .Read( l[2], ResourceState.PixelShaderResource ).Write( l[3], ResourceState.RenderTarget );
        graph.AddPass( "Wide.Vertical", c => Blur( c, 3, 2, false ) )
            .Read( l[3], ResourceState.PixelShaderResource ).Write( l[2], ResourceState.RenderTarget );
        graph.AddPass( "Composite", Composite ).Read( _sceneHandle, ResourceState.PixelShaderResource )
            .Read( l[0], ResourceState.PixelShaderResource ).Read( l[2], ResourceState.PixelShaderResource );
        _graph = graph.Compile();

        using var root = device.CreateTextureRootSignature( 12, linearFiltering: true, wrap: false );
        using var compositeRoot = device.CreateTextureRootSignature( 4, 3, linearFiltering: true, wrap: false );
        var vertex = compiler.Compile( Shader, "VS", "vs_6_0" );
        _descriptors = device.CreateDescriptorPool( 8 );
        try {
            _targets = device.CreateRenderTargetHeap( 4 );
            _extract = CreatePass( "Extract" );
            _reduce = CreatePass( "Reduce" );
            _blur = CreatePass( "Blur" );
            _composite = device.CreateGraphicsPipeline( compositeRoot, vertex, compiler.Compile( Shader, "Composite", "ps_6_0" ) );
        } catch {
            Dispose();
            throw;
        }

        PipelineState CreatePass( string entry ) => device.CreateGraphicsPipeline( root, vertex,
            compiler.Compile( Shader, entry, "ps_6_0" ), PixelFormat.Rgba16Float );
    }

    // The host target enters and leaves this subgraph in RenderTarget state. CopyRenderTarget owns the temporary
    // CopySource transition. The host has drained all submissions before a size change can replace the descriptors.
    internal void Apply( DesktopFrame frame, Vector4 star ) {
        uint width = (uint)frame.Size.Width, height = (uint)frame.Size.Height;
        var description = new Texture2DDescription( width, height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM );
        if ( _scene?.Description != description ) Resize( description );
        _graph.Execute( frame.Commands, new( frame, star ), _bindings );
    }

    void Extract( BloomFrame c ) {
        float width = c.Frame.Size.Width, height = c.Frame.Size.Height;
        var star = c.Star;
        Pass( c.Frame.Commands, _extract, _scene!, _levels[0], new( 1 / width, 1 / height ),
            new( star.X / width, star.Y / height, width / MathF.Max( star.Z, 1 ), height / MathF.Max( star.Z, 1 ) ) );
    }

    void Reduce( BloomFrame c ) {
        var narrow = _levels[0].Texture.Description;
        Pass( c.Frame.Commands, _reduce, _levels[0].Texture, _levels[2], new( 1.25f / narrow.Width, 1.25f / narrow.Height ) );
    }

    void Blur( BloomFrame c, int source, int destination, bool horizontal ) {
        var size = _levels[source].Texture.Description;
        Vector2 step = horizontal ? new( 1.65f / size.Width, 0 ) : new( 0, 1.65f / size.Height );
        Pass( c.Frame.Commands, _blur, _levels[source].Texture, _levels[destination], step );
    }

    void Composite( BloomFrame c ) {
        var frame = c.Frame;
        var commands = frame.Commands;
        if ( frame.Depth is { } depth ) commands.SetRenderTarget( frame.Target, depth );
        else commands.SetRenderTarget( frame.Target );
        commands.SetViewport( (uint)frame.Size.Width, (uint)frame.Size.Height );
        commands.SetGraphicsPipeline( _composite );
        ReadOnlySpan<Vector4> strength = [Strength];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( strength ) );
        commands.SetGraphicsTextureTables( 1, [_scene!, _levels[0].Texture, _levels[2].Texture] );
        commands.Draw( 3 );
    }

    static void Pass( GraphicsCommandList commands, PipelineState pipeline, Texture2D input, Surface output,
        Vector2 step, Vector4 emitter = default ) {
        var size = output.Texture.Description;
        commands.SetRenderTarget( output.Target );
        commands.SetViewport( size.Width, size.Height );
        commands.SetGraphicsPipeline( pipeline );
        ReadOnlySpan<Vector4> values = [Strength, new( step, 0, 0 ), emitter];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( values ) );
        commands.SetGraphicsTexture( input, 1 );
        commands.Draw( 3 );
    }

    private void Resize( Texture2DDescription description ) {
        ReleaseSurfaces();
        try {
            _scene = _device.CreateTexture2D( description, _descriptors );
            for ( int i = 0; i < _levels.Length; ++i ) {
                uint divisor = i < 2 ? 4u : 14u;
                var texture = _device.CreateRenderTexture( new( Math.Max( 1, description.Width / divisor ),
                    Math.Max( 1, description.Height / divisor ), DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT ), _descriptors );
                _levels[i] = new( texture, default );
                _levels[i] = new( texture, _device.CreateRenderTargetView( texture, _targets, (uint)i ) );
            }
            _bindings.Set( _sceneHandle, _scene );
            for ( int i = 0; i < _levels.Length; ++i ) _bindings.Set( _levelHandles[i], _levels[i].Texture );
        } catch {
            ReleaseSurfaces();
            throw;
        }
    }

    private void ReleaseSurfaces() {
        _scene?.Dispose();
        _scene = null;
        foreach ( var level in _levels ) level.Texture?.Dispose();
        Array.Clear( _levels );
    }

    public void Dispose() {
        ReleaseSurfaces();
        _composite?.Dispose();
        _blur?.Dispose();
        _reduce?.Dispose();
        _extract?.Dispose();
        _targets?.Dispose();
        _descriptors.Dispose();
    }
}
