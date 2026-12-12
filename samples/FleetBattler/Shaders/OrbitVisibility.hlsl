cbuffer View : register(b0) {
    row_major float4x4 ViewProjection;
    float4 Viewport; // pixels, arc count, segments per arc
};

struct Arc { float4 pivot; float4 radial; float4 tangent; };
struct Line { float4 segment; float4 style; float4 lift; };
RWStructuredBuffer<Arc> Arcs : register(u0);
RWStructuredBuffer<Line> Lines : register(u1);

float3 OnArc(Arc arc, float angle) {
    // cos(angle) - 1, evaluated without subtracting two nearly equal floats at close zoom.
    float halfSine = sin(angle * 0.5);
    return arc.pivot.xyz + arc.radial.xyz * (-2 * halfSine * halfSine) + arc.tangent.xyz * sin(angle);
}

float3 Project(float3 position, float w) {
    return mul(float4(position.xzy, w), ViewProjection).xyz;
}

[numthreads(32, 1, 1)]
void ExpandOrbits(uint3 thread : SV_DispatchThreadID) {
    if (thread.x >= (uint)Viewport.z) return;
    Arc arc = Arcs[thread.x];
    uint capacity = (uint)Viewport.w;
    uint first = thread.x * capacity, count = 0;
    float3 accelerationBound = abs(Project(arc.radial.xyz, 0)) + abs(Project(arc.tangent.xyz, 0));
    float2 pending[18];
    pending[0] = float2(-arc.pivot.w, arc.pivot.w);
    // An empty arc (a system with fewer orbits than the buffer holds) emits nothing.
    int depth = arc.pivot.w > 0 ? 1 : 0;
    [loop] for (int visit = 0; visit < 96 && depth > 0 && count < capacity; ++visit) {
        float2 interval = pending[--depth];
        float middle = (interval.x + interval.y) * 0.5;
        float3 a = OnArc(arc, interval.x), b = OnArc(arc, interval.y);
        float3 p = Project(a, 1), q = Project(b, 1);
        float span = interval.y - interval.x;
        // The chord error of a twice differentiable curve is bounded by max |p''| times span² / 8.
        float3 error = accelerationBound * (span * span / 8);
        float3 low = min(p, q) - error, high = max(p, q) + error;
        float2 margin = 1 + 5 / Viewport.xy;
        if (any(low.xy > margin) || any(high.xy < -margin) || low.z > 1 || high.z < 0) continue;
        float2 pixelError = error.xy * (Viewport.xy * 0.5);
        if (max(pixelError.x, pixelError.y) > 0.55 && depth < 16 && span > arc.pivot.w / 65536 &&
            count + depth + 2 <= capacity) {
            pending[depth++] = float2(middle, interval.y);
            pending[depth++] = float2(interval.x, middle);
            continue;
        }
        Line segment;
        segment.segment = float4(a.xy, b.xy);
        segment.style = float4(0, 0, 5, 0);
        segment.lift = float4(a.z, b.z, 0, 0);
        Lines[first + count++] = segment;
    }
    [loop] for (; count < capacity; ++count) Lines[first + count] = (Line)0;
}
