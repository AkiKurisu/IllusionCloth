using System;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Illusion.Cloth
{
    /// <summary>Draws a garment with one colour per vertex and picks the surface under the pointer.</summary>
    public sealed class ClothPaintViewport : IDisposable
    {
        struct Vertex
        {
            public Vector3 View;
            public Color32 Color;
        }

        readonly Vector3[] positions;
        readonly int[] triangles;
        readonly Vector3 pivot;
        readonly float depth;
        readonly Vertex[] vertices;
        readonly GraphicsBuffer vertexBuffer, indexBuffer;
        readonly Material material;
        readonly CommandBuffer commands;

        Vector2 size, fit, focus;
        float yaw, pitch, zoom, pixelScale;

        public RenderTexture Texture { get; private set; }
        public float UnitsPerPixel => Mathf.Max(fit.x / size.x, fit.y / size.y) / zoom;

        public ClothPaintViewport(Shader shader, Vector3[] positions, int[] triangles)
        {
            this.positions = positions;
            this.triangles = triangles;
            vertices = new Vertex[positions.Length];
            var bounds = new Bounds(positions[0], Vector3.zero);
            foreach (var p in positions) bounds.Encapsulate(p);
            pivot = bounds.center;
            depth = bounds.size.magnitude;
            ResetView();

            vertexBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, vertices.Length, 16);
            indexBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, triangles.Length, sizeof(int));
            indexBuffer.SetData(triangles);
            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetBuffer("_Vertices", vertexBuffer);
            material.SetBuffer("_Triangles", indexBuffer);
            commands = new CommandBuffer { name = "Cloth Painter" };
        }

        public void Resize(Vector2 size, float scale)
        {
            if (!(size.x > 0 && size.y > 0)) return;
            this.size = size;
            pixelScale = scale;
            int width = Mathf.Max(1, Mathf.RoundToInt(size.x * scale));
            int height = Mathf.Max(1, Mathf.RoundToInt(size.y * scale));
            if (Texture && Texture.width == width && Texture.height == height) return;

            Object.Destroy(Texture);
            Texture = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            {
                name = "Cloth Painter",
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear
            };
            Texture.Create();
        }

        public void ResetView()
        {
            yaw = -25f;
            pitch = 20f;
            zoom = 1;
            Rotate();
            var bounds = new Bounds(vertices[0].View, Vector3.zero);
            foreach (var v in vertices) bounds.Encapsulate(v.View);
            fit = bounds.size * 1.12f;
            focus = bounds.center;
        }

        void Rotate()
        {
            var rotation = Quaternion.Inverse(Quaternion.Euler(pitch, yaw, 0));
            for (int i = 0; i < vertices.Length; ++i)
                vertices[i].View = rotation * (positions[i] - pivot);
        }

        public void Orbit(Vector2 delta)
        {
            yaw += delta.x * .45f;
            pitch = Mathf.Clamp(pitch + delta.y * .45f, -90, 90);
            Rotate();
        }

        public void Pan(Vector2 delta)
        {
            focus += new Vector2(-delta.x, delta.y) * UnitsPerPixel;
        }

        Vector2 ToView(Vector2 local) =>
            focus + new Vector2(local.x - size.x * .5f, size.y * .5f - local.y) * UnitsPerPixel;

        public void Zoom(Vector2 local, float wheelY)
        {
            var anchor = ToView(local);
            zoom = Mathf.Clamp(zoom * Mathf.Pow(2, -wheelY * .065f), .2f, 40);
            focus += anchor - ToView(local);
        }

        public void Draw(Color32[] colors, bool wireframe)
        {
            if (!Texture) return;
            for (int i = 0; i < vertices.Length; ++i) vertices[i].Color = colors[i];
            vertexBuffer.SetData(vertices);

            var half = size * (.5f * UnitsPerPixel);
            var ortho = Matrix4x4.Ortho(focus.x - half.x, focus.x + half.x,
                focus.y - half.y, focus.y + half.y, -depth, depth);
            material.SetMatrix("_ClipFromView", GL.GetGPUProjectionMatrix(ortho, true));
            material.SetFloat("_WireWidth", wireframe ? .45f * pixelScale : 0);

            commands.Clear();
            commands.SetRenderTarget(Texture);
            commands.ClearRenderTarget(true, true, Color.clear);
            commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, triangles.Length);
            Graphics.ExecuteCommandBuffer(commands);
        }

        public bool Pick(Vector2 local, out int triangle, out Vector3 point, out int vertex)
        {
            triangle = vertex = -1;
            point = default;
            if (!new Rect(Vector2.zero, size).Contains(local)) return false;
            var p = ToView(local);
            double closest = double.PositiveInfinity;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int ia = triangles[i], ib = triangles[i + 1], ic = triangles[i + 2];
                var a = vertices[ia].View;
                var b = vertices[ib].View;
                var c = vertices[ic].View;
                if ((p.x < a.x && p.x < b.x && p.x < c.x) || (p.x > a.x && p.x > b.x && p.x > c.x) ||
                    (p.y < a.y && p.y < b.y && p.y < c.y) || (p.y > a.y && p.y > b.y && p.y > c.y)) continue;

                double wa = Edge(b, c, p), wb = Edge(c, a, p), wc = Edge(a, b, p);
                if ((wa < 0 || wb < 0 || wc < 0) && (wa > 0 || wb > 0 || wc > 0)) continue;
                double sum = wa + wb + wc;
                if (sum == 0) continue;
                double z = (wa * a.z + wb * b.z + wc * c.z) / sum;
                if (z > closest) continue;

                closest = z;
                triangle = i / 3;
                point = positions[ia] + (positions[ib] - positions[ia]) * (float)(wb / sum)
                    + (positions[ic] - positions[ia]) * (float)(wc / sum);
                float da = (point - positions[ia]).sqrMagnitude;
                float db = (point - positions[ib]).sqrMagnitude;
                float dc = (point - positions[ic]).sqrMagnitude;
                vertex = da <= db && da <= dc ? ia : db <= dc ? ib : ic;
            }
            return triangle >= 0;
        }

        static double Edge(Vector3 a, Vector3 b, Vector2 p) =>
            ((double)a.x - p.x) * ((double)b.y - p.y) - ((double)a.y - p.y) * ((double)b.x - p.x);

        public void Dispose()
        {
            commands.Dispose();
            vertexBuffer.Dispose();
            indexBuffer.Dispose();
            Object.Destroy(material);
            Object.Destroy(Texture);
            Texture = null;
        }
    }
}
