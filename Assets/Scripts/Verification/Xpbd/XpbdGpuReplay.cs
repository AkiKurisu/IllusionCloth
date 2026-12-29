using System;
using System.IO;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    public sealed class XpbdGpuReplay : IDisposable
    {
        readonly XpbdRecording input;
        readonly XpbdSolver solver;
        readonly BinaryReader reader;
        readonly BinaryWriter writer;
        readonly Vector3[] output;
        readonly int iterations;
        int frame;

        public int Samples => input.Samples;
        public int Substeps { get; private set; }
        public int Phases => solver.Phases;
        public int GuardPhases => solver.GuardPhases;

        public XpbdGpuReplay(ComputeShader template, string recording, string destination,
            int iterations = 2, float responseLimit = .96f)
        {
            this.iterations = iterations;
            try
            {
                reader = new BinaryReader(File.OpenRead(recording));
                input = new XpbdRecording(reader);
                input.ReadBoundary();
                solver = new XpbdSolver(template, input.Pattern, input.Body, new Vector3(0, -.981f, 0), iterations, responseLimit);
                output = new Vector3[input.Seed.Length + input.Skin.Length];
                writer = new BinaryWriter(File.Open(destination, FileMode.CreateNew));
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Step()
        {
            if (frame >= Samples) throw new InvalidOperationException("Motion already complete");
            if (frame != 0) input.ReadBoundary();
            solver.Step(input.Skin, input.Body, frame == 0 ? input.Seed : null);
            solver.World.GetData(output);
            foreach (var v in output)
            {
                if (!float.IsFinite(v.sqrMagnitude))
                    throw new ArithmeticException("Invalid vertex at sample " + frame);
                writer.Write(v.x);
                writer.Write(v.y);
                writer.Write(v.z);
            }
            if (++frame != Samples) return;
            var counts = new int[3];
            solver.Counters.GetData(counts);
            Substeps = counts[0];
            if (Substeps != (Samples - 1) * 2 || counts[1] != Substeps * Phases * iterations || counts[2] != Substeps)
                throw new InvalidDataException("GPU dispatch count: " + string.Join("/", counts));
        }

        public void Dispose()
        {
            solver?.Dispose();
            reader?.Dispose();
            writer?.Dispose();
        }
    }
}
