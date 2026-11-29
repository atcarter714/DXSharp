using System.Numerics;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace FleetBattler;

// Draws a HudCanvas's glyphs as one instanced draw: each glyph is a quad whose kind picks how the pixel shader fills it.
// HUD glyphs sit in front of the scene; planet sprites, when the canvas gives them a depth scale, sit at their real depth
// so ships pass in front of and behind them.
internal static class HudRenderer {
    internal const uint Stride = 48;
    internal const uint BufferBytes = HudCanvas.Capacity * Stride;

    private const string Shader = """
        cbuffer Hud : register(b0) { float4 Viewport; };
        Texture2D<float4> Atlas : register(t0);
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
            if (input.bits.z == 8) return float4(pow(Atlas.Sample(ArtSampler,float2((input.uv.x+input.bits.x)*0.5,input.uv.y)).rgb,1.0/2.2),1);
            if (input.bits.z == 6) {
                float2 p = input.uv*4.4-2.2;
                float d = length(p);
                float2 ringPlane = float2(p.x*0.94-p.y*0.34,p.x*0.34+p.y*0.94);
                float ring = length(ringPlane*float2(1,3.15));
                float sphereDepth = sqrt(saturate(1-d*d));
                float ringDepth = ringPlane.y * sqrt(3.15*3.15-1);
                bool ringVisible = (input.bits.x & 1) != 0 && ring >= 1.24 && ring <= 2.05 && (d > 1 || ringDepth > sphereDepth);
                uint body = (input.bits.x >> 1) & 63;
                float spin = (input.bits.x >> 7) * (6.2831853 / 65535.0) - 3.1415927;
                bool atmosphere = (body >= 6 && body <= 10) || body == 17;
                clip(d <= 1 || ringVisible ? 1 : -1);
                if (input.bulge > 0) depth = input.position.z - (d > 1 ? ringDepth : ringVisible ? max(sphereDepth, ringDepth) : sphereDepth) * input.bulge;
                float sunAngle = asfloat(input.bits.y);
                float2 sun = float2(cos(sunAngle),sin(sunAngle));
                float3 light = normalize(float3(sun*0.9,0.48));
                float lit = 0.23+0.77*saturate(dot(float3(p,sphereDepth),light));
                float3 surface = float3(p,sphereDepth);
                float lon = atan2(p.x,sphereDepth) + spin;
                float relief = sin(7*lon+4*p.y)*cos(11*p.y-2*lon)+0.35*sin(24*lon+17*p.y);
                float belts = sin(p.y*36+0.8*sin(3*lon)+0.4*sin(8*lon+p.y*18));
                float bands = body >= 8 && body <= 10 ? 0.90+0.10*belts : 0.90+0.11*relief;
                if (body == 6) bands = 0.92+0.12*sin(16*p.y+3*sin(lon*2+p.y));
                float3 planet = input.tint.rgb*lit*bands;
                if (atmosphere) planet += (body == 7 ? float3(.40,.13,.05) : body == 6 || body == 17 ? float3(.43,.30,.13) : float3(.06,.20,.32))
                    * pow(1-sphereDepth,2.6)*(0.14+smoothstep(-.18,.36,dot(surface,light)));
                if (!ringVisible) return float4(planet,1);
                float3 ringPoint = float3(p,ringDepth);
                float towardLight = dot(ringPoint,light);
                float distanceToLightRay = dot(ringPoint,ringPoint) - towardLight*towardLight;
                float shadow = towardLight < 0 ? smoothstep(0.86,1.12,distanceToLightRay) : 1;
                float brightness = (0.52+0.20*sin(ring*72))*lerp(0.20,1,shadow);
                float3 ringColor = input.tint.rgb*brightness;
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

    internal static PipelineState CreatePipeline( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) =>
        device.CreateGraphicsPipeline( root, compiler.Compile( Shader, "VS", "vs_6_0" ),
            compiler.Compile( Shader, "PS", "ps_6_0" ), [
                new( "POSITION", VertexFormat.Float4, 0, InstanceStepRate: 1 ),
                new( "COLOR", VertexFormat.Float4, 16, InstanceStepRate: 1 ),
                new( "TEXCOORD", VertexFormat.UInt4, 32, InstanceStepRate: 1 )
            ], depthEnabled: true );

    // Uploads the canvas's glyphs and records their draw; texture is the art atlas or artwork the glyphs sample.
    internal static void Draw( GraphicsCommandList commands, PipelineState pipeline, GpuResource upload, HudCanvas canvas,
        int width, int height, SampledTexture2D texture ) {
        var glyphs = canvas.Glyphs;
        upload.Write<HudGlyph>( glyphs );
        commands.SetGraphicsPipeline( pipeline );
        commands.SetGraphicsConstants( [BitConverter.SingleToUInt32Bits( width ), BitConverter.SingleToUInt32Bits( height ), BitConverter.SingleToUInt32Bits( canvas.DepthPerPixel ), 0] );
        commands.SetGraphicsTexture( texture, 1 );
        commands.SetVertexBuffer( 0, upload, Stride );
        commands.Draw( 6, (uint)glyphs.Length );
    }
}
