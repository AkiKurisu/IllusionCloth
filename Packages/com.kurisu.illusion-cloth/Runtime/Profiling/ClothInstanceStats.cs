#if UNITY_EDITOR
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEngine;

namespace Illusion.Cloth
{
    public enum ClothFitSource { None, Build, Cached, Shared }

    public sealed class ClothInstanceStats
    {
        static readonly List<ClothInstanceStats> instances = new();
        public static IReadOnlyList<ClothInstanceStats> Instances => instances;
        internal static event System.Action<ClothInstanceStats> Added, Removed;
        internal readonly ProfilerMarker Marker;
        readonly XpbdTopology graph;
        readonly XpbdPlayback playback;
        readonly int slot;
        int stepFrame = -1, frameSteps;

        public Object Owner { get; set; }
        public string Wearer { get; set; }
        public string Garment { get; set; }
        public ClothFitSource FitSource { get; set; }
        public double FitMilliseconds { get; set; } = double.NaN;
        public double ReadyMilliseconds { get; set; } = double.NaN;
        public bool Retained { get; set; }
        public bool Preview { get; set; }

        public int Vertices { get; }
        public int Particles { get; }
        public int Links => graph.Edges.Length;
        public int BodyTriangles { get; }
        public XpbdSchedule Schedule { get; }
        public int Steps => playback.Steps;
        public int FrameSteps => Time.frameCount - stepFrame <= 1 ? frameSteps : 0;
        public int Members { get; private set; }
        public long PrivateBytes { get; private set; }
        public long SharedBytes => graph.SharedBytes;

        public static long BufferBytes
        {
            get
            {
                long bytes = 0;
                for (int i = 0; i < instances.Count; i++)
                {
                    var item = instances[i];
                    bytes += item.PrivateBytes;
                    int first = 0;
                    while (instances[first].graph != item.graph) first++;
                    if (first == i) bytes += item.SharedBytes;
                }
                return bytes;
            }
        }

        internal ClothInstanceStats(XpbdPlayback playback, XpbdSolver solver, XpbdPattern pattern, XpbdSchedule schedule)
        {
            this.playback = playback;
            graph = solver.Graph;
            PrivateBytes = solver.PrivateBytes;
            Particles = pattern.Particles.Length;
            Vertices = pattern.Rest.Length;
            BodyTriangles = pattern.BodyFaces.Length / 3;
            Schedule = schedule;
            // Reuse marker names across clothing changes. Unity keeps registered markers for the whole session.
            int index = 0;
            while (index < instances.Count && instances[index].slot == index) index++;
            slot = index;
            Garment = $"Cloth {slot + 1}";
            Marker = new ProfilerMarker(ProfilerCategory.Render, $"Cloth XPBD Instance {slot + 1}", MarkerFlags.SampleGPU);
            instances.Insert(index, this);
            Added?.Invoke(this);
        }

        internal static long Bytes(List<GraphicsBuffer> buffers)
        {
            long bytes = 0;
            foreach (var buffer in buffers) bytes += (long)buffer.count * buffer.stride;
            return bytes;
        }

        internal static ClothInstanceStats Attach(GraphicsBuffer world, long bytes)
        {
            foreach (var item in instances)
            {
                if (item.playback.World != world) continue;
                item.PrivateBytes += bytes;
                item.Members++;
                return item;
            }
            return null;
        }

        internal void Detach(long bytes)
        {
            PrivateBytes -= bytes;
            Members--;
        }

        internal void RecordSteps(int count)
        {
            if (stepFrame != Time.frameCount || count == 0) frameSteps = 0;
            stepFrame = Time.frameCount;
            frameSteps += count;
        }

        internal void Unregister()
        {
            if (instances.Remove(this)) Removed?.Invoke(this);
        }
    }
}
#endif
