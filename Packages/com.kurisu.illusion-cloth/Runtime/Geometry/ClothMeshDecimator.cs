using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    internal static class ClothMeshDecimator
    {
        public struct Result
        {
            public int[] SourceVertices;
            public float[] Freedoms;
            public int[] Triangles;
        }

        // Keep each corner's subtraction order to preserve collapse ties.
        private readonly struct Corner
        {
            public readonly int Next, Prev;
            public readonly Vector3 Cross;
            public readonly float Magnitude, OppositeSq, MaxSq;
            public readonly float NextQuality, PrevQuality;

            public Corner(Vector3[] pos, int center, int next, int prev)
            {
                Next = next;
                Prev = prev;
                Vector3 p = pos[center], a = pos[next], b = pos[prev];
                Vector3 da = a - p, db = b - p;
                Cross = Vector3.Cross(da, db);
                Magnitude = Cross.magnitude;
                OppositeSq = (b - a).sqrMagnitude;
                MaxSq = Mathf.Max(OppositeSq, Mathf.Max(da.sqrMagnitude, db.sqrMagnitude));
                NextQuality = Quality(p - b, a - b);
                PrevQuality = Quality(p - a, b - a);
            }

            private static float Quality(Vector3 a, Vector3 b)
            {
                float l2 = Mathf.Max(a.sqrMagnitude, Mathf.Max(b.sqrMagnitude, (a - b).sqrMagnitude));
                return Vector3.Cross(a, b).magnitude / l2;
            }
        }

        private struct HeapItem
        {
            public float Cost;
            public int U;
            public int V;
            public int Generation;
        }

        private sealed class MinHeap
        {
            private HeapItem[] _data;
            public int Count { get; private set; }

            public MinHeap(int capacity)
            {
                _data = new HeapItem[Mathf.Max(64, capacity)];
            }

            public void Push(HeapItem item)
            {
                if (Count == _data.Length)
                    Array.Resize(ref _data, _data.Length * 2);
                int i = Count++;
                while (i > 0)
                {
                    int p = (i - 1) >> 1;
                    if (_data[p].Cost <= item.Cost) break;
                    _data[i] = _data[p];
                    i = p;
                }
                _data[i] = item;
            }

            public HeapItem Pop()
            {
                HeapItem top = _data[0];
                HeapItem last = _data[--Count];
                int i = 0;
                while (true)
                {
                    int l = (i << 1) + 1;
                    if (l >= Count) break;
                    int r = l + 1;
                    int c = (r < Count && _data[r].Cost < _data[l].Cost) ? r : l;
                    if (last.Cost <= _data[c].Cost) break;
                    _data[i] = _data[c];
                    i = c;
                }
                if (Count > 0) _data[i] = last;
                return top;
            }
        }

        public static Result Decimate(Vector3[] verts, int[] tris, float[] freedom, int[] primaryMap,
            int targetNodes, int[] islands)
        {
            int vCount = verts.Length;
            var primaryToCompact = new int[vCount];

            var srcList = new List<int>(vCount);
            var freeList = new List<float>(vCount);

            for (int i = 0; i < vCount; i++)
            {
                if (primaryMap[i] != i) continue;
                primaryToCompact[i] = srcList.Count;
                srcList.Add(i);
                freeList.Add(freedom[i]);
            }

            for (int i = 0; i < vCount; i++)
            {
                int w = primaryToCompact[primaryMap[i]];
                if (freedom[i] < freeList[w])
                {
                    freeList[w] = freedom[i];
                    if (freedom[i] <= 0.001f)
                        srcList[w] = i;
                }
            }

            int wCount = srcList.Count;
            var wPos = new Vector3[wCount];
            for (int i = 0; i < wCount; i++) wPos[i] = verts[srcList[i]];
            var wSrc = srcList.ToArray();
            var wFree = freeList.ToArray();

            var faces = new (int A, int B, int C)[tris.Length / 3];
            var seenTris = new HashSet<(int, int, int)>(faces.Length);
            var nearFree = new bool[wCount];
            var movingIslands = islands == null ? null : new HashSet<int>();
            bool hasMovingFaces = false;
            int faceCount = 0;

            for (int t = 0; t + 2 < tris.Length; t += 3)
            {
                if (islands != null && islands[tris[t]] < 0) continue;
                int a = primaryToCompact[primaryMap[tris[t]]];
                int b = primaryToCompact[primaryMap[tris[t + 1]]];
                int c = primaryToCompact[primaryMap[tris[t + 2]]];
                if (a == b || b == c || c == a) continue;

                int s0 = a, s1 = b, s2 = c;
                if (s0 > s1) (s0, s1) = (s1, s0);
                if (s1 > s2) (s1, s2) = (s2, s1);
                if (s0 > s1) (s0, s1) = (s1, s0);
                if (!seenTris.Add((s0, s1, s2))) continue;

                float areaSquared = Vector3.Cross(wPos[b] - wPos[a], wPos[c] - wPos[a]).sqrMagnitude;
                if (areaSquared == 0 || (islands == null && areaSquared < 1e-12f)) continue;

                faces[faceCount++] = (a, b, c);
                if (wFree[a] > 0.001f || wFree[b] > 0.001f || wFree[c] > 0.001f)
                {
                    nearFree[a] = nearFree[b] = nearFree[c] = true;
                    if (islands != null) movingIslands.Add(islands[wSrc[a]]);
                    hasMovingFaces = true;
                }
            }

            var vertCorners = new List<int>[wCount];
            int tCount = 0;
            for (int t = 0; t < faceCount; t++)
            {
                var (a, b, c) = faces[t];
                if (hasMovingFaces && !(nearFree[a] && nearFree[b] && nearFree[c]) &&
                    (islands == null || movingIslands.Contains(islands[wSrc[a]]))) continue;
                faces[tCount] = (a, b, c);
                (vertCorners[a] ??= new List<int>(8)).Add(3 * tCount);
                (vertCorners[b] ??= new List<int>(8)).Add(3 * tCount + 1);
                (vertCorners[c] ??= new List<int>(8)).Add(3 * tCount + 2);
                tCount++;
            }

            var triAlive = new bool[tCount];
            Array.Fill(triAlive, true);
            var vertAlive = new bool[wCount];
            var changedAt = new int[wCount];
            int generation = 0;
            int activeVerts = 0;
            for (int i = 0; i < wCount; i++)
            {
                if (vertCorners[i] != null)
                {
                    vertAlive[i] = true;
                    activeVerts++;
                }
            }

            var edgeTriCount = new Dictionary<(int, int), int>(tCount * 2);
            void IncEdge(int x, int y)
            {
                var k = x < y ? (x, y) : (y, x);
                edgeTriCount[k] = edgeTriCount.TryGetValue(k, out int c) ? c + 1 : 1;
            }
            for (int t = 0; t < tCount; t++)
            {
                var (a, b, c) = faces[t];
                IncEdge(a, b);
                IncEdge(b, c);
                IncEdge(c, a);
            }

            var isBoundary = new bool[wCount];
            var isCorner = new bool[wCount];
            var locked = new bool[wCount];
            var bndNeighbors = new List<int>[wCount];
            foreach (var kv in edgeTriCount)
            {
                var (x, y) = kv.Key;
                if (kv.Value > 2) locked[x] = locked[y] = true;
                if (kv.Value == 1)
                {
                    isBoundary[x] = true;
                    isBoundary[y] = true;
                    (bndNeighbors[x] ??= new List<int>(2)).Add(y);
                    (bndNeighbors[y] ??= new List<int>(2)).Add(x);
                }
            }

            for (int i = 0; i < wCount; i++)
            {
                if (!isBoundary[i]) continue;
                var bn = bndNeighbors[i];
                if (bn.Count != 2)
                {
                    locked[i] = true;
                    continue;
                }
                Vector3 d0 = (wPos[bn[0]] - wPos[i]).normalized;
                Vector3 d1 = (wPos[bn[1]] - wPos[i]).normalized;
                isCorner[i] = Vector3.Dot(d0, d1) > -0.82f;
            }

            if (activeVerts <= targetNodes || tCount == 0)
                return PackResult(wSrc, wFree, faces, triAlive);

            var neighbors = new int[wCount][];
            var degree = new int[wCount];
            var marked = new bool[wCount];
            var corners = new Corner[3 * tCount];
            var area = new float[tCount];

            void UpdateFace(int t)
            {
                var (a, b, c) = faces[t];
                corners[3 * t] = new Corner(wPos, a, b, c);
                corners[3 * t + 1] = new Corner(wPos, b, c, a);
                corners[3 * t + 2] = new Corner(wPos, c, a, b);
                area[t] = 0.5f * corners[3 * t].Magnitude;
            }

            // Changing neighbor order breaks ties between equal-cost edges.
            void RefreshRing(int v)
            {
                var list = vertCorners[v];
                int count = 0, live = 0;
                var ring = neighbors[v];
                if (ring == null || ring.Length < list.Count * 2)
                    neighbors[v] = ring = new int[Math.Max(16, list.Count * 2)];
                marked[v] = true;
                for (int i = 0; i < list.Count; i++)
                {
                    int corner = list[i], t = corner / 3;
                    if (!triAlive[t]) continue;
                    if (live != i) list[live] = corner;
                    live++;
                    var (a, b, c) = faces[t];
                    if (!marked[a]) { marked[a] = true; ring[count++] = a; }
                    if (!marked[b]) { marked[b] = true; ring[count++] = b; }
                    if (!marked[c]) { marked[c] = true; ring[count++] = c; }
                }
                if (live < list.Count) list.RemoveRange(live, list.Count - live);
                degree[v] = count;
                marked[v] = false;
                for (int i = 0; i < count; i++) marked[ring[i]] = false;
            }

            for (int t = 0; t < tCount; t++) UpdateFace(t);
            for (int i = 0; i < wCount; i++)
                if (vertAlive[i]) RefreshRing(i);

            bool HasFace(int a, int b, int c)
            {
                var list = vertCorners[a];
                for (int i = 0; i < list.Count; i++)
                {
                    ref var corner = ref corners[list[i]];
                    if ((corner.Next == b && corner.Prev == c) || (corner.Next == c && corner.Prev == b)) return true;
                }
                return false;
            }

            bool IsBoundaryEdge(int a, int b)
            {
                int count = 0;
                foreach (int i in vertCorners[a])
                    if (corners[i].Next == b || corners[i].Prev == b) count++;
                return count == 1;
            }

            const float minAspect = 0.025f;
            float minNormalDot = 0.32f;
            int maxValence = 9;

            bool CanMerge(int u, int v)
            {
                if (locked[u] || locked[v] || (wFree[u] <= 0.001f) != (wFree[v] <= 0.001f)) return false;
                int sum = degree[u] + degree[v];
                if (sum - 4 > maxValence) return false;
                int shared = 0, oppA = -1, oppB = -1;
                var list = vertCorners[u];
                for (int i = 0; i < list.Count; i++)
                {
                    ref var corner = ref corners[list[i]];
                    if (corner.Next != v && corner.Prev != v) continue;
                    int opposite = corner.Next == v ? corner.Prev : corner.Next;
                    if (++shared == 1) oppA = opposite;
                    else oppB = opposite;
                }

                if (shared != 1 && shared != 2) return false;
                if (sum - shared - 2 > maxValence) return false;
                if (isBoundary[u] && isBoundary[v] && shared != 1) return false;

                int common = 0;
                var left = neighbors[u];
                var right = neighbors[v];
                for (int i = 0; i < degree[u]; ++i) marked[left[i]] = true;
                for (int i = 0; i < degree[v]; ++i) if (marked[right[i]]) common++;
                for (int i = 0; i < degree[u]; ++i) marked[left[i]] = false;
                if (common != shared) return false;

                if (shared == 1 && isBoundary[oppA] && IsBoundaryEdge(u, oppA) && IsBoundaryEdge(v, oppA)) return false;
                if (shared == 2 && HasFace(u, oppA, oppB) && HasFace(v, oppA, oppB)) return false;
                return true;
            }

            bool TryEvaluateCollapse(int u, int v, out float cost)
            {
                cost = float.MaxValue;
                if (isBoundary[u] && !isBoundary[v]) return false;
                if (isCorner[u] && !isCorner[v] && wFree[u] > 0.001f) return false;

                var uCorners = vertCorners[u];
                float quality = 1f;
                Vector3 pu = wPos[u];
                Vector3 pv = wPos[v];
                float maxNormDev = 0f;
                float maxNewEdgeSq = (pu - pv).sqrMagnitude;
                float newFanArea = 0f, oldFanArea = 0f;

                for (int i = 0; i < uCorners.Count; i++)
                {
                    int index = uCorners[i];
                    ref var corner = ref corners[index];
                    if (corner.Next == v || corner.Prev == v)
                    {
                        quality = Mathf.Min(quality, corner.Next == v ? corner.NextQuality : corner.PrevQuality);
                        oldFanArea += area[index / 3];
                        continue;
                    }

                    Vector3 d1 = wPos[corner.Next] - pv;
                    Vector3 d2 = wPos[corner.Prev] - pv;
                    Vector3 newCross = Vector3.Cross(d1, d2);
                    float oldMag = corner.Magnitude;
                    oldFanArea += 0.5f * oldMag;
                    float newMag = newCross.magnitude;
                    if (newMag < 1e-6f) return false;

                    float maxESq = Mathf.Max(corner.OppositeSq, Mathf.Max(d1.sqrMagnitude, d2.sqrMagnitude));
                    if (maxESq > maxNewEdgeSq) maxNewEdgeSq = maxESq;

                    float newArea = 0.5f * newMag;
                    if (newArea < maxESq * minAspect && newMag * corner.MaxSq <= oldMag * maxESq) return false;
                    newFanArea += newArea;

                    if (oldMag > 1e-7f)
                    {
                        float dot = Vector3.Dot(corner.Cross, newCross) / (oldMag * newMag);
                        if (dot < minNormalDot) return false;
                        float dev = 1f - dot;
                        if (dev > maxNormDev) maxNormDev = dev;
                    }
                }

                float areaError = Mathf.Abs(oldFanArea - newFanArea);
                var vCorners = vertCorners[v];
                for (int i = 0; i < vCorners.Count; i++)
                {
                    int index = vCorners[i];
                    if (corners[index].Next == u || corners[index].Prev == u) continue;
                    newFanArea += area[index / 3];
                }

                float bFactor = isCorner[u] ? 2.5f : isBoundary[u] ? 1.10f : 1.0f;
                float pinFactor = (wFree[u] <= 0.001f) ? 1.4f : 1.0f;
                float priority = Mathf.Clamp(quality / 0.16f, 0.025f, 1f);
                float size = (pu - pv).sqrMagnitude + maxNewEdgeSq * 0.35f + newFanArea * 0.3f;
                cost = (size * (1f + 2f * maxNormDev) + 5f * areaError) * bFactor * pinFactor * priority;
                return true;
            }

            var heap = new MinHeap(edgeTriCount.Count * 2);
            void EnqueuePair(int a, int b)
            {
                if (!CanMerge(a, b)) return;
                if (TryEvaluateCollapse(a, b, out float cab))
                    heap.Push(new HeapItem { Cost = cab, U = a, V = b, Generation = generation });
                if (TryEvaluateCollapse(b, a, out float cba))
                    heap.Push(new HeapItem { Cost = cba, U = b, V = a, Generation = generation });
            }

            foreach (var kv in edgeTriCount)
            {
                var (a, b) = kv.Key;
                EnqueuePair(a, b);
            }

            void Collapse(HeapItem item)
            {
                int u = item.U;
                int v = item.V;
                if (!vertAlive[u] || !vertAlive[v]) return;
                if (changedAt[u] > item.Generation || changedAt[v] > item.Generation) return;
                if (!CanMerge(u, v) || !TryEvaluateCollapse(u, v, out _)) return;

                vertAlive[u] = false;
                activeVerts--;

                var uCorners = vertCorners[u];
                for (int i = 0; i < uCorners.Count; i++)
                {
                    int t = uCorners[i] / 3;
                    ref var face = ref faces[t];
                    if (face.A == v || face.B == v || face.C == v)
                    {
                        triAlive[t] = false;
                    }
                    else
                    {
                        if (face.A == u) face.A = v;
                        else if (face.B == u) face.B = v;
                        else if (face.C == u) face.C = v;
                        UpdateFace(t);
                        vertCorners[v].Add(uCorners[i]);
                    }
                }
                uCorners.Clear();

                changedAt[v] = ++generation;
                RefreshRing(v);
                var ring = neighbors[v];
                for (int i = 0; i < degree[v]; i++)
                {
                    int w = ring[i];
                    changedAt[w] = generation;
                    RefreshRing(w);
                }

                for (int i = 0; i < degree[v]; i++)
                {
                    int w = ring[i];
                    EnqueuePair(v, w);
                    for (int k = 0; k < degree[w]; k++)
                    {
                        int j = neighbors[w][k];
                        if (j != v && (w < j || changedAt[j] != generation)) EnqueuePair(w, j);
                    }
                }
            }

            while (activeVerts > targetNodes && heap.Count > 0) Collapse(heap.Pop());
            if (activeVerts > targetNodes)
            {
                minNormalDot = 0.05f;
                maxValence = 11;
                for (int i = 0; i < wCount; i++)
                {
                    if (!vertAlive[i]) continue;
                    for (int k = 0; k < degree[i]; k++)
                    {
                        int j = neighbors[i][k];
                        if (i < j) EnqueuePair(i, j);
                    }
                }
                while (activeVerts > targetNodes && heap.Count > 0) Collapse(heap.Pop());
            }

            return PackResult(wSrc, wFree, faces, triAlive);
        }

        private static Result PackResult(int[] wSrc, float[] wFree, (int A, int B, int C)[] faces, bool[] triAlive)
        {
            int wCount = wSrc.Length, tCount = triAlive.Length;
            var remap = new int[wCount];
            for (int t = 0; t < tCount; t++)
                if (triAlive[t]) remap[faces[t].A] = remap[faces[t].B] = remap[faces[t].C] = 1;
            var outSrc = new List<int>(wCount);
            var outFree = new List<float>(wCount);

            for (int i = 0; i < wCount; i++)
            {
                if (remap[i] == 0) continue;
                remap[i] = outSrc.Count;
                outSrc.Add(wSrc[i]);
                outFree.Add(wFree[i] <= 0.001f ? 0f : wFree[i]);
            }

            var outTris = new List<int>(tCount * 3);
            for (int t = 0; t < tCount; t++)
            {
                if (!triAlive[t]) continue;
                var (a, b, c) = faces[t];
                outTris.Add(remap[a]);
                outTris.Add(remap[b]);
                outTris.Add(remap[c]);
            }

            return new Result
            {
                SourceVertices = outSrc.ToArray(),
                Freedoms = outFree.ToArray(),
                Triangles = outTris.ToArray()
            };
        }
    }
}
