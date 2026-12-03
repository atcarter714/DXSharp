using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Shaders;

namespace FleetBattler;

internal static class BattleDraw {
    internal const uint EffectStride = 48;
    internal const uint ConstantCount = 20;
    internal const int RouteSegments = FleetSimulation.RouteResolution, RouteCapacity = RouteSegments + 3;
    // Per body: a work beam for each facility, the yard's welder, and a survey's scanner cone and footprint.
    internal const int SiteEffectCapacity = (FleetSimulation.FacilityCount + 4) * CelestialSystem.BodyCount;

    // A survey's footprint over the body it maps: a grid painted in one band per orbit, from the limb inward, behind a
    // bright scan line that follows the scanning ship. Orbits is 0 for a timed survey, which paints a single band.
    // height is the body's centre above the frame's origin.
    internal static BattleEffect SurveyFootprint( Vector2 center, float radius, float heading, int orbits, float progress, float time, float height = 0 ) =>
        new( new( center.X, center.Y, radius, 0 ), new( time, Math.Max( 1, orbits ) + Math.Clamp( progress, 0, .999f ), 11, heading ),
            new( height, height, 0, 0 ) );
    // A survey's scanner: a cone of light from the ship to a swath of the body's surface, with pulses running down it and
    // a bright line sweeping across it. It is light, not a solid, so it draws in the additive glow pass.
    // shipHeight and swathHeight are the two ends' heights above the frame's origin.
    internal static BattleEffect ScannerCone( Vector2 ship, Vector2 swath, float halfWidth, float time, float strength,
        float shipHeight = 0, float swathHeight = 0 ) =>
        new( new( ship.X, ship.Y, swath.X, swath.Y ), new( time, halfWidth, 12, strength ), new( shipHeight, swathHeight, 0, 0 ) );
    private const int OrbitSegments = 72;
    // One track for every body that orbits something, and the main belt's and the Kuiper belt's edges.
    internal const int SolarTrackCapacity = (CelestialSystem.BodyCount - 1 + 4) * OrbitSegments;

    internal static BattleEffect ReceiverSignal( Vector2 position, int tick, float interpolation, float height = 0 ) {
        const int period = 150;
        float phase = (tick % period + interpolation) / period;
        return new( new( position.X, position.Y, position.X, position.Y ), new( phase, 0, 10, 0 ), new( height, height, 0, 0 ) );
    }

