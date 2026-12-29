using System;
using System.Collections.Generic;
using Unity.Profiling;
using Unity.Profiling.LowLevel;
using UnityEngine;
using UnityEngine.Rendering;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Illusion.Cloth
{
    public static class ClothProfilerSamplers
    {
        public static readonly ProfilerMarker Prepare = new("Cloth XPBD Prepare");
        public static readonly ProfilerMarker Fit = new("Cloth XPBD Fit");
        public static readonly ProfilerMarker Activate = new("Cloth XPBD Activate");
        public static readonly ProfilerMarker Skinning = new("Cloth XPBD Skinning");
        public static readonly ProfilerMarker Simulation = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Simulation", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Surface = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Surface", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Predict = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Predict", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Project = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Project", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Separate = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Separate", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Contact = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Contact", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Reconstruct = new ProfilerMarker(ProfilerCategory.Render, "Cloth XPBD Reconstruct", MarkerFlags.SampleGPU);
        public static readonly ProfilerMarker Publish = new("Cloth XPBD Record and Submit");
        internal static readonly ProfilerMarker PublishGpu = new(ProfilerCategory.Render, "Cloth XPBD Publish", MarkerFlags.SampleGPU);
    }

    public sealed class ClothPassTimings : IDisposable
    {
        private const double AveragingWindowSeconds = 1.0;
        private const float NanosecondsToMilliseconds = 1e-6f;

        public sealed class PassGroup
        {
            public readonly string DisplayName;
            public readonly PassEntry[] Entries;

            internal PassGroup(string displayName, PassEntry[] entries)
            {
                DisplayName = displayName;
                Entries = entries;
            }
        }

        public sealed class PassEntry
        {
            public readonly string DisplayName;
            public readonly bool IsGroupTotal;
            readonly ProfilerMarker marker;
            readonly ProfilerMarker? gpuMarker;
            internal ProfilerRecorder CpuRecorder;
            internal ProfilerRecorder GpuRecorder;
            internal Timing Cpu;
            internal Timing Gpu;

            public bool DisplayActive => Cpu.DisplayActive || Gpu.DisplayActive;

            internal PassEntry(ProfilerMarker marker, string displayName, bool isGroupTotal = false,
                bool cpuOnly = false, ProfilerMarker? gpu = null)
            {
                this.marker = marker;
                gpuMarker = cpuOnly ? null : gpu ?? marker;
                DisplayName = displayName;
                IsGroupTotal = isGroupTotal;
            }

            internal void Start(bool recordGpu)
            {
                CpuRecorder = ProfilerRecorder.StartNew(marker);
                if (recordGpu && gpuMarker.HasValue)
                    GpuRecorder = ProfilerRecorder.StartNew(gpuMarker.Value, 1,
                        ProfilerRecorderOptions.Default | ProfilerRecorderOptions.GpuRecorder);
            }

            internal void Stop()
            {
                if (CpuRecorder.Valid) CpuRecorder.Dispose();
                if (GpuRecorder.Valid) GpuRecorder.Dispose();
                CpuRecorder = GpuRecorder = default;
            }

            internal void Reset()
            {
                Cpu = Gpu = default;
                if (CpuRecorder.Valid)
                {
                    CpuRecorder.Reset();
                    CpuRecorder.Start();
                }
                if (GpuRecorder.Valid)
                {
                    GpuRecorder.Reset();
                    GpuRecorder.Start();
                }
            }
        }

        internal struct Timing
        {
            private float _last;
            private float _peak;
            private bool _active;
            private int _frames;
            private float _sum;
            private float _max;
            private bool _windowActive;
            private float _displayAverage;
            private float _displayMax;
            public bool DisplayActive { get; private set; }

            public float Value(bool average)
            {
                if (average) return DisplayActive ? _displayAverage : float.NaN;
                return _active ? _last : float.NaN;
            }

            public float Peak(bool average)
            {
                if (average) return DisplayActive ? _displayMax : float.NaN;
                return _active ? _peak : float.NaN;
            }

            public void Record(float ms, bool active, bool display, bool endWindow)
            {
                _last = ms;
                _active = active;
                _peak = Mathf.Max(_peak, ms);
                ++_frames;
                _sum += ms;
                _max = Mathf.Max(_max, ms);
                _windowActive |= active;
                if (display)
                {
                    _displayAverage = _sum / _frames;
                    _displayMax = _max;
                    DisplayActive = _windowActive;
                }
                if (endWindow)
                {
                    _frames = 0;
                    _sum = 0f;
                    _max = 0f;
                    _windowActive = false;
                }
            }
        }

        public readonly PassGroup[] Groups;
        public bool AverageOverOneSecond = true;
        public bool HideInactivePasses;
        public bool SupportsGpuRecorder => SystemInfo.supportsGpuRecorder;

        public float TotalCpuMs => _totalCpu.Value(AverageOverOneSecond);
        public float TotalGpuMs => _totalGpu.Value(AverageOverOneSecond);
        public float TotalGpuPeakMs => _totalGpu.Peak(AverageOverOneSecond);

        private Timing _totalCpu;
        private Timing _totalGpu;
        private readonly PassEntry[] _allEntries;
        private bool _isRecording;
        private bool _disposed;
        private bool _hasCompletedWindow;
        private double _windowStartTime;
        private int _lastSampledFrame = -1;

#if UNITY_EDITOR
        readonly Dictionary<ClothInstanceStats, PassEntry> instances = new();
        public IReadOnlyDictionary<ClothInstanceStats, PassEntry> Instances => instances;

        void Added(ClothInstanceStats item)
        {
            var entry = new PassEntry(item.Marker, item.Garment);
            entry.Start(SupportsGpuRecorder);
            instances.Add(item, entry);
        }

        void Removed(ClothInstanceStats item)
        {
            if (instances.Remove(item, out var entry)) entry.Stop();
        }
#endif

        public ClothPassTimings()
        {
            _allEntries = new[]
            {
                new PassEntry(ClothProfilerSamplers.Skinning, "Skinning", isGroupTotal: true, cpuOnly: true),
                new PassEntry(ClothProfilerSamplers.Simulation, "Simulation", isGroupTotal: true),
                new PassEntry(ClothProfilerSamplers.Surface, "Boundary Refit"),
                new PassEntry(ClothProfilerSamplers.Predict, "Predict"),
                new PassEntry(ClothProfilerSamplers.Project, "Project"),
                new PassEntry(ClothProfilerSamplers.Separate, "Separate"),
                new PassEntry(ClothProfilerSamplers.Contact, "Contact"),
                new PassEntry(ClothProfilerSamplers.Reconstruct, "Reconstruct", isGroupTotal: true),
                new PassEntry(ClothProfilerSamplers.Publish, "Publish", isGroupTotal: true, gpu: ClothProfilerSamplers.PublishGpu)
            };
            Groups = new[] { new PassGroup("XPBD", _allEntries) };
        }

        public void Start(bool trackInstances = false)
        {
            if (_disposed || _isRecording)
                return;

            ResetStats();
            bool recordGpu = SupportsGpuRecorder;
            foreach (var entry in _allEntries) entry.Start(recordGpu);
#if UNITY_EDITOR
            if (trackInstances)
            {
                ClothInstanceStats.Added += Added;
                ClothInstanceStats.Removed += Removed;
                foreach (var item in ClothInstanceStats.Instances) Added(item);
            }
#endif

            _isRecording = true;
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
#if UNITY_EDITOR
            EditorApplication.update += OnEditorUpdate;
            AssemblyReloadEvents.beforeAssemblyReload += Stop;
#endif
        }

        public void Stop()
        {
            if (!_isRecording)
                return;

            _isRecording = false;
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
#if UNITY_EDITOR
            EditorApplication.update -= OnEditorUpdate;
            AssemblyReloadEvents.beforeAssemblyReload -= Stop;
            ClothInstanceStats.Added -= Added;
            ClothInstanceStats.Removed -= Removed;
            foreach (var entry in instances.Values) entry.Stop();
            instances.Clear();
#endif
            foreach (var entry in _allEntries) entry.Stop();
        }

        public void ResetStats()
        {
            _hasCompletedWindow = false;
            _windowStartTime = Time.realtimeSinceStartupAsDouble;
            _lastSampledFrame = -1;
            _totalCpu = default;
            _totalGpu = default;
            foreach (var entry in _allEntries) entry.Reset();
#if UNITY_EDITOR
            foreach (var entry in instances.Values) entry.Reset();
#endif
        }

        public float GetCpuMaxMs(PassEntry entry) => entry.Cpu.Peak(AverageOverOneSecond);
        public float TotalCpuPeakMs => _totalCpu.Peak(AverageOverOneSecond);
        public float GetCpuMs(PassEntry entry) => entry.Cpu.Value(AverageOverOneSecond);
        public float GetGpuMs(PassEntry entry) => entry.Gpu.Value(AverageOverOneSecond);
        public float GetGpuMaxMs(PassEntry entry) => entry.Gpu.Peak(AverageOverOneSecond);

        public void SampleNow()
        {
            if (!_isRecording)
                return;

            if (Application.isPlaying)
            {
                int frame = Time.frameCount;
                if (frame == _lastSampledFrame)
                    return;
                _lastSampledFrame = frame;
            }

            SampleFrame(Time.realtimeSinceStartupAsDouble);
        }

        public void Dispose()
        {
            _disposed = true;
            Stop();
        }

        private void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras)
        {
            if (cameras != null && cameras.Count > 0)
                SampleNow();
        }

#if UNITY_EDITOR
        private void OnEditorUpdate()
        {
            if (GraphicsSettings.currentRenderPipeline == null)
                SampleNow();
        }
#endif

        private static ProfilerRecorderSample ReadSample(ProfilerRecorder recorder)
        {
            return recorder.Valid && recorder.Count > 0 ? recorder.GetSample(0) : default;
        }

        private void SampleFrame(double now)
        {
            bool endWindow = now - _windowStartTime >= AveragingWindowSeconds;
            bool display = !_hasCompletedWindow || endWindow;
            float frameCpu = 0f;
            float frameGpu = 0f;
            bool cpuActive = false;
            bool gpuActive = false;

            foreach (var entry in _allEntries)
            {
                var cpu = ReadSample(entry.CpuRecorder);
                var gpu = ReadSample(entry.GpuRecorder);
                float cpuMs = cpu.Value * NanosecondsToMilliseconds;
                float gpuMs = gpu.Value * NanosecondsToMilliseconds;
                entry.Cpu.Record(cpuMs, cpu.Count > 0, display, endWindow);
                entry.Gpu.Record(gpuMs, gpu.Count > 0, display, endWindow);

                if (!entry.IsGroupTotal) continue;
                frameCpu += cpuMs;
                frameGpu += gpuMs;
                cpuActive |= cpu.Count > 0;
                gpuActive |= gpu.Count > 0;
            }

#if UNITY_EDITOR
            foreach (var pair in instances)
            {
                var entry = pair.Value;
                if (pair.Key.Retained)
                {
                    entry.Cpu = entry.Gpu = default;
                    continue;
                }
                var cpu = ReadSample(entry.CpuRecorder);
                var gpu = ReadSample(entry.GpuRecorder);
                entry.Cpu.Record(cpu.Value * NanosecondsToMilliseconds, cpu.Count > 0, display, endWindow);
                entry.Gpu.Record(gpu.Value * NanosecondsToMilliseconds, gpu.Count > 0, display, endWindow);
            }
#endif
            _totalCpu.Record(frameCpu, cpuActive, display, endWindow);
            _totalGpu.Record(frameGpu, gpuActive, display, endWindow);
            if (endWindow)
            {
                _hasCompletedWindow = true;
                _windowStartTime = now;
            }
        }
    }
}
