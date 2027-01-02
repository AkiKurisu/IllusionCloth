using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    public static class XpbdFitter
    {
        // How far the cloth may move from the skinned pose, in meters.
        internal static float Radius(float freedom)
        {
            float loose = Mathf.Max(0, freedom - .6f);
            return freedom >= 1 ? float.PositiveInfinity : .08f * freedom + 2.8f * loose * loose;
        }

        static int[] BuildWeldMap(Vector3[] source, Vector3[] fitted, float tolerance)
        {
            var map = new int[source.Length];
            var roots = new Dictionary<Vector3, int>(source.Length);
            for (int i = 0; i < source.Length; i++)
            {
                if (roots.TryGetValue(source[i], out int existing) &&
                    (fitted[existing] - fitted[i]).sqrMagnitude <= tolerance * tolerance)
                    map[i] = existing;
                else
                    roots[source[i]] = map[i] = i;
            }
            return map;
        }

        static int[] BuildSurfaceRoots(byte[] counts, BoneWeight1[] bones, Vector3[] source, Vector3[] worn,
            ClothProfile profile, int[] islands)
        {
            var roots = new int[source.Length];
            var offsets = new int[source.Length + 1];
            for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];

            bool SameSkin(int a, int b)
            {
                int count = offsets[a + 1] - offsets[a];
                if (count != offsets[b + 1] - offsets[b]) return false;
                for (int k = 0; k < count; k++)
                    if (!bones[offsets[a] + k].Equals(bones[offsets[b] + k])) return false;
                return true;
            }

            var heads = new Dictionary<(Vector3, Vector3, float, float), int>();
            var next = new int[source.Length];
            for (int i = 0; i < source.Length; i++)
            {
                roots[i] = i;
                var sample = profile[i];
                if (sample.Freedom == 0) continue;
                var key = (source[i], worn[i], sample.Freedom, sample.Gap);
                if (heads.TryGetValue(key, out int first))
                {
                    for (int j = first; j >= 0; j = next[j])
                    {
                        if (islands != null && islands[i] != islands[j]) continue;
                        if (!SameSkin(i, j)) continue;
                        roots[i] = j;
                        break;
                    }
                    if (roots[i] != i) continue;
                    next[i] = first;
                }
                else next[i] = -1;
                heads[key] = i;
            }
            return roots;
        }

        static int[] BuildIslands(int[] weld, int[] faces)
        {
            var parent = (int[])weld.Clone();
            int Root(int v)
            {
                while (parent[v] != v)
                {
                    parent[v] = parent[parent[v]];
                    v = parent[v];
                }
                return v;
            }

            for (int i = 0; i < faces.Length; i += 3)
            {
                int a = weld[faces[i]], b = weld[faces[i + 1]], c = weld[faces[i + 2]];
                if (a == b || b == c || c == a) continue;
                int panel = Root(a);
                parent[Root(b)] = panel;
                parent[Root(c)] = panel;
            }
            for (int i = 0; i < parent.Length; ++i) parent[i] = Root(i);
            return parent;
        }

        static Vector2Int[] ResolveStitches(Vector2Int[] stitches, int[] roots, int[] islands)
        {
            var children = new HashSet<int>();
            var anchors = new Dictionary<int, int>();
            var result = new List<Vector2Int>(stitches.Length);
            foreach (var pair in stitches)
            {
                if ((uint)pair.x >= roots.Length || (uint)pair.y >= roots.Length)
                    throw new ArgumentOutOfRangeException(nameof(stitches), "Stitch vertex outside the source mesh.");
                int x = roots[pair.x], y = roots[pair.y];
                if (islands[x] == islands[y])
                    throw new ArgumentException("A stitch must join distinct welded panels.", nameof(stitches));
                if (!children.Add(pair.x))
                    throw new ArgumentException("Duplicate stitch child.", nameof(stitches));
                if (anchors.TryGetValue(x, out int anchor))
                {
                    if (anchor != y)
                        throw new ArgumentException("Conflicting anchors at a split seam.", nameof(stitches));
                    continue;
                }
                anchors.Add(x, y);
                result.Add(new Vector2Int(x, y));
            }
            foreach (var pair in result)
                if (anchors.ContainsKey(pair.y))
                    throw new ArgumentException("A stitch anchor cannot also be a child.", nameof(stitches));
            return result.ToArray();
        }

        static void MarkFollowers(int[] islands, int[] roots, float[] freedom, Vector2Int[] joins)
        {
            var attached = new bool[roots.Length];
            var simulated = new bool[roots.Length];
            foreach (var pair in joins)
            {
                attached[pair.x] = true;
                simulated[islands[pair.y]] = true;
            }
            for (int i = 0; i < roots.Length; i++)
                if (freedom[i] > 0 && !attached[roots[i]]) simulated[islands[i]] = true;

            // Fully stitched trim follows the surface without its own particles.
            for (int i = 0; i < roots.Length; i++)
                if (!simulated[islands[i]]) islands[i] = -1;
        }

        public static XpbdPattern Fit(Mesh mesh, Vector3[] worn, ClothProfile profile, int[] bodyFaces,
            int targetNodes, float spacing, Vector2Int[] stitches = null)
        {
            ClothMeshDecimator.Result? proxy = null;
            return Fit(mesh.vertices, mesh.triangles, mesh.GetBonesPerVertex().ToArray(),
                mesh.GetAllBoneWeights().ToArray(), worn, profile, bodyFaces, targetNodes, spacing, stitches, ref proxy);
        }

        internal static XpbdPattern Fit(Vector3[] vertices, int[] faces, byte[] counts, BoneWeight1[] bones,
            Vector3[] worn, ClothProfile profile, int[] bodyFaces, int targetNodes, float spacing, Vector2Int[] stitches,
            ref ClothMeshDecimator.Result? reduced)
        {
            if (worn.Length != vertices.Length)
                throw new ArgumentException("Expected one fitted position per mesh vertex.");
            if (!profile.Matches(vertices.Length, faces))
                throw new ArgumentException("Cloth profile does not match the source topology.", nameof(profile));

            var freedom = new float[worn.Length];
            for (int i = 0; i < freedom.Length; ++i) freedom[i] = profile[i].Freedom;
            var weld = BuildWeldMap(vertices, worn, spacing * .01f);
            var islands = stitches is { Length: > 0 } ? BuildIslands(weld, faces) : null;
            var roots = BuildSurfaceRoots(counts, bones, vertices, worn, profile, islands);
            var joins = islands == null ? Array.Empty<Vector2Int>() : ResolveStitches(stitches, roots, islands);
            if (joins.Length != 0) MarkFollowers(islands, roots, freedom, joins);
            reduced ??= ClothMeshDecimator.Decimate(worn, faces, freedom, weld, targetNodes, islands);
            var proxy = reduced.Value;
            var source = proxy.SourceVertices;
            var weights = proxy.Freedoms;
            if (!Array.Exists(weights, w => w > 0))
                throw new ArgumentException("The cloth proxy needs movable vertices.");

            var links = new List<XpbdPattern.Link>();
            var opposite = new Dictionary<(int, int), int>();
            var folds = new List<XpbdPattern.Fold>();
            var tri = proxy.Triangles;
            for (int i = 0; i < tri.Length; i += 3)
            for (int j = 0; j < 3; j++)
            {
                int a = tri[i + j], b = tri[i + (j + 1) % 3], c = tri[i + (j + 2) % 3];
                int from = a, to = b;
                if (a > b) (a, b) = (b, a);
                if (opposite.TryGetValue((a, b), out int d))
                    folds.Add(new XpbdPattern.Fold { A = from, B = to, C = c, D = d, Response = profile.BendResponse });
                else
                {
                    opposite.Add((a, b), c);
                    Connect(a, b, profile.StretchResponse);
                }
            }
            foreach (var pair in joins)
            {
                if (islands[pair.x] < 0 || freedom[pair.x] + freedom[pair.y] == 0) continue;
                int a = Nearest(pair.x), b = Nearest(pair.y);
                if (opposite.TryAdd(a < b ? (a, b) : (b, a), -1))
                    Connect(a, b, profile.StretchResponse, true);
            }
            var bends = new Dictionary<(int, int), int>();
            for (int i = 0; i < folds.Count; i++)
            {
                var fold = folds[i];
                var edge = fold.C < fold.D ? (fold.C, fold.D) : (fold.D, fold.C);
                int count = links.Count;
                if (opposite.TryAdd(edge, -1)) Connect(edge.Item1, edge.Item2, profile.BendResponse);
                if (links.Count > count) bends.Add(edge, count);
                fold.Link = bends.GetValueOrDefault(edge, -1);
                folds[i] = fold;
            }

            var pattern = new XpbdPattern(roots, source.Length, links.Count, bodyFaces, faces, spacing)
            {
                Islands = islands, Weld = weld, Stitches = joins, Folds = folds.ToArray()
            };
            links.CopyTo(pattern.Links);
            Array.Copy(worn, pattern.Rest, worn.Length);
            Array.Copy(freedom, pattern.Weights, worn.Length);
            for (int i = 0; i < worn.Length; ++i) pattern.Gaps[i] = profile[i].Gap;
            for (int i = 0; i < source.Length; i++)
            {
                var sample = profile[source[i]];
                float w = weights[i];
                pattern.Particles[i] = new XpbdPattern.Particle
                {
                    Source = source[i], Rest = worn[source[i]], Freedom = w,
                    Radius = Radius(w),
                    Decay = sample.Decay, Friction = sample.Friction, Gap = sample.Gap
                };
            }
            return pattern;

            int Nearest(int vertex)
            {
                int nearest = -1;
                float best = float.PositiveInfinity;
                for (int i = 0; i < source.Length; ++i)
                {
                    if (islands[source[i]] != islands[vertex]) continue;
                    if (freedom[vertex] == 0 && weights[i] != 0) continue;
                    float d = (worn[source[i]] - worn[vertex]).sqrMagnitude;
                    if (d < best) { best = d; nearest = i; }
                }
                if (nearest < 0) throw new ArgumentException("No proxy for a stitch endpoint.", nameof(stitches));
                return nearest;
            }

            void Connect(int a, int b, float response, bool stitch = false)
            {
                if (weights[a] + weights[b] == 0) return;
                float length = Vector3.Distance(worn[source[a]], worn[source[b]]);
                if (length > 0 || stitch) links.Add(new XpbdPattern.Link { A = a, B = b, Length = length, Response = response });
            }
        }
    }
}
