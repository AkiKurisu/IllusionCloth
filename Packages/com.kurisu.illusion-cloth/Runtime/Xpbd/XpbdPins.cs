using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    public readonly struct ClothPin
    {
        public readonly int Vertex;
        public readonly Vector3 Target;

        public ClothPin(int vertex, Vector3 target)
        {
            Vertex = vertex;
            Target = target;
        }
    }

    internal sealed class XpbdPins
    {
        struct Sample
        {
            public int Particle, Pin, Vertex;
            public float Weight;
        }

        const int Capacity = 64;
        const float Radius = .1f, Pull = .012f;

        static readonly int Targets = Shader.PropertyToID("_Pins");
        static readonly int PinCount = Shader.PropertyToID("_PinCount");
        static readonly int SampleCount = Shader.PropertyToID("_PinSampleCount");

        readonly ComputeShader shader;
        readonly int kernel;
        readonly XpbdPattern pattern;
        readonly GraphicsBuffer samples;
        readonly Vector4[] reach = new Vector4[Capacity];
        int[] vertices = Array.Empty<int>();
        // Targets at the ends of the current frame and of the current simulation interval.
        Vector3[] frameFrom = Array.Empty<Vector3>(), frameTo = Array.Empty<Vector3>();
        Vector3[] stepFrom = Array.Empty<Vector3>(), stepTo = Array.Empty<Vector3>();
        bool changed;

        public static int BufferSize(int particles) => particles + Capacity;
        public static int Stride => 16;

        public XpbdPins(ComputeShader shader, int kernel, XpbdPattern pattern, GraphicsBuffer samples)
        {
            this.shader = shader;
            this.kernel = kernel;
            this.pattern = pattern;
            this.samples = samples;
        }

        public bool CanPin(int vertex) =>
            pattern.Weights[vertex] > 0 && (pattern.Islands == null || pattern.Islands[vertex] >= 0);

        public void Set(ReadOnlySpan<ClothPin> pins)
        {
            if (pins.Length > Capacity)
                throw new ArgumentException($"At most {Capacity} pins are supported.", nameof(pins));
            bool same = pins.Length == vertices.Length;
            for (int i = 0; same && i < pins.Length; i++) same = vertices[i] == pins[i].Vertex;
            if (!same) Rebuild(pins);
            for (int i = 0; i < pins.Length; i++) frameTo[i] = pins[i].Target;
        }

        void Rebuild(ReadOnlySpan<ClothPin> pins)
        {
            int count = pins.Length;
            var ids = new int[count];
            Vector3[] from = new Vector3[count], step = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                ids[i] = pins[i].Vertex;
                int old = Array.IndexOf(vertices, ids[i]);
                from[i] = old < 0 ? pins[i].Target : frameFrom[old];
                step[i] = old < 0 ? pins[i].Target : stepTo[old];
            }
            var patches = Patches(ids);
            vertices = ids;
            frameFrom = from;
            frameTo = new Vector3[count];
            stepFrom = new Vector3[count];
            stepTo = step;
            if (count > 0) samples.SetData(patches);
            shader.SetInt(PinCount, count);
            shader.SetInt(SampleCount, patches.Length);
            changed = true;
        }

        Sample[] Patches(int[] ids)
        {
            var particles = pattern.Particles;
            var owner = new Sample[particles.Length];
            var reached = new float[particles.Length];
            var centers = new int[ids.Length];
            var neighbors = Neighbors();
            for (int k = 0; k < ids.Length; k++)
            {
                int center = centers[k] = Nearest(ids[k]);
                if (center < 0) continue;
                var distance = new Dictionary<int, float> { [center] = 0 };
                var open = new Queue<int>();
                open.Enqueue(center);
                while (open.TryDequeue(out int i))
                    foreach (var (j, length) in neighbors[i])
                    {
                        float d = distance[i] + length;
                        if (d >= Radius || particles[j].Freedom == 0 || distance.TryGetValue(j, out float known) && known <= d)
                            continue;
                        distance[j] = d;
                        open.Enqueue(j);
                    }
                foreach (var pair in distance)
                {
                    // The inner half moves as one piece, otherwise display smoothing flattens the peak.
                    float weight = Mathf.SmoothStep(0, 1, 2 - 2 * pair.Value / Radius);
                    float held = owner[pair.Key].Weight;
                    if (weight < held || weight == 0 || weight == held && pair.Value >= reached[pair.Key]) continue;
                    owner[pair.Key] = new Sample { Particle = pair.Key, Pin = k, Weight = weight };
                    reached[pair.Key] = pair.Value;
                }
            }

            // Each pin's center comes first so the kernel can look it up by pin index.
            var result = new List<Sample>();
            for (int k = 0; k < ids.Length; k++)
            {
                bool owned = centers[k] >= 0 && owner[centers[k]].Pin == k;
                result.Add(new Sample { Particle = Math.Max(0, centers[k]), Pin = k, Vertex = ids[k], Weight = owned ? 1 : 0 });
            }
            foreach (var sample in owner)
                if (sample.Weight > 0 && centers[sample.Pin] != sample.Particle) result.Add(sample);
            return result.ToArray();
        }

        List<(int, float)>[] Neighbors()
        {
            var result = new List<(int, float)>[pattern.Particles.Length];
            for (int i = 0; i < result.Length; i++) result[i] = new List<(int, float)>();
            foreach (var edge in pattern.Links)
            {
                result[edge.A].Add((edge.B, edge.Length));
                result[edge.B].Add((edge.A, edge.Length));
            }
            return result;
        }

        int Nearest(int vertex)
        {
            if (!CanPin(vertex)) return -1;
            var islands = pattern.Islands;
            int nearest = -1;
            float best = float.PositiveInfinity;
            for (int i = 0; i < pattern.Particles.Length; i++)
            {
                ref var particle = ref pattern.Particles[i];
                if (particle.Freedom == 0 || islands != null && islands[particle.Source] != islands[vertex]) continue;
                float d = (particle.Rest - pattern.Rest[vertex]).sqrMagnitude;
                if (d < best)
                {
                    best = d;
                    nearest = i;
                }
            }
            return nearest;
        }

        public void Restart()
        {
            frameTo.CopyTo(frameFrom, 0);
            frameTo.CopyTo(stepFrom, 0);
            frameTo.CopyTo(stepTo, 0);
        }

        public void BeginStep(float t)
        {
            stepTo.CopyTo(stepFrom, 0);
            for (int i = 0; i < stepTo.Length; i++) stepTo[i] = Vector3.Lerp(frameFrom[i], frameTo[i], t);
        }

        public void EndFrame() => frameTo.CopyTo(frameFrom, 0);

        public bool ConsumeMotion(Vector3 shift)
        {
            bool moving = changed;
            changed = false;
            for (int i = 0; !moving && i < stepTo.Length; i++)
                moving = (stepTo[i] - stepFrom[i] - shift).sqrMagnitude > 4e-10f;
            return moving;
        }

        public void Place(float t, float last, Vector3 center, Vector3 previous, int substeps)
        {
            if (vertices.Length == 0) return;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 target = Vector3.Lerp(stepFrom[i], stepTo[i], t) - center;
                Vector3 before = Vector3.Lerp(stepFrom[i], stepTo[i], last) - previous;
                reach[i] = target;
                reach[i].w = Pull / substeps + Vector3.Distance(target, before);
            }
            shader.SetVectorArray(Targets, reach);
        }

        public void Hold()
        {
            if (vertices.Length > 0) shader.Dispatch(kernel, 1, 1, 1);
        }
    }
}
