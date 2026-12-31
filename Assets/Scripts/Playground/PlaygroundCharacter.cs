using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

namespace Illusion.Cloth.Playground
{
    /// <summary>Plays the mannequin on the playground clock and samples the skirt and body it drives.</summary>
    sealed class PlaygroundCharacter : IDisposable
    {
        const float BlendTime = .35f;

        readonly SkinnedMeshRenderer body;
        readonly Transform pelvis;
        readonly Matrix4x4 bind;
        readonly Mesh baked = new();
        readonly List<Vector3> points = new();
        readonly AnimationClip[] clips;
        readonly PlayableGraph graph;
        readonly AnimationMixerPlayable mixer;

        public int Motion { get; private set; }
        public Vector3[] Rest { get; }
        public int[] BodyTriangles { get; }
        public int BodyVertexCount { get; }

        /// <param name="rest">Skirt positions in world space, worn on the current bind pose.</param>
        public PlaygroundCharacter(Animator animator, SkinnedMeshRenderer body, Transform pelvis,
            AnimationClip[] clips, Vector3[] rest)
        {
            this.body = body;
            this.pelvis = pelvis;
            this.clips = clips;
            Rest = rest;
            bind = pelvis.worldToLocalMatrix;
            BodyTriangles = body.sharedMesh.triangles;
            BodyVertexCount = body.sharedMesh.vertexCount;

            graph = PlayableGraph.Create("Playground Character");
            graph.SetTimeUpdateMode(DirectorUpdateMode.Manual);
            mixer = AnimationMixerPlayable.Create(graph, clips.Length);
            for (int i = 0; i < clips.Length; i++)
                graph.Connect(AnimationClipPlayable.Create(graph, clips[i]), 0, mixer, i);
            AnimationPlayableOutput.Create(graph, "Pose", animator).SetSourcePlayable(mixer);
            graph.Play();
            Restart(0);
        }

        public void Restart(int motion)
        {
            Motion = motion;
            for (int i = 0; i < clips.Length; i++)
            {
                mixer.GetInput(i).SetTime(0);
                mixer.SetInputWeight(i, i == motion ? 1 : 0);
            }
            graph.Evaluate(0);
        }

        public void Play(int motion)
        {
            Motion = motion;
            mixer.GetInput(motion).SetTime(0);
        }

        public void Advance(float dt)
        {
            for (int i = 0; i < clips.Length; i++)
                mixer.SetInputWeight(i, Mathf.MoveTowards(mixer.GetInputWeight(i), i == Motion ? 1 : 0, dt / BlendTime));
            graph.Evaluate(dt);
        }

        public void Sample(Vector3[] skirt, Vector3[] bodyPoints)
        {
            Rest.CopyTo(skirt, 0);
            XpbdPlayback.TransformSamples(skirt, pelvis.localToWorldMatrix * bind);
            SampleBody(bodyPoints);
        }

        void SampleBody(Vector3[] world)
        {
            body.BakeMesh(baked, true);
            baked.GetVertices(points);
            points.CopyTo(world);
            XpbdPlayback.TransformSamples(world.AsSpan(0, points.Count), body.transform.localToWorldMatrix);
        }

        public void Dispose()
        {
            graph.Destroy();
            ClothPlaygroundPresets.SafeDestroy(baked);
        }
    }
}
