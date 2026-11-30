namespace FleetBattler;

// Shared shader functions for drawing bodies: noise, the procedural planet surfaces that SurfaceCatalog styles, and the
// Sun's disc and flare. Both the system backdrop (SpaceDraw) and the HUD's planet sprites (HudRenderer) include it, so
// every planet, wherever it is drawn, is painted by the same code from the same table.
//
// Directions are in the view's frame: x to the right, y up, z toward the viewer. BodyFrame turns them into a body's own
// frame (y through its north pole), so a surface turns with the body and leans with its axis wherever the camera is.
internal static class SpaceMaterials {
    // The shader source for this catalog: its style and pole tables first, then the functions that read them.
    internal static string Hlsl( SurfaceCatalog catalog ) => Noise + catalog.Hlsl( ) + BodyAxes.Hlsl( catalog ) + Surfaces + Stellar;

    private const string Noise = """
        float Hash(float2 p) {
            float3 q = frac(p.xyx * 0.1031);
            q += dot(q, q.yzx + 33.33);
            return frac((q.x + q.y) * q.z);
        }

        float Noise(float2 p) {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3 - 2*f);
            return lerp(lerp(Hash(i), Hash(i + float2(1,0)), f.x),
                        lerp(Hash(i + float2(0,1)), Hash(i + 1), f.x), f.y);
        }

        float Hash3(float3 p) {
            p = frac(p * 0.1031);
            p += dot(p, p.zyx + 31.32);
            return frac((p.x + p.y) * p.z);
        }

        // Value noise on a sphere's direction, so a surface has no seam at the date line and no pinch at the poles.
        float Noise3(float3 p) {
            float3 i = floor(p), f = frac(p);
            f = f * f * (3 - 2*f);
            float a = Hash3(i), b = Hash3(i + float3(1,0,0)), c = Hash3(i + float3(0,1,0)), d = Hash3(i + float3(1,1,0));
            float e = Hash3(i + float3(0,0,1)), g = Hash3(i + float3(1,0,1)), h = Hash3(i + float3(0,1,1)), k = Hash3(i + 1);
            return lerp(lerp(lerp(a,b,f.x), lerp(c,d,f.x), f.y), lerp(lerp(e,g,f.x), lerp(h,k,f.x), f.y), f.z);
        }

        // Value noise and its gradient, for bump mapping without sampling the noise three more times: the value in w and
        // d(value)/dp in xyz.
        float4 NoiseD3(float3 p) {
            float3 i = floor(p), f = frac(p);
            float3 u = f * f * (3 - 2*f), du = 6 * f * (1 - f);
            float a = Hash3(i), b = Hash3(i + float3(1,0,0)), c = Hash3(i + float3(0,1,0)), d = Hash3(i + float3(1,1,0));
            float e = Hash3(i + float3(0,0,1)), g = Hash3(i + float3(1,0,1)), h = Hash3(i + float3(0,1,1)), k = Hash3(i + 1);
            float kb = b - a, kc = c - a, ke = e - a, kbc = a - b - c + d, kbe = a - b - e + g, kce = a - c - e + h;
            float kbce = -a + b + c - d + e - g - h + k;
            float value = a + kb*u.x + kc*u.y + ke*u.z + kbc*u.x*u.y + kbe*u.x*u.z + kce*u.y*u.z + kbce*u.x*u.y*u.z;
            float3 gradient = du * float3(kb + kbc*u.y + kbe*u.z + kbce*u.y*u.z,
                                          kc + kbc*u.x + kce*u.z + kbce*u.x*u.z,
                                          ke + kbe*u.x + kce*u.y + kbce*u.x*u.y);
            return float4(gradient, value);
        }

        // Fbm3 with its gradient in xyz, in the same octaves, so Fbm3(p, n) equals FbmD3(p, n).w.
        float4 FbmD3(float3 p, int octaves) {
            float4 sum = 0;
            float amplitude = .5, total = 0, scale = 1;
            for (int i = 0; i < octaves; ++i) {
                float4 n = NoiseD3(p);
                sum += amplitude * float4(n.xyz * scale, n.w);
                total += amplitude;
                p = p * 2.03 + float3(17.1, 9.2, 3.7);
                scale *= 2.03;
                amplitude *= .5;
            }
            return sum / total;
        }

        float Fbm3(float3 p, int octaves) {
            float sum = 0, amplitude = .5, total = 0;
            for (int i = 0; i < octaves; ++i) {
                sum += amplitude * Noise3(p);
                total += amplitude;
                p = p * 2.03 + float3(17.1, 9.2, 3.7);
                amplitude *= .5;
            }
            return sum / total;
        }

        """;