    private const string Effects = """
        cbuffer Scene : register(b0) { row_major float4x4 ViewProjection; float4 Viewport; };
        struct Input { float4 segment : POSITION; float4 style : COLOR; float4 lift : TEXCOORD5; };
        struct Output {
            float4 position : SV_Position;
            float2 uv : TEXCOORD0;
            nointerpolation float4 style : COLOR;
            // A cone's width at this point, which uv is multiplied by so it interpolates evenly across the trapezoid.
            float width : TEXCOORD1;
        };
        Output VS(Input input, uint id : SV_VertexID) {
            const float2 corners[6] = {float2(0,-1),float2(1,-1),float2(0,1),float2(0,1),float2(1,-1),float2(1,1)};
            float2 uv = corners[id];
            float2 screenScale = float2(Viewport.x,Viewport.y)*0.5;
            // lift carries each end's height above the frame's origin, which is zero on a board that plays in the plane.
            float4 start = mul(float4(input.segment.x,0.36+input.lift.x,input.segment.y,1),ViewProjection);
            float4 end = mul(float4(input.segment.z,0.36+input.lift.y,input.segment.w,1),ViewProjection);
            float2 delta = (end.xy/end.w-start.xy/start.w)*screenScale;
            float2 right = float2(-delta.y,delta.x) / max(0.01,length(delta));
            float2 pos = lerp(start.xy/start.w,end.xy/end.w,uv.x) + right*uv.y*Viewport.z*2.4/screenScale;
            float width = 1, depth = -1;
            if (input.style.z == 4 || input.style.z == 8 || input.style.z == 9) {
                uv.x = uv.x*2-1;
                pos = start.xy/start.w + uv*(input.style.z == 8 ? 7 : 8)*Viewport.z/screenScale;
                if (input.style.z == 9) pos += float2(0,16)*Viewport.z/screenScale;
            } else if (input.style.z == 11) {
                uv.x = uv.x*2-1;
                float reach = input.segment.z*1.12;
                float4 corner = mul(float4(input.segment.x+uv.x*reach,input.lift.x,input.segment.y+uv.y*reach,1),ViewProjection);
                pos = corner.xy/corner.w;
            } else if (input.style.z == 12) {
                // A cone from the ship (narrow, at ship height) to a swath on the body (wide, on the plane), at true depth
                // so a body in front of it hides it.
                float2 along = input.segment.zw - input.segment.xy;
                float2 across = float2(-along.y, along.x) * (input.style.y / max(length(along), 1e-4));
                width = lerp(0.04, 1, uv.x);
                float2 world = lerp(input.segment.xy, input.segment.zw, uv.x) + across * uv.y * width;
                float4 corner = mul(float4(world.x, lerp(0.36+input.lift.x, input.lift.y, uv.x), world.y, 1), ViewProjection);
                pos = corner.xy/corner.w;
                depth = corner.z/corner.w;
            } else if (input.style.z == 1 || input.style.z == 10) {
                uv.x = uv.x*2-1;
                float extent = input.style.z == 10 ? 25 : 3+input.style.x*18;
                pos = start.xy/start.w + uv*extent*Viewport.z/screenScale;
            }
            Output output;
            output.position = float4(pos,depth >= 0 ? depth : input.style.z == 5 ? 0.9995 : input.style.z == 2 || input.style.z >= 7 || input.style.z == 4 ? 0.07 : 0.065,1);
            output.uv = uv * width;
            output.width = width;
            output.style = input.style;
            return output;
        }
        float4 PS(Output input) : SV_Target {
            if (input.style.z == 12) {
                // Scanner cone, drawn additively: a soft body brighter toward the swath, pulses running down from the ship,
                // a line sweeping side to side across the swath, and faint edges. style.w fades the whole cone.
                float u = input.uv.x / input.width, v = input.uv.y / input.width;
                float edge = saturate(1 - abs(v));
                float glow = pow(edge, 1.6) * lerp(0.15, 1, u) * smoothstep(0, 0.12, u);
                float pulses = pow(saturate(sin(u*26 - input.style.x*9)), 10) * edge * smoothstep(0, 0.2, u);
                float sweep = exp(-pow((v - sin(input.style.x*1.7)*0.85)*7, 2)) * smoothstep(0.15, 0.7, u);
                float rims = exp(-edge*18) * u;
                float light = (glow*0.20 + pulses*0.32 + sweep*0.50 + rims*0.22) * input.style.w;
                return float4(lerp(float3(0.10,0.48,0.86), float3(0.55,0.95,1), sweep) * light, 1);
            }
            if (input.style.z == 11) {
                // Survey footprint, in body radii: style.y packs the orbits needed and the share mapped, style.w is the
                // scanner's bearing from the body's centre.
                float2 p = input.uv*1.12;
                float r = length(p);
                clip(1.08-r);
                float bands = floor(input.style.y);
                float mapped = frac(input.style.y)*bands;
                float angle = atan2(p.y,p.x);
                float behind = frac((input.style.w-angle)/6.2831853);
                float depth = saturate((1-r)/0.94)*bands;
                float band = min(floor(depth),bands-1);
                float covered = band < floor(mapped) ? 1 : band < mapped ? step(behind,frac(mapped)) : 0;
                float grid = max(step(frac(depth),0.07)*step(0.06,r),step(frac(angle*5.729578+0.5),0.07)*step(r,1));
                float edge = exp(-behind*55)*step(r,1);
                float wave = step(behind,0.045)*step(0.6,frac(r*9-input.style.x*1.7))*step(r,1);
                float filled = step(frac(angle/6.2831853+1),frac(input.style.y));
                float limb = (1-smoothstep(0.012,0.03,abs(r-1.04)))*lerp(0.32,1,filled);
                float signal = max(max(covered*grid*0.62,edge),max(wave*0.7,limb));
                clip(signal-0.2);
                return float4(lerp(float3(0.10,0.46,0.66),float3(0.62,1,0.94),signal)*signal,1);
            }
            if (input.style.z == 10) {
                float radius = length(input.uv);
                float phase = input.style.x;
                float primary = (1-smoothstep(0.02,0.055,abs(radius-lerp(0.23,0.91,phase))))*(1-phase);
                float echoPhase = saturate((phase-0.19)/0.81);
                float echo = (1-smoothstep(0.02,0.06,abs(radius-lerp(0.19,0.77,echoPhase))))*(1-echoPhase)*step(0.19,phase)*0.65;
                float signal = max(primary,echo);
                clip(signal-0.16);
                return float4(float3(0.31,0.94,1)*lerp(0.44,1,signal),1);
            }
            if (input.style.z == 9) {
                float2 p = abs(input.uv);
                clip(0.85-max(p.x,p.y));
                float cross = step(min(p.x,p.y),0.25)*step(max(p.x,p.y),0.65);
                return float4(lerp(float3(0.04,0.19,0.15),float3(0.38,1,0.64),cross),1);
            }
            if (input.style.z == 8) {
                float2 p = abs(input.uv);
                clip(0.14-abs(max(p.x,p.y)-0.77));
                clip(min(p.x,p.y)-0.37);
                return float4(0.86,0.72,0.36,1);
            }
            if (input.style.z == 7) {
                clip(0.26-abs(input.uv.y));
                clip(frac(input.uv.x*9)-0.42);
                return float4(0.56,0.46,0.27,1);
            }
            if (input.style.z == 6) {
                // A facility's or the yard's work beam: sparks running along an amber line.
                float spark = 0.32+0.68*pow(saturate(sin(input.uv.x*21-input.style.x*12)),4);
                clip((1-abs(input.uv.y))*spark-0.22);
                return float4(float3(1,0.55,0.16)*spark,1);
            }
            if (input.style.z == 5) {
                clip(0.26-abs(input.uv.y));
                return float4(0.11,0.16,0.23,1);
            }
            if (input.style.z == 2) {
                // Route: gold dashes, so it stands apart from the cyan ships and selection ring. style.x is how far
                // along the route the segment starts and style.y its length, both in world units; Viewport.w turns
                // them into pixels, so the dashes keep the same size on screen at every zoom.
                float pixels = (input.style.x + input.uv.x*input.style.y) * Viewport.w / Viewport.z;
                clip(0.46-abs(input.uv.y));
                clip(0.55-frac(pixels/11));
                return float4(1,0.80,0.30,1);
            }
            if (input.style.z == 4) {
                clip(0.14-abs(abs(input.uv.x)+abs(input.uv.y)-0.86));
                return float4(1,0.86,0.42,1);
            }
            float3 faction = input.style.y < 0.5 ? float3(0.21,0.86,1) : float3(1,0.42,0.12);
            if (input.style.z == 1) {
                float radius = length(input.uv);
                float ring = 1-smoothstep(0.12,0.25,abs(radius-0.72));
                float core = 1-smoothstep(0.04,0.43,radius);
                float flare = max(ring*0.87,core*(1-input.style.x));
                clip(flare*(1-input.style.x)-0.10);
                return float4(lerp(faction,float3(1,0.92,0.67),core)*flare*(1-input.style.x),1);
            }
            if (input.style.w == 2) {
                float width = exp(-abs(input.uv.y)*3.7);
                float wave = .44 + .56*pow(.5+.5*cos(input.uv.x*34-input.style.x*13),3);
                clip(width*wave-.16);
                return float4(float3(.51,.64,.98)*wave*width*(1-input.style.x*.66),1);
            }
            if (input.style.w == 3) {
                float front = 1-smoothstep(.08,.28,abs(input.uv.x-input.style.x));
                clip(front*(1-abs(input.uv.y))-.18);
                return float4(float3(1,.30,.07)*front,1);
            }
            if (input.style.w == 1) {
                float streak = 1 - smoothstep(0.03,0.14,abs(input.uv.x - saturate(input.style.x * 1.6)));
                clip(streak * (1 - abs(input.uv.y)) - 0.12);
                return float4(lerp(faction,float3(1,0.87,0.38),0.8)*streak,1);
            }
            float head = saturate(input.style.x*2.6+0.18);
            float beam = 1 - smoothstep(0.03,0.32,abs(input.uv.x-head));
            clip(beam*(1-abs(input.uv.y))-0.09);
            return float4(lerp(faction,float3(0.96,0.99,1),beam*(1-abs(input.uv.y)))*(1-input.style.x*0.58),1);
        }
        """;

