using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Illusion.Cloth
{
    public sealed class XpbdFit
    {
        internal readonly XpbdPattern Pattern;
        internal readonly XpbdTopology Graph;
        internal readonly int[] CornerOffsets;
        internal readonly Vector2Int[] Corners;

        public int ParticleCount => Pattern.Particles.Length;
        public bool Anchored { get; }
#if UNITY_EDITOR
        public double BuildMilliseconds { get; internal set; }
#endif

        internal XpbdFit(XpbdPattern pattern)
        {
            Pattern = pattern;
            Graph = new XpbdTopology(pattern, XpbdSchedule.Realtime);
            Anchored = ConnectedToAnchors();
            XpbdTopology.BuildCorners(pattern.Rest.Length, pattern.Faces, out CornerOffsets, out Corners);
        }

        bool ConnectedToAnchors()
        {
            int count = ParticleCount;
            var parent = new int[count + 1];
            for (int i = 0; i <= count; i++)
                parent[i] = i == count || Pattern.Particles[i].Freedom == 0 ? count : i;

            int Root(int i)
            {
                while (i != parent[i])
                {
                    parent[i] = parent[parent[i]];
                    i = parent[i];
                }
                return i;
            }

            foreach (var edge in Graph.Edges)
            {
                int a = Root(edge.A), b = Root(edge.B);
                parent[Math.Min(a, b)] = Math.Max(a, b);
            }
            for (int i = 0; i < count; i++)
                if (Root(i) != count) return false;
            return true;
        }

        public XpbdPlayback CreatePlayback(ComputeShader solver, Vector3[] body, Vector3 acceleration) =>
            new(solver, Pattern, body, acceleration, XpbdSchedule.Realtime, Graph);
    }

    public sealed class XpbdFitCache
    {
        readonly int targetNodes, maxNodes;
        readonly float spacing;
        readonly List<Entry> recent = new();
        readonly SemaphoreSlim workers = new(2);

        public XpbdFitCache(int targetNodes, float spacing, int maxNodes)
        {
            this.targetNodes = targetNodes;
            this.spacing = spacing;
            this.maxNodes = maxNodes;
        }

        static unsafe bool SameBits<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b) where T : unmanaged
        {
            if (a.Length != b.Length) return false;
            if (a.IsEmpty) return true;
            fixed (T* left = a, right = b)
                return UnsafeUtility.MemCmp(left, right, (long)a.Length * sizeof(T)) == 0;
        }

        internal sealed class Entry
        {
            public Vector3[] Source, Worn;
            public int[] Faces, BodyFaces;
            public byte[] Counts;
            public BoneWeight1[] Bones;
            public Vector2Int[] Stitches;
            public ClothProfile Profile;
            public ClothMeshDecimator.Result? Proxy;
            public readonly CancellationTokenSource Queue = new();
            public int Users, Nodes;
            public volatile bool Started;
            public Task<XpbdFit> Work;

            public bool SameSurface(Mesh mesh, Vector3[] source, int[] faces, Vector3[] worn, ClothProfile profile,
                int[] bodyFaces, Vector2Int[] stitches)
            {
                return Profile.VertexCount == profile.VertexCount && Profile.Topology == profile.Topology &&
                    SameBits<Vector3>(Worn, worn) && SameBits<Vector3>(Source, source) &&
                    SameBits<int>(Faces, faces) && SameBits<int>(BodyFaces, bodyFaces) &&
                    SameBits<Vector2Int>(Stitches, stitches) &&
                    SameBits(Counts, mesh.GetBonesPerVertex().AsReadOnlySpan()) &&
                    SameBits(Bones, mesh.GetAllBoneWeights().AsReadOnlySpan());
            }

            public bool SameLayout(ClothProfile profile)
            {
                for (int i = 0; i < profile.VertexCount; i++)
                    if (Profile[i].Freedom != profile[i].Freedom || Profile[i].Gap != profile[i].Gap) return false;
                return true;
            }
        }

        public sealed class Request : IDisposable
        {
            readonly XpbdFitCache owner;
            Entry entry;
            public Task<XpbdFit> Work => entry.Work;

#if UNITY_EDITOR
            public static int Pending { get; private set; }
            public ClothFitSource Source { get; }
#endif
            internal Request(XpbdFitCache owner, Entry entry, bool reused)
            {
                this.owner = owner;
                this.entry = entry;
                entry.Users++;
#if UNITY_EDITOR
                Pending++;
                Source = !reused ? ClothFitSource.Build : entry.Work.IsCompletedSuccessfully ? ClothFitSource.Cached : ClothFitSource.Shared;
#endif
            }

            public void Dispose()
            {
                if (entry == null) return;
#if UNITY_EDITOR
                Pending--;
#endif
                if (--entry.Users == 0 && !entry.Started)
                {
                    entry.Queue.Cancel();
                    owner.recent.Remove(entry);
                }
                owner.Trim();
                entry = null;
            }
        }

        public Request Prepare(Mesh mesh, Vector3[] worn, ClothProfile profile, int[] bodyFaces,
            Vector2Int[] stitches, int nodes = 0)
        {
            if (nodes == 0) nodes = targetNodes;
            var vertices = mesh.vertices;
            var faces = mesh.triangles;
            ClothMeshDecimator.Result? proxy = null;
            for (int i = recent.Count - 1; i >= 0; --i)
            {
                var hit = recent[i];
                if (hit.Work.IsFaulted)
                {
                    recent.RemoveAt(i);
                    continue;
                }
                if (hit.Nodes != nodes || !hit.SameSurface(mesh, vertices, faces, worn, profile, bodyFaces, stitches)) continue;
                if (hit.Profile.StretchResponse == profile.StretchResponse &&
                    hit.Profile.BendResponse == profile.BendResponse &&
                    SameBits(hit.Profile.Vertices, profile.Vertices))
                {
                    recent.RemoveAt(i);
                    recent.Add(hit);
                    return new Request(this, hit, true);
                }
                if (!proxy.HasValue && hit.Work.IsCompletedSuccessfully && hit.SameLayout(profile))
                    proxy = hit.Proxy;
            }

            var entry = new Entry
            {
                Source = vertices, Faces = faces, Worn = (Vector3[])worn.Clone(), Profile = profile,
                BodyFaces = (int[])bodyFaces.Clone(), Stitches = (Vector2Int[])stitches.Clone(),
                Bones = mesh.GetAllBoneWeights().ToArray(), Counts = mesh.GetBonesPerVertex().ToArray(),
                Proxy = proxy, Nodes = nodes
            };
            entry.Work = Task.Run(() => Build(entry));
            recent.Add(entry);
            Trim();
            return new Request(this, entry, false);
        }

        void Trim()
        {
            for (int i = 0; recent.Count > 8 && i < recent.Count; i++)
                if (recent[i].Work.IsCompleted) recent.RemoveAt(i--);
        }

        async Task<XpbdFit> Build(Entry entry)
        {
            await workers.WaitAsync(entry.Queue.Token).ConfigureAwait(false);
            try
            {
                entry.Started = true;
                entry.Queue.Token.ThrowIfCancellationRequested();
                using var sample = ClothProfilerSamplers.Fit.Auto();
#if UNITY_EDITOR
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                var pattern = XpbdFitter.Fit(entry.Source, entry.Faces, entry.Counts, entry.Bones,
                    entry.Worn, entry.Profile, entry.BodyFaces, entry.Nodes, spacing, entry.Stitches, ref entry.Proxy);
                if (pattern.Particles.Length > maxNodes)
                    throw new ArgumentException("Too many particles after fitting.");
                var fit = new XpbdFit(pattern);
#if UNITY_EDITOR
                fit.BuildMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
#endif
                return fit;
            }
            finally
            {
                workers.Release();
            }
        }
    }
}