    private const string Surfaces = """
        // A field of craters, one per cell where the cell's roll allows: bowls below the plain, a raised rim at the edge.
        // Returns the height's gradient in xyz and the height in w, so the caller can bend the normal without sampling
        // the field again. A crater reaches at most half a cell from its center, so only the 2x2x2 cells nearest p can
        // touch it: eight cells a pixel rather than twenty-seven.
        float4 CraterField(float3 p, float density) {
            float3 cell = floor(p - .5);
            float4 result = 0;
            [unroll] for (int z = 0; z <= 1; ++z)
            [unroll] for (int y = 0; y <= 1; ++y)
            [unroll] for (int x = 0; x <= 1; ++x) {
                float3 id = cell + float3(x, y, z);
                float3 center = id + float3(Hash3(id), Hash3(id + 7.7), Hash3(id + 3.1));
                // Radius up to .34, felt out to 1.45 radii: under half a cell.
                float radius = .12 + .22 * Hash3(id + 1.9);
                float3 offset = p - center;
                float span = length(offset);
                float d = span / radius;
                if (Hash3(id + 5.3) <= density && d < 1.45) {
                    float bowl = d < 1 ? .55 * (d*d - 1) : 0;
                    float slope = d < 1 ? 1.1 * d : 0;
                    float rim = .32 * exp(-(d - 1) * (d - 1) * 36);
                    slope += rim * -72 * (d - 1);
                    result.w += bowl + rim;
                    result.xyz += slope * offset / max(span * radius, 1e-4);
                }
            }
            return result;
        }

        float4 SurfaceRow(uint slot, uint row) { return SurfaceTable[min(slot, 63u) * SurfaceRows + row]; }

        // The atmosphere a slot's style draws at the limb: color in rgb and thickness in w.
        float4 SurfaceHaze(uint slot) { return SurfaceRow(slot, 3); }
        // A slot's rings: opacity, inner and outer radius in planet radii, and banding.
        float4 SurfaceRing(uint slot) { return SurfaceRow(slot, 6); }
        float3 SurfaceRingColor(uint slot) { return SurfaceRow(slot, 7).rgb; }

        float3 ToLinear(float3 color) { return pow(max(color, 0), 2.2); }

        // How much of the star a surface point sees past one sphere (center, radius), from 0 in its umbra to 1 in full
        // light. toStar is a unit vector; starAngle is the star's angular radius, which widens the penumbra with distance
        // behind the sphere. Any frame and unit will do, as long as all four share them.
        float ShadowOf(float3 surface, float3 toStar, float starAngle, float3 center, float radius) {
            float3 offset = center - surface;
            float along = dot(offset, toStar);
            if (radius <= 0 || along <= 0) return 1;
            float miss = length(offset - toStar * along);
            float spread = max(along * starAngle, radius * .03);
            float shade = smoothstep(radius - spread, radius + spread, miss);
            return lerp(1, shade, saturate(radius * radius / (spread * spread)));
        }

        // A body's own axes in the view's frame, as the rows of the matrix that turns a view direction into the body's
        // frame: x and z on its equator (longitude 0 along z, east along x), y through its north pole. The pole comes
        // from SurfacePoles; an archetype's lean turns by the generated system's seed. spin turns the body about its pole.
        // right, up and toward are the camera's axes in world space. BodyAxes.Frame is the same construction on the CPU.
        float3x3 BodyFrame(uint slot, float spin, float seed, float3 right, float3 up, float3 toward) {
            float4 entry = SurfacePoles[min(slot, 63u)];
            float3 pole = entry.xyz;
            if (entry.w > 0) {
                float lean = seed * 6.2831853;
                float cl = cos(lean), sl = sin(lean);
                pole = float3(pole.x*cl - pole.z*sl, pole.y, pole.x*sl + pole.z*cl);
            }
            float3 helper = abs(pole.z) < .9 ? float3(0,0,1) : float3(1,0,0);
            float3 x0 = normalize(cross(helper, pole));
            float3 z0 = cross(x0, pole);
            float c = cos(spin), s = sin(spin);
            float3x3 world = float3x3(x0*c - z0*s, pole, z0*c + x0*s);
            return mul(world, transpose(float3x3(right, up, toward)));
        }

        // Where the view's ray through p crosses a body's equatorial plane, the plane its rings lie in. p is in body radii
        // across the screen (x right, y up); pole is the body's north pole in the view's frame (BodyFrame's middle row).
        // The result's length is the distance from the center in body radii and its z how far the point sits toward the
        // eye. Rings seen exactly edge-on keep a sliver of width, as their real thickness would give them.
        float3 RingPoint(float2 p, float3 pole) {
            float towardEye = abs(pole.z) < .02 ? (pole.z < 0 ? -.02 : .02) : pole.z;
            return float3(p, -(pole.x*p.x + pole.y*p.y) / towardEye);
        }

        // The lit color of a body's surface at sphere normal n, as a display color.
        // - light: unit direction toward the star in the same frame.
        // - frame: the body's axes from BodyFrame; seed: a per-system offset in [0, 1) for generated worlds; time: seconds,
        //   which moves clouds and storms.
        // - sunlight: the share of the star the point sees, below 1 where another body's shadow falls on it.
        float3 ShadeSurface(float3 n, float3 light, float3x3 frame, uint slot, float seed, float time, float sunlight) {
            float4 s0 = SurfaceRow(slot, 0), s1 = SurfaceRow(slot, 1), s2 = SurfaceRow(slot, 2), s3 = SurfaceRow(slot, 3);
            float4 s4 = SurfaceRow(slot, 4), s5 = SurfaceRow(slot, 5);
            uint pattern = (uint)(s0.w + .5);
            float relief = s1.w, craters = s2.w, clouds = s4.x, caps = s4.y, bands = s4.z;
            // A generated world nudges its colors as well as its noise, so two of one archetype differ at a glance.
            float3 shift = 1 + (float3(frac(seed * 7.31), frac(seed * 3.17), frac(seed * 5.71)) - .5) * (seed > 0 ? .18 : 0);
            float3 low = ToLinear(saturate(s0.rgb * shift)), high = ToLinear(saturate(s1.rgb * shift)), accent = ToLinear(s2.rgb);
            float3 haze = ToLinear(s3.rgb);

            // Turn the view direction into the body's own frame, so its features turn and lean with it.
            float3 q = mul(frame, n);
            float base = s4.w * 1.618 + seed * 31.7;
            float3 o = float3(base * 7.13, base * 3.71, base * 5.27);
            float latitude = q.y;

            float3 albedo = low;
            float3 gradient = 0;
            float specular = 0, glow = 0, cloud = 0, limbDark = 0, bump = 0;
            float3 glowColor = float3(1, .72, .36);
            float glowByDay = .15;

            // One pattern per body, so the branch is the same for every pixel of it and only that pattern's noise runs.
            [branch] if (pattern == 6) {
                // Banded: latitude bands bent by turbulence, finer streaks drifting with time, and an optional storm.
                float warp = Fbm3(q * float3(2, 6, 2) + o, 4);
                float y = latitude + (warp - .5) * (.10 + .14 * bands);
                float streak = Fbm3(q * float3(6, 34, 6) + o + float3(time * .004, 0, 0), 3);
                float belt = .5 + .5 * sin(y * (8 + 26 * bands) + (streak - .5) * 4);
                albedo = lerp(low, high, saturate(belt * (.55 + .45 * bands) + (streak - .5) * .5 + .5 * (1 - bands) * .4));
                if (s5.z > 0) {
                    float longitude = atan2(q.x, q.z);
                    float across = atan2(sin(longitude - s5.y), cos(longitude - s5.y)) * sqrt(saturate(1 - latitude*latitude));
                    float2 e = float2(across / (s5.z * 2.1), (latitude - s5.x) / s5.z);
                    float r = length(e);
                    float swirl = .5 + .5 * sin(r * 13 - atan2(e.y, e.x) * 2 + streak * 4);
                    albedo = lerp(albedo, accent * (.75 + .35 * swirl), 1 - smoothstep(.62, 1.05, r));
                }
                albedo *= lerp(1, .7, smoothstep(.62, .96, abs(latitude)));
                limbDark = .55;
            } else [branch] if (pattern == 4) {
                // Hazy: a smooth cloud deck with faint, slow bands; nothing of the ground shows.
                float deck = Fbm3(q * float3(2, 5, 2) + o + float3(time * .002, 0, 0), 4);
                float y = latitude + (deck - .5) * .3;
                float belt = .5 + .5 * sin(y * (5 + 10 * bands));
                albedo = lerp(low, high, saturate(deck * .7 + belt * bands * .6 + .15));
                limbDark = .35;
            } else [branch] if (pattern == 2) {
                // Ocean: continents above sea level, deserts and green lowlands, ice caps, then clouds over all of it.
                float land = Fbm3(q * 1.9 + o, 6);
                float sea = lerp(.58, .46, relief);
                float coast = smoothstep(sea, sea + .012, land);
                float elevation = saturate((land - sea) / (1 - sea));
                // Deserts gather in the subtropics, about 25 degrees from the equator.
                float dry = smoothstep(.45, .62, Fbm3(q * 3.1 + o + 11, 4) + .25 * exp(-pow((abs(latitude) - .42) / .15, 2)) - .08);
                float3 ground = lerp(high, accent, dry) * (.85 + .3 * elevation);
                float3 water = lerp(low * .7, low * 1.6 + .01, smoothstep(sea - .07, sea, land));
                albedo = lerp(water, ground, coast);
                float cap = smoothstep(1 - caps * 1.1, 1 - caps * .8, abs(latitude) + .08 * Fbm3(q * 9 + o, 3));
                albedo = lerp(albedo, float3(.86, .9, .94), cap);
                specular = (1 - coast) * (1 - cap);
                // City lights: settled regions are broad and soft, the towns in them fine points that crowd the coasts.
                // Each point is a value-noise peak raised to a high power, so the night side reads as specks, not patches.
                float settled = smoothstep(.45, .72, Fbm3(q * 3.3 + o + 3, 3)) * (1 - dry * .85);
                float shore = 1 - smoothstep(sea + .012, sea + .1, land);
                float towns = pow(Noise3(q * 48 + o + 5), 10) * 2.2 + pow(Noise3(q * 105 + o + 8), 14) * 1.6;
                glowByDay = 0;
                glow = s5.w * coast * (1 - cap) * settled * (.4 + .6 * shore) * (saturate(towns) * .3 + .025);
                float3 wind = q * float3(3, 7, 3) + float3(time * .006, 0, 0);
                float warp = Fbm3(wind * .7 + o, 3);
                cloud = clouds * smoothstep(.48, .74, Fbm3(wind + warp * 1.8 + o, 5));
                bump = relief * coast * .6;
                if (bump > 0) gradient = FbmD3(q * 6 + o, 3).xyz * 6 * .08;
            } else [branch] if (pattern == 5) {
                // Icy: bright ice crossed by dark cracks, with a few soft craters and tinted polar frost.
                float ridge = 1 - abs(2 * Fbm3(q * 3.3 + o, 5) - 1);
                float cracks = smoothstep(.90, .985, ridge) + .5 * smoothstep(.93, .99, 1 - abs(2 * Fbm3(q * 7.9 + o + 4, 4) - 1));
                float mottling = Fbm3(q * 4 + o + 9, 4);
                albedo = lerp(low, high, smoothstep(.3, .75, mottling));
                albedo = lerp(albedo, accent, saturate(cracks) * .8);
                float4 field = CraterField(q * 5 + o, craters);
                gradient = field.xyz * .04;
                albedo *= 1 + field.w * .2;
                float cap = smoothstep(1 - caps, 1 - caps * .6, abs(latitude));
                albedo = lerp(albedo, high * float3(1, .97, .95), cap);
                bump = .3 + relief;
            } else [branch] if (pattern == 3) {
                // Volcanic: sulphur plains with dark, hot calderas and bright frost halos around them.
                float plains = Fbm3(q * 3 + o, 5);
                albedo = lerp(low, high, smoothstep(.3, .7, plains));
                float4 vents = CraterField(q * 6 + o + 2.7, .55);
                float caldera = saturate(-vents.w * 1.6);
                float halo = saturate(vents.w * 2.5);
                albedo = lerp(albedo, high * 1.1, halo * .4);
                albedo = lerp(albedo, accent, caldera);
                glow = s5.w * caldera * (.6 + .4 * Noise3(q * 30 + o + time * .2));
                glowColor = float3(1, .42, .12);
                gradient = vents.xyz * .03;
                bump = relief;
            } else {
                // Cratered and Desert: rough ground, dark basins or albedo marks, craters at two scales, and caps.
                float ground = Fbm3(q * 3 + o, 5);
                float basins = smoothstep(.52, .40, Fbm3(q * 1.3 + o + 21, 4));
                float4 big = CraterField(q * 3.2 + o, craters * .9);
                float4 small = CraterField(q * 9.5 + o + 13, craters);
                albedo = lerp(low, high, smoothstep(.28, .78, ground + (big.w + small.w * .4) * .35));
                albedo = lerp(albedo, accent, basins * (pattern == 1 ? .75 : .6));
                // Fresh craters throw bright rays and rims; old basins stay dark.
                albedo *= 1 + saturate(big.w) * .35 + saturate(small.w) * .2;
                if (pattern == 1) {
                    float cap = smoothstep(1 - caps * 1.2, 1 - caps * .7, abs(latitude) + .06 * Fbm3(q * 8 + o, 3));
                    albedo = lerp(albedo, float3(.9, .88, .86), cap);
                }
                float3 roughness = FbmD3(q * 7 + o, 3).xyz * 7;
                gradient = roughness * relief * .09 + (big.xyz * 3.2 + small.xyz * 9.5 * .5) * craters * .012;
                bump = 1;
            }

            // Bend the normal by the ground's slope, in the body's frame, then turn it back into the view's.
            float3 bodyNormal = q;
            if (bump > 0) {
                float3 tangential = gradient - dot(gradient, q) * q;
                bodyNormal = normalize(q - tangential * bump);
            }
            float3 normal = mul(bodyNormal, frame);

            // The terminator follows the smooth sphere, so bumps never light the night side.
            float sun = dot(n, light);
            float day = smoothstep(-.08, .18, sun) * sunlight;
            float diffuse = saturate(dot(normal, light)) * day;
            float3 color = albedo * (diffuse + .012);
            if (specular > 0) {
                float3 halfway = normalize(light + float3(0, 0, 1));
                color += float3(.55, .62, .68) * specular * pow(saturate(dot(n, halfway)), 70) * day;
            }
            if (cloud > 0) {
                float3 cloudLit = float3(.92, .94, .97) * (saturate(sun) * sunlight * .95 + .02);
                color = lerp(color * (1 - cloud * .35), cloudLit, cloud);
            }
            if (limbDark > 0) color *= lerp(1 - limbDark, 1, pow(saturate(n.z), .45));
            // City lights show only past the terminator; lava still shows a little by day. Clouds dim both.
            color += glowColor * glow * lerp(1, glowByDay, smoothstep(-.1, .12, sun) * sunlight) * (1 - cloud * .8);
            // Daylight scatters in the atmosphere toward the limb.
            float rim = pow(1 - saturate(n.z), 3);
            color += haze * s3.w * rim * smoothstep(-.25, .4, sun) * sunlight * 1.2;
            return pow(saturate(color), 1 / 2.2);
        }

        """;

