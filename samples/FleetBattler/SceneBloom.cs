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
    private readonly PipelineState _composite;
    private Texture2D? _scene;
    readonly record struct BloomFrame( DesktopFrame Frame, Vector4 Star );
    readonly RenderResource _sceneHandle;
    readonly RenderBindings _bindings = new();
    readonly CompiledRenderGraph<BloomFrame> _graph;

    private const string Shader = """
        Texture2D Scene : register(t0);
        SamplerState LinearClamp : register(s0);
        // Emitter is the Sun's pixel position, apparent radius and visibility.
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
        float4 Composite(Surface input) : SV_Target {
            float3 color = ReadLinear(input.uv);
            float3 light = 0;
            float2 viewport = Filter.xy;
            float2 star = Emitter.xy;
            float radius = max(Emitter.z, 1);
            float2 delta = input.position.xy - star;
            float r = length(delta);
            float scale = max(viewport.y / 1080, .5);
            float distanceFromLimb = max(0, r-radius);
            float core = exp(-distanceFromLimb/max(2*scale, radius*.18));
            float halo = exp(-distanceFromLimb/max(22*scale, radius*.55));
            float veil = exp(-distanceFromLimb/max(62*scale, radius*.9));
            float2 axis = normalize(float2(1,.12));
            float streak = exp(-abs(dot(delta,float2(-axis.y,axis.x))) / (1.5*scale))
                * exp(-abs(dot(delta,axis))/(69*scale));
            float2 toCenter = viewport*.5-star;
            float edge = min(min(star.x,star.y), min(viewport.x-star.x,viewport.y-star.y));
            float flare = smoothstep(-radius, 48*scale, edge) * smoothstep(18*scale,160*scale,length(toCenter));
            float ghostR = length(delta-toCenter*1.29)/(18*scale);
            float ghost = exp(-pow((ghostR-.82)*5,2))*.0024 + exp(-ghostR*ghostR*3)*.0013;
            float emberR = length(delta-toCenter*.57)/(10*scale);
            float ember = exp(-emberR*emberR*2)*.0035;
            light += Emitter.w * Strength.z * (float3(1,.66,.29) *
                (.24*core+.038*halo*Strength.x+.006*veil*Strength.y+.042*streak*flare)
                + flare*(float3(.33,.67,1)*ghost + float3(1,.54,.24)*ember));
            color += light * (1-saturate(color));
            return float4(pow(max(color,0),1.0/2.2),1);
        }
        """;

    internal SceneBloom( GraphicsDevice device, ShaderCompiler compiler ) {
        _device = device;
        var graph = new RenderGraph<BloomFrame>();
        _sceneHandle = graph.Import( "SceneCopy", ResourceState.CopyDestination, ResourceState.CopyDestination );
        graph.AddPass( "Copy", c => c.Frame.Commands.CopyRenderTarget( c.Frame.Target, _scene! ) )
            .Write( _sceneHandle, ResourceState.CopyDestination );
        graph.AddPass( "Composite", Composite ).Read( _sceneHandle, ResourceState.PixelShaderResource );
        _graph = graph.Compile();

        using var root = device.CreateTextureRootSignature( 12, linearFiltering: true, wrap: false );
        var vertex = compiler.Compile( Shader, "VS", "vs_6_0" );
        var pixel = compiler.Compile( Shader, "Composite", "ps_6_0" );
        _descriptors = device.CreateDescriptorPool( 1 );
        try { _composite = device.CreateGraphicsPipeline( root, vertex, pixel ); }
        catch { _descriptors.Dispose(); throw; }
    }

    // The host target enters and leaves this subgraph in RenderTarget state. CopyRenderTarget owns the temporary
    // CopySource transition. The host has drained all submissions before a size change can replace the descriptors.
    internal void Apply( DesktopFrame frame, Vector4 star ) {
        if ( !float.IsFinite( star.X ) || !float.IsFinite( star.Y ) || !float.IsFinite( star.Z ) ||
             star.W is not (>= 0 and <= 1) || star.Z <= 0 ) return;
        uint width = (uint)frame.Size.Width, height = (uint)frame.Size.Height;
        var description = new Texture2DDescription( width, height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM );
        if ( _scene?.Description != description ) Resize( description );
        _graph.Execute( frame.Commands, new( frame, star ), _bindings );
    }

    void Composite( BloomFrame c ) {
        var frame = c.Frame;
        var commands = frame.Commands;
        if ( frame.Depth is { } depth ) commands.SetRenderTarget( frame.Target, depth );
        else commands.SetRenderTarget( frame.Target );
        commands.SetViewport( (uint)frame.Size.Width, (uint)frame.Size.Height );
        commands.SetGraphicsPipeline( _composite );
        var star = c.Star;
        var glow = GlowTuning.Current;
        ReadOnlySpan<Vector4> strength = [new( glow.BloomNear, glow.BloomWide, glow.BloomStar, 0 ), new( frame.Size.Width, frame.Size.Height, 0, 0 ),
            new( star.X, star.Y, star.Z, 1 )];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( strength ) );
        commands.SetGraphicsTexture( _scene!, 1 );
        commands.Draw( 3 );
    }

    private void Resize( Texture2DDescription description ) {
        _scene?.Dispose();
        _scene = null;
        _scene = _device.CreateTexture2D( description, _descriptors );
        _bindings.Set( _sceneHandle, _scene );
    }

    public void Dispose() {
        _scene?.Dispose();
        _composite.Dispose();
        _descriptors.Dispose();
    }
}
