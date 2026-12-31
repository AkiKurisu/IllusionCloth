using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth.Playground
{
    static class PlaygroundMeshes
    {
        static int[] GridTriangles(int nx, int ny)
        {
            var tris = new int[nx * ny * 6];
            int ti = 0;
            for (int j = 0; j < ny; j++)
            for (int i = 0; i < nx; i++)
            {
                int v0 = j * (nx + 1) + i, v1 = v0 + 1, v2 = v0 + nx + 1, v3 = v2 + 1;
                tris[ti++] = v0; tris[ti++] = v2; tris[ti++] = v1;
                tris[ti++] = v1; tris[ti++] = v2; tris[ti++] = v3;
            }
            return tris;
        }

        public static Mesh Grid(string name, int n, bool vertical, float yOffset)
        {
            var verts = new Vector3[(n + 1) * (n + 1)];
            var uvs = new Vector2[verts.Length];

            for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float u = (float)i / n;
                float v = (float)j / n;
                int idx = j * (n + 1) + i;
                verts[idx] = vertical
                    ? new Vector3(u - 0.5f, yOffset - v, 0f)
                    : new Vector3(u - 0.5f, yOffset, v - 0.5f);
                uvs[idx] = new Vector2(u, v);
            }
            return SingleBoneMesh(name, verts, uvs, GridTriangles(n, n));
        }

        static void AddTubeTriangles(List<int> tris, int start, int sides, int rows)
        {
            for (int row = 0; row < rows; row++)
            for (int u = 0; u < sides; u++)
            {
                int a = start + row * sides + u;
                int b = start + row * sides + (u + 1) % sides;
                tris.Add(a); tris.Add(b); tris.Add(a + sides);
                tris.Add(b); tris.Add(b + sides); tris.Add(a + sides);
            }
        }

        public static Mesh LegLiftSkirt(out float[] freedom)
        {
            const int segU = 64, segV = 28;
            const float topY = 0.92f, skirtLen = 0.44f, topR = 0.135f, botR = 0.215f;
            var verts = new Vector3[segU * (segV + 1)];
            var uvs = new Vector2[verts.Length];
            var tris = new List<int>(segU * segV * 6);
            freedom = new float[verts.Length];

            for (int v = 0; v <= segV; v++)
            {
                float tv = (float)v / segV;
                float y = topY - tv * skirtLen;
                float baseR = Mathf.Lerp(topR, botR, tv);
                float pleatAmp = 0.010f * tv;
                for (int u = 0; u < segU; u++)
                {
                    float ang = (float)u / segU * Mathf.PI * 2f;
                    float r = baseR + pleatAmp * Mathf.Sin(ang * 12f);
                    int idx = v * segU + u;
                    verts[idx] = new Vector3(Mathf.Cos(ang) * r, y, Mathf.Sin(ang) * r);
                    uvs[idx] = new Vector2((float)u / segU * 3f, tv);
                    freedom[idx] = Mathf.Clamp01(tv / 0.35f);
                }
            }
            AddTubeTriangles(tris, 0, segU, segV);
            return SingleBoneMesh("SkirtLegLift_64x28", verts, uvs, tris.ToArray());
        }

        static Mesh SingleBoneMesh(string name, Vector3[] verts, Vector2[] uvs, int[] tris)
        {
            var mesh = new Mesh { name = name };
            mesh.vertices = verts;
            mesh.uv = uvs;
            mesh.triangles = tris;
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            var bw = new BoneWeight[verts.Length];
            for (int i = 0; i < bw.Length; i++) bw[i] = new BoneWeight { boneIndex0 = 0, weight0 = 1f };
            mesh.boneWeights = bw;
            mesh.bindposes = new[] { Matrix4x4.identity };
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Builds an accordion-pleated skirt around the hips of a body in world space.</summary>
        public static Mesh PleatedSkirt(Vector3[] body, out float[] freedom)
        {
            const int pleats = 30, panel = 3, sides = pleats * 2 * panel, rows = 24;
            const float top = 1.035f, length = .34f, slab = .025f;
            const float ease = .006f, flare = .075f, depth = .017f, reach = .3f;

            var center = Vector2.zero;
            int near = 0;
            foreach (var p in body)
            {
                if (Mathf.Abs(p.y - top) > slab || Mathf.Abs(p.x) > reach) continue;
                center += new Vector2(p.x, p.z);
                near++;
            }
            center /= near;

            var radius = new float[sides];
            var slice = new float[sides];
            var verts = new Vector3[(sides + 1) * (rows + 1)];
            var uvs = new Vector2[verts.Length];
            freedom = new float[verts.Length];
            for (int row = 0; row <= rows; row++)
            {
                float t = (float)row / rows, y = top - t * length;
                HullRadii(body, center, y, slab, reach, slice);
                for (int i = 0; i < sides; i++)
                    radius[i] = Mathf.Max(radius[i] + flare / rows, slice[i] + ease);

                for (int i = 0; i <= sides; i++)
                {
                    int side = i % sides;
                    float angle = -side * 2 * Mathf.PI / sides;
                    float fold = Mathf.PingPong((float)side / panel, 1);
                    float r = radius[side] + fold * depth * Mathf.SmoothStep(.12f, 1, t);
                    int v = row * (sides + 1) + i;
                    verts[v] = new Vector3(center.x + Mathf.Cos(angle) * r, y, center.y + Mathf.Sin(angle) * r);
                    uvs[v] = new Vector2((float)i / (2 * panel), 1 - t);
                    freedom[v] = Mathf.Clamp01((t - .06f) / .3f);
                }
            }
            return SingleBoneMesh("Pleated Skirt", verts, uvs, GridTriangles(sides, rows));
        }

        // Distance from the centre to the convex outline of the body slice, so the skirt bridges the legs.
        static void HullRadii(Vector3[] body, Vector2 center, float y, float slab, float reach, float[] radii)
        {
            const int directions = 72;
            var support = new float[directions];
            foreach (var p in body)
            {
                if (Mathf.Abs(p.y - y) > slab || Mathf.Abs(p.x) > reach) continue;
                var q = new Vector2(p.x, p.z) - center;
                for (int d = 0; d < directions; d++)
                {
                    float a = d * 2 * Mathf.PI / directions;
                    support[d] = Mathf.Max(support[d], q.x * Mathf.Cos(a) + q.y * Mathf.Sin(a));
                }
            }
            for (int i = 0; i < radii.Length; i++)
            {
                float angle = -i * 2 * Mathf.PI / radii.Length;
                float r = float.PositiveInfinity;
                for (int d = 0; d < directions; d++)
                {
                    float c = Mathf.Cos(angle - d * 2 * Mathf.PI / directions);
                    if (c > .2f) r = Mathf.Min(r, support[d] / c);
                }
                radii[i] = r;
            }
        }

        public static Mesh Fold(out float[] freedom)
        {
            const int n = 18;
            var verts = new Vector3[(n + 1) * (n + 1)];
            var uvs = new Vector2[verts.Length];
            freedom = new float[verts.Length];

            float tilt = 72f * Mathf.Deg2Rad;
            for (int j = 0; j <= n; j++)
            for (int i = 0; i <= n; i++)
            {
                float u = (float)i / n - 0.5f;
                float v = (float)j / n;
                int idx = j * (n + 1) + i;
                verts[idx] = new Vector3(u * 0.85f, 0.08f + v * 0.85f * Mathf.Sin(tilt), v * 0.85f * Mathf.Cos(tilt));
                uvs[idx] = new Vector2((float)i / n, v);
                freedom[idx] = 1f;
            }

            return SingleBoneMesh("SelfFold_18x18", verts, uvs, GridTriangles(n, n));
        }

        public static Mesh Flag(out float[] freedom)
        {
            const int nx = 24, ny = 14;
            var verts = new Vector3[(nx + 1) * (ny + 1)];
            var uvs = new Vector2[verts.Length];
            freedom = new float[verts.Length];

            for (int j = 0; j <= ny; j++)
            for (int i = 0; i <= nx; i++)
            {
                float u = (float)i / nx;
                float v = (float)j / ny;
                int idx = j * (nx + 1) + i;
                verts[idx] = new Vector3(-0.6f + u * 1.35f, 1.55f - v * 0.80f, 0f);
                uvs[idx] = new Vector2(u, v);
                freedom[idx] = Mathf.Clamp01(u / 0.15f);
            }

            return SingleBoneMesh("WindFlag_24x14", verts, uvs, GridTriangles(nx, ny));
        }
    }
}
