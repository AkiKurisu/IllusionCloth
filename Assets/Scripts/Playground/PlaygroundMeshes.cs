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

        public static Mesh PleatedSkirt(string name, bool highRes, out float[] freedom)
        {
            int segU = highRes ? 64 : 32;
            int segV = highRes ? 28 : 14;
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
            return SingleBoneMesh(name, verts, uvs, tris.ToArray());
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

        public static Mesh Mannequin(Transform[] bones)
        {
            var verts = new List<Vector3>();
            var tris = new List<int>();
            var weights = new List<BoneWeight>();

            void AddCapsulePart(Vector3 a, Vector3 b, float rA, float rB, int boneIdx)
            {
                const int segU = 18, segV = 12;
                int baseV = verts.Count;
                Vector3 axis = (b - a).normalized;
                Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.x) < 0.8f ? Vector3.right : Vector3.forward).normalized;
                Vector3 fwd = Vector3.Cross(axis, side);

                for (int v = 0; v <= segV; v++)
                {
                    float t = (float)v / segV;
                    Vector3 c = Vector3.Lerp(a, b, t);
                    float capFactor = 1f;
                    if (t < 0.15f) capFactor = Mathf.Sqrt(Mathf.Max(0.02f, 1f - Mathf.Pow((0.15f - t) / 0.15f, 2f)));
                    else if (t > 0.85f) capFactor = Mathf.Sqrt(Mathf.Max(0.02f, 1f - Mathf.Pow((t - 0.85f) / 0.15f, 2f)));
                    float r = Mathf.Lerp(rA, rB, t) * capFactor;
                    for (int u = 0; u < segU; u++)
                    {
                        float ang = (float)u / segU * Mathf.PI * 2f;
                        verts.Add(c + (side * Mathf.Cos(ang) + fwd * Mathf.Sin(ang)) * r);
                        weights.Add(new BoneWeight { boneIndex0 = boneIdx, weight0 = 1f });
                    }
                }
                AddTubeTriangles(tris, baseV, segU, segV);
            }

            AddCapsulePart(new Vector3(0f, 0.84f, 0f), new Vector3(0f, 1.24f, 0f), 0.105f, 0.090f, 0);
            AddCapsulePart(new Vector3(-0.075f, 0.84f, 0f), new Vector3(-0.075f, 0.34f, 0f), 0.068f, 0.050f, 2);
            AddCapsulePart(new Vector3(0.075f, 0.84f, 0f), new Vector3(0.075f, 0.34f, 0f), 0.068f, 0.050f, 4);

            var mesh = new Mesh { name = "ProceduralBodyMesh" };
            mesh.SetVertices(verts);
            mesh.SetTriangles(tris, 0);
            mesh.RecalculateNormals();
            mesh.boneWeights = weights.ToArray();
            var bindposes = new Matrix4x4[bones.Length];
            for (int i = 0; i < bones.Length; i++) bindposes[i] = bones[i].worldToLocalMatrix;
            mesh.bindposes = bindposes;
            mesh.RecalculateBounds();
            return mesh;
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
