using System.Numerics;
using System.Runtime.InteropServices;
using DXSharp.Graphics;
using DXSharp.Shaders;
using StbImageSharp;

namespace FleetBattler;

internal static class SpaceDraw {
    internal const uint Constants = 63;
    internal static readonly Vector4 Cyan = new( 0.20f, 0.83f, 1.0f, 1 );
    internal static readonly Vector4 Amber = new( 1.0f, 0.58f, 0.24f, 1 );
    internal static readonly Vector4 Neutral = new( 0.81f, 0.88f, 0.66f, 1 );

    // The backdrop shader: sky, orbit tracks, plane markings, the star and the four bodies a system view paints, whose
    // surfaces come from the surface catalog's table.
    // The Sun's brightness from glow.json is compiled in, since the constants are full.
    private static string Shader( SurfaceCatalog surfaces, GlowTuning glow ) =>
        Header + FormattableString.Invariant( $"static const float SunGain = {glow.SunGain:0.0###};\n" ) +
        SpaceMaterials.Hlsl( surfaces ) + GalacticSky.Hlsl + Scene;

    private const string Header = """
        Texture2D<float4> MoonMap : register(t0);
        SamplerState MoonSampler : register(s0);
        cbuffer Scene : register(b0) {
            // The orthographic inverse uses xyz only. Its first two w components carry the render origin's x and y,
            // and its last two carry the Sun's clip depth and projected radius in Sol.
            row_major float4x4 InverseViewProjection;
            float4 Viewport;
            float4 Star;
            float4 Rocky;
            float4 Giant;
            float4 Moon;
            float4 Orbits;
            float4 MoonOrbit;
            float4 Site;
            float4 SiteTint;
            float4 Selected;
            float4 Order;
            float3 BodySpin;
        };

        """;

