using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    public enum StandardBenchmarkId
    {
        SquareHang20x20,
        SphereDrape24x24,
        SkirtLegLiftCylinder
    }

    public sealed class BenchmarkSceneDefinition
    {
        public string Name;
        public Mesh ClothMesh;
        public float[] Freedom;
        public List<int> PinnedIndices;
        public int FrameCount;
        public float Fps;
        public float Thickness;
        public float Friction;
        public List<ReferenceColliderDto> RefColliders;
        public Func<int, CoreCapsuleData[]> SampleCapsulesForFrame;
    }

    public static class StandardClothBenchmarks
    {
        public static BenchmarkSceneDefinition CreateDefinition(StandardBenchmarkId id)
        {
            return id switch
            {
                StandardBenchmarkId.SquareHang20x20 => BuildSquareHang(),
                StandardBenchmarkId.SphereDrape24x24 => BuildSphereDrape(),
                StandardBenchmarkId.SkirtLegLiftCylinder => BuildSkirtLegLift(),
                _ => throw new ArgumentOutOfRangeException(nameof(id))
            };
        }

        public static ClothBenchmarkReport RunBenchmark(
            StandardBenchmarkId id,
            ComputeShader clothSolverShader,
            string workRootDir,
            bool compareCachedReference = false,
            bool enableProxyReduction = false,
            int targetProxyNodes = 256)
        {
            var def = CreateDefinition(id);
            string caseDir = Path.Combine(workRootDir, def.Name);
            string refOutDir = Path.Combine(caseDir, "reference");

            try
            {
                Vector3[] restVerts = def.ClothMesh.vertices;
                int[] tris = def.ClothMesh.triangles;

                var caseDto = new ReferenceCaseDto
                {
                    Name = def.Name,
                    Fps = def.Fps,
                    FrameCount = def.FrameCount,
                    Thickness = def.Thickness,
                    Friction = def.Friction,
                    PinnedVertices = def.PinnedIndices,
                    Colliders = def.RefColliders
                };
                ReferenceCaseIO.ExportCase(caseDir, caseDto, restVerts, tris);
                var refSeq = compareCachedReference ? ReferenceCaseIO.ReadReferenceSequence(refOutDir) : null;
                if (refSeq != null && (refSeq.Frames.Count != def.FrameCount ||
                    refSeq.Frames[0].Length != restVerts.Length ||
                    (refSeq.Meta != null && (refSeq.Meta.CaseName != def.Name || refSeq.Meta.Fps != def.Fps))))
                    throw new InvalidDataException($"Cached reference does not match {def.Name}.");

                var samples = new ClothProfile.Vertex[restVerts.Length];
                for (int i = 0; i < samples.Length; i++)
                    samples[i] = new ClothProfile.Vertex(def.Freedom[i], def.Friction, gap: def.Thickness);
                var profile = new ClothProfile(def.ClothMesh, samples, bendResponse: .125f);
                var capsules = def.SampleCapsulesForFrame(0);
                var body = new CapsuleSurface(capsules.Length);
                body.Update(capsules);
                int target = enableProxyReduction ? targetProxyNodes : restVerts.Length;
                var pattern = XpbdFitter.Fit(def.ClothMesh, restVerts, profile, body.Triangles, target, spacing: 0f);
                int proxyCount = pattern.Particles.Length;
                var simFrames = new List<Vector3[]>(def.FrameCount);
                var schedule = XpbdSchedule.SmallSteps;
                using var playback = new XpbdPlayback(clothSolverShader, pattern, body.Vertices,
                    Vector3.down * 9.81f, schedule);
                playback.Reset(restVerts, body.Vertices);
                var initial = new int[3];
                playback.Counters.GetData(initial);

                bool moved = false;
                var sw = Stopwatch.StartNew();
                for (int f = 0; f < def.FrameCount; f++)
                {
                    if (f > 0)
                    {
                        capsules = def.SampleCapsulesForFrame(f);
                        body.Update(capsules);
                    }
                    playback.Advance(restVerts, body.Vertices, 1.0 / def.Fps);
                    if (playback.Steps != f + 1)
                        throw new InvalidOperationException($"Unexpected XPBD step count at frame {f}.");

                    var frame = new Vector3[restVerts.Length];
                    playback.World.GetData(frame, 0, proxyCount, frame.Length);
                    for (int i = 0; i < frame.Length; i++)
                    {
                        if (!float.IsFinite(frame[i].sqrMagnitude))
                            throw new ArithmeticException($"Non-finite XPBD vertex {i} at frame {f}.");
                        if (def.Freedom[i] == 0f && frame[i] != restVerts[i])
                            throw new InvalidOperationException($"Pinned vertex {i} moved at frame {f}.");
                        if (f > 0 && (frame[i] - simFrames[0][i]).sqrMagnitude > 1e-8f)
                            moved = true;
                    }
                    simFrames.Add(frame);
                }
                sw.Stop();
                var final = new int[3];
                playback.Counters.GetData(final);
                int substeps = def.FrameCount * schedule.Substeps;
                if (final[0] - initial[0] != substeps || final[1] - initial[1] != substeps * schedule.Iterations * playback.Phases ||
                    final[2] - initial[2] != substeps)
                    throw new InvalidOperationException($"GPU dispatch counts do not match XPBD {schedule}.");

                ReferenceCaseIO.WriteObj(Path.Combine(caseDir, "sim_frame_final.obj"), simFrames[^1], tris);

                var simStrain = ClothBenchmarkMetrics.ComputeEdgeStrain(restVerts, simFrames[^1], tris);
                var simPen = WorstPenetration(def, simFrames);
                var simStab = ClothBenchmarkMetrics.ComputeTemporalStability(simFrames, def.Freedom, 40);

                StrainMetrics refStrain = default;
                PenetrationAuditResult refPen = default;
                TemporalStabilityMetrics refStab = default;
                ReferenceComparisonMetrics refCmp = default;

                if (refSeq != null)
                {
                    Vector3[] rLast = refSeq.Frames[^1];
                    refStrain = ClothBenchmarkMetrics.ComputeEdgeStrain(restVerts, rLast, tris);
                    refPen = WorstPenetration(def, refSeq.Frames);
                    refStab = ClothBenchmarkMetrics.ComputeTemporalStability(refSeq.Frames, def.Freedom, 40);
                    refCmp = ClothBenchmarkMetrics.CompareToReference(simFrames, refSeq.Frames, refSeq.Meta?.Solver ?? "External Reference");
                }

                bool passPen = simPen.ClippedVertexCount == 0;
                bool passStrain = simStrain.P95StrainPct < 5.0f;
                float stabLimitMm = refCmp.HasReference ? Mathf.Max(3.0f, refStab.MedianFrameMaxDeltaMm * 1.25f) : 3.0f;
                bool passStab = simStab.MedianFrameMaxDeltaMm <= stabLimitMm;

                return new ClothBenchmarkReport
                {
                    CaseName = def.Name,
                    SolverMode = $"XPBD {schedule} · {proxyCount} particles",
                    VertexCount = restVerts.Length,
                    TriangleCount = tris.Length / 3,
                    ProxyNodeCount = proxyCount,
                    FrameCount = def.FrameCount,
                    GpuWallMilliseconds = sw.Elapsed.TotalMilliseconds,
                    SimStrain = simStrain,
                    RefStrain = refStrain,
                    SimPenetration = simPen,
                    RefPenetration = refPen,
                    SimStability = simStab,
                    RefStability = refStab,
                    ReferenceComparison = refCmp,
                    PassedRedLines = passPen && passStrain && passStab && moved,
                    Notes = !moved ? "No cloth motion after the first step."
                        : compareCachedReference && !refCmp.HasReference ? "No cached reference for this fixture." : null
                };
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(def.ClothMesh);
            }
        }

        private static PenetrationAuditResult WorstPenetration(BenchmarkSceneDefinition def, List<Vector3[]> frames)
        {
            PenetrationAuditResult worst = default;
            for (int f = 0; f < frames.Count; f++)
            {
                var result = ExactMeshCollisionOracle.EvaluateAgainstCapsules(frames[f], def.Freedom,
                    def.SampleCapsulesForFrame(f), 2f);
                if (f == 0 || result.WorstPenetrationMm > worst.WorstPenetrationMm) worst = result;
            }
            return worst;
        }

        private static BenchmarkSceneDefinition BuildSquareHang()
        {
            const int n = 20;
            Mesh mesh = CreateGridMesh("SquareHang_20x20", n, n, 1.0f, 1.0f, vertical: true, yOffset: 1.5f);
            var freedom = new float[mesh.vertexCount];
            Array.Fill(freedom, 1f);
            var pinned = new List<int> { 0, n };
            foreach (int p in pinned) freedom[p] = 0f;

            return new BenchmarkSceneDefinition
            {
                Name = "square_hang_20x20",
                ClothMesh = mesh,
                Freedom = freedom,
                PinnedIndices = pinned,
                FrameCount = 120,
                Fps = 60f,
                Thickness = 0.008f,
                Friction = 0.5f,
                RefColliders = new List<ReferenceColliderDto>(),
                SampleCapsulesForFrame = _ => Array.Empty<CoreCapsuleData>()
            };
        }

        private static BenchmarkSceneDefinition BuildSphereDrape()
        {
            const int n = 24;
            Mesh mesh = CreateGridMesh("SphereDrape_24x24", n, n, 1.0f, 1.0f, vertical: false, yOffset: 0.62f);
            var freedom = new float[mesh.vertexCount];
            Array.Fill(freedom, 1f);

            Vector3 sphereCenter = new Vector3(0f, 0.32f, 0f);
            float sphereRadius = 0.22f;
            var caps = new[]
            {
                new CoreCapsuleData { A = sphereCenter, RadiusA = sphereRadius, B = sphereCenter, RadiusB = sphereRadius }
            };

            return new BenchmarkSceneDefinition
            {
                Name = "sphere_drape_24x24",
                ClothMesh = mesh,
                Freedom = freedom,
                PinnedIndices = new List<int>(),
                FrameCount = 120,
                Fps = 60f,
                Thickness = 0.008f,
                Friction = 0.65f,
                RefColliders = new List<ReferenceColliderDto>
                {
                    new ReferenceColliderDto
                    {
                        Type = "sphere",
                        Center = new[] { sphereCenter.x, sphereCenter.y, sphereCenter.z },
                        Radius = sphereRadius
                    }
                },
                SampleCapsulesForFrame = _ => caps
            };
        }

        private static BenchmarkSceneDefinition BuildSkirtLegLift()
        {
            const int segU = 32;
            const int segV = 14;
            const float topY = 0.92f;
            const float skirtLen = 0.44f;
            const float topR = 0.135f;
            const float botR = 0.215f;
            const int frames = 120;

            var verts = new Vector3[segU * (segV + 1)];
            var norms = new Vector3[verts.Length];
            var tris = new List<int>(segU * segV * 6);
            var freedom = new float[verts.Length];
            var pinned = new List<int>();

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
                    norms[idx] = new Vector3(Mathf.Cos(ang), 0f, Mathf.Sin(ang)).normalized;
                    if (v == 0)
                    {
                        freedom[idx] = 0f;
                        pinned.Add(idx);
                    }
                    else
                    {
                        freedom[idx] = Mathf.Clamp01(tv / 0.35f);
                    }
                }
            }

            for (int v = 0; v < segV; v++)
            {
                for (int u = 0; u < segU; u++)
                {
                    int uNext = (u + 1) % segU;
                    int i0 = v * segU + u;
                    int i1 = v * segU + uNext;
                    int i2 = (v + 1) * segU + u;
                    int i3 = (v + 1) * segU + uNext;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }

            var mesh = new Mesh { name = "SkirtLegLift_Cylinder" };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.triangles = tris.ToArray();
            mesh.RecalculateBounds();

            Vector3 pelvisA = new Vector3(0f, 0.88f, 0f);
            Vector3 pelvisB = new Vector3(0f, 1.15f, 0f);
            float pelvisR = 0.095f;

            Vector3 rHip = new Vector3(-0.075f, 0.82f, 0f);
            Vector3 rKnee = new Vector3(-0.075f, 0.38f, 0f);
            float legR = 0.062f;

            Vector3 lHip = new Vector3(0.075f, 0.82f, 0f);
            float thighLen = 0.44f;

            Vector3 EvalLeftKnee(int frame)
            {
                float t = Mathf.Clamp01((frame - 20f) / 55f);
                float smooth = t * t * (3f - 2f * t);
                float rad = smooth * 65f * Mathf.Deg2Rad;
                return lHip + new Vector3(0f, -thighLen * Mathf.Cos(rad), thighLen * Mathf.Sin(rad));
            }

            var lKeyframes = new List<ReferenceKeyframeDto>(frames);
            for (int f = 0; f < frames; f++)
            {
                Vector3 lk = EvalLeftKnee(f);
                lKeyframes.Add(new ReferenceKeyframeDto
                {
                    A = new[] { lHip.x, lHip.y, lHip.z },
                    B = new[] { lk.x, lk.y, lk.z }
                });
            }

            var refCols = new List<ReferenceColliderDto>
            {
                new ReferenceColliderDto { Type = "capsule", A = new[] { pelvisA.x, pelvisA.y, pelvisA.z }, B = new[] { pelvisB.x, pelvisB.y, pelvisB.z }, RadiusA = pelvisR, RadiusB = pelvisR },
                new ReferenceColliderDto { Type = "capsule", A = new[] { rHip.x, rHip.y, rHip.z }, B = new[] { rKnee.x, rKnee.y, rKnee.z }, RadiusA = legR, RadiusB = legR },
                new ReferenceColliderDto { Type = "capsule", A = lKeyframes[0].A, B = lKeyframes[0].B, RadiusA = legR, RadiusB = legR, Keyframes = lKeyframes }
            };

            return new BenchmarkSceneDefinition
            {
                Name = "skirt_leglift_cylinder",
                ClothMesh = mesh,
                Freedom = freedom,
                PinnedIndices = pinned,
                FrameCount = frames,
                Fps = 60f,
                Thickness = 0.008f,
                Friction = 0.55f,
                RefColliders = refCols,
                SampleCapsulesForFrame = f => new[]
                {
                    new CoreCapsuleData { A = pelvisA, RadiusA = pelvisR, B = pelvisB, RadiusB = pelvisR },
                    new CoreCapsuleData { A = rHip, RadiusA = legR, B = rKnee, RadiusB = legR },
                    new CoreCapsuleData { A = lHip, RadiusA = legR, B = EvalLeftKnee(f), RadiusB = legR }
                }
            };
        }

        private static Mesh CreateGridMesh(string name, int nx, int ny, float width, float height, bool vertical, float yOffset)
        {
            var verts = new Vector3[(nx + 1) * (ny + 1)];
            var norms = new Vector3[verts.Length];
            var tris = new int[nx * ny * 6];

            for (int j = 0; j <= ny; j++)
            {
                for (int i = 0; i <= nx; i++)
                {
                    float u = (float)i / nx - 0.5f;
                    float v = (float)j / ny;
                    int idx = j * (nx + 1) + i;
                    if (vertical)
                    {
                        verts[idx] = new Vector3(u * width, yOffset - v * height, 0f);
                        norms[idx] = Vector3.back;
                    }
                    else
                    {
                        verts[idx] = new Vector3(u * width, yOffset, (v - 0.5f) * height);
                        norms[idx] = Vector3.up;
                    }
                }
            }

            int ti = 0;
            for (int j = 0; j < ny; j++)
            {
                for (int i = 0; i < nx; i++)
                {
                    int v0 = j * (nx + 1) + i;
                    int v1 = v0 + 1;
                    int v2 = v0 + (nx + 1);
                    int v3 = v2 + 1;
                    tris[ti++] = v0; tris[ti++] = v2; tris[ti++] = v1;
                    tris[ti++] = v1; tris[ti++] = v2; tris[ti++] = v3;
                }
            }

            var mesh = new Mesh { name = name };
            mesh.vertices = verts;
            mesh.normals = norms;
            mesh.triangles = tris;
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
