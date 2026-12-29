using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    [Serializable]
    public struct StrainMetrics
    {
        public float MeanStrainPct;
        public float P95StrainPct;
        public float MaxStrainPct;
    }

    [Serializable]
    public struct ReferenceComparisonMetrics
    {
        public bool HasReference;
        public string ReferenceSolver;
        public float FinalRmsErrorMm;
        public float FinalMeanErrorMm;
        public float FinalP95ErrorMm;
        public float FinalMaxErrorMm;
        public float SequenceMeanRmsErrorMm;
        public float CenterOfMassDeltaMm;
        public float VerticalSagDeltaMm;
    }

    [Serializable]
    public struct TemporalStabilityMetrics
    {
        public int WindowFrames;
        public float MedianFrameMaxDeltaMm;
        public float P95FrameMaxDeltaMm;
        public float WorstFrameMaxDeltaMm;
        public float MeanVertexFrameDeltaMm;
    }

    [Serializable]
    public sealed class ClothBenchmarkReport
    {
        public string CaseName;
        public string SolverMode;
        public int VertexCount;
        public int TriangleCount;
        public int ProxyNodeCount;
        public int FrameCount;
        public double GpuWallMilliseconds;
        public StrainMetrics SimStrain;
        public StrainMetrics RefStrain;
        public PenetrationAuditResult SimPenetration;
        public PenetrationAuditResult RefPenetration;
        public TemporalStabilityMetrics SimStability;
        public TemporalStabilityMetrics RefStability;
        public ReferenceComparisonMetrics ReferenceComparison;
        public bool PassedRedLines;
        public string Notes;
    }

    public static class ClothBenchmarkMetrics
    {
        public static StrainMetrics ComputeEdgeStrain(Vector3[] restWorldVerts, Vector3[] currentWorldVerts, int[] triangles)
        {
            var seen = new HashSet<long>(triangles.Length);
            var strains = new List<float>(triangles.Length);

            void CheckEdge(int a, int b)
            {
                int lo = Mathf.Min(a, b), hi = Mathf.Max(a, b);
                long key = ((long)lo << 32) | (uint)hi;
                if (!seen.Add(key)) return;
                float restLen = Vector3.Distance(restWorldVerts[lo], restWorldVerts[hi]);
                if (restLen < 1e-6f) return;
                float curLen = Vector3.Distance(currentWorldVerts[lo], currentWorldVerts[hi]);
                strains.Add(Mathf.Abs(curLen - restLen) / restLen * 100f);
            }

            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                CheckEdge(triangles[t], triangles[t + 1]);
                CheckEdge(triangles[t + 1], triangles[t + 2]);
                CheckEdge(triangles[t + 2], triangles[t]);
            }

            if (strains.Count == 0) return default;
            strains.Sort();
            double sum = 0.0;
            for (int i = 0; i < strains.Count; i++) sum += strains[i];
            int p95Idx = Mathf.Clamp((int)(strains.Count * 0.95f), 0, strains.Count - 1);

            return new StrainMetrics
            {
                MeanStrainPct = (float)(sum / strains.Count),
                P95StrainPct = strains[p95Idx],
                MaxStrainPct = strains[^1]
            };
        }

        public static TemporalStabilityMetrics ComputeTemporalStability(List<Vector3[]> frames, float[] freedom, int tailFrames = 40)
        {
            if (frames == null || frames.Count < 2) return default;
            int start = Mathf.Max(1, frames.Count - tailFrames);
            int window = frames.Count - start;
            var perFrameMaxMm = new float[window];
            double totalVertDeltaSum = 0.0;
            long totalVertSamples = 0;

            for (int f = start; f < frames.Count; f++)
            {
                Vector3[] prev = frames[f - 1];
                Vector3[] cur = frames[f];
                float maxMm = 0f;
                int n = Mathf.Min(prev.Length, cur.Length);
                for (int i = 0; i < n; i++)
                {
                    if (freedom != null && i < freedom.Length && freedom[i] <= 0.05f) continue;
                    float dMm = Vector3.Distance(cur[i], prev[i]) * 1000f;
                    if (dMm > maxMm) maxMm = dMm;
                    totalVertDeltaSum += dMm;
                    totalVertSamples++;
                }
                perFrameMaxMm[f - start] = maxMm;
            }

            Array.Sort(perFrameMaxMm);
            return new TemporalStabilityMetrics
            {
                WindowFrames = window,
                MedianFrameMaxDeltaMm = perFrameMaxMm[window / 2],
                P95FrameMaxDeltaMm = perFrameMaxMm[Mathf.Clamp((int)(window * 0.95f), 0, window - 1)],
                WorstFrameMaxDeltaMm = perFrameMaxMm[^1],
                MeanVertexFrameDeltaMm = totalVertSamples > 0 ? (float)(totalVertDeltaSum / totalVertSamples) : 0f
            };
        }

        public static ReferenceComparisonMetrics CompareToReference(
            List<Vector3[]> simFrames,
            List<Vector3[]> refFrames,
            string refSolverName)
        {
            if (simFrames == null || refFrames == null || simFrames.Count == 0 || refFrames.Count == 0)
                return default;

            int fCount = Mathf.Min(simFrames.Count, refFrames.Count);
            double seqRmsSum = 0.0;
            for (int f = 0; f < fCount; f++)
            {
                Vector3[] sv = simFrames[f];
                Vector3[] rv = refFrames[f];
                int n = Mathf.Min(sv.Length, rv.Length);
                double sqSum = 0.0;
                for (int i = 0; i < n; i++)
                {
                    float dMm = Vector3.Distance(sv[i], rv[i]) * 1000f;
                    sqSum += dMm * dMm;
                }
                seqRmsSum += Math.Sqrt(sqSum / Math.Max(n, 1));
            }

            Vector3[] sFinal = simFrames[fCount - 1];
            Vector3[] rFinal = refFrames[fCount - 1];
            int vc = Mathf.Min(sFinal.Length, rFinal.Length);
            var errs = new float[vc];
            double finalSq = 0.0, finalSum = 0.0;
            Vector3 sCom = Vector3.zero, rCom = Vector3.zero;
            float sMinY = float.MaxValue, rMinY = float.MaxValue;

            for (int i = 0; i < vc; i++)
            {
                float dMm = Vector3.Distance(sFinal[i], rFinal[i]) * 1000f;
                errs[i] = dMm;
                finalSq += dMm * dMm;
                finalSum += dMm;
                sCom += sFinal[i];
                rCom += rFinal[i];
                if (sFinal[i].y < sMinY) sMinY = sFinal[i].y;
                if (rFinal[i].y < rMinY) rMinY = rFinal[i].y;
            }
            Array.Sort(errs);
            sCom /= Mathf.Max(vc, 1);
            rCom /= Mathf.Max(vc, 1);

            return new ReferenceComparisonMetrics
            {
                HasReference = true,
                ReferenceSolver = refSolverName,
                FinalRmsErrorMm = (float)Math.Sqrt(finalSq / Math.Max(vc, 1)),
                FinalMeanErrorMm = (float)(finalSum / Math.Max(vc, 1)),
                FinalP95ErrorMm = errs[Mathf.Clamp((int)(vc * 0.95f), 0, vc - 1)],
                FinalMaxErrorMm = errs[^1],
                SequenceMeanRmsErrorMm = (float)(seqRmsSum / fCount),
                CenterOfMassDeltaMm = Vector3.Distance(sCom, rCom) * 1000f,
                VerticalSagDeltaMm = Mathf.Abs(sMinY - rMinY) * 1000f
            };
        }
    }
}
