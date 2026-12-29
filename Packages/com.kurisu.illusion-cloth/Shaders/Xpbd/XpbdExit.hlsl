struct Crossings
{
    float2 next, after;
    int2 layers, change;
};

Crossings StartLine()
{
    Crossings r;
    r.next = r.after = 1e20;
    r.layers = r.change = 0;
    return r;
}

bool HitBox(SurfaceBox box, float3 p, float3 inv)
{
    float3 a = (box.lo - p) * inv, b = (box.hi - p) * inv;
    float3 lo = min(a, b), hi = max(a, b);
    return max(lo.x, max(lo.y, lo.z)) <= min(hi.x, min(hi.y, hi.z));
}

void AddCrossing(float distance, int winding, inout int layers, inout int change, inout float nearest, inout float after)
{
    layers += winding;
    if (distance < nearest)
    {
        after = nearest;
        nearest = distance;
        change = winding;
    }
    else if (distance == nearest) change += winding;
    else after = min(after, distance);
}

void TraceLeaf(float3 p, float3 axis, float2 cursor, SurfaceBox box, inout Crossings r)
{
    for (uint j = 0; j < (box.range & 7); ++j)
    {
        SurfaceTriangle tri = _Triangles[(box.range >> 3) + j];
        float3 x = tri.a, ab = tri.ab, ac = tri.ac;
        float3 h = cross(axis, ac);
        float det = dot(h, ab);
        if (abs(det) < 1e-12) continue;
        float3 ap = p - x, q = cross(ap, ab);
        float u = dot(ap, h) / det, v = dot(axis, q) / det;
        if (u < 0 || v < 0 || u + v > 1) continue;
        float d = dot(ac, q) / det;
        // Dynamic component writes force FXC to unroll the enclosing BVH traversal.
        if (d >= 0)
        {
            if (d > cursor.x) AddCrossing(abs(d), det < 0 ? 1 : -1, r.layers.x, r.change.x, r.next.x, r.after.x);
        }
        else if (-d > cursor.y) AddCrossing(-d, det < 0 ? -1 : 1, r.layers.y, r.change.y, r.next.y, r.after.y);
    }
}

void TraceBranch(float3 p, float3 axis, float2 cursor, uint i, uint end, inout Crossings r)
{
    float3 inv = rcp(axis);
    [loop]
    while (i < end)
    {
        SurfaceBox box = _SurfaceBounds[i];
        if (!HitBox(box, p, inv))
        {
            i = box.skip;
            continue;
        }
        TraceLeaf(p, axis, cursor, box, r);
        ++i;
    }
}

void TraceTile(float3 p, float3 axis, uint j, inout Crossings r)
{
    SurfaceBox box = _SurfaceBounds[_SurfaceNodeCount + j];
    if (!HitBox(box, p, rcp(axis))) return;
    for (uint k = box.range; k < box.skip; k++)
    {
        SurfaceBox leaf = _SurfaceBounds[k];
        if (HitBox(leaf, p, rcp(axis))) TraceLeaf(p, axis, -1, leaf, r);
    }
}

bool ExitLine(float3 p, float3 axis, float clearance, inout float3 move, inout float best, Crossings r)
{
    if (r.layers.x <= 0 || r.layers.x != r.layers.y) return false;
    [loop]
    do
    {
        [unroll]
        for (uint s = 0; s < 2; s++)
        {
            if (r.next[s] < best && r.layers[s] > 0 && r.layers[s] == r.change[s] && r.after[s] - r.next[s] >= clearance)
            {
                move = s == 0 ? axis : -axis;
                best = r.next[s];
            }
        }
        if (all(r.after >= best)) break;
        float2 cursor = r.next;
        r = StartLine();
        TraceBranch(p, axis, cursor, 0, _SurfaceNodeCount, r);
    } while (true);
    return true;
}

