#ifndef XPBD_SURFACE_INCLUDED
#define XPBD_SURFACE_INCLUDED

// Unity cannot compile double precision for Vulkan.
#if defined(XPBD_REALTIME) || defined(SHADER_API_VULKAN)
#define XPBD_SINGLE_PRECISION
#endif

struct SurfaceNode
{
    uint start, count, right, skip, firstLeaf, leaves;
};

struct SurfaceBox
{
    float3 lo;
    uint skip;
    float3 hi;
    uint range;
};

#ifdef XPBD_REALTIME
uint _TileFirst, _TileCount;
struct SurfaceTriangle
{
    float3 a;
    uint face;
    float3 ab, ac;
};
RWStructuredBuffer<SurfaceTriangle> _TriangleOutput;
StructuredBuffer<SurfaceTriangle> _Triangles;
#endif

StructuredBuffer<float3> _SurfacePrevious, _SurfaceCurrent, _SurfaceNormals;
StructuredBuffer<uint> _SurfaceFaces, _SurfaceOrder, _SurfaceOffsets, _SurfaceIncident, _SurfaceSchedule;
StructuredBuffer<SurfaceNode> _SurfaceNodes;
StructuredBuffer<SurfaceBox> _SurfaceBounds;
// A refit group reads boxes its other threads wrote, which Vulkan only guarantees for coherent buffers.
#ifdef SHADER_API_VULKAN
globallycoherent
#endif
RWStructuredBuffer<SurfaceBox> _SurfaceBoundsOutput;
RWStructuredBuffer<float3> _SurfaceNormalOutput;
uint _SurfaceNodeCount, _SurfaceVertexCount, _SurfaceLevelStart, _SurfaceLevelCount;

uint3 SurfaceIndices(uint f)
{
    return uint3(_SurfaceFaces[3 * f], _SurfaceFaces[3 * f + 1], _SurfaceFaces[3 * f + 2]);
}

precise float SurfaceDotF(float3 a, float3 b)
{
    precise float result = a.x * b.x + a.y * b.y + a.z * b.z;
    return result;
}

// One refinement can still tie when squared is the float just below one.
precise double RefinedRoot(float squared)
{
    precise double r = (double)sqrt(squared);
    r = (r + (double)squared / r) * 0.5;
    r = (r + (double)squared / r) * 0.5;
    return r;
}

[numthreads(64, 1, 1)]
void SurfaceNormals(uint3 id : SV_DispatchThreadID)
{
    uint i = id.x;
    if (i >= _SurfaceVertexCount) return;
    precise float3 sum = 0;
    uint end = _SurfaceOffsets[i + 1];
    for (uint j = _SurfaceOffsets[i]; j < end; ++j)
    {
        uint3 t = SurfaceIndices(_SurfaceIncident[j]);
        float3 a = _SurfaceCurrent[t.x];
        precise float3 ab = _SurfaceCurrent[t.y] - a;
        precise float3 ac = _SurfaceCurrent[t.z] - a;
        sum += ab.yzx * ac.zxy - ab.zxy * ac.yzx;
    }
    float squared = SurfaceDotF(sum, sum);
    if (squared > 0)
    {
#ifdef XPBD_SINGLE_PRECISION
        sum *= rsqrt(squared);
#else
        sum *= (float)(1.0L / RefinedRoot(squared));
#endif
    }
    _SurfaceNormalOutput[i] = sum;
}

