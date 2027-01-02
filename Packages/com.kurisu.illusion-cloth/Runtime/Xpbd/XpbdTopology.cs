using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    internal sealed class XpbdTopology
    {
        internal struct Edge
        {
            public int A, B;
            public float Length, Compliance;
        }

        // Keeps the angle between two triangles. The weights cancel out when the triangles lie flat.
        internal struct Fold
        {
            public int A, B, C, D;
            public Vector4 Weights;
            public float Height, Fraction;
        }

        internal struct Neighbor
        {
            public int Index;
            public float Length;
        }

        internal struct Patch
        {
            public int A, B, C;
            public Vector3 Offset;
            public float Weight, Gap, Radius;
        }

        sealed class Phase
        {
            public float Response;
            public readonly HashSet<int> Used = new();
            public readonly List<Edge> Edges = new();
        }

        const float MinFoldHeight = .003f, SharpestFold = 150;

        public readonly Edge[] Edges;
        public readonly Fold[] Folds = Array.Empty<Fold>();
        public readonly Vector2Int[] FoldPhases = Array.Empty<Vector2Int>();
        public readonly Patch[] Patches;
        public readonly int[] NeighborStarts, Anchors;
        public readonly Vector2Int[] Projection, Stitches;
        public readonly float[] StitchLengths;
        public readonly Neighbor[] Neighbors;
        public readonly Vector2Int[] Segments, Copies;
        public readonly int[] PhaseOffsets, SegmentOffsets, RigidPhases;
        public readonly bool JoinDuringRelaxation;

        public XpbdSurface.Layout BodyLayout;
        readonly Dictionary<Array, GraphicsBuffer> shared = new();
        int users;
#if UNITY_EDITOR
        internal long SharedBytes { get; private set; }
#endif

        public void Retain() => users++;

        public unsafe GraphicsBuffer Upload<T>(T[] values) where T : unmanaged
        {
            if (shared.TryGetValue(values, out var existing)) return existing;
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, values.Length), sizeof(T));
            try
            {
                if (values.Length > 0) buffer.SetData(values);
                shared.Add(values, buffer);
#if UNITY_EDITOR
                SharedBytes += (long)buffer.count * buffer.stride;
#endif
                return buffer;
            }
            catch
            {
                buffer.Dispose();
                throw;
            }
        }

        public void Release()
        {
            if (--users != 0) return;
            foreach (var buffer in shared.Values) buffer.Dispose();
            shared.Clear();
#if UNITY_EDITOR
            SharedBytes = 0;
#endif
        }

        public XpbdTopology(XpbdPattern data, XpbdSchedule schedule)
        {
            Anchors = Array.ConvertAll(Array.FindAll(data.Particles, p => p.Freedom <= .02f), p => p.Source);
            Stitches = Array.FindAll(data.Stitches, pair => data.Weights[pair.x] > 0);
            JoinDuringRelaxation = Array.Exists(Stitches, pair => data.Islands[pair.x] >= 0);
            StitchLengths = Array.ConvertAll(Stitches, pair => Vector3.Distance(data.Rest[pair.x], data.Rest[pair.y]));

            bool grouped = schedule.Method == XpbdSchedule.Mode.Realtime && data.Particles.Length <= 1024;
            var folded = new HashSet<int>();
            if (grouped) BuildFolds(data, folded, out Folds, out FoldPhases);

            var phases = new List<Phase>();
            const float match = 1f / 120;
            for (int link = 0; link < data.Links.Length; link++)
            {
                if (folded.Contains(link)) continue;
                var e = data.Links[link];
                float sum = (data.Particles[e.A].Freedom > 0 ? 1 : 0) + (data.Particles[e.B].Freedom > 0 ? 1 : 0);
                float uncorrected = (float)(1f - Math.Min(e.Response, schedule.ResponseLimit));
                float fraction = (float)(1f - (float)Math.Sqrt(uncorrected));
                if (sum == 0 || fraction == 0) continue;
                Phase phase = null;
                foreach (var candidate in phases)
                {
                    if (candidate.Response != e.Response || candidate.Used.Contains(e.A) || candidate.Used.Contains(e.B)) continue;
                    phase = candidate;
                    break;
                }
                if (phase == null)
                {
                    phase = new Phase { Response = e.Response };
                    phases.Add(phase);
                }
                phase.Used.Add(e.A);
                phase.Used.Add(e.B);
                float scale = match * match * sum;
                float numerator = (float)(scale * (float)(1f - fraction));
                phase.Edges.Add(new Edge
                {
                    A = e.A, B = e.B, Length = e.Length,
                    Compliance = numerator / fraction
                });
            }
            var rigid = new List<int>();
            if (schedule.Method == XpbdSchedule.Mode.Realtime)
                for (int i = 0; i < phases.Count; i++)
                    if (phases[i].Response == 1) rigid.Add(i);
            RigidPhases = rigid.ToArray();
            PhaseOffsets = new int[phases.Count + 1];
            for (int i = 0; i < phases.Count; i++) PhaseOffsets[i + 1] = PhaseOffsets[i] + phases[i].Edges.Count;
            Edges = new Edge[PhaseOffsets[^1]];
            for (int i = 0; i < phases.Count; i++) phases[i].Edges.CopyTo(Edges, PhaseOffsets[i]);

            if (grouped)
            {
                Projection = new Vector2Int[phases.Count + RigidPhases.Length * XpbdSchedule.TensionSweeps];
                int cursor = 0;
                void Add(int i) => Projection[cursor++] = new Vector2Int(PhaseOffsets[i], PhaseOffsets[i + 1]);
                for (int i = 0; i < phases.Count; ++i) Add(i);
                for (int i = 0; i < XpbdSchedule.TensionSweeps; ++i)
                    foreach (int phase in RigidPhases) Add(phase);
            }

            Patches = new Patch[data.Rest.Length];
            var search = new BindingSearch(data);
            for (int i = 0; i < Patches.Length; i++) Patches[i] = search.Bind(i);

            var copies = new List<Vector2Int>();
            var roots = data.SurfaceRoots;
            for (int i = 0; i < roots.Length; ++i)
                if (i != roots[i]) copies.Add(new Vector2Int(roots[i], i));
            Copies = copies.ToArray();

            var next = schedule.Method == XpbdSchedule.Mode.Reference ? new int[Patches.Length] : null;
            var used = new List<HashSet<int>>();
            var groups = new List<List<Vector2Int>>();
            var unique = new HashSet<(int, int)>();
            for (int i = 0; i < data.Faces.Length; i += 3)
            for (int j = 0; j < 3; j++)
            {
                if (data.Islands != null && data.Islands[data.Faces[i]] < 0) continue;
                int a = roots[data.Faces[i + j]], b = roots[data.Faces[i + (j + 1) % 3]];
                if (a == b || data.Weights[a] + data.Weights[b] == 0 || !unique.Add((Math.Min(a, b), Math.Max(a, b)))) continue;
                int level = 0;
                if (next == null)
                {
                    while (level < used.Count && (used[level].Contains(a) || used[level].Contains(b))) level++;
                    if (level == used.Count) used.Add(new HashSet<int>());
                    used[level].Add(a);
                    used[level].Add(b);
                }
                else
                {
                    level = Math.Max(next[a], next[b]);
                    next[a] = next[b] = level + 1;
                }
                if (groups.Count == level) groups.Add(new List<Vector2Int>());
                groups[level].Add(new Vector2Int(a, b));
            }
            SegmentOffsets = new int[groups.Count + 1];
            Segments = new Vector2Int[unique.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                groups[i].CopyTo(Segments, SegmentOffsets[i]);
                SegmentOffsets[i + 1] = SegmentOffsets[i] + groups[i].Count;
            }
            if (schedule.Method != XpbdSchedule.Mode.Reference && data.Particles.Length < data.Rest.Length)
                BuildNeighbors(data.Rest, out NeighborStarts, out Neighbors);
        }

        static void BuildFolds(XpbdPattern data, HashSet<int> replaced, out Fold[] folds, out Vector2Int[] phases)
        {
            var groups = new List<List<Fold>>();
            var used = new List<HashSet<int>>();
            var refused = new HashSet<int>();
            foreach (var source in data.Folds)
            {
                if (!TryFold(data.Particles, source, out var fold))
                {
                    refused.Add(source.Link);
                    continue;
                }
                replaced.Add(source.Link);
                int[] ids = { fold.A, fold.B, fold.C, fold.D };
                int level = 0;
                while (level < used.Count && used[level].Overlaps(ids)) level++;
                if (level == used.Count)
                {
                    used.Add(new HashSet<int>());
                    groups.Add(new List<Fold>());
                }
                used[level].UnionWith(ids);
                groups[level].Add(fold);
            }
            replaced.ExceptWith(refused);

            var ordered = new List<Fold>();
            phases = new Vector2Int[groups.Count];
            for (int i = 0; i < groups.Count; i++)
            {
                phases[i] = new Vector2Int(ordered.Count, ordered.Count + groups[i].Count);
                ordered.AddRange(groups[i]);
            }
            folds = ordered.ToArray();
        }

        static bool TryFold(XpbdPattern.Particle[] particles, XpbdPattern.Fold source, out Fold fold)
        {
            fold = default;
            float fraction = 1 - Mathf.Sqrt(1 - source.Response);
            if (fraction == 0) return false;
            if (particles[source.A].Freedom + particles[source.B].Freedom +
                particles[source.C].Freedom + particles[source.D].Freedom == 0) return false;

            Vector3 a = particles[source.A].Rest, edge = particles[source.B].Rest - a;
            Vector3 toC = particles[source.C].Rest - a, toD = particles[source.D].Rest - a;
            float alongC = Vector3.Dot(toC, edge) / edge.sqrMagnitude, alongD = Vector3.Dot(toD, edge) / edge.sqrMagnitude;
            // A foot far outside the edge belongs to a sliver whose weights would be extreme.
            if (!(Mathf.Abs(alongC - .5f) <= 1.5f && Mathf.Abs(alongD - .5f) <= 1.5f)) return false;
            Vector3 upC = toC - alongC * edge, upD = toD - alongD * edge;
            float heightC = upC.magnitude, heightD = upD.magnitude;
            if (heightC < MinFoldHeight || heightD < MinFoldHeight) return false;

            // Near a full fold the bisector is undefined, so the distance link has to hold the crease.
            var bisector = Vector3.Cross(edge, toC).normalized - Vector3.Cross(edge, toD).normalized;
            if (bisector.magnitude < 2 * Mathf.Cos(SharpestFold * .5f * Mathf.Deg2Rad)) return false;

            float weightC = heightD / (heightC + heightD), weightD = heightC / (heightC + heightD);
            var height = weightC * upC + weightD * upD;
            fold = new Fold
            {
                A = source.A, B = source.B, C = source.C, D = source.D,
                Weights = new Vector4(-(1 - alongC) * weightC - (1 - alongD) * weightD,
                    -alongC * weightC - alongD * weightD, weightC, weightD),
                Height = Vector3.Dot(height, bisector) < 0 ? -height.magnitude : height.magnitude,
                Fraction = fraction
            };
            return true;
        }

        internal static void BuildCorners(int vertexCount, int[] triangles, out int[] starts, out Vector2Int[] pairs)
        {
            starts = new int[vertexCount + 1];
            foreach (int v in triangles) starts[v + 1]++;
            for (int i = 1; i <= vertexCount; i++) starts[i] += starts[i - 1];

            var cursor = (int[])starts.Clone();
            pairs = new Vector2Int[Math.Max(1, triangles.Length)];
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int a = triangles[i], b = triangles[i + 1], c = triangles[i + 2];
                pairs[cursor[a]++] = new Vector2Int(b, c);
                pairs[cursor[b]++] = new Vector2Int(c, a);
                pairs[cursor[c]++] = new Vector2Int(a, b);
            }
        }

        void BuildNeighbors(Vector3[] rest, out int[] starts, out Neighbor[] neighbors)
        {
            starts = new int[rest.Length + 1];
            foreach (var edge in Segments)
            {
                starts[edge.x + 1]++;
                starts[edge.y + 1]++;
            }
            for (int i = 1; i < starts.Length; i++) starts[i] += starts[i - 1];
            var cursor = (int[])starts.Clone();
            neighbors = new Neighbor[starts[^1]];
            foreach (var edge in Segments)
            {
                float length = Vector3.Distance(rest[edge.x], rest[edge.y]);
                neighbors[cursor[edge.x]++] = new Neighbor { Index = edge.y, Length = length };
                neighbors[cursor[edge.y]++] = new Neighbor { Index = edge.x, Length = length };
            }
        }

        // Mono needs explicit rounding here to match the reference's float sums.
        static float Dot(Vector3 a, Vector3 b)
        {
            var d = Vector3.Scale(a, b);
            return (float)(d.x + d.y) + d.z;
        }

        static Vector3 Cross(Vector3 a, Vector3 b) =>
            new Vector3(a.y * b.z, a.z * b.x, a.x * b.y) - new Vector3(a.z * b.y, a.x * b.z, a.y * b.x);

        internal static float Squared(Vector3 v) => Dot(v, v);

        static Vector3 Unit(Vector3 v) => v / (float)Math.Sqrt(Squared(v));

        sealed class BindingSearch
        {
            struct Point
            {
                public Vector3 Rest;
                public int Index, Axis;
            }

            sealed class ByAxis : IComparer<Point>
            {
                public int Axis;
                public int Compare(Point x, Point y) => x.Rest[Axis].CompareTo(y.Rest[Axis]);
            }

            const int LeafSize = 4;
            readonly XpbdPattern data;
            readonly Dictionary<int, (int start, int end)> ranges = new();
            readonly Point[] points;
            readonly XpbdReach reach;
            readonly ByAxis order = new();

            Vector3 origin, offset, u;
            int chosen, a, b;
            float best, limit;

            public BindingSearch(XpbdPattern data)
            {
                this.data = data;
                if (data.Weld != null) reach = new XpbdReach(data);
                var nodes = data.Particles;
                points = new Point[nodes.Length];
                var panels = new Dictionary<int, List<int>>();
                for (int j = 0; j < nodes.Length; ++j)
                {
                    int island = data.Islands == null ? 0 : data.Islands[nodes[j].Source];
                    if (island < 0) continue;
                    if (!panels.TryGetValue(island, out var ids)) panels.Add(island, ids = new List<int>());
                    ids.Add(j);
                }
                int count = 0;
                foreach (var panel in panels)
                {
                    int start = count;
                    foreach (int j in panel.Value)
                        points[count++] = new Point { Index = j, Rest = nodes[j].Rest };
                    ranges.Add(panel.Key, (start, count));
                    Split(start, count);
                }
            }

            void Split(int lo, int hi)
            {
                if (hi - lo <= LeafSize) return;
                var min = points[lo].Rest;
                var max = min;
                for (int i = lo + 1; i < hi; i++)
                {
                    min = Vector3.Min(min, points[i].Rest);
                    max = Vector3.Max(max, points[i].Rest);
                }
                var span = max - min;
                int axis = span.x > span.y ? 0 : 1;
                order.Axis = span.z > span[axis] ? 2 : axis;
                Array.Sort(points, lo, hi - lo, order);
                int mid = lo + (hi - lo) / 2;
                points[mid].Axis = order.Axis;
                Split(lo, mid);
                Split(mid + 1, hi);
            }

            public Patch Bind(int i)
            {
                int island = data.Islands == null ? 0 : data.Islands[i];
                if (island < 0) return default;
                ranges.TryGetValue(island, out var range);
                var nodes = data.Particles;
                origin = data.Rest[i];
                a = b = -1;
                a = Find(i, range);
                if (a < 0) throw new ArgumentException("No binding particle on this panel.");
                origin = nodes[a].Rest;
                offset = data.Rest[i] - origin;
                var patch = new Patch
                {
                    A = a, B = -1, C = -1, Offset = offset, Weight = data.Weights[i], Gap = data.Gaps[i],
                    Radius = XpbdFitter.Radius(data.Weights[i])
                };
                if (best <= 1e-12f || patch.Weight == 0) return patch;

                b = Find(i, range);
                if (b < 0) throw new ArgumentException("Missing distinct binding edge");
                u = Unit(nodes[b].Rest - origin);
                int c = Find(i, range);
                if (c < 0) return patch;
                var n = Unit(Cross(u, nodes[c].Rest - origin));
                patch.B = b;
                patch.C = c;
                patch.Offset = new Vector3(Dot(u, offset), Dot(Cross(n, u), offset), Dot(n, offset));
                return patch;
            }

            int Find(int vertex, (int start, int end) range)
            {
                limit = best = float.PositiveInfinity;
                chosen = -1;
                if (reach != null)
                {
                    foreach (var (particle, distance) in reach[vertex])
                        Test(particle, data.Particles[particle].Rest - origin, distance * distance);
                    if (chosen >= 0) return chosen;
                }
                Search(range.start, range.end);
                return chosen;
            }

            void Search(int lo, int hi)
            {
                if (hi - lo <= LeafSize)
                {
                    for (int i = lo; i < hi; i++) Test(i);
                    return;
                }
                int mid = lo + (hi - lo) / 2;
                int axis = points[mid].Axis;
                float delta = (float)(origin[axis] - points[mid].Rest[axis]);
                if (delta < 0) Search(lo, mid);
                else Search(mid + 1, hi);

                float bound = (float)(delta * delta);
                if (bound > limit) return;
                if (a >= 0)
                {
                    float target = (float)(offset[axis] + delta);
                    if ((target < 0) == (delta < 0) && (float)(bound + 2 * (float)(target * target)) > limit)
                        return;
                }
                Test(mid);
                if (delta < 0) Search(mid + 1, hi);
                else Search(lo, mid);
            }

            void Test(int i)
            {
                ref var node = ref points[i];
                var v = node.Rest - origin;
                Test(node.Index, v, Squared(a < 0 ? v : offset - v));
            }

            void Test(int j, Vector3 v, float away)
            {
                if (j == a || j == b) return;
                if ((float)(v.x * v.x) > limit || (float)(v.y * v.y) > limit || (float)(v.z * v.z) > limit) return;
                float d = Squared(v);
                if (d > limit) return;
                float score = a < 0 ? away : d;
                if (a >= 0)
                {
                    if (d < 1e-10f) return;
                    score = (float)(d + 2 * away);
                    if (b >= 0)
                    {
                        if (score > limit) return;
                        float projected = Squared(Cross(u, v));
                        if (projected < (float)(.08f * d)) return;
                        score = (float)(score * d) / projected;
                    }
                }
                if (score < best || (score == best && j < chosen))
                {
                    best = score;
                    chosen = j;
                    // Allow for rounding in the projected length when pruning the third point.
                    limit = b < 0 ? score : score * 2;
                }
            }
        }
    }
}
