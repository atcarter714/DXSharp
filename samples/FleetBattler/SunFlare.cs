using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Framework.Desktop;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace FleetBattler;

// The Sun's optical glow in the system view: its core, halo, veil, lens streak and the ghost and ember reflections across
// the frame, drawn analytically in one additive pass over the scene, with no render-target copies or blur passes to pay
// for. glow.json's bloom-near, bloom-wide and bloom-star rows scale the halo, the veil and the whole glow. Drive plumes
// and explosions carry their own glow in their sprites, so nothing else feeds this pass.
internal sealed class SunFlare : IDisposable {
    private readonly PipelineState _composite;

    private const string Shader = """
        cbuffer Settings : register(b0) { float4 Strength; float4 Viewport; float4 Emitter; float4 Bounds; };
        float4 VS(uint vertex : SV_VertexID) : SV_Position {
            const float2 corners[6] = {float2(0,0),float2(1,0),float2(0,1),float2(0,1),float2(1,0),float2(1,1)};
            float2 pixel = lerp(Bounds.xy,Bounds.zw,corners[vertex]);
            return float4(pixel / Viewport.xy * float2(2,-2) + float2(-1,1), 0, 1);
        }
        float4 Composite(float4 pixel : SV_Position) : SV_Target {
            float2 viewport = Viewport.xy;
            float2 star = Emitter.xy;
            float radius = max(Emitter.z, 1);
            float2 delta = pixel.xy - star;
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
            float3 light = Strength.z * (float3(1,.66,.29) *
                (.24*core+.038*halo*Strength.x+.006*veil*Strength.y+.042*streak*flare)
                + flare*(float3(.33,.67,1)*ghost + float3(1,.54,.24)*ember));
            // Draw the optical light directly and leave the emitter's textured disc legible.
            float limb = smoothstep(radius*.64, radius+scale, r);
            float edgeFade = 1-smoothstep(.78,1,r/Emitter.w);
            float3 glow = saturate(pow(max(light,0),.52) - .018) * limb * edgeFade;
            return float4(glow, 0);
        }
        """;

    internal SunFlare( GraphicsDevice device, ShaderCompiler compiler ) {
        using var root = device.CreateGraphicsConstantsRootSignature( 16 );
        var vertex = compiler.Compile( Shader, "VS", "vs_6_0" );
        var pixel = compiler.Compile( Shader, "Composite", "ps_6_0" );
        _composite = device.CreateGraphicsPipeline( root, vertex, pixel, [], PixelFormat.Rgba8Unorm,
            new() { DepthEnabled = false }, additiveBlend: true );
    }

    // The optical pass draws into the active render target, without copying or sampling it.
    internal void Apply( DesktopFrame frame, Vector4 star ) {
        if ( !float.IsFinite( star.X ) || !float.IsFinite( star.Y ) || !float.IsFinite( star.Z ) ||
             star.W is not (>= 0 and <= 1) || star.Z <= 0 ) return;
        var viewport = new Vector2( frame.Size.Width, frame.Size.Height );
        var source = new Vector2( star.X, star.Y );
        float reach = star.Z * 4 + viewport.Y * .36f;
        var min = source - new Vector2( reach );
        var max = source + new Vector2( reach );
        if ( star.X > -star.Z && star.Y > -star.Z && star.X < viewport.X + star.Z && star.Y < viewport.Y + star.Z ) {
            var axis = viewport / 2 - source;
            var ghost = source + axis * 1.29f;
            var ember = source + axis * .57f;
            var padding = new Vector2( MathF.Max( 30, viewport.Y * .045f ) );
            min = Vector2.Min( min, Vector2.Min( ghost, ember ) - padding );
            max = Vector2.Max( max, Vector2.Max( ghost, ember ) + padding );
            reach = MathF.Max( reach, axis.Length( ) * 1.65f + padding.X );
        }
        min = Vector2.Max( min, Vector2.Zero );
        max = Vector2.Min( max, viewport );
        if ( min.X >= max.X || min.Y >= max.Y ) return;
        var commands = frame.Commands;
        if ( frame.Depth is { } depth ) commands.SetRenderTarget( frame.Target, depth );
        else commands.SetRenderTarget( frame.Target );
        commands.SetViewport( (uint)frame.Size.Width, (uint)frame.Size.Height );
        commands.SetGraphicsPipeline( _composite );
        var glow = GlowTuning.Current;
        ReadOnlySpan<Vector4> strength = [new( glow.BloomNear, glow.BloomWide, glow.BloomStar, 0 ), new( viewport, 0, 0 ),
            new( star.X, star.Y, star.Z, reach ), new( min.X, min.Y, max.X, max.Y )];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( strength ) );
        commands.Draw( 6 );
    }

    public void Dispose() => _composite.Dispose();
}