void RefitBox(uint i, uint level, uint lane)
{
    SurfaceNode node = _SurfaceNodes[i];
    SurfaceBox box;
    box.skip = node.skip;
    box.range = (node.start << 3) | node.count;
    if (node.count == 0)
    {
        SurfaceBox a = _SurfaceBoundsOutput[i + 1];
        SurfaceBox b = _SurfaceBoundsOutput[node.right];
        box.lo = min(a.lo, b.lo);
        box.hi = max(a.hi, b.hi);
    }
    else
    {
        box.lo = box.hi = _SurfaceCurrent[_SurfaceFaces[3 * _SurfaceOrder[node.start]]];
        for (uint j = 0; j < node.count; ++j)
        {
            uint f = _SurfaceOrder[node.start + j];
            uint3 t = SurfaceIndices(f);
            float3 a = _SurfaceCurrent[t.x], b = _SurfaceCurrent[t.y], c = _SurfaceCurrent[t.z];
#ifdef XPBD_REALTIME
            SurfaceTriangle tri;
            tri.a = a;
            tri.face = f;
            tri.ab = b - a;
            tri.ac = c - a;
            _TriangleOutput[node.start + j] = tri;
#endif
            box.lo = min(box.lo, min(a, min(b, c)));
            box.hi = max(box.hi, max(a, max(b, c)));
        }
    }
    _SurfaceBoundsOutput[i] = box;
#ifdef XPBD_REALTIME
    uint first = _SurfaceNodeCount + _TileCount + node.firstLeaf;
    if (node.count > 0) _SurfaceBoundsOutput[first] = box;
    if (level == _TileFirst)
    {
        box.range = first;
        box.skip = first + node.leaves;
        _SurfaceBoundsOutput[_SurfaceNodeCount + lane] = box;
    }
#endif
}

[numthreads(64, 1, 1)]
void SurfaceRefit(uint3 id : SV_DispatchThreadID)
{
    uint start = _SurfaceLevelStart, count = _SurfaceLevelCount;
    [loop]
    for (;;)
    {
        if (id.x < count) RefitBox(_SurfaceSchedule[start + id.x], start, id.x);
        if (count <= 1 || count > 64 || start + 1 != count) break;
        DeviceMemoryBarrierWithGroupSync();
        count >>= 1;
        start -= count;
    }
}

#ifdef XPBD_SINGLE_PRECISION
typedef float QueryScalar;
typedef float3 QueryPoint;
#else
typedef double QueryScalar;
typedef double3 QueryPoint;
#endif

precise QueryScalar SurfaceDot(QueryPoint a, QueryPoint b)
{
    precise QueryScalar result = a.x * b.x + a.y * b.y + a.z * b.z;
    return result;
}

precise QueryPoint SurfaceCross(QueryPoint a, QueryPoint b)
{
    precise QueryPoint result = a.yzx * b.zxy - a.zxy * b.yzx;
    return result;
}

struct SurfaceCandidate
{
    int face;
    QueryScalar d2, u, v;
};

void SurfaceConsider(int f, QueryPoint delta, QueryScalar u, QueryScalar v, inout SurfaceCandidate best)
{
    QueryScalar d = SurfaceDot(delta, delta);
    if (d > best.d2 || (d == best.d2 && best.face >= 0 && f >= best.face)) return;
    best.face = f;
    best.d2 = d;
    best.u = u;
    best.v = v;
}

precise QueryScalar SurfaceFraction(QueryPoint offset, QueryPoint edge)
{
    precise QueryScalar t = SurfaceDot(offset, edge) / SurfaceDot(edge, edge);
    return t <= 0 ? 0 : t >= 1 ? 1 : t;
}