    private const string Scene = """

        float4 VS(uint id : SV_VertexID) : SV_Position {
            return float4(float2((id << 1) & 2, id & 2) * float2(2,-2) + float2(-1,1), 0.9999, 1);
        }

        float3 Stars(float2 p, float cells, float threshold) {
            float2 q = p * cells, id = floor(q);
            float seed = Hash(id);
            float2 center = 0.2 + 0.6 * float2(Hash(id+17.7), Hash(id+69.1));
            float radius = lerp(0.034, 0.12, seed);
            float core = 1 - smoothstep(radius * 0.22, radius, length(frac(q) - center));
            return step(threshold, seed) * core * lerp(float3(0.41,0.58,0.93), float3(1,0.8,0.52), Hash(id+11.1));
        }

        // The galaxy chart's backdrop, painted flat on the screen.
        float3 ScreenSky(float2 p) {
            float2 dust = p * float2(3.2,5.8) + float2(1.2,-1.8);
            float nebula = saturate(Noise(dust)*0.66 + Noise(dust*2.5)*0.34 - 0.30);
            float band = exp(-abs(p.y - p.x*0.34 + 0.12)*4.1);
            float3 sky = float3(0.008,0.011,0.022) + float3(0.067,0.044,0.096)*nebula*band
                       + float3(0.016,0.058,0.081)*saturate(1-length(p+float2(0.36,-0.23)));
            return sky + (Stars(p, 68, 0.69)*0.39 + Stars(p+0.19, 29, 0.88)*0.74) * .20;
        }

        // Stars on a sphere of radius cells around center, seen along dir, in the sphere's own cell units. Only cells
        // whose star lies near the shell light, so a star is never cut by its cell's edge.
        float3 SphereStars(float3 center, float3 dir, float cells, float threshold) {
            float3 q = center + dir * cells, id = floor(q);
            float seed = Hash3(id);
            float3 star = id + .3 + .4 * float3(Hash3(id + 17.7), Hash3(id + 69.1), Hash3(id + 41.3));
            float3 toStar = star - center;
            float shell = length(toStar);
            float radius = lerp(0.034, 0.12, seed);
            float core = 1 - smoothstep(radius * 0.22, radius, length(q - center - toStar * (cells / shell)));
            return step(threshold, seed) * step(abs(shell - cells), .3) * core
                 * lerp(float3(0.41,0.58,0.93), float3(1,0.8,0.52), Hash3(id + 11.1));
        }

        // How far SkyDirection fans out per unit of p, and so the angle one pixel spans in the middle of the screen.
        static const float SkyLens = .9;

        // The direction a backdrop pixel looks along: the orthographic view's forward, fanned out as if through a lens,
        // so the sky turns with the camera's yaw and tilt but never slides with its pan or zoom, as distant stars don't.
        float3 SkyDirection(float2 p) {
            float3 forward = normalize(mul(float4(0,0,1,0), InverseViewProjection).xyz);
            float3 right = normalize(mul(float4(1,0,0,0), InverseViewProjection).xyz);
            float3 up = normalize(mul(float4(0,1,0,0), InverseViewProjection).xyz);
            return normalize(forward + (right * p.x - up * p.y) * SkyLens);
        }

        // A star's colour from its surface temperature in kelvin: Tanner Helland's fit to a black body, softened toward
        // white the way the eye sees stars, so cool stars read orange and hot ones blue without looking painted.
        float3 StarColor(float kelvin) {
            float t = kelvin / 100;
            float3 c;
            c.r = t <= 66 ? 1 : saturate(1.292936 * pow(t - 60, -0.1332047));
            c.g = t <= 66 ? saturate(0.3900816 * log(t) - 0.6318414) : saturate(1.129891 * pow(t - 60, -0.0755148));
            c.b = t >= 66 ? 1 : t <= 19 ? 0 : saturate(0.5432068 * log(t - 10) - 1.1962541);
            c /= max(dot(c, float3(.2126,.7152,.0722)), 1e-3);
            return lerp(1, c, .6);
        }

        // One layer of point stars. The sky is cut into cells on the six faces of a cube, cells to a face, and a cell
        // holds a star with this chance, placed well inside it so one cell is all a pixel has to read. Brightness
        // follows the counts of a field of stars spread through space, where each halving of brightness brings 2.8 times
        // as many stars (N above L goes as L^-3/2), from faintest up to brightest. A star is drawn as the eye's blur of
        // a point, sized in pixels rather than in sky, so it stays sharp at any window size; a bright star blooms wider.
        float3 StarLayer(float3 dir, float cells, float chance, float faintest, float brightest, float pixelAngle, float salt) {
            float3 a = abs(dir);
            float2 uv;
            float face;
            if (a.x >= a.y && a.x >= a.z) { uv = dir.yz / a.x; face = dir.x > 0 ? 0 : 1; }
            else if (a.y >= a.z) { uv = dir.xz / a.y; face = dir.y > 0 ? 2 : 3; }
            else { uv = dir.xy / a.z; face = dir.z > 0 ? 4 : 5; }
            float2 cell = floor((uv * .5 + .5) * cells);
            float3 key = float3(cell, face * 4099 + salt);
            [branch] if (Hash3(key) > chance) return 0;
            float2 at = (cell + .25 + .5 * float2(Hash3(key + 17.7), Hash3(key + 69.1))) / cells * 2 - 1;
            float3 star = face < 2 ? float3(face == 0 ? 1 : -1, at) : face < 4 ? float3(at.x, face == 2 ? 1 : -1, at.y) : float3(at, face == 4 ? 1 : -1);
            float pixels = length(dir - normalize(star)) / pixelAngle;
            float light = min(faintest * pow(max(Hash3(key + 5.3), 1e-4), -2.0 / 3), brightest);
            float sigma = .55 + .3 * saturate(log2(light + 1));
            float glow = light * exp(-.5 * pixels * pixels / (sigma * sigma)) + .03 * light * light * exp(-pixels * .55);
            // Most stars are cool dwarfs, orange to yellow-white; about one in twelve is a hot blue-white star.
            float h = Hash3(key + 11.1);
            float kelvin = h < .08 ? lerp(9000, 28000, h / .08) : lerp(2900, 7000, pow((h - .08) / .92, .8));
            return StarColor(kelvin) * glow;
        }

        // The Milky Way's unresolved glow: a disc of light along the galactic equator, thicker and warmer toward the
        // centre's bulge, mottled by star clouds and cut by the dark lanes of dust along its middle. band returns how
        // close dir is to the galactic plane, which thickens the faint stars there.
        float3 MilkyWay(float3 dir, float2x3 galaxy, out float band) {
            float3 pole = galaxy[0], center = galaxy[1];
            float latitude = dot(dir, pole);
            float toward = dot(dir, center);
            float width = lerp(.09, .20, saturate(toward) * saturate(toward));
            band = exp(-latitude * latitude / (width * width));
            float3 offset = dir - center;
            float bulge = exp(-dot(offset, offset) / .05);
            float clouds = Fbm3(dir * 7 + 3.1, 4);
            float dust = smoothstep(.48, .72, Fbm3(dir * 11 + 9.4, 4)) * exp(-latitude * latitude / (.05 * .05));
            float light = (band * (.45 + .55 * saturate(toward * .5 + .5)) * (.35 + 1.1 * clouds) + bulge * .9) * (1 - .8 * dust);
            float3 tint = lerp(float3(.80,.86,1.0), float3(1.0,.86,.66), saturate(toward * .5 + .5));
            return tint * light * .055;
        }

        // A system view's sky, fixed to the stars: the Milky Way where it lies for this system and three layers of stars
        // from the few bright ones to the many faint, thickest along the band. A faint near layer of dust drifts against
        // them as the camera's focus moves through the system, at a fixed distance of a few orbits, so following a
        // moving body shows motion.
        float3 CelestialSky(float2 p) {
            float3 dir = SkyDirection(p);
            float pixelAngle = SkyLens / Viewport.y / (1 + SkyLens * SkyLens * dot(p, p));
            float band;
            float3 sky = float3(.003,.004,.008) + MilkyWay(dir, GalacticFrame(frac(Star.w)), band);
            sky += StarLayer(dir, 36, .45, .35, 6.0, pixelAngle, 1);
            sky += StarLayer(dir, 100, .5, .12, 1.2, pixelAngle, 2);
            sky += StarLayer(dir, 240, .18 + .5 * band, .045, .25, pixelAngle, 3);
            float3 focus = float3(InverseViewProjection._14, 0, InverseViewProjection._24) / max(Orbits.z * 3, 1e-3);
            sky += SphereStars(focus * 110, dir, 110, 0.7) * float3(.13,.15,.18);
            return sky;
        }

        // Light the star scatters off the dust in its own plane, the zodiacal light: densest near the star and fading
        // past the outer orbit, brighter where the plane is seen edge-on and the line of sight runs through more of it.
        float3 ZodiacalLight(float2 world, float edgeOn) {
            float distance = length(world - Orbits.xy) / max(Orbits.z, 1e-3);
            float reach = max(Orbits.w / max(Orbits.z, 1e-3), 1) * 2.5;
            float light = .016 * pow(max(distance, .6), -1.3) * exp(-distance / reach) * min(edgeOn, 4);
            return StarColor(Star.w) * light;
        }

        float Line(float distance, float thickness) {
            return 1 - smoothstep(thickness, thickness + Viewport.w * 1.4, abs(distance));
        }

        float Orbit(float2 worldPosition, float2 focus, float axis, float eccentricity) {
            float2 delta = worldPosition - focus + float2(axis * eccentricity, 0);
            delta.y *= rsqrt(1 - eccentricity * eccentricity);
            return Line(length(delta) - axis, Viewport.w * 0.45);
        }

        float3 StarBody(float3 sky, float2 pixel, float4 body) {
            if (body.z <= 0) return sky;
            float2 p = (pixel - body.xy) / body.z;
            [branch] if (any(abs(p) > 3.6)) return sky;
            return StellarSurface(sky, p, length(p), Viewport.z, Star.w);
        }

        // World units per unit of depth along the orthographic view.
        float WorldPerDepth() { return length(mul(float4(0,0,1,0), InverseViewProjection).xyz); }

        // Depth of the orbital plane under a pixel, in the same 0..1 range the ships are drawn in.
        float PlaneDepth(float2 pixel) {
            float2 ndc = pixel / Viewport.xy * float2(2,-2) + float2(-1,1);
            float3 nearPoint = mul(float4(ndc,0,1), InverseViewProjection).xyz;
            float3 ray = mul(float4(0,0,1,0), InverseViewProjection).xyz;
            return -nearPoint.y / ray.y;
        }

        // Bodies are drawn as screen discs, so give each one the depth of a real sphere: the plane depth at its
        // center, pulled toward the eye by the bulge. Ships that pass behind a body then fail the depth test.
        float SphereDepth(float depth, float2 pixel, float4 body, float centerDepth) {
            if (body.z <= 0) return depth;
            float2 p = (pixel - body.xy) / body.z;
            float d2 = dot(p,p);
            if (d2 >= 1) return depth;
            return min(depth, centerDepth - sqrt(1 - d2) * body.z * Viewport.w / WorldPerDepth());
        }

        // How much of the star a point on body's visible surface sees, from 0 in another body's umbra to 1 in full light.
        // Positions are in pixels with z toward the eye. Sol stores clip depth in w, so convert the depth
        // difference to pixels. The board systems already pass depth differences in pixels.
        float Occlusion(float3 surface, float3 toStar, float starAngle, float4 body, float4 occluder, float depthToPixels) {
            if (occluder.z <= 0 || all(occluder == body)) return 1;
            return ShadowOf(surface, toStar, starAngle, float3(occluder.x, -occluder.y, (body.w - occluder.w) * depthToPixels), occluder.z);
        }

        float Sunlight(float2 pixel, float sphereDepth, float4 body) {
            float3 surface = float3(pixel.x, -pixel.y, sphereDepth * body.z);
            bool solar = SiteTint.x > 0.99 && SiteTint.w == 0;
            float depthToPixels = solar ? WorldPerDepth() / Viewport.w : 1;
            float3 star = float3(Star.x, -Star.y, (body.w - (solar ? InverseViewProjection._34 : 0)) * depthToPixels);
            float3 toStar = star - surface;
            float distance = max(length(toStar), 1);
            toStar /= distance;
            float starAngle = max(solar ? InverseViewProjection._44 : Star.z, 1) / distance;
            return Occlusion(surface, toStar, starAngle, body, Giant, depthToPixels)
                 * Occlusion(surface, toStar, starAngle, body, Rocky, depthToPixels)
                 * Occlusion(surface, toStar, starAngle, body, Moon, depthToPixels);
        }

        // A planet or moon: its surface from the style in slot, its rings and atmosphere from the same style. The body is a
        // sphere seen from the camera: frame (from BodyFrame) turns its surface with its spin and leans it, and its rings,
        // with its axis. flatLight lights the disc face-on, for markers that sit on the plane.
        // front is the nearest body surface under the pixel (from SphereDepth): a body behind another is not painted there,
        // whatever order the bodies are drawn in.
        float3 Body(float3 sky, float2 pixel, float4 body, uint slot, float3x3 frame, bool flatLight, bool moonMap, float front) {
            if (body.z <= 0) return sky;
            float2 p = (pixel - body.xy) / body.z;
            [branch] if (any(abs(p) > 2.5)) return sky;
            float d2 = dot(p,p);
            float d = sqrt(d2);
            bool solar = SiteTint.x > 0.99 && SiteTint.w == 0;
            float centerDepth = solar && !flatLight ? body.w : PlaneDepth(body.xy);
            float ownDepth = d2 < 1 ? centerDepth - sqrt(1 - d2) * body.z * Viewport.w / WorldPerDepth() : centerDepth;
            [branch] if (ownDepth > front + 1e-6) return sky;

            float4 ring = SurfaceRing(slot);
            // The rings lie in the equator, so the view's ray meets them where it crosses that plane.
            float3 ringPoint = RingPoint(float2(p.x, -p.y), frame[1]);
            float ringDistance = length(ringPoint);
            float rings = smoothstep(ring.y - .05, ring.y + .01, ringDistance) * (1 - smoothstep(ring.z - .11, ring.z, ringDistance));
            rings *= lerp(1, 0.38 + 0.57 * smoothstep(-0.3,0.7,sin(ringDistance*59.0)), ring.w) * ring.x;
            float3 ringTint = SurfaceRingColor(slot);
            float ringDepth = ringPoint.z;
            float sphereDepth = sqrt(saturate(1-d*d));
            bool ringInFront = ringDepth > sphereDepth;
            if (ring.x > 0 && !ringInFront) sky = lerp(sky, ringTint, rings*0.65);

            float3 n = float3(p.x, -p.y, sphereDepth);
            float2 towardSun = Star.xy - body.xy;
            // The projected star direction supplies the sky-plane components. The third
            // component is the signed projection along the orthographic view direction.
            float towardEye = solar ? (body.w - InverseViewProjection._34) * WorldPerDepth() / Viewport.w : body.w;
            float3 light = normalize(float3(towardSun.x, -towardSun.y, flatLight ? 0 : towardEye) + float3(0,0,0.00001));
            float4 haze = SurfaceHaze(slot);
            if (haze.w > 0) {
                float daylight = smoothstep(-0.19,0.36,dot(normalize(float3(p.x,-p.y,0) + float3(0,0,0.0001)),light));
                sky += haze.rgb*haze.w*exp(-max(d-1,0)*34)*(0.12+0.68*daylight)*0.55;
            }
            // The surface is shaded only under the disc and its soft edge; the halo and rings around it need none of it.
            [branch] if (d >= 1.015) return ring.x > 0 && ringInFront ? lerp(sky, ringTint, rings*0.65) : sky;
            // Another body's shadow on this one: the Moon on Earth in a solar eclipse, or Earth's on the Moon.
            float sunlight = flatLight ? 1 : Sunlight(pixel, sphereDepth, body);
            float3 surface;
            if (moonMap) {
                // The map is equirectangular with longitude 0, the near side, at its center.
                float3 q = mul(frame, n);
                float2 uv = float2(0.5 + atan2(q.x,q.z) / 6.2831853, acos(clamp(q.y,-1,1)) / 3.14159265);
                float3 albedo = MoonMap.SampleLevel(MoonSampler,float2(frac(uv.x),clamp(uv.y,0.002,0.998)),0).rgb;
                surface = pow(saturate(albedo*(0.14 + 0.86*saturate(dot(n, light))*sunlight)),1.0/2.2);
            } else {
                // Sol's own worlds carry no system seed; a generated system's seed rides in the star's temperature.
                surface = ShadeSurface(n, light, frame, slot, frac(Star.w), Viewport.z, sunlight);
            }
            sky = lerp(sky, surface, 1 - smoothstep(0.97,1.015,d));
            if (ring.x > 0 && ringInFront) sky = lerp(sky,ringTint,rings*0.65);
            return sky;
        }

        uint SlotOf(uint packed, uint index) { return (packed >> (index * 6)) & 63; }

        float4 PS(float4 position : SV_Position, out float depth : SV_Depth) : SV_Target {
            float2 pixel = position.xy;
            depth = position.z;
            float2 p = (pixel - 0.5*Viewport.xy) / Viewport.y;
            float3 sky = Viewport.w == 0 ? ScreenSky(p) : CelestialSky(p);

            if (Viewport.w == 0) {
                float2 center = Star.xy + Star.zw*.5 + Rocky.xy;
                float diameter = max(1,min(Star.z,Star.w))*Rocky.z;
                float2 disk = (pixel-center)/diameter/float2(1.17,.98);
                float r = length(disk);
                float angle = atan2(disk.y,disk.x) - r*8.7;
                float lanes = pow(.5 + .5*cos(angle*3),4) * (1-smoothstep(.30,.53,r));
                float dustLane = .27 + .73*Noise(disk*22 + Noise(disk*7)*2.2);
                float halo = exp(-r*6.2);
                float nucleus = exp(-r*r*220);
                sky = sky*.55 + float3(.21,.34,.48)*lanes*dustLane*.43
                    + float3(.58,.28,.13)*halo*.37 + float3(.57,.32,.15)*nucleus*.47;
                return float4(saturate(sky),1);
            }

            float2 ndc = pixel / Viewport.xy * float2(2,-2) + float2(-1,1);
            float3 nearPoint = mul(float4(ndc,0,1), InverseViewProjection).xyz;
            float3 ray = mul(float4(0,0,1,0), InverseViewProjection).xyz;
            float2 world = (nearPoint - ray*(nearPoint.y/ray.y)).xz;
            bool solar = SiteTint.x > 0.99 && SiteTint.w == 0;
            float bodyDepth = SphereDepth(1, pixel, Star, solar ? InverseViewProjection._34 : PlaneDepth(Star.xy));
            bodyDepth = SphereDepth(bodyDepth, pixel, Giant, solar ? Giant.w : PlaneDepth(Giant.xy));
            bodyDepth = SphereDepth(bodyDepth, pixel, Rocky, solar ? Rocky.w : PlaneDepth(Rocky.xy));
            bodyDepth = SphereDepth(bodyDepth, pixel, Moon, solar ? Moon.w : PlaneDepth(Moon.xy));
            if (SiteTint.w == 0 && Site.w > 0) bodyDepth = SphereDepth(bodyDepth, pixel, Site, PlaneDepth(Site.xy));
            depth = min(depth, bodyDepth);
            // Plane markings (selection ring, route, site marker) hide where a body stands in front of the plane.
            float planeVisible = bodyDepth < -nearPoint.y / ray.y ? 0 : 1;
            sky += ZodiacalLight(world, length(ray) / max(abs(ray.y), 1e-3));
            float tracks = Orbit(world,Orbits.xy,Orbits.z,solar ? 0.0167 : 0.16) + Orbit(world,Orbits.xy,Orbits.w,solar ? 0.0484 : 0.12)
                         + Orbit(world,MoonOrbit.xy,MoonOrbit.z,solar ? 0.0549 : 0.08);
            sky += float3(0.066,0.108,0.172) * saturate(tracks);

            float3 starless = sky;
            sky = starless + (StarBody(starless,pixel,Star) - starless) * SunGain;
            if (Star.z > 0) sky += StellarFlare(pixel, Star.xy, Star.z, Viewport.xy) * SunGain;
            // Which styles paint the four bodies: Sol's own, a frontier system's (packed in SiteTint.z), or a
            // skirmish board's classic look.
            uint slots = solar ? (SiteTint.z > .5 ? (uint)(SiteTint.z + .5) : SolarSlots) : SiteTint.w == 0 ? (uint)(SiteTint.z + .5) : ClassicSlots;
            // The camera's axes, from the rows of the orthographic inverse: across, up the screen, and into it.
            float3 right = normalize(InverseViewProjection[0].xyz), up = normalize(InverseViewProjection[1].xyz);
            float3 toward = -normalize(InverseViewProjection[2].xyz);
            float seed = frac(Star.w);
            sky = Body(sky,pixel,Giant,SlotOf(slots,1),BodyFrame(SlotOf(slots,1),BodySpin.y,seed,right,up,toward),false,false,bodyDepth);
            sky = Body(sky,pixel,Rocky,SlotOf(slots,0),BodyFrame(SlotOf(slots,0),BodySpin.x,seed,right,up,toward),false,false,bodyDepth);
            sky = Body(sky,pixel,Moon,SlotOf(slots,2),BodyFrame(SlotOf(slots,2),BodySpin.z,seed,right,up,toward),false,MoonOrbit.w > 0,bodyDepth);
            if (SiteTint.w == 0 && Site.w > 0) {
                float belt = Orbit(world,Orbits.xy,Site.w,solar ? 0.044 : 0.06);
                sky += float3(0.15,0.17,0.22) * belt;
                sky = Body(sky,pixel,Site,SlotOf(slots,3),BodyFrame(SlotOf(slots,3),0,seed,right,up,toward),true,false,bodyDepth);
            }

            if (SiteTint.y > 0.99 && SiteTint.w == 0) {
                float haze = Noise(p*14 + float2(7.3,3.1)) * 0.055;
                float luma = dot(sky,float3(0.22,0.68,0.10));
                return float4(saturate(lerp(sky, luma*float3(0.59,0.8,1.13),0.73)*0.72 + haze*float3(0.31,0.56,0.94)),1);
            }

            float2 marker = world - Site.xy;
            float distanceToSite = length(marker);
            float arc = frac(atan2(marker.x,-marker.y) / 6.2831853 + 1);
            float ring = Line(distanceToSite-Site.z, Viewport.w*0.7);
            float crossMark = Line(abs(marker.x)+abs(marker.y) - Viewport.w*7, Viewport.w*0.85);
            float pulse = 0.65 + 0.35*sin(Viewport.z*3.4);
            float segment = step(0.18, frac(arc*12));
            float progress = step(arc, Site.w) * step(0.001,Site.w);
            sky = lerp(sky, SiteTint.rgb, saturate(ring*(segment*0.45 + progress*0.60) + crossMark*pulse)*SiteTint.w*planeVisible);
            sky += SiteTint.rgb * (1 - saturate(distanceToSite/max(Site.z,0.001))) * (0.085*SiteTint.w*planeVisible);

            float2 selectionDelta = pixel - Selected.xy;
            float selectionRadius = max(Selected.z, 11);
            float selectionRing = 1 - smoothstep(0.55,1.65,abs(length(selectionDelta)-selectionRadius));
            float bracket = step(0.7, max(abs(normalize(selectionDelta + 0.0001).x),abs(normalize(selectionDelta + 0.0001).y)));
            sky = lerp(sky,float3(0.28,0.92,1),selectionRing*bracket*0.56*Selected.w);
            float2 orderVector = Order.xy - Selected.xy;
            float orderT = dot(selectionDelta,orderVector) / max(dot(orderVector,orderVector),0.0001);
            float commandDash = step(0.35,frac(orderT*length(orderVector)/12));
            float route = (1 - smoothstep(0.6,1.6,length(selectionDelta - orderVector*saturate(orderT)))) *
                         step(0,orderT)*step(orderT,1)*commandDash;
            float2 destinationOffset = abs(pixel-Order.xy);
            float destination = 1 - smoothstep(0.8,1.8,abs(destinationOffset.x+destinationOffset.y-9));
            float3 orderTint = Order.w == 4 ? float3(1,0.48,0.21) : Order.w == 3 ? float3(0.62,1,0.63) : float3(0.30,0.87,0.96);
            sky = lerp(sky,orderTint,saturate((route*0.73*step(Order.z,1.0)+destination)*min(1,Order.z))*planeVisible);
            return float4(saturate(sky),1);
        }
        """;

