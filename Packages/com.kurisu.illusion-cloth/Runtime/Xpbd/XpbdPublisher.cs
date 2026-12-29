using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Illusion.Cloth
{
    public sealed class XpbdPublisher : IDisposable
    {
        readonly ComputeShader shader;
        readonly int kernel, particleCount, vertexCount, memberStart;
        readonly XpbdTopology graph;
        bool disposed;
        readonly GraphicsBuffer world, offsets, corners, uv;
        CommandBuffer commands;
#if UNITY_EDITOR
        readonly ClothInstanceStats statistics;
        readonly long bufferBytes;
#endif

        public XpbdPublisher(ComputeShader template, Mesh mesh, GraphicsBuffer world, int particleCount,
            XpbdFit fit = null)
        {
            shader = template;
            kernel = shader.FindKernel("Publish");
            this.world = world;
            this.particleCount = particleCount;
            vertexCount = mesh.vertexCount;

            var texcoords = mesh.uv;
            if (texcoords.Length == 0) texcoords = new Vector2[vertexCount];
            graph = fit?.Graph;
            graph?.Retain();
            try
            {
                if (fit == null)
                {
                    XpbdTopology.BuildCorners(vertexCount, mesh.triangles, out var starts, out var pairs);
                    offsets = new GraphicsBuffer(GraphicsBuffer.Target.Structured, starts.Length, 4);
                    offsets.SetData(starts);
                    corners = new GraphicsBuffer(GraphicsBuffer.Target.Structured, pairs.Length, 8);
                    corners.SetData(pairs);
                }
                else
                {
                    memberStart = particleCount - fit.ParticleCount;
                    offsets = graph.Upload(fit.CornerOffsets);
                    corners = graph.Upload(fit.Corners);
                }
                uv = new GraphicsBuffer(GraphicsBuffer.Target.Structured, vertexCount, 8);
                uv.SetData(texcoords);
#if UNITY_EDITOR
                bufferBytes = (long)uv.count * uv.stride;
                if (graph == null) bufferBytes += (long)offsets.count * offsets.stride + (long)corners.count * corners.stride;
                statistics = ClothInstanceStats.Attach(world, bufferBytes);
#endif
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public void Publish(ScriptableRenderContext context, SkinnedMeshRenderer target, Matrix4x4 worldToBuffer)
        {
            using var measure = ClothProfilerSamplers.Publish.Auto();
            using var vertices = target.GetVertexBuffer();
            if (vertices == null) return;

            commands ??= new CommandBuffer { name = "Cloth.XpbdPublish" };
            commands.Clear();
            Record(commands, vertices, worldToBuffer);
            context.ExecuteCommandBuffer(commands);
        }

        public void Record(CommandBuffer commands, GraphicsBuffer vertices, Matrix4x4 worldToBuffer)
        {
            commands.SetComputeIntParam(shader, "_ParticleCount", particleCount);
            commands.SetComputeIntParam(shader, "_VertexCount", vertexCount);
            commands.SetComputeIntParam(shader, "_MemberStart", memberStart);
            commands.SetComputeMatrixParam(shader, "_WorldToBuffer", worldToBuffer);
            commands.SetComputeBufferParam(shader, kernel, "_World", world);
            commands.SetComputeBufferParam(shader, kernel, "_Offsets", offsets);
            commands.SetComputeBufferParam(shader, kernel, "_Corners", corners);
            commands.SetComputeBufferParam(shader, kernel, "_UV", uv);
            commands.SetComputeBufferParam(shader, kernel, "_Vertices", vertices);
            commands.BeginSample(ClothProfilerSamplers.PublishGpu);
            commands.DispatchCompute(shader, kernel, (vertexCount + 63) / 64, 1, 1);
            commands.EndSample(ClothProfilerSamplers.PublishGpu);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
#if UNITY_EDITOR
            statistics?.Detach(bufferBytes);
#endif
            commands?.Dispose();
            uv?.Dispose();
            if (graph != null) graph.Release();
            else
            {
                corners?.Dispose();
                offsets?.Dispose();
            }
        }
    }
}
