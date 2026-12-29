float4 _Preview;

bool DisplayContact(float3 p, bool grouped, uint lane, out float3 hit, out float3 normal, out float3 travel)
{
#ifdef XPBD_REALTIME
    if (grouped) return ClosestParticle(p, lane, hit, normal, travel);
#endif
    return ClosestSurface(p, hit, normal, travel);
}

#ifdef XPBD_REALTIME
RWStructuredBuffer<uint> _Recoveries;
groupshared float4 remaining[72];
#endif

float3 ParticlePosition(uint i)
{
    if (_Preview.w == 0) return _World[i];
    Particle node = _Nodes[i];
    if (node.freedom == 0) return _SkinTo[node.source];
    return _World[i] + _Preview.xyz + _Velocity[i] * _Preview.w;
}

precise float3 Rebuild(Patch bind)
{
    float3 p = ParticlePosition(bind.a);
    if (bind.c < 0) return p + bind.offset;
    precise float3 ab = ParticlePosition(bind.b) - p;
    float3 crossValue = CrossF(ab, ParticlePosition(bind.c) - p);
    if (SurfaceDotF(crossValue, crossValue) < 1e-18) return p;
    float3 u = DivideVector(ab, Magnitude(ab));
    float3 n = DivideVector(crossValue, Magnitude(crossValue));
    precise float3 result = p + u * bind.offset.x + CrossF(n, u) * bind.offset.y + n * bind.offset.z;
    return result;
}

void ReconstructPoint(uint i, uint lane, bool grouped)
{
    if (i >= _RenderCount) return;
    Patch bind = _Binding[i];
#ifdef XPBD_REALTIME
    if (lane == 0 && i == 0)
    {
        _Recoveries[0] = 0;
        _Recoveries[1] = 0;
    }
#endif
#if defined(XPBD_COUPLED) || defined(XPBD_REALTIME)
    if (lane == 0)
    {
        _Supports[i].plane = 0;
        _Supports[i].pressure = bind.weight == 0 || (bind.c < 0 && _Nodes[bind.a].freedom == 0) ? 2 : 1;
    }
#endif
    precise float3 p = _SkinTo[i];
    if (bind.weight > 0)
    {
#ifdef XPBD_REALTIME
        float3 raw = Rebuild(bind);
        float3 blend = (p - raw) * (1 - bind.weight);
        p = raw + blend * min(1, .016 / max(1e-9, length(blend)));
#else
        p = Blend(p, Rebuild(bind), bind.weight);
#endif
        float3 hit, normal, travel;
        if (DisplayContact(p - _Center, grouped, lane, hit, normal, travel))
        {
#ifdef XPBD_COUPLED
            _Supports[i].plane = float4(normal, dot(hit + _Center, normal) + min(.002, bind.gap));
#endif
            precise float depth = bind.gap - SurfaceDotF(p - _Center - hit, normal);
            if (depth > 0) p += min(depth, 4 * bind.gap) * normal;
#ifdef XPBD_REALTIME
            if (lane == 0) _Supports[i].plane = float4(normal, dot(p, normal) + min(0, depth));
#endif
        }
#ifdef XPBD_REALTIME
        else p = raw + blend;
#endif
    }
    if (lane == 0) _World[_ParticleCount + i] = p;
}

[numthreads(64,1,1)]
void Reconstruct(uint3 id : SV_DispatchThreadID)
{
    ReconstructPoint(id.x, 0, false);
}

[numthreads(64,1,1)]
void ReconstructGroup(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    ReconstructPoint(QueryGroup(group), lane, true);
}

struct Neighbor
{
    uint index;
    float length;
};

StructuredBuffer<uint> _NeighborStart;
StructuredBuffer<Neighbor> _Neighbors;
RWStructuredBuffer<float3> _Scratch;
uint _RelaxPass;
bool _StretchOnly;

float3 ReadSurface(uint i)
{
    return (_RelaxPass & 1) == 0 ? _World[_ParticleCount + i] : _Scratch[i];
}

groupshared float4 region[1536];

float4 RelaxSample(uint i, bool grouped)
{
    if (grouped) return region[i];
    return float4(ReadSurface(i), _Supports[i].pressure);
}

