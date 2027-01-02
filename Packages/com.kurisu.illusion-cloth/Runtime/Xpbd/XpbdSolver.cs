using System;
using System.Collections.Generic;
using UnityEngine;

namespace Illusion.Cloth
{
    public readonly struct XpbdSchedule
    {
        internal enum Mode { Reference, Realtime, Coupled }

        public static readonly XpbdSchedule SmallSteps = new(4, 4, 1f, Mode.Coupled);
        public static readonly XpbdSchedule Realtime = new(2, 1, 1f, Mode.Realtime);
        public static readonly XpbdSchedule Calibrated = new(2, .96f);

        public readonly int Substeps, Iterations;
        public readonly float ResponseLimit;
        internal readonly Mode Method;

        public XpbdSchedule(int iterations, float responseLimit) : this(2, iterations, responseLimit, Mode.Reference) { }

        XpbdSchedule(int substeps, int iterations, float responseLimit, Mode method)
        {
            Substeps = substeps;
            Iterations = iterations;
            ResponseLimit = responseLimit;
            Method = method;
        }

        internal const int TensionSweeps = 4;

        public override string ToString() => Method == Mode.Realtime
            ? $"{Substeps}×{Iterations} + {TensionSweeps} tension sweeps"
            : $"{Substeps}×{Iterations}";
    }

    public sealed class XpbdSolver : IDisposable
    {
        public const float Interval = 1f / 60;
        readonly ComputeShader shader;
        readonly XpbdPattern input;
        readonly XpbdTopology graph;
        readonly XpbdSurface surface;
        readonly List<GraphicsBuffer> owned = new();
        readonly GraphicsBuffer initial, world;
        internal readonly XpbdPins Pins;
        GraphicsBuffer skinFrom, skinTo, bodyFrom, bodyTo;
        readonly int[] anchors;
        readonly Vector3[] lastAnchors;
        readonly int bodyCount;
        readonly int seed, freeze, boundary, predict, project, hold, limit, separate, contact, rebuild, sampleEdges, guard;
        readonly int relax = -1, weld = -1, resolve = -1, recover = -1, stitch = -1;
        readonly int stitchCount;
        static readonly int RelaxPass = Shader.PropertyToID("_RelaxPass");
        static readonly int StretchOnly = Shader.PropertyToID("_StretchOnly");
        static readonly int WindPush = Shader.PropertyToID("_Wind");
        static readonly int WindShape = Shader.PropertyToID("_WindShape");
        readonly int iterations, substeps;
        readonly float h;
        readonly bool realtime, groupDisplay, compactRelax;
        bool disposed;
        Vector3 origin, lastShift, lastAcceleration;
        ClothWind wind;
        float idle, windSpeed, windPhase;

#if UNITY_EDITOR
        internal XpbdTopology Graph => graph;
        internal long PrivateBytes => ClothInstanceStats.Bytes(owned) + surface.PrivateBytes;
#endif
        public GraphicsBuffer World => world;
        public GraphicsBuffer Counters { get; }
        public int Phases => graph.PhaseOffsets.Length - 1;
        public int GuardPhases => graph.SegmentOffsets.Length - 1;

        public XpbdSolver(ComputeShader template, XpbdPattern pattern, Vector3[] body, Vector3 acceleration,
            int iterations, float responseLimit)
            : this(template, pattern, body, acceleration, new XpbdSchedule(iterations, responseLimit)) { }

