using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    internal sealed class XpbdSurface : IDisposable
    {
        internal struct Node
        {
            public int Start, Count, Right, Skip, FirstLeaf, Leaves;
        }

        internal sealed class Layout
        {
            public readonly int[] Offsets, Incident, Levels, Schedule;
            public readonly Node[] Nodes;

            public Layout(int[] triangles)
            {
                int vertexCount = 0;
                foreach (int v in triangles) vertexCount = Math.Max(vertexCount, v + 1);
                Offsets = new int[vertexCount + 1];
                foreach (int v in triangles) Offsets[v + 1]++;
                for (int i = 1; i <= vertexCount; i++) Offsets[i] += Offsets[i - 1];
                var cursor = (int[])Offsets.Clone();
                Incident = new int[triangles.Length];
                for (int i = 0; i < triangles.Length; i++)
                    Incident[cursor[triangles[i]]++] = i / 3;

                var tree = new List<Node>();
                var levels = new List<List<int>>();
                int leaves = 0;
                if (triangles.Length != 0) Build(0, triangles.Length / 3, 0);
                Nodes = tree.ToArray();
                Levels = new int[levels.Count + 1];
                Schedule = new int[Nodes.Length];
                for (int i = 0; i < levels.Count; i++)
                {
                    levels[i].CopyTo(Schedule, Levels[i]);
                    Levels[i + 1] = Levels[i] + levels[i].Count;
                }

                int Build(int start, int count, int depth)
                {
                    int index = tree.Count, first = leaves;
                    tree.Add(default);
                    if (depth == levels.Count) levels.Add(new List<int>());
                    levels[depth].Add(index);
                    var node = new Node { FirstLeaf = first };
                    if (count <= 4)
                    {
                        node.Start = start;
                        node.Count = count;
                        leaves++;
                    }
                    else
                    {
                        int half = count / 2;
                        Build(start, half, depth + 1);
                        node.Right = Build(start + half, count - half, depth + 1);
                    }
                    node.Leaves = leaves - first;
                    node.Skip = tree.Count;
                    tree[index] = node;
                    return index;
                }
            }
        }

        readonly ComputeShader shader;
        readonly GraphicsBuffer previous, current;
        readonly List<GraphicsBuffer> owned = new();
#if UNITY_EDITOR
        internal long PrivateBytes => ClothInstanceStats.Bytes(owned);
#endif
        readonly GraphicsBuffer faces, order, bounds, normals, trianglesByLeaf;
        readonly int vertexCount, nodeCount, normalKernel, refitKernel;
        readonly int gridKernel, pages;
        readonly GraphicsBuffer masks;
        readonly int[] levelOffsets;
        static readonly int LevelStart = Shader.PropertyToID("_SurfaceLevelStart");
        static readonly int LevelCount = Shader.PropertyToID("_SurfaceLevelCount");

        public XpbdSurface(ComputeShader shader, Vector3[] seed, int[] triangles, XpbdTopology graph,
            GraphicsBuffer previous, GraphicsBuffer current, bool realtime, bool dense)
        {
            if (triangles.Length % 3 != 0) throw new ArgumentException("Incomplete triangle");
            this.shader = shader;
            this.previous = previous;
            this.current = current;
            int count = triangles.Length / 3;
            var indices = new int[count];
            var centers = new Vector3[count];
            for (int i = 0; i < count; i++)
            {
                int f = 3 * i;
                indices[i] = i;
                centers[i] = (seed[triangles[f]] + seed[triangles[f + 1]] + seed[triangles[f + 2]]) / 3;
            }
            Sort(centers, new float[count], indices, 0, count);
            var layout = graph.BodyLayout ??= new Layout(triangles);
            vertexCount = layout.Offsets.Length - 1;
            nodeCount = layout.Nodes.Length;
            levelOffsets = layout.Levels;

            try
            {
                faces = graph.Upload(triangles);
                order = Buffer(count, 4, indices);
                if (realtime) trianglesByLeaf = Buffer(count, 40);
                normals = Buffer(vertexCount, 12);
                shader.SetInt("_SurfaceNodeCount", nodeCount);
                int depth = Math.Max(0, levelOffsets.Length - 4);
                int tileCount = realtime && nodeCount > 0 ? levelOffsets[depth + 1] - levelOffsets[depth] : 0;
                int leaves = realtime && nodeCount > 0 ? layout.Nodes[0].Leaves : 0;
                bounds = Buffer(nodeCount + tileCount + leaves, 32);
                if (realtime)
                {
                    shader.SetInt("_TileFirst", levelOffsets[depth]);
                    shader.SetInt("_TileCount", tileCount);
                    pages = dense ? (tileCount + 31) / 32 : 0;
                    shader.SetInt("_MaskPages", pages);
                    masks = Buffer(pages * 5 * 128, 4);
                    gridKernel = shader.FindKernel("SurfaceGrid");
                    shader.SetBuffer(gridKernel, "_SurfaceBounds", bounds);
                    shader.SetBuffer(gridKernel, "_MaskOut", masks);
                }
                if (nodeCount == 0) return;

                normalKernel = shader.FindKernel("SurfaceNormals");
                refitKernel = shader.FindKernel("SurfaceRefit");
                shader.SetInt("_SurfaceVertexCount", vertexCount);
                shader.SetBuffer(normalKernel, "_SurfaceOffsets", graph.Upload(layout.Offsets));
                shader.SetBuffer(normalKernel, "_SurfaceIncident", graph.Upload(layout.Incident));
                shader.SetBuffer(normalKernel, "_SurfaceFaces", faces);
                shader.SetBuffer(normalKernel, "_SurfaceCurrent", current);
                shader.SetBuffer(normalKernel, "_SurfaceNormalOutput", normals);
                shader.SetBuffer(refitKernel, "_SurfaceCurrent", current);
                shader.SetBuffer(refitKernel, "_SurfaceFaces", faces);
                shader.SetBuffer(refitKernel, "_SurfaceOrder", order);
                shader.SetBuffer(refitKernel, "_SurfaceNodes", graph.Upload(layout.Nodes));
                if (realtime) shader.SetBuffer(refitKernel, "_TriangleOutput", trianglesByLeaf);
                shader.SetBuffer(refitKernel, "_SurfaceSchedule", graph.Upload(layout.Schedule));
                shader.SetBuffer(refitKernel, "_SurfaceBoundsOutput", bounds);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        GraphicsBuffer Buffer(int count, int stride, Array data = null)
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, count), stride);
            owned.Add(buffer);
            if (data is { Length: > 0 }) buffer.SetData(data);
            return buffer;
        }

        static void Sort(Vector3[] centers, float[] keys, int[] order, int start, int count)
        {
            if (count <= 4) return;
            Vector3 min = centers[order[start]], max = min;
            for (int i = start + 1; i < start + count; i++)
            {
                Vector3 p = centers[order[i]];
                min = Vector3.Min(min, p);
                max = Vector3.Max(max, p);
            }
            Vector3 size = max - min;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            for (int i = start; i < start + count; i++) keys[i] = centers[order[i]][axis];
            Array.Sort(keys, order, start, count);
            if (count >= 2048)
            {
                SortHalves(centers, keys, order, start, count);
                return;
            }
            int half = count / 2;
            Sort(centers, keys, order, start, half);
            Sort(centers, keys, order, start + half, count - half);
        }

        // Isolate the lambdas so small subtrees allocate no closures.
        static void SortHalves(Vector3[] centers, float[] keys, int[] order, int start, int count)
        {
            int half = count / 2;
            System.Threading.Tasks.Parallel.Invoke(
                () => Sort(centers, keys, order, start, half),
                () => Sort(centers, keys, order, start + half, count - half));
        }

        public void Bind(int kernel, bool particle = false)
        {
            if (masks != null && !particle) shader.SetBuffer(kernel, "_Masks", masks);
            shader.SetBuffer(kernel, "_SurfaceCurrent", current);
            shader.SetBuffer(kernel, "_SurfaceFaces", faces);
            if (trianglesByLeaf != null) shader.SetBuffer(kernel, "_Triangles", trianglesByLeaf);
            else shader.SetBuffer(kernel, "_SurfaceOrder", order);
            shader.SetBuffer(kernel, "_SurfacePrevious", previous);
            shader.SetBuffer(kernel, "_SurfaceNormals", normals);
            shader.SetBuffer(kernel, "_SurfaceBounds", bounds);
        }

        public void IndexDisplay()
        {
            if (pages > 0) shader.Dispatch(gridKernel, pages, 1, 1);
        }

        public void Refit()
        {
            if (nodeCount == 0) return;
            shader.Dispatch(normalKernel, (vertexCount + 63) / 64, 1, 1);
            for (int i = levelOffsets.Length - 2; i >= 0; i--)
            {
                int count = levelOffsets[i + 1] - levelOffsets[i];
                shader.SetInt(LevelStart, levelOffsets[i]);
                shader.SetInt(LevelCount, count);
                shader.Dispatch(refitKernel, (count + 63) / 64, 1, 1);
                if (count <= 64 && levelOffsets[i] + 1 == count) break;
            }
        }

        public void Dispose()
        {
            foreach (var buffer in owned) buffer.Dispose();
            owned.Clear();
        }
    }
}