float3 RelaxPoint(uint i, uint iteration, float3 previous, bool grouped)
{
    float4 vertex = RelaxSample(i, grouped);
    float3 p = vertex.xyz;
    uint start = _NeighborStart[i], end = _NeighborStart[i + 1];
    if (end > start && vertex.w == 1)
    {
        float3 sum = 0;
        float total = 0;
#ifdef XPBD_REALTIME
        bool dense = _RenderCount > 16 * _ParticleCount;
        float3 motion = 0;
#else
        const bool dense = false;
#endif
        for (uint j = start; j < end; ++j)
        {
            Neighbor edge = _Neighbors[j];
            float4 other = RelaxSample(edge.index, grouped);
            float3 d = other.xyz - p;
#ifdef XPBD_REALTIME
            if (dense) motion += d - (_SkinTo[edge.index] - _SkinTo[i]);
#endif
            float len = length(d);
            if (len <= 1e-7) continue;
#ifdef XPBD_REALTIME
            float weight = rcp(max(1e-6, edge.length));
#else
            float weight = 1;
#endif
            total += weight;
            float strain = 1 - edge.length / len;
            if (_StretchOnly || dense) strain = max(0, strain);
            sum += weight * d * strain * (other.w == 2 ? 2 : 1);
        }
        if (!_StretchOnly && iteration > 0)
        {
            // The destination still holds the position from two passes ago.
            if (!grouped) previous = (iteration & 1) == 0 ? _Scratch[i] : _World[_ParticleCount + i];
            p += (dense ? .68 : .8) * (p - previous);
        }
        float3 correction = sum / max(total, 1e-5);
#ifdef XPBD_REALTIME
        if (dense) correction = .17 * motion / (end - start) + .72 * correction;
#endif
        p += correction;
        if (!_StretchOnly)
        {
            float4 plane = _Supports[i].plane;
            p += (dense ? .26 : 1) * max(0, plane.w - dot(plane.xyz, p)) * plane.xyz;
        }
    }
    return p;
}

[numthreads(64,1,1)]
void RelaxSurface(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= _RenderCount) return;
    float3 p = RelaxPoint(i, _RelaxPass, 0, false);
    if ((_RelaxPass & 1) == 0) _Scratch[i] = p;
    else _World[_ParticleCount + i] = p;
}

[numthreads(512,1,1)]
void RelaxGraph(uint lane : SV_GroupIndex)
{
    float3 previous[3];
    [unroll]
    for (uint k = 0; k < 3; k++)
    {
        uint i = lane + k * 512;
        if (i < _RenderCount) region[i] = float4(_World[_ParticleCount + i], _Supports[i].pressure);
        previous[k] = 0;
    }
    [loop]
    for (uint iteration = 0; iteration < _RelaxPass; iteration++)
    {
        GroupMemoryBarrierWithGroupSync();
        float3 next[3];
        [unroll]
        for (uint k = 0; k < 3; k++)
        {
            uint i = lane + k * 512;
            if (i < _RenderCount) next[k] = RelaxPoint(i, iteration, previous[k], true);
        }
        GroupMemoryBarrierWithGroupSync();
        [unroll]
        for (uint j = 0; j < 3; j++)
        {
            uint i = lane + j * 512;
            if (i >= _RenderCount) continue;
            previous[j] = region[i].xyz;
            region[i].xyz = next[j];
        }
    }
    for (uint i = lane; i < _RenderCount; i += 512) _World[_ParticleCount + i] = region[i].xyz;
}

void ResolveSurfacePoint(uint i, uint lane, bool grouped)
{
#ifdef XPBD_REALTIME
    if (i >= _RenderCount) return;
    if (_Binding[i].weight == 0) return;
    float gap = _Binding[i].gap;
    float3 p = _World[_ParticleCount + i];
    float3 hit, normal, travel;
    if (DisplayContact(p - _Center, grouped, lane, hit, normal, travel))
        p += normal * clamp(gap - dot(p - _Center - hit, normal), 0, .016);
    float3 direction = 0;
    float distance = .13;
    if (CastPrimary(p - _Center, ExitAxis(0, normal), gap, direction, distance, lane, grouped) && lane == 0)
    {
        uint slot;
        InterlockedAdd(_Recoveries[_StretchOnly ? 1 : 0], 1, slot);
        _Recoveries[slot + 2] = i | (asuint(direction.x) & 0x80000000);
        _Supports[i].plane = float4(normal, distance);
    }
    if (lane == 0) _World[_ParticleCount + i] = p;
#endif
}

[numthreads(64,1,1)]
void ResolveSurface(uint3 id : SV_DispatchThreadID)
{
    ResolveSurfacePoint(id.x, 0, false);
}

[numthreads(64,1,1)]
void ResolveSurfaceGroup(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    ResolveSurfacePoint(QueryGroup(group), lane, true);
}

