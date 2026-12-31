using System;
using System.Collections.Generic;
using Illusion.Cloth.Verification;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Cloth.Playground
{
    sealed class PlaygroundSimulation : IDisposable
    {
        readonly PlaygroundPresetRig rig;
        readonly XpbdPattern pattern;
        readonly XpbdPublisher publisher;
        readonly Vector3[] skin, body;
        readonly CoreCapsuleData[] capsules;
        readonly CapsuleSurface surface;
        readonly List<ClothPin> pins = new();
        readonly XpbdPlayback playback;

        public int Steps => playback.Steps;
        public int Count => pattern.Particles.Length;

        public PlaygroundSimulation(PlaygroundPresetRig rig, ComputeShader solver, ComputeShader publish,
            ClothProfile profile, bool reduced, bool separate, XpbdSchedule schedule,
            float angle)
        {
            this.rig = rig;
            skin = rig.Character?.Rest.Clone() as Vector3[] ?? rig.ClothMesh.vertices;
            int[] triangles;
            int n;
            if (rig.Character != null)
            {
                triangles = rig.Character.BodyTriangles;
                n = rig.Character.BodyVertexCount;
            }
            else if (rig.DraggableSphere || rig.LeftThighVisual)
            {
                capsules = new CoreCapsuleData[rig.StaticCapsules.Length + 1];
                rig.StaticCapsules.CopyTo(capsules, 0);
                surface = new CapsuleSurface(capsules.Length);
                triangles = surface.Triangles;
                n = surface.Vertices.Length;
            }
            else
            {
                triangles = Array.Empty<int>();
                n = 0;
            }

            body = new Vector3[n + 4];
            body[n] = new Vector3(-6, 0, -6);
            body[n + 1] = new Vector3(-6, 0, 6);
            body[n + 2] = new Vector3(6, 0, 6);
            body[n + 3] = new Vector3(6, 0, -6);
            int[] faces = new int[triangles.Length + 6];
            triangles.CopyTo(faces, 0);
            new[] { n, n + 1, n + 2, n, n + 2, n + 3 }.CopyTo(faces, triangles.Length);

            float spacing = rig.Id == PlaygroundPresetId.Fold ? .022f : .012f;
            int budget = reduced ? Mathf.Min(450, skin.Length / 2) : skin.Length;
            try
            {
#if UNITY_EDITOR
                long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                using (ClothProfilerSamplers.Fit.Auto())
                    pattern = XpbdFitter.Fit(rig.ClothMesh, skin, profile, faces, budget, separate ? spacing : 0);
#if UNITY_EDITOR
                long fitted = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                SampleBody(angle);
                playback = new XpbdPlayback(solver, pattern, body, Physics.gravity, schedule);
                publisher = new XpbdPublisher(publish, rig.ClothMesh, playback.World, Count);
#if UNITY_EDITOR
                var stats = playback.Statistics;
                stats.Garment = rig.Title;
                stats.FitSource = ClothFitSource.Build;
                stats.FitMilliseconds = (fitted - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                stats.ReadyMilliseconds = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
#endif
                playback.Reset(skin, body);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        void SampleBody(float angle)
        {
            if (rig.Character != null) rig.Character.Sample(skin, body);
            else if (surface != null)
            {
                Vector3 a, b;
                float r;
                if (rig.DraggableSphere)
                {
                    a = b = rig.DraggableSphere.position;
                    r = rig.SphereRadius;
                }
                else
                {
                    a = rig.LeftHipPivot;
                    b = a + Quaternion.Euler(-angle, 0, 0) * Vector3.down * rig.ThighLength;
                    r = rig.LegRadius;
                    ClothPlaygroundPresets.PositionCapsuleVisual(rig.LeftThighVisual, a, b, r);
                }
                capsules[^1] = new CoreCapsuleData { A = a, B = b, RadiusA = r, RadiusB = r };
                surface.Update(capsules);
                surface.Vertices.CopyTo(body, 0);
            }
        }

        public void Reset()
        {
            playback.SetPins(default);
            rig.Character?.Restart(rig.Character.Motion);
            SampleBody(0);
            playback.SetAcceleration(Physics.gravity);
            playback.Reset(skin, body);
        }

        public void Advance(float dt, float angle, Vector3 wind)
        {
            using (ClothProfilerSamplers.Skinning.Auto())
            {
                rig.Character?.Advance(dt);
                SampleBody(angle);
            }
            playback.SetAcceleration(Physics.gravity + wind);
            playback.Advance(skin, body, dt);
        }

        public void Publish(ScriptableRenderContext context)
        {
            var renderer = rig.ClothRenderer;
            var root = renderer.rootBone;
            publisher.Publish(context, renderer, Matrix4x4.TRS(root.position, root.rotation, Vector3.one).inverse);
        }

        /// <summary>Finds the source vertex to hold for a grab along a ray, or -1.</summary>
        public int Pick(Ray ray, out Vector3 point)
        {
            var positions = new Vector3[Count];
            playback.World.GetData(positions, 0, 0, Count);
            int pick = -1;
            point = default;
            float best = float.PositiveInfinity;
            for (int i = 0; i < Count; ++i)
            {
                if (!CanPin(pattern.Particles[i].Source)) continue;
                float depth = Vector3.Dot(positions[i] - ray.origin, ray.direction);
                float distance = Vector3.Distance(ray.GetPoint(depth), positions[i]);
                float score = distance + .06f * depth;
                if (depth <= 0 || distance > .06f || score >= best) continue;
                pick = pattern.Particles[i].Source;
                point = positions[i];
                best = score;
            }
            return pick;
        }

        public bool CanPin(int vertex) => playback.CanPin(vertex);

        public void SetPins(Dictionary<int, Transform> markers)
        {
            pins.Clear();
            foreach (var (vertex, marker) in markers) pins.Add(new ClothPin(vertex, marker.position));
            playback.SetPins(pins.ToArray());
        }

        public void Dispose()
        {
            publisher?.Dispose();
            playback?.Dispose();
        }
    }
}