    internal static SampledTexture2D LoadMoon( GraphicsDevice device, GraphicsCommandList commands, string? path ) {
        if ( path is null ) return device.CreateSampledTexture2D( commands, 1, 1, [255, 255, 255, 255], srgb: true );
        using var stream = File.OpenRead( path );
        var info = ImageInfo.FromStream( stream );
        if ( info is not { Width: > 0 and <= 4096, Height: > 0 and <= 2048 } size || size.Width != 2 * size.Height )
            throw new InvalidDataException( "The Moon map must be a 2:1 equirectangular image no larger than 4096 by 2048." );
        stream.Position = 0;
        var pixels = ImageResult.FromStream( stream, ColorComponents.RedGreenBlueAlpha );
        if ( pixels.Width != size.Width || pixels.Height != size.Height )
            throw new InvalidDataException( "The Moon map dimensions changed during decoding." );
        return device.CreateSampledTexture2D( commands, (uint)pixels.Width, (uint)pixels.Height, pixels.Data, srgb: true );
    }

    internal static PipelineState CreatePipeline( GraphicsDevice device, RootSignature root, ShaderCompiler compiler ) {
        string source = Shader( SurfaceCatalog.Current, GlowTuning.Current );
        return device.CreateGraphicsPipeline( root, compiler.Compile( source, "VS", "vs_6_0" ),
            compiler.Compile( source, "PS", "ps_6_0" ), PixelFormat.Rgba8Unorm, depthEnabled: true );
    }

