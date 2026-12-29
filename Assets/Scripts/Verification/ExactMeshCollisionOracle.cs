using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    [Serializable]
    public struct PenetrationAuditResult
    {
        public int EvaluatedVertices;
        public int ClippedVertexCount;
        public float WorstPenetrationMm;
        public float MeanPenetrationMm;
        public int WorstVertexIndex;
    }

    public static class ExactMeshCollisionOracle
    {
        public static PenetrationAuditResult EvaluateAgainstCapsules(
            Vector3[] worldVertices,
            float[] vertexFreedom,
            CoreCapsuleData[] capsules,
            float penetrationThresholdMm = 2.0f)
        {
            if (worldVertices == null || worldVertices.Length == 0 || capsules == null || capsules.Length == 0)
                return default;

            float threshM = penetrationThresholdMm * 0.001f;
            int evaluated = 0;
            int clipped = 0;
            float worstM = 0f;
            float sumClipM = 0f;
            int worstIdx = -1;

            for (int i = 0; i < worldVertices.Length; i++)
            {
                if (vertexFreedom != null && i < vertexFreedom.Length && vertexFreedom[i] <= 0.05f)
                    continue;
                evaluated++;
                Vector3 p = worldVertices[i];
                float maxPen = 0f;

                for (int c = 0; c < capsules.Length; c++)
                {
                    CoreCapsuleData cap = capsules[c];
                    Vector3 ab = cap.B - cap.A;
                    float lenSq = ab.sqrMagnitude;
                    float t = lenSq > 1e-10f ? Mathf.Clamp01(Vector3.Dot(p - cap.A, ab) / lenSq) : 0f;
                    Vector3 closest = cap.A + ab * t;
                    float r = Mathf.Lerp(cap.RadiusA, cap.RadiusB, t);
                    float dist = Vector3.Distance(p, closest);
                    float pen = r - dist;
                    if (pen > maxPen) maxPen = pen;
                }

                if (maxPen > threshM)
                {
                    clipped++;
                    sumClipM += maxPen;
                }
                if (maxPen > worstM)
                {
                    worstM = maxPen;
                    worstIdx = i;
                }
            }

            return new PenetrationAuditResult
            {
                EvaluatedVertices = evaluated,
                ClippedVertexCount = clipped,
                WorstPenetrationMm = worstM * 1000f,
                MeanPenetrationMm = clipped > 0 ? (sumClipM / clipped) * 1000f : 0f,
                WorstVertexIndex = worstIdx
            };
        }

        public static PenetrationAuditResult EvaluateAgainstBodyMesh(
            Vector3[] clothWorldVertices,
            float[] vertexFreedom,
            SkinnedMeshRenderer bodyRenderer,
            float cellSize = 0.035f,
            float penetrationThresholdMm = 2.0f,
            float maxSearchDepthMeters = 0.05f)
        {
            if (clothWorldVertices == null || clothWorldVertices.Length == 0 || !bodyRenderer || !bodyRenderer.sharedMesh)
                return default;

            var baked = new Mesh();
            bodyRenderer.BakeMesh(baked, false);
            Vector3[] bLocal = baked.vertices;
            int[] bTris = baked.triangles;
            UnityEngine.Object.DestroyImmediate(baked);

            Matrix4x4 bodyToWorld = Matrix4x4.TRS(bodyRenderer.transform.position, bodyRenderer.transform.rotation, Vector3.one);
            var bWorld = new Vector3[bLocal.Length];
            for (int i = 0; i < bLocal.Length; i++)
                bWorld[i] = bodyToWorld.MultiplyPoint3x4(bLocal[i]);

            return EvaluateAgainstTriangleMesh(
                clothWorldVertices,
                vertexFreedom,
                bWorld,
                bTris,
                cellSize,
                penetrationThresholdMm,
                maxSearchDepthMeters);
        }

        public static PenetrationAuditResult EvaluateAgainstTriangleMesh(
            Vector3[] clothWorldVertices,
            float[] vertexFreedom,
            Vector3[] colliderWorldVertices,
            int[] colliderTriangles,
            float cellSize = 0.035f,
            float penetrationThresholdMm = 2.0f,
            float maxSearchDepthMeters = 0.05f)
        {
            int triCount = colliderTriangles.Length / 3;
            float invCell = 1f / Mathf.Max(cellSize, 1e-3f);
            var grid = new Dictionary<long, List<int>>(triCount);

            for (int t = 0; t < triCount; t++)
            {
                Vector3 a = colliderWorldVertices[colliderTriangles[t * 3]];
                Vector3 b = colliderWorldVertices[colliderTriangles[t * 3 + 1]];
                Vector3 c = colliderWorldVertices[colliderTriangles[t * 3 + 2]];
                Vector3 mn = Vector3.Min(a, Vector3.Min(b, c));
                Vector3 mx = Vector3.Max(a, Vector3.Max(b, c));
                int x0 = Mathf.FloorToInt(mn.x * invCell), x1 = Mathf.FloorToInt(mx.x * invCell);
                int y0 = Mathf.FloorToInt(mn.y * invCell), y1 = Mathf.FloorToInt(mx.y * invCell);
                int z0 = Mathf.FloorToInt(mn.z * invCell), z1 = Mathf.FloorToInt(mx.z * invCell);

                for (int z = z0; z <= z1; z++)
                for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    long key = CellKey(x, y, z);
                    if (!grid.TryGetValue(key, out var list))
                    {
                        list = new List<int>(8);
                        grid[key] = list;
                    }
                    list.Add(t);
                }
            }

            float threshM = penetrationThresholdMm * 0.001f;
            float maxDepthSq = maxSearchDepthMeters * maxSearchDepthMeters;
            int evaluated = 0;
            int clipped = 0;
            float worstM = 0f;
            float sumClipM = 0f;
            int worstIdx = -1;

            for (int i = 0; i < clothWorldVertices.Length; i++)
            {
                if (vertexFreedom != null && i < vertexFreedom.Length && vertexFreedom[i] <= 0.05f)
                    continue;
                evaluated++;
                Vector3 p = clothWorldVertices[i];
                int cx = Mathf.FloorToInt(p.x * invCell);
                int cy = Mathf.FloorToInt(p.y * invCell);
                int cz = Mathf.FloorToInt(p.z * invCell);

                float bestDSq = maxDepthSq;
                float bestSigned = 1e9f;

                for (int dz = -1; dz <= 1; dz++)
                for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (!grid.TryGetValue(CellKey(cx + dx, cy + dy, cz + dz), out var bucket))
                        continue;
                    for (int k = 0; k < bucket.Count; k++)
                    {
                        int t = bucket[k];
                        Vector3 a = colliderWorldVertices[colliderTriangles[t * 3]];
                        Vector3 b = colliderWorldVertices[colliderTriangles[t * 3 + 1]];
                        Vector3 c = colliderWorldVertices[colliderTriangles[t * 3 + 2]];
                        Vector3 q = ClosestPointOnTriangle(p, a, b, c);
                        Vector3 diff = p - q;
                        float dSq = diff.sqrMagnitude;
                        if (dSq < bestDSq)
                        {
                            Vector3 n = Vector3.Cross(b - a, c - a);
                            float nLen = n.magnitude;
                            if (nLen < 1e-8f) continue;
                            n /= nLen;
                            bestDSq = dSq;
                            float d = Mathf.Sqrt(dSq);
                            bestSigned = Vector3.Dot(diff, n) >= 0f ? d : -d;
                        }
                    }
                }

                if (bestSigned < 0f)
                {
                    float pen = -bestSigned;
                    if (pen > threshM)
                    {
                        clipped++;
                        sumClipM += pen;
                    }
                    if (pen > worstM)
                    {
                        worstM = pen;
                        worstIdx = i;
                    }
                }
            }

            return new PenetrationAuditResult
            {
                EvaluatedVertices = evaluated,
                ClippedVertexCount = clipped,
                WorstPenetrationMm = worstM * 1000f,
                MeanPenetrationMm = clipped > 0 ? (sumClipM / clipped) * 1000f : 0f,
                WorstVertexIndex = worstIdx
            };
        }

        private static Vector3 ClosestPointOnTriangle(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0f && d2 <= 0f) return a;

            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0f && d4 <= d3) return b;

            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0f && d1 >= 0f && d3 <= 0f)
                return a + ab * (d1 / (d1 - d3));

            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0f && d5 <= d6) return c;

            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0f && d2 >= 0f && d6 <= 0f)
                return a + ac * (d2 / (d2 - d6));

            float va = d3 * d6 - d5 * d4;
            if (va <= 0f && (d4 - d3) >= 0f && (d5 - d6) >= 0f)
                return b + (c - b) * ((d4 - d3) / ((d4 - d3) + (d5 - d6)));

            float denom = 1f / (va + vb + vc);
            float v = vb * denom;
            float w = vc * denom;
            return a + ab * v + ac * w;
        }

        private static long CellKey(int x, int y, int z) =>
            ((long)(x + 65536) << 36) | ((long)(y + 65536) << 18) | (uint)(z + 65536);
    }
}