    private const string Markers = """
        cbuffer Scene : register(b0) { row_major float4x4 ViewProjection; float4 Viewport; };
        struct Input { float2 center : TEXCOORD0; float4 tint : TEXCOORD2; float4 motion : TEXCOORD3; float4 place : TEXCOORD5; };
        struct Output {
            float4 position : SV_Position;
            float2 uv : TEXCOORD;
            nointerpolation float4 marker : COLOR;
        };
        Output VS(Input input, uint id : SV_VertexID) {
            const float2 corners[6] = {float2(-1,-1),float2(1,-1),float2(-1,1),float2(-1,1),float2(1,-1),float2(1,1)};
            float2 uv = corners[id];
            float4 projected = mul(float4(input.center.x,0.1+input.place.x,input.center.y,1),ViewProjection);
            float size = clamp(1.86*Viewport.w, 6, 80);
            Output output;
            output.position = float4(projected.xy/projected.w + uv*(2*size/Viewport.xy),0.06,1);
            if (input.motion.w >= 0.98 && input.motion.w < 2)
                output.position = float4(2,2,0.06,1);
            output.uv = uv;
            output.marker = float4(input.motion.w >= 2 ? 1 : 0,input.motion.w >= 2 ? input.motion.w-2 : input.motion.w,
                                   input.tint.z > input.tint.x ? 0 : 1,size);
            return output;
        }
        float4 PS(Output input) : SV_Target {
            float2 uv = input.uv;
            float unit = Viewport.z / input.marker.w;
            float corner = step(2.5,Viewport.w)*step(0.67,abs(uv.x))*step(0.67,abs(uv.y))*
                max(step(1-1.3*unit,abs(uv.x)),step(1-1.3*unit,abs(uv.y))) * input.marker.x;
            float bar = step(0.68,uv.y)*step(uv.y,0.68+2.7*unit)*step(abs(uv.x),0.57) *
                max(input.marker.x,step(input.marker.y,0.98));
            clip(max(corner,bar)-0.5);
            float3 tint = input.marker.z < 0.5 ? float3(0.19,0.85,1) : float3(1,0.48,0.22);
            if (bar > 0.5 && (uv.x+0.57)/1.14 > input.marker.y) tint *= 0.18;
            return float4(tint,1);
        }
        """;

