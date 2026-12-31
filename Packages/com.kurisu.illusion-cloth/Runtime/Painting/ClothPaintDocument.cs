using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    /// <summary>Per-vertex values of a <see cref="ClothProfile"/> that a brush can change.</summary>
    public enum ClothPaintChannel { Freedom, Friction, Decay, Gap }

    /// <summary>Edits a <see cref="ClothProfile"/> with brush strokes and undo. The source mesh is never changed.</summary>
    public sealed class ClothPaintDocument
    {
        const int HistoryLimit = 32;

        struct State
        {
            public float[][] Maps;
            public float Stretch, Bend;
            public int Differences;
        }

        readonly Mesh mesh;
        readonly Vector3[] positions;
        readonly int[] triangles;
        readonly List<(int vertex, float length)>[] graph;
        readonly float[] distances, coverage;
        readonly Queue<int> pending = new();

        readonly List<State> history = new();
        readonly State initial;
        State current;
        int cursor;
        int channel;
        float target, strength;

        public bool Dirty => current.Differences != 0 || Stretch != initial.Stretch || Bend != initial.Bend;
        public bool CanUndo => !InStroke && cursor > 0;
        public bool CanRedo => !InStroke && cursor + 1 < history.Count;
        public bool InStroke { get; private set; }
        public float Stretch => current.Stretch;
        public float Bend => current.Bend;

        public ClothPaintDocument(Mesh mesh, Vector3[] positions, ClothProfile original)
        {
            this.mesh = mesh;
            triangles = mesh.triangles;
            int n = mesh.vertexCount;
            if (positions.Length != n || !original.Matches(n, triangles))
                throw new ArgumentException("The fitted positions and profile must match the source mesh.");

            this.positions = (Vector3[])positions.Clone();
            graph = new List<(int, float)>[n];
            distances = new float[n];
            coverage = new float[n];
            var maps = new[] { new float[n], new float[n], new float[n], new float[n] };
            for (int i = 0; i < n; i++)
            {
                var v = original[i];
                maps[(int)ClothPaintChannel.Freedom][i] = v.Freedom;
                maps[(int)ClothPaintChannel.Friction][i] = v.Friction;
                maps[(int)ClothPaintChannel.Decay][i] = v.Decay;
                maps[(int)ClothPaintChannel.Gap][i] = v.Gap;
            }
            initial = new State { Maps = maps, Stretch = original.StretchResponse, Bend = original.BendResponse };
            current = initial;
            history.Add(initial);
            BuildGraph();
        }

        void BuildGraph()
        {
            var edges = new HashSet<(int, int)>();
            for (int i = 0; i < triangles.Length; i += 3)
            for (int j = 0; j < 3; j++)
            {
                int a = triangles[i + j], b = triangles[i + (j + 1) % 3];
                if (edges.Add(a < b ? (a, b) : (b, a)))
                    Connect(a, b, Vector3.Distance(positions[a], positions[b]));
            }

            var vertices = mesh.vertices;
            var counts = mesh.GetBonesPerVertex();
            var bones = mesh.GetAllBoneWeights();
            var offsets = new int[vertices.Length + 1];
            for (int i = 0; i < counts.Length; i++) offsets[i + 1] = offsets[i] + counts[i];

            bool SameSkin(int a, int b)
            {
                int count = offsets[a + 1] - offsets[a];
                if (count != offsets[b + 1] - offsets[b]) return false;
                for (int i = 0; i < count; i++)
                    if (!bones[offsets[a] + i].Equals(bones[offsets[b] + i])) return false;
                return true;
            }

            // Seam identity must not depend on a channel that the brush itself can change.
            var heads = new Dictionary<(Vector3, Vector3), int>();
            var next = new int[vertices.Length];
            for (int i = 0; i < vertices.Length; i++)
            {
                var key = (vertices[i], positions[i]);
                int match = heads.TryGetValue(key, out int first) ? first : -1;
                next[i] = match;
                while (match >= 0 && !SameSkin(i, match)) match = next[match];
                if (match >= 0) Connect(i, match, 0);
                else heads[key] = i;
            }

            void Connect(int a, int b, float length)
            {
                (graph[a] ??= new List<(int, float)>()).Add((b, length));
                (graph[b] ??= new List<(int, float)>()).Add((a, length));
            }
        }

        public float Value(ClothPaintChannel channel, int vertex) => current.Maps[(int)channel][vertex];

        public void BeginStroke(ClothPaintChannel channel, float value, float strength)
        {
            if (InStroke) throw new InvalidOperationException("Finish the current stroke first.");
            if (!float.IsFinite(value) || value < 0 || (channel == ClothPaintChannel.Freedom && value > 1)
                || (channel == ClothPaintChannel.Gap && value >= .035f))
                throw new ArgumentOutOfRangeException(nameof(value));
            if (!(strength >= 0 && strength <= 1)) throw new ArgumentOutOfRangeException(nameof(strength));

            this.channel = (int)channel;
            this.strength = strength;
            target = value;
            Array.Clear(coverage, 0, coverage.Length);
            // History shares untouched maps. Interpolate from the stroke start, never the last dab.
            current.Maps = (float[][])current.Maps.Clone();
            current.Maps[this.channel] = (float[])current.Maps[this.channel].Clone();
            InStroke = true;
        }

        /// <summary>Paints around a point on a triangle. The brush spreads along the connected surface, so it never reaches the back of a fold.</summary>
        public bool Dab(int triangle, Vector3 point, float radius)
        {
            if (!InStroke || strength == 0 || (uint)triangle >= triangles.Length / 3 || !(radius >= 0))
                return false;

            Array.Fill(distances, float.PositiveInfinity);
            int nearest = -1;
            float closest = float.PositiveInfinity;
            for (int i = 0; i < 3; i++)
            {
                int v = triangles[3 * triangle + i];
                float distance = Vector3.Distance(positions[v], point);
                if (distance < closest)
                {
                    nearest = v;
                    closest = distance;
                }
                if (distance < radius) Visit(v, distance);
            }
            if (pending.Count == 0)
            {
                radius = 0;
                Visit(nearest, 0);
            }

            bool changed = false;
            while (pending.Count > 0)
            {
                int v = pending.Dequeue();
                float d = distances[v];
                // A full-strength stroke must reach exact zero to pin a vertex.
                float amount = d <= radius * .25f ? strength : strength * Mathf.SmoothStep(1, 0, (d / radius - .25f) / .75f);
                if (amount > coverage[v])
                {
                    coverage[v] = amount;
                    float from = history[cursor].Maps[channel][v];
                    float value = amount == 1 ? target : Mathf.Lerp(from, target, amount);
                    var map = current.Maps[channel];
                    if (map[v] != value)
                    {
                        float original = initial.Maps[channel][v];
                        if (map[v] == original) current.Differences++;
                        if (value == original) current.Differences--;
                        map[v] = value;
                        changed = true;
                    }
                }
                foreach (var edge in graph[v])
                    if (d + edge.length <= radius) Visit(edge.vertex, d + edge.length);
            }
            return changed;

            void Visit(int v, float d)
            {
                if (d >= distances[v]) return;
                distances[v] = d;
                pending.Enqueue(v);
            }
        }

        public bool EndStroke()
        {
            if (!InStroke) return false;
            InStroke = false;
            if (!current.Maps[channel].AsSpan().SequenceEqual(history[cursor].Maps[channel]))
                return Commit();
            current = history[cursor];
            return false;
        }

        public void CancelStroke()
        {
            InStroke = false;
            current = history[cursor];
        }

        public bool SetMaterial(float stretch, float bend)
        {
            if (InStroke || !(stretch > 0 && stretch <= 1 && bend >= 0 && bend <= 1)) return false;
            if (stretch == Stretch && bend == Bend) return false;
            current.Stretch = stretch;
            current.Bend = bend;
            return Commit();
        }

        public bool Undo()
        {
            if (!CanUndo) return false;
            current = history[--cursor];
            return true;
        }

        public bool Redo()
        {
            if (!CanRedo) return false;
            current = history[++cursor];
            return true;
        }

        public bool Restore()
        {
            if (InStroke || !Dirty) return false;
            current = initial;
            return Commit();
        }

        bool Commit()
        {
            history.RemoveRange(cursor + 1, history.Count - cursor - 1);
            history.Add(current);
            if (history.Count > HistoryLimit + 1) history.RemoveAt(0);
            cursor = history.Count - 1;
            return true;
        }

        public ClothProfile Snapshot()
        {
            var samples = new ClothProfile.Vertex[positions.Length];
            for (int i = 0; i < samples.Length; i++)
                samples[i] = new ClothProfile.Vertex(Value(ClothPaintChannel.Freedom, i), Value(ClothPaintChannel.Friction, i),
                    Value(ClothPaintChannel.Decay, i), Value(ClothPaintChannel.Gap, i));
            return new ClothProfile(mesh, samples, Stretch, Bend);
        }
    }
}