        internal XpbdSolver(ComputeShader template, XpbdPattern pattern, Vector3[] body, Vector3 acceleration,
            XpbdSchedule schedule, XpbdTopology topology = null)
        {
            iterations = schedule.Iterations;
            substeps = schedule.Substeps;
            if (substeps < 1 || iterations < 1 || !(schedule.ResponseLimit > 0 && schedule.ResponseLimit <= 1))
                throw new ArgumentException("Invalid XPBD schedule");
            h = Interval / substeps;
            input = pattern;
            bodyCount = body.Length;
            try
            {
                graph = topology ?? new XpbdTopology(input, schedule);
                graph.Retain();
                int p = input.Particles.Length, n = input.Rest.Length, b = bodyCount;
                anchors = graph.Anchors;
                lastAnchors = new Vector3[anchors.Length];
                shader = UnityEngine.Object.Instantiate(template);
                realtime = schedule.Method == XpbdSchedule.Mode.Realtime;
                shader.SetKeyword(new UnityEngine.Rendering.LocalKeyword(shader, "XPBD_REALTIME"), realtime);
                shader.SetKeyword(new UnityEngine.Rendering.LocalKeyword(shader, "XPBD_COUPLED"),
                    schedule.Method == XpbdSchedule.Mode.Coupled);
                seed = Kernel("Seed");
                freeze = Kernel("FreezeDrape");
                boundary = Kernel("Boundary");
                predict = Kernel("Predict");
                project = Kernel(graph.Projection != null ? "ProjectGraph" : "ProjectLinks");
                limit = Kernel("Limit");
                separate = Kernel("Separate");
                contact = Kernel("Contact");
                groupDisplay = realtime && n <= 16 * p && input.BodyFaces.Length > 0;
                rebuild = Kernel(groupDisplay ? "ReconstructGroup" : "Reconstruct");
                sampleEdges = Kernel(groupDisplay ? "SampleEdgesGroup" : "SampleEdges");
                guard = Kernel("GuardEdges");
                shader.SetInt("_ParticleCount", p);
                shader.SetInt("_RenderCount", n);
                shader.SetInt("_BodyCount", b);
                shader.SetFloat("_H", h);
                SetAcceleration(acceleration);
                shader.SetFloat("_Separation", input.Spacing);
                if (input.Spacing > 0) shader.SetFloat("_InvCell", .5f / input.Spacing);

                hold = Kernel("HoldPins");
                var nodes = Buffer(p, 36, input.Particles);
                Bind("_Nodes", nodes, predict, project, hold, limit, separate, contact, rebuild);
                initial = Buffer(p, 12);
                Bind("_Initial", initial, seed);
                Bind("_Links", graph.Upload(graph.Edges), project);
                if (graph.Projection != null)
                {
                    Bind("_Phases", graph.Upload(graph.Projection), project);
                    shader.SetInt("_PhaseCount", graph.Projection.Length);
                    shader.SetInt("_FirstSweep", Phases);
                    Bind("_Folds", graph.Upload(graph.Folds), project);
                    Bind("_FoldPhases", graph.Upload(graph.FoldPhases), project);
                    shader.SetInt("_FoldPhaseCount", graph.FoldPhases.Length);
                }
                else Bind("_Lambda", Buffer(graph.Edges.Length, 4), project);
                var bindings = graph.Upload(graph.Patches);
                Bind("_Binding", bindings, hold, rebuild, sampleEdges, guard);
                Bind("_Segments", graph.Upload(graph.Segments), sampleEdges, guard);
                Bind("_GuardSamples", Buffer(graph.Segments.Length, 24), sampleEdges, guard);
                if (!realtime)
                {
                    int buckets = Mathf.NextPowerOfTwo(2 * p);
                    shader.SetInt("_Mask", buckets - 1);
                    Bind("_Heads", Buffer(buckets, 4), separate);
                    Bind("_Chain", Buffer(p, 16), separate);
                }
                Bind("_Pos", Buffer(p, 12), seed, freeze, predict, project, hold, limit, separate, contact);
                var pinned = Buffer(XpbdPins.BufferSize(p), XpbdPins.Stride);
                Bind("_PinSamples", pinned, hold);
                Pins = new XpbdPins(shader, hold, input, pinned);
                Bind("_Before", Buffer(p, 12), predict, contact);
                Bind("_Velocity", Buffer(p, 12), seed, freeze, predict, contact, rebuild);
                Bind("_Predicted", Buffer(p, 12), limit, contact);
                Counters = Buffer(3, 4, new int[3]);
                Bind("_Counts", Counters, predict, project, contact);
                world = Buffer(p + n, 12);
                Bind("_World", world, seed, freeze, contact, rebuild, sampleEdges, guard);
                if (realtime) Bind("_World", world, separate);
                skinFrom = Buffer(n, 12);
                skinTo = Buffer(n, 12);
                bodyFrom = Buffer(b, 12);
                bodyTo = Buffer(b, 12);
                var previous = Buffer(b, 12);
                var current = Buffer(b, 12);
                Bind("_PreviousSurface", previous, boundary);
                Bind("_CurrentSurface", current, boundary);
                surface = new XpbdSurface(shader, body, input.BodyFaces, graph, previous, current, realtime, n > 16 * p);
                if (schedule.Method != XpbdSchedule.Mode.Reference)
                {
                    surface.Bind(predict, realtime);
                    var supports = Buffer(Math.Max(n, p), 20);
                    Bind("_Supports", supports, predict, project, contact, rebuild);
                    if (realtime)
                    {
                        Bind("_Supports", supports, limit);
                        resolve = Kernel(groupDisplay ? "ResolveSurfaceGroup" : "ResolveSurface");
                        recover = Kernel("RecoverSurface");
                        Bind("_Recoveries", Buffer(input.BodyFaces.Length > 0 ? n + 2 : 2, 4), rebuild, resolve, recover);
                        Bind("_Supports", supports, resolve, recover);
                        Bind("_Binding", bindings, resolve, recover);
                        Bind("_World", world, resolve, recover);
                        surface.Bind(recover);
                        surface.Bind(resolve);
                    }
                    if (p < n)
                    {
                        compactRelax = realtime && n <= 1536 && !graph.JoinDuringRelaxation;
                        relax = Kernel(compactRelax ? "RelaxGraph" : "RelaxSurface");
                        Bind("_Supports", supports, relax);
                        Bind("_World", world, relax);
                        Bind("_Binding", bindings, relax);
                        Bind("_NeighborStart", graph.Upload(graph.NeighborStarts), relax);
                        Bind("_Neighbors", graph.Upload(graph.Neighbors), relax);
                        if (!compactRelax) Bind("_Scratch", Buffer(n, 12), relax);
                    }
                }
                stitchCount = graph.Stitches.Length;
                if (stitchCount > 0)
                {
                    stitch = Kernel("StitchSurface");
                    Bind("_Stitches", graph.Upload(graph.Stitches), stitch);
                    Bind("_StitchLengths", graph.Upload(graph.StitchLengths), stitch);
                    Bind("_World", world, stitch);
                    shader.SetInt("_StitchCount", stitchCount);
                }
                if (graph.Copies.Length > 0)
                {
                    weld = Kernel("WeldSurface");
                    Bind("_Copies", graph.Upload(graph.Copies), weld);
                    Bind("_World", world, weld);
                }
                surface.Bind(contact, realtime);
                surface.Bind(rebuild);
                surface.Bind(sampleEdges);
                surface.Bind(guard);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void SetAcceleration(Vector3 acceleration)
        {
            if (acceleration != lastAcceleration) idle = 0;
            lastAcceleration = acceleration;
            shader.SetVector("_Acceleration", acceleration * (h * h));
        }

        internal void SetWind(ClothWind value)
        {
            if (wind.Equals(value)) return;
            wind = value;
            idle = 0;
            float strength = wind.Acceleration.magnitude;
            windSpeed = strength > 0 ? 1.5f + 2.2f * Mathf.Sqrt(strength) : 0;
            Vector4 push = wind.Acceleration;
            push.w = strength;
            shader.SetVector(WindPush, push);
            PlaceWind();
        }

        void PlaceWind() => shader.SetVector(WindShape, new Vector4(wind.Gust, wind.Flutter, windPhase));

        int Kernel(string name)
        {
            int index = shader.FindKernel(name);
            if (index < 0 || !shader.IsSupported(index))
                throw new NotSupportedException("Unavailable XPBD kernel: " + name);
            return index;
        }

        GraphicsBuffer Buffer(int count, int stride, Array values = null)
        {
            var buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Math.Max(1, count), stride);
            owned.Add(buffer);
            if (values is { Length: > 0 }) buffer.SetData(values);
            return buffer;
        }

        void Bind(string name, GraphicsBuffer buffer, params int[] kernels)
        {
            foreach (int id in kernels) shader.SetBuffer(id, name, buffer);
        }

        void Dispatch(int kernel, int count) => shader.Dispatch(kernel, (count + 63) / 64, 1, 1);

        void Batch(int kernel, int[] offsets, int i)
        {
            int count = offsets[i + 1] - offsets[i];
            shader.SetInt("_Begin", offsets[i]);
            shader.SetInt("_Batch", count);
            Dispatch(kernel, count);
        }

        void Batches(int kernel, int[] offsets)
        {
            for (int i = 0; i + 1 < offsets.Length; i++) Batch(kernel, offsets, i);
        }

        Vector3 Center(Vector3[] skin)
        {
            Vector3 sum = Vector3.zero;
            foreach (int i in anchors) sum += skin[i];
            return anchors.Length == 0 ? Vector3.zero : sum / anchors.Length;
        }

        void SetBoundary(float t, float oldT, Vector3 center, Vector3 previous)
        {
            shader.SetFloat("_T", t);
            shader.SetFloat("_LastT", oldT);
            shader.SetVector("_Center", center);
            shader.SetVector("_LastCenter", previous);
            if (bodyCount > 0)
            {
                using var measure = ClothProfilerSamplers.Surface.Auto();
                Dispatch(boundary, bodyCount);
                surface.Refit();
            }
        }

        void Advance(Vector3 target, Vector3[] skin)
        {
            float travel = (float)Math.Sqrt(XpbdTopology.Squared(target - origin));
            bool moving = travel > 5e-6f;
            for (int i = 0; !moving && i < anchors.Length; i++)
                moving = XpbdTopology.Squared(lastAnchors[i] - skin[anchors[i]]) > 4e-10f;
            moving |= Pins.ConsumeMotion(target - origin);
            moving |= windSpeed > 0;
            idle = moving ? 0 : idle + Interval;
            float rest = Mathf.Clamp01((idle - .28f) * 2);
            float speed = travel / Interval;
            float ramp = Mathf.Clamp01((float)(speed - .9f) / 1.6f);
            float loss = .011f + (float)(.108f * ramp);
            float damping = loss + (float)((float)(.46f - loss) * rest);
            float remaining = 1f - damping;
            float retention = 1 - (float)(.75f * rest);
            shader.SetFloat("_Keep", (float)Math.Pow(remaining, 1.0 / substeps));
            shader.SetFloat("_Retention", (float)Math.Pow(retention, 2.0 / substeps));

            Vector3 previous = origin;
            for (int j = 1; j <= substeps; ++j)
            {
                float t = (float)j / substeps;
                Vector3 center = origin * (1 - t) + target * t;
                SetBoundary(t, (float)(j - 1) / substeps, center, previous);
                Pins.Place(t, (float)(j - 1) / substeps, center, previous, substeps);
                var shift = center - previous;
                shader.SetVector("_InertialDelta", (lastShift - shift) * .86f);
                if (windSpeed > 0)
                {
                    windPhase += windSpeed * h;
                    PlaceWind();
                }
                SolveSubstep();
                lastShift = shift;
                previous = center;
            }
        }

        void DispatchGroups(int kernel, int count) =>
            shader.Dispatch(kernel, Math.Min(count, 65535), (count + 65534) / 65535, 1);

        void DispatchParticles(int kernel)
        {
            if (realtime) DispatchGroups(kernel, input.Particles.Length);
            else Dispatch(kernel, input.Particles.Length);
        }

        void SolveSubstep()
        {
            using (ClothProfilerSamplers.Predict.Auto())
                DispatchParticles(predict);
            using (ClothProfilerSamplers.Project.Auto())
            {
                if (graph.Projection != null) shader.Dispatch(project, 1, 1, 1);
                else
                {
                    for (int k = 0; k < iterations; k++)
                    {
                        shader.SetInt("_FirstPass", k == 0 ? 1 : 0);
                        Batches(project, graph.PhaseOffsets);
                    }
                    if (graph.RigidPhases.Length != 0)
                    {
                        shader.SetInt("_FirstPass", 0);
                        for (int sweep = 0; sweep < XpbdSchedule.TensionSweeps; sweep++)
                            foreach (int phase in graph.RigidPhases) Batch(project, graph.PhaseOffsets, phase);
                    }
                }
                Pins.Hold();
                Dispatch(limit, input.Particles.Length);
            }
            if (input.Spacing > 0)
            {
                using var measure = ClothProfilerSamplers.Separate.Auto();
                if (realtime) Dispatch(separate, input.Particles.Length);
                else shader.Dispatch(separate, 1, 1, 1);
            }
            using (ClothProfilerSamplers.Contact.Auto())
                DispatchParticles(contact);
        }

        internal void Drape(Vector3[] skin, Vector3[] body, Vector3[] seedPositions)
        {
            for (int i = 0; i < input.Particles.Length; i++)
                seedPositions[i] = skin[input.Particles[i].Source];
            Simulate(skin, body, seedPositions);
            shader.SetBuffer(predict, "_SkinFrom", skinTo);
            shader.SetBuffer(limit, "_SkinFrom", skinTo);
            shader.SetBuffer(hold, "_SkinFrom", skinTo);
            shader.SetVector("_InertialDelta", Vector3.zero);
            shader.SetFloat("_Keep", 0);
            shader.SetFloat("_Retention", 0);
            Pins.Restart();
            Pins.Place(1, 1, origin, origin, substeps);
            using (ClothProfilerSamplers.Simulation.Auto())
                for (int pass = 0; pass < 12; pass++) SolveSubstep();
            Dispatch(freeze, input.Particles.Length);
            Reconstruct();
        }

        public void Step(Vector3[] skin, Vector3[] body, Vector3[] seedPositions = null)
        {
            Simulate(skin, body, seedPositions);
            Reconstruct();
        }

        internal void Simulate(Vector3[] skin, Vector3[] body, Vector3[] seedPositions = null)
        {
            using var measure = ClothProfilerSamplers.Simulation.Auto();
            (skinFrom, skinTo) = (skinTo, skinFrom);
            (bodyFrom, bodyTo) = (bodyTo, bodyFrom);
            skinTo.SetData(skin);
            if (bodyCount != 0) bodyTo.SetData(body);
            shader.SetBuffer(predict, "_SkinFrom", skinFrom);
            shader.SetBuffer(predict, "_SkinTo", skinTo);
            shader.SetBuffer(limit, "_SkinFrom", skinFrom);
            shader.SetBuffer(hold, "_SkinFrom", skinFrom);
            shader.SetBuffer(limit, "_SkinTo", skinTo);
            shader.SetBuffer(hold, "_SkinTo", skinTo);
            shader.SetBuffer(boundary, "_BodyFrom", bodyFrom);
            shader.SetBuffer(boundary, "_BodyTo", bodyTo);

            Vector3 target = Center(skin);
            if (seedPositions != null)
            {
                idle = 0;
                windPhase = 0;
                PlaceWind();
                lastShift = Vector3.zero;
                initial.SetData(seedPositions);
                if (bodyCount != 0) bodyFrom.SetData(body);
                SetBoundary(1, 1, target, target);
                Dispatch(seed, input.Particles.Length);
            }
            else Advance(target, skin);
            for (int i = 0; i < anchors.Length; i++) lastAnchors[i] = skin[anchors[i]];
            origin = target;
        }

        internal void Reconstruct(Vector3[] skin = null, Vector3[] body = null, float remainder = 0)
        {
            using var measure = ClothProfilerSamplers.Reconstruct.Auto();
            Vector4 preview = Vector4.zero;
            if (remainder > 0)
            {
                // Preview into From so the next swap preserves the last simulated boundary.
                skinFrom.SetData(skin);
                if (bodyCount != 0) bodyFrom.SetData(body);
                Vector3 center = Center(skin);
                SetBoundary(0, 0, center, center);
                preview = center - origin;
                preview.w = remainder;
            }
            var displaySkin = remainder > 0 ? skinFrom : skinTo;
            shader.SetBuffer(rebuild, "_SkinTo", displaySkin);
            if (stitch >= 0) shader.SetBuffer(stitch, "_SkinTo", displaySkin);
            if (realtime && relax >= 0) shader.SetBuffer(relax, "_SkinTo", displaySkin);
            shader.SetVector("_Preview", preview);
            surface.IndexDisplay();
            DispatchDisplay(rebuild, input.Rest.Length);
            if (relax >= 0) Relax(realtime ? 16 : 32, false);
            if (resolve >= 0 && input.BodyFaces.Length > 0)
            {
                Resolve();
                if (relax >= 0)
                {
                    Relax(4, true);
                    Resolve();
                }
            }
            if (input.BodyFaces.Length > 0 && graph.Segments.Length > 0)
            {
                shader.SetInt("_Batch", graph.Segments.Length);
                DispatchDisplay(sampleEdges, graph.Segments.Length);
                Batches(guard, graph.SegmentOffsets);
            }
            if (stitch >= 0) Dispatch(stitch, stitchCount);
            if (weld >= 0)
            {
                shader.SetInt("_Batch", graph.Copies.Length);
                Dispatch(weld, graph.Copies.Length);
            }
        }

        void DispatchDisplay(int kernel, int count)
        {
            if (groupDisplay) DispatchGroups(kernel, count);
            else Dispatch(kernel, count);
        }

        void Resolve()
        {
            DispatchDisplay(resolve, input.Rest.Length);
            DispatchGroups(recover, (input.Rest.Length + 7) / 8);
        }

        void Relax(int passes, bool stretchOnly)
        {
            shader.SetBool(StretchOnly, stretchOnly);
            if (compactRelax)
            {
                shader.SetInt(RelaxPass, passes);
                shader.Dispatch(relax, 1, 1, 1);
                return;
            }
            for (int pass = 0; pass < passes; pass++)
            {
                if (graph.JoinDuringRelaxation && (pass & 3) == 0) Dispatch(stitch, stitchCount);
                shader.SetInt(RelaxPass, pass);
                Dispatch(relax, input.Rest.Length);
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            surface?.Dispose();
            graph?.Release();
            foreach (var buffer in owned) buffer.Dispose();
            owned.Clear();
            if (shader)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(shader);
                else UnityEngine.Object.DestroyImmediate(shader);
            }
        }
    }
}
