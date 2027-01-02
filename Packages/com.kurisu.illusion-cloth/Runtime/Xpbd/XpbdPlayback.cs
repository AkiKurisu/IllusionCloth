using System;
using Unity.Burst;
using UnityEngine;

namespace Illusion.Cloth
{
    [BurstCompile]
    public sealed class XpbdPlayback : IDisposable
    {
        readonly XpbdSolver solver;
        readonly Vector3[] lastSkin, lastBody, skinSample, bodySample, seed;
        double remainder;

        public GraphicsBuffer World => solver.World;
        public GraphicsBuffer Counters => solver.Counters;
        public int Phases => solver.Phases;
        public int Steps { get; private set; }
#if UNITY_EDITOR
        public ClothInstanceStats Statistics { get; }
#endif

        public XpbdPlayback(ComputeShader template, XpbdPattern pattern, Vector3[] body, Vector3 acceleration,
            int iterations, float responseLimit)
            : this(template, pattern, body, acceleration, new XpbdSchedule(iterations, responseLimit)) { }

        public XpbdPlayback(ComputeShader template, XpbdPattern pattern, Vector3[] body, Vector3 acceleration,
            XpbdSchedule schedule) : this(template, pattern, body, acceleration, schedule, null) { }

        internal XpbdPlayback(ComputeShader template, XpbdPattern pattern, Vector3[] body, Vector3 acceleration,
            XpbdSchedule schedule, XpbdTopology topology)
        {
            seed = new Vector3[pattern.Particles.Length];
            lastSkin = new Vector3[pattern.Rest.Length];
            lastBody = new Vector3[body.Length];
            skinSample = new Vector3[lastSkin.Length];
            bodySample = new Vector3[body.Length];
            solver = new XpbdSolver(template, pattern, body, acceleration, schedule, topology);
#if UNITY_EDITOR
            Statistics = new ClothInstanceStats(this, solver, pattern, schedule);
#endif
        }

        public void SetAcceleration(Vector3 acceleration) => solver.SetAcceleration(acceleration);

        // The waves advance with simulated time and restart on Reset.
        public void SetWind(ClothWind wind) => solver.SetWind(wind);

        // Replaces all pins. Call once per frame before Advance to move their targets.
        public void SetPins(ReadOnlySpan<ClothPin> pins) => solver.Pins.Set(pins);

        public bool CanPin(int vertex) => solver.Pins.CanPin(vertex);

        public void Reset(Vector3[] skin, Vector3[] body)
        {
#if UNITY_EDITOR
            using var measure = Statistics.Marker.Auto();
            Statistics.RecordSteps(0);
#endif
            solver.Drape(skin, body, seed);
            remainder = 0;
            Steps = 0;
            Remember(skin, body);
        }

        public void Advance(Vector3[] skin, Vector3[] body, double elapsed)
        {
            if (elapsed <= 0) return;
#if UNITY_EDITOR
            using var measure = Statistics.Marker.Auto();
            int before = Steps;
#endif
            const double interval = 1.0 / 60;
            remainder += elapsed;
            while (remainder >= interval - 1e-8)
            {
                remainder -= interval;
                if (Math.Abs(remainder) < 1e-8) remainder = 0;
                float t = (float)(1 - remainder / elapsed);
                solver.Pins.BeginStep(t);
                if (remainder == 0) solver.Simulate(skin, body);
                else
                {
                    Interpolate(lastSkin, skin, skinSample, t);
                    Interpolate(lastBody, body, bodySample, t);
                    solver.Simulate(skinSample, bodySample);
                }
                Steps++;
            }
            solver.Pins.EndFrame();
            solver.Reconstruct(skin, body, (float)remainder);
#if UNITY_EDITOR
            Statistics.RecordSteps(Steps - before);
#endif
            Remember(skin, body);
        }

        void Remember(Vector3[] skin, Vector3[] body)
        {
            Array.Copy(skin, lastSkin, skin.Length);
            Array.Copy(body, lastBody, body.Length);
        }

        static unsafe void Interpolate(Vector3[] a, Vector3[] b, Vector3[] dst, float t)
        {
            fixed (Vector3* from = a, to = b.AsSpan(0, dst.Length), result = dst)
                BlendSamples(from, to, result, dst.Length, t);
        }

        [BurstCompile(FloatMode = FloatMode.Strict)]
        static unsafe void BlendSamples([NoAlias] Vector3* from, [NoAlias] Vector3* to,
            [NoAlias] Vector3* result, int count, float t)
        {
            // Match Mono's single rounding per coordinate to avoid drift on catch-up frames.
            for (int i = 0; i < count; i++)
            {
                double x = from[i].x, y = from[i].y, z = from[i].z;
                result[i] = new Vector3(
                    (float)(x + (to[i].x - x) * t),
                    (float)(y + (to[i].y - y) * t),
                    (float)(z + (to[i].z - z) * t));
            }
        }

        public static unsafe void TransformSamples(Span<Vector3> points, Matrix4x4 matrix)
        {
            fixed (Vector3* p = points) TransformBatch(p, points.Length, in matrix);
        }

        [BurstCompile(FloatMode = FloatMode.Strict)]
        static unsafe void TransformBatch(Vector3* points, int count, in Matrix4x4 matrix)
        {
            for (int i = 0; i < count; i++)
            {
                double x = points[i].x, y = points[i].y, z = points[i].z;
                points[i] = new Vector3(
                    (float)(matrix.m00 * x + matrix.m01 * y + matrix.m02 * z + matrix.m03),
                    (float)(matrix.m10 * x + matrix.m11 * y + matrix.m12 * z + matrix.m13),
                    (float)(matrix.m20 * x + matrix.m21 * y + matrix.m22 * z + matrix.m23));
            }
        }

        public void Dispose()
        {
#if UNITY_EDITOR
            Statistics.Unregister();
#endif
            solver.Dispose();
        }
    }
}