[numthreads(72,1,1)]
void RecoverSurface(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
#ifdef XPBD_REALTIME
    uint index = QueryGroup(group) * 8 + lane / 9;
    uint k = lane % 9;
    uint count = _Recoveries[_StretchOnly ? 1 : 0];
    uint entry = 0, i = 0;
    float distance = 0, gap = 0;
    float3 normal = 0, p = 0;
    if (index < count)
    {
        entry = _Recoveries[index + 2];
        i = entry & 0x7fffffff;
        Support first = _Supports[i];
        normal = first.plane.xyz;
        distance = first.plane.w;
        gap = _Binding[i].gap;
        p = _World[_ParticleCount + i];
        float3 move = 0;
        float best = distance;
        if (k != 0 || any(normal))
            CastLine(p - _Center, ExitAxis(k + 1, normal), gap, move, best);
        remaining[lane] = float4(move, best);
    }
    GroupMemoryBarrierWithGroupSync();
    if (k != 0 || index >= count) return;
    float3 direction = ((int)entry < 0 ? -1 : 1) * ExitAxis(0, normal);
    [unroll]
    for (int j = 0; j < 9; j++)
    {
        float4 option = remaining[lane + j];
        if ((j == 0 || distance > .012) && option.w < distance)
        {
            direction = option.xyz;
            distance = option.w;
        }
    }
    float3 delta = distance < .13 ? direction * min(distance + gap, .024) : 0;
    _World[_ParticleCount + i] = p + delta;
#endif
}

StructuredBuffer<uint2> _Stitches;
StructuredBuffer<float> _StitchLengths;
uint _StitchCount;

[numthreads(64,1,1)]
void StitchSurface(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _StitchCount) return;
    uint2 pair = _Stitches[id.x];
    float3 offset = _SkinTo[pair.x] - _SkinTo[pair.y];
    offset *= _StitchLengths[id.x] / max(1e-8, length(offset));
    _World[_ParticleCount + pair.x] = _World[_ParticleCount + pair.y] + offset;
}

StructuredBuffer<uint2> _Copies;

[numthreads(64,1,1)]
void WeldSurface(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _Batch) return;
    uint2 pair = _Copies[id.x];
    _World[_ParticleCount + pair.y] = _World[_ParticleCount + pair.x];
}

struct GuardSample
{
    float3 mid, push;
};

RWStructuredBuffer<GuardSample> _GuardSamples;

precise float3 GuardPush(float3 mid, uint2 edge)
{
    float3 hit, normal, travel;
    if (!ClosestSurface(mid, hit, normal, travel)) return 0;
    precise float depth = .002 - SurfaceDotF(mid - hit, normal);
    if (depth <= 0) return 0;
    float wa = _Binding[edge.x].weight, wb = _Binding[edge.y].weight;
    precise float3 push = normal * Divide(2 * min(depth, .003), wa + wb);
    return push;
}

void SampleEdgesPoint(uint i, uint lane, bool grouped)
{
    if (i >= _Batch) return;
    uint2 edge = _Segments[i];
    float3 a = _World[_ParticleCount + edge.x], b = _World[_ParticleCount + edge.y];
    precise float3 mid = (a + b) * .5 - _Center;
    GuardSample s;
#ifdef XPBD_REALTIME
    s = (GuardSample)0;
    float3 hit, normal, travel;
    if (dot(a - b, a - b) >= .000225 && DisplayContact(mid, grouped, lane, hit, normal, travel))
    {
        s.mid = hit;
        s.push = normal;
    }
#else
    s.mid = mid;
    s.push = GuardPush(mid, edge);
#endif
    if (lane == 0) _GuardSamples[i] = s;
}

[numthreads(64,1,1)]
void SampleEdges(uint3 id : SV_DispatchThreadID)
{
    SampleEdgesPoint(id.x, 0, false);
}

[numthreads(64,1,1)]
void SampleEdgesGroup(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    SampleEdgesPoint(QueryGroup(group), lane, true);
}

[numthreads(64,1,1)]
void GuardEdges(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _Batch) return;
    uint i = _Begin + id.x;
    uint2 edge = _Segments[i];
    uint ia = _ParticleCount + edge.x;
    uint ib = _ParticleCount + edge.y;
    float3 a = _World[ia], b = _World[ib];
    float3 d = a - b;
    if (SurfaceDotF(d, d) < .000225) return;
    precise float3 mid = (a + b) * .5 - _Center;
    GuardSample s = _GuardSamples[i];
#ifdef XPBD_REALTIME
    float depth = .002 - dot(mid - s.mid, s.push);
    float sum = _Binding[edge.x].weight + _Binding[edge.y].weight;
    float3 push = s.push * (2 * clamp(depth, 0, .003) / sum);
#else
    precise float3 push = s.push;
    [branch] if (any(s.mid != mid)) push = GuardPush(mid, edge);
#endif
    if (!any(push)) return;
    precise float3 pa = a + _Binding[edge.x].weight * push;
    precise float3 pb = b + _Binding[edge.y].weight * push;
    _World[ia] = pa;
    _World[ib] = pb;
}
