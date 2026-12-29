using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Newtonsoft.Json;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    public sealed class ReferenceKeyframeDto
    {
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public float[] Center;
        [JsonProperty("a", NullValueHandling = NullValueHandling.Ignore)] public float[] A;
        [JsonProperty("b", NullValueHandling = NullValueHandling.Ignore)] public float[] B;
    }

    public sealed class ReferenceColliderDto
    {
        [JsonProperty("type")] public string Type;
        [JsonProperty("center", NullValueHandling = NullValueHandling.Ignore)] public float[] Center;
        [JsonProperty("radius", NullValueHandling = NullValueHandling.Ignore)] public float? Radius;
        [JsonProperty("a", NullValueHandling = NullValueHandling.Ignore)] public float[] A;
        [JsonProperty("b", NullValueHandling = NullValueHandling.Ignore)] public float[] B;
        [JsonProperty("radiusA", NullValueHandling = NullValueHandling.Ignore)] public float? RadiusA;
        [JsonProperty("radiusB", NullValueHandling = NullValueHandling.Ignore)] public float? RadiusB;
        [JsonProperty("objPath", NullValueHandling = NullValueHandling.Ignore)] public string ObjPath;
        [JsonProperty("keyframes", NullValueHandling = NullValueHandling.Ignore)] public List<ReferenceKeyframeDto> Keyframes;
    }

    public sealed class ReferenceMaterialDto
    {
        [JsonProperty("density")] public float Density = 0.20f;
        [JsonProperty("triKe")] public float TriKe = 2500f;
        [JsonProperty("triKa")] public float TriKa = 2500f;
        [JsonProperty("triKd")] public float TriKd = 0.4f;
        [JsonProperty("edgeKe")] public float EdgeKe = 0.0005f;
        [JsonProperty("edgeKd")] public float EdgeKd = 0.0008f;
    }

    public sealed class ReferenceCaseDto
    {
        [JsonProperty("name")] public string Name;
        [JsonProperty("clothObj")] public string ClothObj = "cloth.obj";
        [JsonProperty("fps")] public float Fps = 60f;
        [JsonProperty("frameCount")] public int FrameCount = 120;
        [JsonProperty("refSubsteps")] public int RefSubsteps = 10;
        [JsonProperty("refIterations")] public int RefIterations = 20;
        [JsonProperty("gravity")] public float[] Gravity = { 0f, -9.81f, 0f };
        [JsonProperty("thickness")] public float Thickness = 0.008f;
        [JsonProperty("friction")] public float Friction = 0.55f;
        [JsonProperty("selfContact")] public bool SelfContact;
        [JsonProperty("material")] public ReferenceMaterialDto Material = new();
        [JsonProperty("pinnedVertices")] public List<int> PinnedVertices = new();
        [JsonProperty("colliders")] public List<ReferenceColliderDto> Colliders = new();
    }

    public sealed class ReferenceMetaDto
    {
        [JsonProperty("caseName")] public string CaseName;
        [JsonProperty("solver")] public string Solver;
        [JsonProperty("solverVersion")] public string SolverVersion;
        [JsonProperty("device")] public string Device;
        [JsonProperty("fps")] public float Fps;
        [JsonProperty("frameCount")] public int FrameCount;
        [JsonProperty("vertexCount")] public int VertexCount;
        [JsonProperty("substeps")] public int Substeps;
        [JsonProperty("iterations")] public int Iterations;
        [JsonProperty("wallSeconds")] public double WallSeconds;
        [JsonProperty("finalMeanEdgeStrainPct")] public float FinalMeanEdgeStrainPct;
        [JsonProperty("finalP95EdgeStrainPct")] public float FinalP95EdgeStrainPct;
        [JsonProperty("finalMaxEdgeStrainPct")] public float FinalMaxEdgeStrainPct;
    }

    public sealed class ReferenceSequence
    {
        public ReferenceMetaDto Meta;
        public List<Vector3[]> Frames;
    }

    public static class ReferenceCaseIO
    {
        public static void WriteObj(string path, Vector3[] worldVertices, int[] triangles)
        {
            var sb = new StringBuilder(worldVertices.Length * 32 + triangles.Length * 12);
            sb.AppendLine("# IllusionCloth Neutral Benchmark Mesh (Unity LH Y-up, meters)");
            var inv = CultureInfo.InvariantCulture;
            for (int i = 0; i < worldVertices.Length; i++)
            {
                Vector3 v = worldVertices[i];
                sb.Append("v ")
                  .Append(v.x.ToString("F6", inv)).Append(' ')
                  .Append(v.y.ToString("F6", inv)).Append(' ')
                  .Append(v.z.ToString("F6", inv)).Append('\n');
            }
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                sb.Append("f ")
                  .Append(triangles[t] + 1).Append(' ')
                  .Append(triangles[t + 1] + 1).Append(' ')
                  .Append(triangles[t + 2] + 1).Append('\n');
            }
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        }

        public static void ExportCase(string exportDir, ReferenceCaseDto spec, Vector3[] restWorldVertices, int[] triangles)
        {
            Directory.CreateDirectory(exportDir);
            WriteObj(Path.Combine(exportDir, spec.ClothObj), restWorldVertices, triangles);
            string caseJsonPath = Path.Combine(exportDir, "case.json");
            File.WriteAllText(caseJsonPath, JsonConvert.SerializeObject(spec, Formatting.Indented), new UTF8Encoding(false));
        }

        public static ReferenceSequence ReadReferenceSequence(string refOutputDir)
        {
            string binPath = Path.Combine(refOutputDir, "frames.bin");
            if (!File.Exists(binPath)) return null;

            ReferenceMetaDto meta = null;
            string metaPath = Path.Combine(refOutputDir, "meta.json");
            if (File.Exists(metaPath))
                meta = JsonConvert.DeserializeObject<ReferenceMetaDto>(File.ReadAllText(metaPath, Encoding.UTF8));

            using var fs = File.OpenRead(binPath);
            using var br = new BinaryReader(fs);
            byte[] magic = br.ReadBytes(4);
            if (magic.Length != 4 || magic[0] != 'I' || magic[1] != 'C' || magic[2] != 'R' || magic[3] != 'F')
                throw new InvalidDataException("Invalid IllusionCloth reference frames.bin magic header.");

            uint version = br.ReadUInt32();
            if (version != 1u)
                throw new InvalidDataException($"Unsupported reference frames.bin version {version}.");

            int frameCount = (int)br.ReadUInt32();
            int vertCount = (int)br.ReadUInt32();
            if (frameCount <= 0 || vertCount <= 0 || fs.Length - fs.Position != (long)frameCount * vertCount * 12)
                throw new InvalidDataException("Invalid reference frame dimensions or payload length.");

            var frames = new List<Vector3[]>(frameCount);

            for (int f = 0; f < frameCount; f++)
            {
                var verts = new Vector3[vertCount];
                for (int v = 0; v < vertCount; v++)
                {
                    verts[v] = new Vector3(br.ReadSingle(), br.ReadSingle(), br.ReadSingle());
                    if (!float.IsFinite(verts[v].sqrMagnitude))
                        throw new InvalidDataException($"Non-finite reference vertex {v} at frame {f}.");
                }
                frames.Add(verts);
            }

            return new ReferenceSequence { Meta = meta, Frames = frames };
        }
    }
}
