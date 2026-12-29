using System.IO;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    internal sealed class XpbdRecording
    {
        readonly BinaryReader reader;
        public readonly XpbdPattern Pattern;
        public readonly Vector3[] Seed, Skin, Body;
        public readonly int Samples;

        public XpbdRecording(BinaryReader reader)
        {
            this.reader = reader;
            if (reader.ReadInt32() != 0x50444349) throw new InvalidDataException("Expected ICDP");
            int n = reader.ReadInt32(), b = reader.ReadInt32(), p = reader.ReadInt32(), e = reader.ReadInt32();
            int bi = reader.ReadInt32(), ri = reader.ReadInt32();
            float interval = reader.ReadSingle();
            float spacing = reader.ReadSingle();
            if (n <= 0 || b < 0 || p <= 0 || e < 0 || bi < 0 || ri < 0 || bi % 3 != 0 || ri % 3 != 0 ||
                interval != XpbdSolver.Interval || !(spacing >= 0))
                throw new InvalidDataException("Expected a 60 Hz mesh recording");
            long bytes = reader.BaseStream.Length - reader.BaseStream.Position -
                         4L * (4L * e + 9L * p + bi + ri + 5L * n);
            long stride = 12L * (n + (long)b);
            if (bytes < stride * 2 || bytes % stride != 0) throw new InvalidDataException("Partial ICDP samples");
            Samples = checked((int)(bytes / stride));

            int Index(int size)
            {
                int i = reader.ReadInt32();
                if ((uint)i >= (uint)size) throw new InvalidDataException("Invalid mesh index");
                return i;
            }

            Pattern = new XpbdPattern(n, p, e, new int[bi], new int[ri], spacing);
            for (int i = 0; i < e; i++)
            {
                var link = new XpbdPattern.Link { A = Index(p), B = Index(p), Length = reader.ReadSingle(), Response = reader.ReadSingle() };
                if (link.A == link.B || !(link.Length > 0) || !(link.Response >= 0 && link.Response <= 1))
                    throw new InvalidDataException("Invalid distance link");
                Pattern.Links[i] = link;
            }
            for (int i = 0; i < p; i++) Pattern.Particles[i].Source = Index(n);
            for (int i = 0; i < bi; i++) Pattern.BodyFaces[i] = Index(b);
            for (int i = 0; i < ri; i++) Pattern.Faces[i] = Index(n);
            for (int i = 0; i < p; i++) Pattern.Particles[i].Freedom = reader.ReadSingle();
            for (int i = 0; i < p; i++) Pattern.Particles[i].Radius = reader.ReadSingle();
            for (int i = 0; i < p; i++) Pattern.Particles[i].Decay = reader.ReadSingle();
            for (int i = 0; i < p; i++) Pattern.Particles[i].Friction = reader.ReadSingle();
            for (int i = 0; i < p; i++) Pattern.Particles[i].Gap = reader.ReadSingle();
            for (int i = 0; i < n; i++) Pattern.Weights[i] = reader.ReadSingle();
            for (int i = 0; i < n; i++) Pattern.Gaps[i] = reader.ReadSingle();
            Seed = new Vector3[p];
            Skin = new Vector3[n];
            Body = new Vector3[b];
            ReadPoints(Pattern.Rest);
            ReadPoints(Seed);
            for (int i = 0; i < p; i++) Pattern.Particles[i].Rest = Pattern.Rest[Pattern.Particles[i].Source];
        }

        void ReadPoints(Vector3[] values)
        {
            for (int i = 0; i < values.Length; i++)
                values[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }

        public void ReadBoundary()
        {
            ReadPoints(Skin);
            ReadPoints(Body);
        }
    }
}
