using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace FleetBattler;

// Draws a HudCanvas's glyphs as one instanced draw: each glyph is a quad whose kind picks how the pixel shader fills it.
// HUD glyphs sit in front of the scene; planet sprites, when the canvas gives them a depth scale, sit at their real depth
// so ships pass in front of and behind them.
internal static class HudRenderer {
    internal const uint Stride = 48;
    // Root constants: the viewport and depth scale, then the camera's three axes.
    internal const uint ConstantCount = 16;
    internal const uint WorldSpritesOffset = HudCanvas.Capacity * Stride;
    internal const uint BufferBytes = WorldSpritesOffset + CelestialSystem.BodyCount * Stride;

    // Planet sprites are painted by the shared surface library, from the same style table as the system backdrop.
    private static string Shader( SurfaceCatalog surfaces ) => SpaceMaterials.Hlsl( surfaces ) + Glyphs;

    private const string Glyphs = """
        // ViewRight, ViewUp and ViewToward are the camera's axes in world space, so planet sprites lean with their real
        // axes. All zero (menus and other canvases with no camera) means a plain view from the system's north.
        cbuffer Hud : register(b0) { float4 Viewport; float4 ViewRight; float4 ViewUp; float4 ViewToward; };
        Texture2D<float4> Atlas : register(t0);
        // The icon sheet: each icon at 64, 32 and 16 pixels, sixteen to a row, one strip per size (HudSprites.cs).
        Texture2D<float4> Icons : register(t1);
        SamplerState ArtSampler : register(s0);
        struct Input { float4 rect : POSITION; float4 tint : COLOR; uint4 bits : TEXCOORD; };
        struct Output {
            float4 position : SV_Position;
            float2 uv : TEXCOORD0;
            nointerpolation uint3 bits : TEXCOORD1;
            nointerpolation float4 tint : COLOR;
            nointerpolation float bulge : TEXCOORD2;
        };
        Output VS(Input input, uint id : SV_VertexID) {
            const float2 corners[6] = {
                float2(0,0), float2(1,0), float2(0,1),
                float2(0,1), float2(1,0), float2(1,1)
            };
            Output output;
            output.uv = corners[id];
            float2 pixel = input.rect.xy + output.uv * input.rect.zw;
            // With a depth scale set, body sprites sit at their real depth (tint.w) so ships pass in front and behind.
            bool sphere = input.bits.z == 6 && Viewport.z > 0;
            output.bulge = sphere ? input.rect.z / 4.4 * Viewport.z : 0;
            float depth = sphere ? input.tint.w : input.bits.z == 6 ? 0.9994 : input.bits.z == 1 ? 0.04 : input.bits.z == 2 ? 0.025 : input.bits.z == 3 ? 0.018 : input.bits.z == 4 ? 0.014 : input.bits.z == 5 ? 0.015 : 0.01;
            output.position = float4(pixel/Viewport.xy*float2(2,-2)+float2(-1,1),depth*(input.bits.w == 0 ? 1 : input.bits.w == 1 ? 0.15 : input.bits.w == 2 ? 0.02 : 0.002),1);
            output.bits = input.bits.xyz;
            // An icon draws from the strip nearest its size on screen: 0 for 64 pixels, 1 for 32, 2 for 16.
            if (input.bits.z == 10) output.bits.y = input.rect.z > 40 ? 0 : input.rect.z > 20 ? 1 : 2;
            output.tint = input.tint;
            return output;
        }
        float4 PS(Output input, out float depth : SV_Depth) : SV_Target {
            depth = input.position.z;
            if (input.bits.z == 9) {
                float d = length(input.uv*2-1);
                if (input.bits.x == 0) {
                    clip(.73-d);
                    return float4(input.tint.rgb*lerp(.45,1,1-smoothstep(.25,.73,d)),1);
                }
                clip(.98-d);
                float ring = 1-smoothstep(.06,.13,abs(d-.75));
                float core = 1-smoothstep(.19,.43,d);
                return float4(lerp(float3(.045,.067,.10),input.tint.rgb,max(core,ring*.87)),1);
            }
            if (input.bits.z == 10) {
                float cell = 64 >> input.bits.y;
                float top = input.bits.y == 0 ? 0 : input.bits.y == 1 ? 256 : 384;
                // Stay half a texel inside the cell so filtering never reaches the next icon.
                float2 inside = clamp(input.uv * cell, 0.5, cell - 0.5);
                float2 texel = float2(input.bits.x % 16, input.bits.x / 16) * cell + float2(0, top) + inside;
                float4 icon = Icons.SampleLevel(ArtSampler, texel / float2(1024, 448), 0);
                clip(icon.a - 0.5);
                return float4(input.tint.rgb * icon.rgb, 1);
            }
            if (input.bits.z == 8) return float4(pow(Atlas.Sample(ArtSampler,float2((input.uv.x+input.bits.x)*0.5,input.uv.y)).rgb,1.0/2.2),1);
            if (input.bits.z == 6) {
                float2 p = input.uv*4.4-2.2;
                float d = length(p);
                uint body = (input.bits.x >> 1) & 63;
                float4 rings = SurfaceRing(body);
                float spin = ((input.bits.x >> 7) & 65535) * (6.2831853 / 65535.0) - 3.1415927;
                bool camera = dot(ViewRight.xyz, ViewRight.xyz) > 0;
                float3x3 frame = BodyFrame(body, spin, 0, camera ? ViewRight.xyz : float3(1,0,0),
                    camera ? ViewUp.xyz : float3(0,-1,0), camera ? ViewToward.xyz : float3(0,0,-1));
                // The rings lie in the equator, so the view's ray meets them where it crosses that plane.
                float3 ringPoint = RingPoint(float2(p.x,-p.y), frame[1]);
                float ring = length(ringPoint);
                float sphereDepth = sqrt(saturate(1-d*d));
                float ringDepth = ringPoint.z;
                bool ringVisible = rings.x > 0 && ring >= rings.y && ring <= rings.z && (d > 1 || ringDepth > sphereDepth);
                clip(d <= 1 || ringVisible ? 1 : -1);
                if (input.bulge > 0) depth = input.position.z - (d > 1 ? ringDepth : ringVisible ? max(sphereDepth, ringDepth) : sphereDepth) * input.bulge;
                // bits.y packs the direction to the star: its screen angle in the low half, its toward-eye part in the high.
                float sunAngle = (input.bits.y & 65535) * (6.2831853 / 65535.0) - 3.1415927;
                float towardEye = (input.bits.y >> 16) * (2 / 65535.0) - 1;
                float3 light = float3(float2(cos(sunAngle),sin(sunAngle))*sqrt(saturate(1-towardEye*towardEye)), towardEye);
                // A moon may sit in its planet's shadow: tint.rgb is the planet's center from this body's, in this body's
                // radii (screen x, screen y down, toward the eye), and the top bits of bits.x its radius in eighths.
                float occluderRadius = (input.bits.x >> 23) / 8.0;
                float sunlight = d <= 1 ? ShadowOf(float3(p,sphereDepth), light, .004, input.tint.rgb, occluderRadius) : 1;
                // The sprite's y runs down the screen; the surface library wants north up.
                // Only the disc is shaded: a ring pixel beside the planet never needs the surface.
                float3 planet = 0;
                [branch] if (d <= 1) planet = ShadeSurface(float3(p.x,-p.y,sphereDepth), float3(light.x,-light.y,light.z), frame, body, 0, 0, sunlight);
                if (!ringVisible) return float4(planet,1);
                // The planet's shadow on the rings, in the sprite's own frame (screen y down) like light.
                float3 onRing = float3(p,ringDepth);
                float towardLight = dot(onRing,light);
                float distanceToLightRay = dot(onRing,onRing) - towardLight*towardLight;
                float shadow = towardLight < 0 ? smoothstep(0.86,1.12,distanceToLightRay) : 1;
                float brightness = lerp(.62, 0.52+0.20*sin(ring*72), rings.w)*lerp(0.20,1,shadow)*rings.x*1.25;
                float3 ringColor = SurfaceRingColor(body)*brightness;
                return float4(d <= 1 ? lerp(planet,ringColor,0.80) : ringColor,1);
            }
            if (input.bits.z == 4) {
                float2 tile = float2(input.bits.x % 3,input.bits.x / 3);
                float2 sampleUv = input.bits.y == 0 ? input.uv : float2(input.uv.x, lerp(0.34,0.66,input.uv.y));
                float2 uv = (tile + lerp(0.02,0.98,sampleUv)) / float2(3,3);
                return float4(pow(saturate(Atlas.Sample(ArtSampler,uv).rgb*input.tint.rgb),1.0/2.2),1);
            }
            uint columns = input.bits.z == 7 ? 7 : 5;
            uint2 cell = min(uint2(input.uv*float2(columns,7)), uint2(columns-1,6));
            uint index = cell.x + cell.y*columns;
            uint bits = index < 32 ? input.bits.x : input.bits.y;
            clip((float)((bits >> (index & 31)) & 1) - 0.5);
            return input.tint;
        }
        """;