void SurfaceTest(uint index, QueryPoint p, inout SurfaceCandidate best)
{
#ifdef XPBD_REALTIME
    SurfaceTriangle tri = _Triangles[index];
    int f = tri.face;
    float3 a = tri.a, ab = tri.ab, ac = tri.ac;
#else
    int f = _SurfaceOrder[index];
    uint3 ids = SurfaceIndices(f);
    QueryPoint a = (QueryPoint)_SurfaceCurrent[ids.x];
    precise QueryPoint ab = (QueryPoint)_SurfaceCurrent[ids.y] - a;
    precise QueryPoint ac = (QueryPoint)_SurfaceCurrent[ids.z] - a;
#endif
    precise QueryPoint ap = p - a;
    QueryPoint n = SurfaceCross(ab, ac);
    QueryScalar area2 = SurfaceDot(n, n);
    if (area2 == 0) return;
    precise QueryScalar u = SurfaceDot(SurfaceCross(ap, ac), n) / area2;
    precise QueryScalar v = SurfaceDot(SurfaceCross(ab, ap), n) / area2;
    precise QueryScalar uv = u + v;
    precise QueryPoint delta;
    if (u >= 0 && v >= 0 && uv <= 1)
    {
        delta = ap - ab * u - ac * v;
        SurfaceConsider(f, delta, u, v, best);
        return;
    }
    QueryScalar t = SurfaceFraction(ap, ab);
    delta = ap - ab * t;
    SurfaceConsider(f, delta, t, 0, best);
    t = SurfaceFraction(ap, ac);
    delta = ap - ac * t;
    SurfaceConsider(f, delta, 0, t, best);
    precise QueryPoint bp = ap - ab, bc = ac - ab;
    t = SurfaceFraction(bp, bc);
    delta = bp - bc * t;
    SurfaceConsider(f, delta, 1 - t, t, best);
}

SurfaceCandidate StartSearch()
{
    SurfaceCandidate best;
    best.face = -1;
    const QueryScalar radius = (QueryScalar)0.035f;
    best.d2 = radius * radius;
    best.u = best.v = 0;
    return best;
}

void SearchBranch(QueryPoint p, uint i, uint stop, inout SurfaceCandidate best)
{
    [loop]
    while (i < stop)
    {
        SurfaceBox box = _SurfaceBounds[i];
        precise QueryPoint delta = (QueryPoint)clamp(p, box.lo, box.hi) - (QueryPoint)p;
        if (SurfaceDot(delta, delta) > best.d2)
        {
            i = box.skip;
            continue;
        }
        for (uint j = 0; j < (box.range & 7); ++j)
            SurfaceTest((box.range >> 3) + j, (QueryPoint)p, best);
        ++i;
    }
}

bool SurfaceResult(SurfaceCandidate best, out float3 hit, out float3 n, out float3 travel)
{
    hit = n = travel = 0;
    if (best.face < 0) return false;

    uint3 ids = SurfaceIndices(best.face);
    precise QueryScalar w = 1 - best.u - best.v;
    QueryPoint x = (QueryPoint)_SurfaceCurrent[ids.x];
    QueryPoint y = (QueryPoint)_SurfaceCurrent[ids.y];
    QueryPoint z = (QueryPoint)_SurfaceCurrent[ids.z];
    precise QueryPoint q = x * w + y * best.u + z * best.v;
    precise QueryPoint motion = (x - (QueryPoint)_SurfacePrevious[ids.x]) * w
        + (y - (QueryPoint)_SurfacePrevious[ids.y]) * best.u
        + (z - (QueryPoint)_SurfacePrevious[ids.z]) * best.v;
    hit = (float3)q;
    travel = (float3)motion;
    float3 face = (float3)SurfaceCross(y - x, z - x);
    precise float3 smoothNormal = _SurfaceNormals[ids.x] * (float)w
        + _SurfaceNormals[ids.y] * (float)best.u + _SurfaceNormals[ids.z] * (float)best.v;
    float3 chosen = SurfaceDotF(smoothNormal, face) > 0 ? smoothNormal : face;
    float squared = SurfaceDotF(chosen, chosen);
#ifdef XPBD_SINGLE_PRECISION
    n = chosen * rsqrt(squared);
#else
    precise double inverse = 1.0L / (double)(float)RefinedRoot(squared);
    precise double3 unit = (double3)chosen * inverse;
    n = (float3)unit;
#endif
    return true;
}