    private const string Stellar = """
        float3 StellarSurface(float3 sky, float2 p, float radius, float time, float kelvin) {
            float a = atan2(p.y,p.x);
            float limb = max(radius - 1,0);
            float loops = 0;
            const float3 activeRegions = float3(-2.3,-.77,.40);
            float plasma = 0;
            [unroll] for(int i = 0; i < 3; ++i) {
                float center = activeRegions[i] + .18*sin(time*.04+i);
                float angle = atan2(sin(a-center),cos(a-center));
                float pulse = .22+.78*smoothstep(.23,.74,.5+.5*sin(time*.115+i*2.03));
                float shear = angle + limb*(.17 + .11*sin(i*2.1));
                float stream = exp(-pow(shear/(.055 + limb*.36),2)) * exp(-limb/(.10 + .25*pulse));
                float strands = .25 + .75*pow(.5+.5*sin(shear*113 + Noise(p*8 + time*.02)*8),3);
                plasma += stream*strands*pulse;
                [unroll] for(int strand = 0; strand < 4; ++strand) {
                    float shift = (strand-1.5)*.023;
                    float across = (angle-shift)/(.13+strand*.016);
                    float arch = (.09 + strand*.042 + .08*pulse)*sqrt(saturate(1-across*across));
                    loops += exp(-abs(limb-arch)*(63+strand*19)) *
                        (1-smoothstep(.89,1.06,abs(across))) * pulse * .25;
                }
            }
            float magnetic = pow(.5 + .5*sin(a*17 + Noise(p*5)*4),3);
            float corona = exp(-limb*(3.4+magnetic*2)) * (.12+.21*magnetic);
            float field = (1-smoothstep(2.3,3.55,radius));
            sky += (float3(1,.32,.08)*(corona + .69*loops) + float3(1,.52,.12)*plasma*.85)*field;
            sky += float3(.96,.46,.10)*exp(-limb*7.8)*.09*field;
            if (radius > 1.02) return sky;
            float view = sqrt(saturate(1-radius*radius));
            float2 surface = float2(atan2(p.x,view) + time*.033, asin(clamp(p.y,-1,1)));
            float2 shear = float2(Noise(surface*9 + time*.013),Noise(surface*12-5.2));
            float2 flow = surface + shear*.14;
            float plasmaLanes = Noise(flow*24)*.57 + Noise(flow*53)*.31 + Noise(flow*99)*.12;
            float granules = Noise(flow*154)*.07;
            float active = Noise(surface*4.4 + float2(9.7,1.8));
            float heat = smoothstep(.20,.83,plasmaLanes + granules + .14*active);
            float3 warm = lerp(float3(.59,.19,.033),float3(.82,.34,.075),saturate((kelvin-3400)/3100));
            float3 hot = lerp(float3(1,.60,.22),float3(1,.93,.68),saturate((kelvin-3400)/3100));
            float magneticRim = pow(1-view,4.4)*(.20+.80*Noise(flow*38));
            float3 disk = lerp(warm,hot,heat)*(.71+.29*view) + float3(1,.55,.14)*magneticRim*.26;
            return lerp(sky,disk,1-smoothstep(.984,1.018,radius));
        }

        float3 StellarFlare(float2 pixel, float2 sun, float radius, float2 size) {
            if (any(sun < -radius*.45) || any(sun > size + radius*.45)) return 0;
            float2 center = size*.5;
            float2 uv = (pixel-sun)/max(radius,4);
            float streak = exp(-abs(uv.x)*.6 - abs(uv.y)*28) * .095;
            float2 axis = center-sun;
            float ghost = exp(-length(pixel-(center+.48*axis))/max(size.y*.024,1)*2.8);
            float halo = abs(length(pixel-(center+.83*axis))/max(size.y*.056,1)-1);
            return float3(1,.44,.19)*streak + float3(.15,.41,.47)*(ghost*.16 + exp(-halo*32)*.05);
        }

        """;
}