    // The HUD's root signature: the constants, then the art at t0 and the icon sheet at t1.
    internal static RootSignature CreateRoot( GraphicsDevice device ) =>
        device.CreateTextureRootSignature( ConstantCount, 2, linearFiltering: true, wrap: true );

    internal static PipelineState CreatePipeline( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) {
        string source = Shader( SurfaceCatalog.Current );
        return device.CreateGraphicsPipeline( root, compiler.Compile( source, "VS", "vs_6_0" ),
            compiler.Compile( source, "PS", "ps_6_0" ), [
                new( "POSITION", VertexFormat.Float4, 0, InstanceStepRate: 1 ),
                new( "COLOR", VertexFormat.Float4, 16, InstanceStepRate: 1 ),
                new( "TEXCOORD", VertexFormat.UInt4, 32, InstanceStepRate: 1 )
            ], depthEnabled: true );
    }

    // Uploads the canvas's glyphs and records their draw; texture is the art atlas or artwork the glyphs sample, and icons
    // the icon sheet.
    internal static void Draw( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, HudCanvas canvas,
        int width, int height, SampledTexture2D texture, SampledTexture2D icons, uint offset = 0 ) {
        var glyphs = canvas.Glyphs;
        if ( glyphs.IsEmpty ) return;
        upload.Write<HudGlyph>( glyphs, offset );
        commands.SetGraphicsPipeline( pipeline );
        var axes = canvas.View;
        Span<Vector4> constants = [
            new( width, height, canvas.DepthPerPixel, 0 ), new( axes.Right, 0 ), new( axes.Up, 0 ), new( axes.Toward, 0 )
        ];
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( constants ) );
        commands.SetGraphicsTexture( texture, 1 );
        commands.SetGraphicsTexture( icons, 2 );
        commands.SetVertexBuffer( 0, upload, Stride, offset, (uint)glyphs.Length * Stride );
        commands.Draw( 6, (uint)glyphs.Length );
    }
}