float3 ExitAxis(uint k, float3 normal)
{
    const float3 jitter = float3(.00031, .00019, .00013);
    const float3 axes[10] = {
        float3(1,0,0), normal, float3(0,1,0), float3(0,0,1),
        float3(1,1,0), float3(0,1,1), float3(1,0,1),
        float3(1,-1,0), float3(0,1,-1), float3(1,0,-1)
    };
    float3 axis = axes[k] + jitter;
    axis += (float3)(abs(axis) < 1e-8) * 1e-7;
    return normalize(axis);
}

groupshared float4 exitMoves[10];
groupshared Crossings rayParts[64];

void MergeLine(inout Crossings r, Crossings b)
{
    r.layers += b.layers;
    [unroll]
    for (int s = 0; s < 2; s++)
    {
        if (b.next[s] < r.next[s])
        {
            r.after[s] = min(b.after[s], r.next[s]);
            r.next[s] = b.next[s];
            r.change[s] = b.change[s];
        }
        else if (b.next[s] == r.next[s])
        {
            r.change[s] += b.change[s];
            r.after[s] = min(r.after[s], b.after[s]);
        }
        else r.after[s] = min(r.after[s], b.next[s]);
    }
}

Crossings SplitRay(float3 p, float3 axis, uint lane)
{
    Crossings r = StartLine();
    for (uint j = lane; j < _TileCount; j += 64)
    {
        TraceTile(p, axis, j, r);
    }
    rayParts[lane] = r;
    GroupMemoryBarrierWithGroupSync();
    [unroll]
    for (uint step = 32; step > 0; step >>= 1)
    {
        if (lane < step)
        {
            MergeLine(r, rayParts[lane + step]);
            rayParts[lane] = r;
        }
        GroupMemoryBarrierWithGroupSync();
    }
    return rayParts[0];
}

float3 RecoverParticle(float3 p, float3 normal, float gap, uint lane)
{
    Crossings primary = SplitRay(p, ExitAxis(0, normal), lane);
    if (primary.layers.x <= 0 || primary.layers.x != primary.layers.y) return 0;
    GroupMemoryBarrierWithGroupSync();
    float3 axis = ExitAxis(lane % 10, normal);
    Crossings r = StartLine();
    if (lane < 60 && lane % 10 != 0)
    {
        for (uint j = lane / 10; j < _TileCount; j += 6)
        {
            TraceTile(p, axis, j, r);
        }
        rayParts[lane] = r;
    }
    GroupMemoryBarrierWithGroupSync();
    if (lane < 10)
    {
        if (lane == 0) r = primary;
        else
        {
            [unroll]
            for (int k = 1; k < 6; k++) MergeLine(r, rayParts[lane + k * 10]);
        }
        float3 move = 0;
        float best = .13;
        if (lane != 1 || any(normal)) ExitLine(p, axis, 2 * gap, move, best, r);
        exitMoves[lane] = float4(move, best);
    }
    GroupMemoryBarrierWithGroupSync();
    float4 choice = exitMoves[0];
    [unroll]
    for (int k = 1; k < 10; k++)
    {
        float4 option = exitMoves[k];
        if ((k == 1 || choice.w > .012) && option.w < choice.w) choice = option;
    }
    return choice.xyz * min(choice.w + gap, .016);
}

bool CastPrimary(float3 p, float3 axis, float gap, inout float3 move, inout float best, uint lane, bool grouped)
{
    if (grouped) return ExitLine(p, axis, 2 * gap, move, best, SplitRay(p, axis, lane));
    Crossings r = StartLine();
    uint y = Slab(384, p.y), z = Slab(512, p.z);
    for (uint page = 0; page < _MaskPages; ++page)
    {
        uint k = page * 640;
        uint mask = _Masks[k + y] & _Masks[k + z];
        while (mask != 0)
        {
            TraceTile(p, axis, page * 32 + firstbitlow(mask), r);
            mask &= mask - 1;
        }
    }
    return ExitLine(p, axis, 2 * gap, move, best, r);
}

bool CastLine(float3 p, float3 axis, float gap, inout float3 move, inout float best)
{
    Crossings r = StartLine();
    TraceBranch(p, axis, -1, 0, _SurfaceNodeCount, r);
    return ExitLine(p, axis, 2 * gap, move, best, r);
}