#ifdef XPBD_REALTIME
void SearchTile(float3 p, uint j, inout SurfaceCandidate best)
{
    SurfaceBox box = _SurfaceBounds[_SurfaceNodeCount + j];
    precise float3 delta = clamp(p, box.lo, box.hi) - p;
    if (SurfaceDotF(delta, delta) > best.d2) return;
    for (uint k = box.range; k < box.skip; k++)
    {
        SurfaceBox leaf = _SurfaceBounds[k];
        precise float3 d = clamp(p, leaf.lo, leaf.hi) - p;
        if (SurfaceDotF(d, d) > best.d2) continue;
        for (uint m = 0; m < (leaf.range & 7); m++)
            SurfaceTest((leaf.range >> 3) + m, p, best);
    }
}

uint _MaskPages;
RWStructuredBuffer<uint> _MaskOut;
StructuredBuffer<uint> _Masks;
groupshared uint masks[640];

void SetSlab(uint offset, float lo, float hi, uint bit)
{
    int a = (int)floor(lo * 64);
    int count = min(128, (int)floor(hi * 64) - a + 1);
    for (int j = 0; j < count; j++) InterlockedOr(masks[offset + ((a + j) & 127)], bit);
}

uint Slab(uint offset, float x)
{
    return offset + ((int)floor(x * 64) & 127);
}
#endif

[numthreads(32,1,1)]
void SurfaceGrid(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
#ifdef XPBD_REALTIME
    for (uint k = lane; k < 640; k += 32) masks[k] = 0;
    GroupMemoryBarrierWithGroupSync();
    uint i = group.x * 32 + lane;
    if (i < _TileCount)
    {
        SurfaceBox box = _SurfaceBounds[_SurfaceNodeCount + i];
        float3 a = box.lo - .03501, b = box.hi + .03501;
        uint bit = 1u << lane;
        SetSlab(0, a.x, b.x, bit);
        SetSlab(128, a.y, b.y, bit);
        SetSlab(256, a.z, b.z, bit);
        // Cover the primary ray's transverse drift across the entire body.
        SurfaceBox body = _SurfaceBounds[0];
        float tilt = (body.hi.x - body.lo.x) * .0002 + .00001;
        float2 lo = box.lo.yz - tilt;
        float2 hi = box.hi.yz + tilt;
        SetSlab(384, lo.x, hi.x, bit);
        SetSlab(512, lo.y, hi.y, bit);
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint j = lane; j < 640; j += 32) _MaskOut[group.x * 640 + j] = masks[j];
#endif
}

bool ClosestSurface(float3 p, out float3 hit, out float3 n, out float3 travel)
{
    SurfaceCandidate best = StartSearch();
#ifdef XPBD_REALTIME
    uint x = Slab(0, p.x), y = Slab(128, p.y), z = Slab(256, p.z);
    for (uint page = 0; page < _MaskPages; ++page)
    {
        uint k = page * 640;
        uint mask = _Masks[k + x] & _Masks[k + y] & _Masks[k + z];
        while (mask != 0)
        {
            SearchTile(p, page * 32 + firstbitlow(mask), best);
            mask &= mask - 1;
        }
    }
    if (_MaskPages == 0)
#endif
        SearchBranch(p, 0, _SurfaceNodeCount, best);
    return SurfaceResult(best, hit, n, travel);
}

#ifdef XPBD_REALTIME
groupshared SurfaceCandidate winners[64];

bool ClosestParticle(float3 p, uint lane, out float3 hit, out float3 n, out float3 travel)
{
    SurfaceCandidate best = StartSearch();
    for (uint j = lane; j < _TileCount; j += 64)
    {
        SearchTile(p, j, best);
    }
    winners[lane] = best;
    GroupMemoryBarrierWithGroupSync();
    [unroll]
    for (uint step = 32; step > 0; step >>= 1)
    {
        if (lane < step)
        {
            SurfaceCandidate b = winners[lane + step];
            if (b.face >= 0 && (best.face < 0 || b.d2 < best.d2 || (b.d2 == best.d2 && b.face < best.face)))
                best = b;
            winners[lane] = best;
        }
        GroupMemoryBarrierWithGroupSync();
    }
    return SurfaceResult(winners[0], hit, n, travel);
}

#include "XpbdExit.hlsl"
#endif

#endif