    internal static PipelineState CreateEffects( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) =>
        device.CreateGraphicsPipeline( root, compiler.Compile( Effects, "VS", "vs_6_0" ), compiler.Compile( Effects, "PS", "ps_6_0" ), [
            new( "POSITION", VertexFormat.Float4, 0, InstanceStepRate: 1 ),
            new( "COLOR", VertexFormat.Float4, 16, InstanceStepRate: 1 ),
            new( "TEXCOORD", VertexFormat.Float4, 32, 5, InstanceStepRate: 1 )
        ], depthEnabled: true );

    // The same effects drawn as light: each one adds to what is behind it and writes no depth.
    internal static PipelineState CreateGlows( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) =>
        device.CreateGraphicsPipeline( root, compiler.Compile( Effects, "VS", "vs_6_0" ), compiler.Compile( Effects, "PS", "ps_6_0" ), [
            new( "POSITION", VertexFormat.Float4, 0, InstanceStepRate: 1 ),
            new( "COLOR", VertexFormat.Float4, 16, InstanceStepRate: 1 ),
            new( "TEXCOORD", VertexFormat.Float4, 32, 5, InstanceStepRate: 1 )
        ], PixelFormat.Rgba8Unorm, new() { DepthEnabled = true, DepthWriteEnabled = false, DepthComparison = ComparisonFunction.Less },
            additiveBlend: true );

