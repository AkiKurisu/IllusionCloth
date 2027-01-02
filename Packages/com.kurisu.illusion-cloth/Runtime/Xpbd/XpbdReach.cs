using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    // The particles nearest to each vertex along the cloth. Layers that lie close together stay apart.
    internal sealed class XpbdReach
    {
        internal const int Width = 12;

        readonly int[] weld, counts;
        readonly (int particle, float distance)[] found;

        public XpbdReach(XpbdPattern data)
        {
            weld = data.Weld;
            counts = new int[weld.Length];
            found = new (int, float)[weld.Length * Width];
            BuildEdges(data, out var starts, out var ends, out var lengths);

            var heap = new Heap(weld.Length);
            for (int i = 0; i < data.Particles.Length; i++) heap.Push(0, weld[data.Particles[i].Source], i);
            while (heap.TryPop(out float distance, out int vertex, out int particle))
            {
                if (counts[vertex] == Width || Has(vertex, particle)) continue;
                found[vertex * Width + counts[vertex]++] = (particle, distance);
                for (int k = starts[vertex]; k < starts[vertex + 1]; k++)
                    if (counts[ends[k]] < Width) heap.Push(distance + lengths[k], ends[k], particle);
            }
        }

        public ReadOnlySpan<(int particle, float distance)> this[int vertex] =>
            new(found, weld[vertex] * Width, counts[weld[vertex]]);

        bool Has(int vertex, int particle)
        {
            for (int k = 0; k < counts[vertex]; k++)
                if (found[vertex * Width + k].particle == particle) return true;
            return false;
        }

        void BuildEdges(XpbdPattern data, out int[] starts, out int[] ends, out float[] lengths)
        {
            var faces = data.Faces;
            var edges = new HashSet<(int, int)>();
            starts = new int[weld.Length + 1];
            for (int i = 0; i < faces.Length; i += 3)
            for (int j = 0; j < 3; j++)
            {
                int a = weld[faces[i + j]], b = weld[faces[i + (j + 1) % 3]];
                if (a == b || !edges.Add(a < b ? (a, b) : (b, a))) continue;
                starts[a + 1]++;
                starts[b + 1]++;
            }
            for (int i = 1; i < starts.Length; i++) starts[i] += starts[i - 1];
            var cursor = (int[])starts.Clone();
            ends = new int[starts[^1]];
            lengths = new float[ends.Length];
            foreach (var (a, b) in edges)
            {
                float length = Vector3.Distance(data.Rest[a], data.Rest[b]);
                ends[cursor[a]] = b;
                lengths[cursor[a]++] = length;
                ends[cursor[b]] = a;
                lengths[cursor[b]++] = length;
            }
        }

        sealed class Heap
        {
            (float key, int vertex, int particle)[] items;
            int count;

            public Heap(int capacity) => items = new (float, int, int)[Math.Max(16, capacity)];

            public void Push(float key, int vertex, int particle)
            {
                if (count == items.Length) Array.Resize(ref items, count * 2);
                int i = count++;
                while (i > 0 && items[(i - 1) / 2].key > key)
                {
                    items[i] = items[(i - 1) / 2];
                    i = (i - 1) / 2;
                }
                items[i] = (key, vertex, particle);
            }

            public bool TryPop(out float key, out int vertex, out int particle)
            {
                (key, vertex, particle) = count > 0 ? items[0] : default;
                if (count == 0) return false;
                var last = items[--count];
                int i = 0;
                while (i * 2 + 1 < count)
                {
                    int child = i * 2 + 1;
                    if (child + 1 < count && items[child + 1].key < items[child].key) child++;
                    if (items[child].key >= last.key) break;
                    items[i] = items[child];
                    i = child;
                }
                items[i] = last;
                return true;
            }
        }
    }
}