    // The selection ring's radius in world units. The shader never draws it smaller than SelectionRingPixels (the 11 in
    // its selectionRadius).
    internal static float SelectionRadius( FleetSimulation fleet, FleetSelection selected ) =>
        selected.IsShip ? 2.8f : 3.5f + MathF.Sqrt( fleet.ShipCount( selected.Squad ) ) * 2.3f;

    internal const float SelectionRingPixels = 11;

    static BodyPose VisualPose( FleetSimulation fleet, ReadOnlySpan<BodyPose> prepared, int body, float interpolation ) =>
        prepared.IsEmpty ? fleet.VisualBody( body, interpolation ) : prepared[body];

    internal static void Record( GraphicsCommandList commands, PipelineState pipeline, SampledTexture2D moon, bool useMoonMap, FleetSimulation fleet, FleetSelection selected,
        Matrix4x4 viewProjection, Matrix4x4 inverse, int width, int height, float halfHeight, bool showSelection = true, float interpolation = 1,
        WorldPoint origin = default, ReadOnlySpan<BodyPose> visualBodies = default ) {
        // Every position the shader sees is relative to origin, the point the matrices were built around.
        float r = fleet.BoardRadius;
        float seconds = ComputeTraffic.RenderTime( fleet.WorldTick, interpolation );
        var bodies = fleet.Bodies;
        float worldPerPixel = halfHeight * 2 / height;
        var dimensions = new Vector2( width, height );
        var center = CommandSelection.Project( fleet.VisualCenter( selected, interpolation ), origin, viewProjection, dimensions );
        var plan = fleet.Plan( selected );
        var target = CommandSelection.Project( plan.Target >= 0 ? fleet.VisualPosition( plan.Target, interpolation ) : plan.Destination,
            origin, viewProjection, dimensions );
        int side = fleet.Capturing >= 0 ? fleet.Capturing : fleet.Owner;
        var tint = side switch { 0 => Cyan, 1 => Amber, _ => Neutral };
        float progress = fleet.CaptureTicks > 0 ? (float)fleet.CaptureTicks / FleetSimulation.CaptureDuration : fleet.Owner >= 0 ? 1 : 0;
        Span<Vector4> values = stackalloc Vector4[16];
        MemoryMarshal.CreateReadOnlySpan( ref inverse, 1 ).CopyTo( MemoryMarshal.Cast<Vector4, Matrix4x4>( values[..4] ) );
        values[0].W = (float)origin.X;
        values[1].W = (float)origin.Y;
        values[4] = new( width, height, seconds, worldPerPixel );
        var towardEye = -Vector3.Normalize( Vector3.TransformNormal( Vector3.UnitZ, inverse ) );
        var star = VisualPose( fleet, visualBodies, 0, interpolation ).Center;
        for ( int i = 0; i < CelestialSystem.OuterBelt; ++i ) {
            var pose = VisualPose( fleet, visualBodies, i, interpolation );
            var projected = CelestialSystem.Project( pose, origin, r, viewProjection, width, height, halfHeight,
                minPixels: CelestialSystem.MinBodyPixels( fleet, i ) );
            // The plane's x and y are the matrices' x and z, and height is their y (see CameraFrame).
            if ( fleet.TrueScale ) {
                if ( i == 0 ) {
                    values[2].W = projected.W;
                    values[3].W = pose.Radius / worldPerPixel;
                }
                if ( projected.W is < 0 or > 1 ) projected.Z = 0;
            } else {
                var direction = WorldPoint.Delta( star, pose.Center );
                projected.W = (direction.X * towardEye.X + direction.Y * towardEye.Z + direction.Z * towardEye.Y) / worldPerPixel;
            }
            // The star's w is its temperature; a generated system adds its surface seed as the fraction, which the
            // star shader cannot see and the planet shader reads back with frac().
            if ( i == 0 ) projected.W = fleet.TrueScale ? fleet.Physical.TemperatureK : fleet.SystemIndex >= CelestialSystem.AuthoredCount
                ? Exoplanets.Get( fleet.SystemIndex ).Temperature + SurfaceCatalog.SystemSeed( fleet.SystemIndex ) : 5772;
            values[5 + i] = projected;
        }
        var sun = bodies[0].Center - origin;
        values[9] = new( sun.X, sun.Y, (fleet.IsSol ? SolarCatalog.Get( 1 ).Axis : fleet.SystemIndex >= CelestialSystem.AuthoredCount ? Exoplanets.Get( fleet.SystemIndex ).InnerAxis : CelestialSystem.RockyAxis) * r, (fleet.IsSol ? SolarCatalog.Get( 2 ).Axis : fleet.SystemIndex >= CelestialSystem.AuthoredCount ? Exoplanets.Get( fleet.SystemIndex ).OuterAxis : CelestialSystem.GiantAxis) * r );
        var earth = VisualPose( fleet, visualBodies, 1, interpolation ).Center - origin;
        values[10] = new( earth.X, earth.Y, (fleet.IsSol ? SolarCatalog.Get( 3 ).Axis : CelestialSystem.MoonAxis) * r, useMoonMap ? 1 : 0 );
        if ( fleet.TrueScale ) {
            // Sol draws tilted orbit tracks in ComputeOrbitTracks, so the backdrop's flat
            // rings stand down: a ring of negative size is never within a line's width of any point.
            float none = -100 * worldPerPixel;
            values[9].Z = values[9].W = values[10].Z = none;
        }
        var site = fleet.Site - origin;
        values[11] = new( site.X, site.Y, fleet.SiteRadius, progress );
        if ( fleet.TrueScale ) values[11] = Vector4.Zero;
        else if ( fleet.Frontier ) {
            var belt = CelestialSystem.Project( VisualPose( fleet, visualBodies, CelestialSystem.OuterBelt, interpolation ), origin, r, viewProjection, width, height, halfHeight );
            if ( fleet.ChartOnly ) belt.Z = 0;
            values[11] = belt with { W = CelestialSystem.BeltAxis * r };
        }
        values[12] = fleet.TrueScale ? new Vector4( 1, 0, 0, 0 ) : fleet.ChartOnly ? new Vector4( 0, 1, 0, 0 ) : fleet.Frontier ? Vector4.Zero : tint;
        // A frontier system outside Sol names the surface styles of its four bodies, six bits each; the packed word is
        // under 2^24, so the float carries it exactly. Sol leaves it zero and paints its own bodies.
        if ( fleet.Frontier && !fleet.IsSol ) values[12].Z = SurfaceCatalog.ForSystem( fleet.SystemIndex ).Packed;
        values[13] = new( center.X, center.Y, SelectionRadius( fleet, selected ) / worldPerPixel, showSelection ? 1 : 0 );
        float orderMode = !showSelection || plan.Order == FlightOrder.Idle ? 0
            : !fleet.Frontier ? 1 : 0;
        values[14] = new( target.X, target.Y, orderMode, (float)plan.Order );
        values[15] = new( fleet.BodySpin( 1, interpolation, 26 ), fleet.BodySpin( 2, interpolation, 12 ), fleet.BodySpin( 3, interpolation, 936 ), 0 );
        Draw( commands, pipeline, moon, values );
    }

    internal static void RecordGalaxy( GraphicsCommandList commands, PipelineState pipeline, SampledTexture2D moon, int width, int height, bool frontier, GalaxyView chart = default ) {
        Span<Vector4> values = stackalloc Vector4[16];
        values.Clear( );
        values[4] = new( width, height, 0, 0 );
        values[5] = FleetHud.GalaxyAreaPixel( width, height, frontier );
        values[6] = new( chart.Offset.X * width, chart.Offset.Y * height, chart.Scale, 0 );
        Draw( commands, pipeline, moon, values );
    }

    private static void Draw( GraphicsCommandList commands, PipelineState pipeline, SampledTexture2D moon, ReadOnlySpan<Vector4> values ) {
        commands.SetGraphicsPipeline( pipeline );
        commands.SetGraphicsConstants( MemoryMarshal.Cast<Vector4, uint>( values )[..(int)Constants] );
        commands.SetGraphicsTexture( moon, 1 );
        commands.Draw( 3 );
    }
}