    internal static PipelineState CreateMarkers( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) =>
        device.CreateGraphicsPipeline( root, compiler.Compile( Markers, "VS", "vs_6_0" ), compiler.Compile( Markers, "PS", "ps_6_0" ), [
            new( "TEXCOORD", VertexFormat.Float2, 0, 0, 1, 1 ),
            new( "TEXCOORD", VertexFormat.Float4, 16, 2, 1, 1 ),
            new( "TEXCOORD", VertexFormat.Float4, 32, 3, 1, 1 ),
            new( "TEXCOORD", VertexFormat.Float4, 48, 5, 1, 1 )
        ], depthEnabled: true );

    // Sol's orbits as the ephemeris has them: each body's true ellipse about its parent, at its real size and tilted as it
    // really is, in km from the parent. Then the main belt's and the Kuiper belt's edges, as rings in the ecliptic about
    // the Sun.
    private static readonly Vector3[] SolarTracks = BuildSolarTracks( );
    private static Vector3[] BuildSolarTracks( ) {
        var system = Orbits.Ephemeris.Sol;
        var tracks = new Vector3[(SolarTrackCapacity / OrbitSegments) * (OrbitSegments + 1)];
        int next = 0;
        for ( int body = 1; body < CelestialSystem.BodyCount; ++body ) {
            for ( int i = 0; i <= OrbitSegments; ++i ) tracks[next++] = TrackPoint( system, body, (double)i / OrbitSegments );
        }
        var belt = ComputeTraffic.Belt( solar: true );
        Ring( belt.Inner );
        Ring( belt.Outer );
        Ring( SolarCatalog.Axis( SolarCatalog.KuiperInnerAu ) );
        Ring( SolarCatalog.Axis( SolarCatalog.KuiperOuterAu ) );
        return tracks;

        void Ring( float radius ) {
            for ( int i = 0; i <= OrbitSegments; ++i ) {
                var (sin, cos) = MathF.SinCos( i * MathF.Tau / OrbitSegments );
                tracks[next++] = new Vector3( cos, sin, 0 ) * (radius * FleetSimulation.AuKm);
            }
        }
    }

    // A point on a body's orbit about its parent, with fraction running once around it. A track sampled by time
    // crosses a comet's whole perihelion passage in one segment and draws it as a long straight V. This walks the
    // eccentric anomaly instead, packed toward both apsides on very eccentric orbits, so the sharp ends stay curved.
    private static Vector3 TrackPoint( Orbits.Ephemeris system, int body, double fraction ) {
        var orbit = system.Orbits[body];
        double e = orbit.Eccentricity, a = orbit.SemiMajorAxis, around = fraction * Math.Tau;
        double anomaly = e > 0.5 ? around - 0.425 * Math.Sin( 2 * around ) : around;
        var (p, q) = Orbits.Kepler.Axes( orbit );
        var point = system.Frames[body].Apply( p * (a * (Math.Cos( anomaly ) - e)) + q * (a * Math.Sqrt( 1 - e * e ) * Math.Sin( anomaly )) );
        return new( (float)point.X, (float)point.Y, (float)point.Z );
    }

    // The Fill methods write effects relative to origin, the render origin of the frame drawing them (see CameraFrame).
    internal static int FillSolarTracks( FleetSimulation fleet, Span<BattleEffect> output, WorldPoint origin, float interpolation = 1 ) {
        if ( !fleet.Solar ) return 0;
        int next = 0;
        for ( int i = 0; i < SolarTracks.Length; i += OrbitSegments + 1 ) {
            int body = 1 + i / (OrbitSegments + 1);
            var parent = body < CelestialSystem.BodyCount ? fleet.VisualBody( SolarCatalog.Get( body ).Parent, interpolation ).Center : default;
            var offset = WorldPoint.Delta( parent, origin );
            for ( int j = 0; j < OrbitSegments; ++j ) {
                var from = offset + SolarTracks[i + j];
                var to = offset + SolarTracks[i + j + 1];
                output[next++] = new( new( from.X, from.Y, to.X, to.Y ), new( 0, 0, 5, 0 ), new( from.Z, to.Z, 0, 0 ) );
            }
        }
        return next;
    }

    internal static int FillRepairs( FleetSimulation fleet, Span<BattleEffect> output, WorldPoint origin, float interpolation ) {
        int count = 0;
        for ( int ship = 0; ship < fleet.Count; ++ship ) {
            if ( !fleet.RepairingAtYard( ship ) ) continue;
            var point = fleet.VisualPosition( ship, interpolation );
            output[count++] = BattleEffect.Between( point, point, origin, new( 0, 0, 9, 0 ) );
        }
        return count;
    }

    // The predicted route as a dashed line. It starts where it leaves a circle of clearance around the ship (just outside
    // the selection ring, see SystemView), so it never runs through, over or under the ship when the camera is close.
    // Each segment carries how far along the leg it starts and how long it is, so the shader spaces the dashes evenly
    // along the whole route and keeps them fixed in space while the ship flies along it.
    internal static int FillRoute( FleetSimulation fleet, FleetSelection unit, Span<BattleEffect> output, WorldPoint origin, float interpolation,
        float clearance = 0 ) {
        Span<WorldPoint> points = stackalloc WorldPoint[RouteSegments + 1];
        int pointCount = fleet.SampleRoute( unit, points, out var routeEnd, out float along, interpolation );
        if ( pointCount < 2 ) return 0;
        var destination = routeEnd - origin;
        var ship = points[0] - origin;
        int count = 0;
        bool clear = clearance <= 0;
        for ( int i = 0; i + 1 < pointCount; ++i ) {
            var start = points[i] - origin;
            var end = points[i + 1] - origin;
            // Each end's height above the origin: a route in Sol climbs and dips with the orbits it follows.
            float rise = (float)(points[i].Z - origin.Z), fall = (float)(points[i + 1].Z - origin.Z);
            float full = Vector2.Distance( start, end );
            if ( !clear ) {
                if ( Vector2.DistanceSquared( end, ship ) <= clearance * clearance ) { along += full; continue; }
                var exit = ExitPoint( start, end, ship, clearance );
                float skipped = Vector2.Distance( start, exit );
                along += skipped;
                rise = float.Lerp( rise, fall, full > 0 ? skipped / full : 0 );
                start = exit;
                clear = true;
            }
            float length = Vector2.Distance( start, end );
            if ( length <= 1e-3f ) { along += length; continue; }
            output[count++] = new( new( start.X, start.Y, end.X, end.Y ), new( along, length, 2, 0 ), new( rise, fall, 0, 0 ) );
            along += length;
        }
        if ( fleet.TrackedRouteTarget( unit, interpolation ) is { } tracked ) {
            var target = tracked - origin;
            if ( Vector2.DistanceSquared( destination, target ) > 0.05f )
                output[count++] = BattleEffect.Between( routeEnd, tracked, origin, new( 0, 0, 7, 0 ) );
            output[count++] = BattleEffect.Between( tracked, tracked, origin, new( 0, 0, 8, 0 ) );
        }
        output[count++] = BattleEffect.Between( routeEnd, routeEnd, origin, new( 0, 0, 4, 0 ) );
        return count;
    }

    // Where the segment from inside the circle to outside it crosses the circle.
    private static Vector2 ExitPoint( Vector2 inside, Vector2 outside, Vector2 center, float radius ) {
        var direction = outside - inside;
        var offset = inside - center;
        float a = direction.LengthSquared( ), b = Vector2.Dot( offset, direction ), c = offset.LengthSquared( ) - radius * radius;
        if ( a <= 1e-12f ) return outside;
        float t = (-b + MathF.Sqrt( MathF.Max( 0, b * b - a * c ) )) / a;
        return inside + direction * Math.Clamp( t, 0, 1 );
    }

    internal static void Record( GraphicsCommandList commands, PipelineState pipeline, GpuResource instances, uint count,
        Matrix4x4 viewProjection, int width, int height, float halfHeight, bool effects, uint first = 0 ) {
        if ( count == 0 ) return;
        Span<Vector4> constants = stackalloc Vector4[5];
        MemoryMarshal.Write( MemoryMarshal.AsBytes( constants[..4] ), in viewProjection );
        constants[4] = new( width, height, Math.Clamp( height / 740f, 1, 2.5f ), height / (2 * halfHeight) );
        commands.SetGraphicsPipeline( pipeline );
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( constants ) );
        uint stride = effects ? EffectStride : FleetDraw.InstanceStride;
        commands.SetVertexBuffer( effects ? 0u : 1u, instances, stride, (ulong)first * stride );
        commands.Draw( 6, count );
    }
}
