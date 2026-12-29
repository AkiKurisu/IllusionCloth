using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using UnityEngine;

namespace Illusion.Cloth
{
    public sealed class ClothProfile
    {
        public readonly struct Vertex
        {
            public readonly float Freedom, Friction, Decay, Gap;

            public Vertex(float freedom, float friction = .46f, float decay = 4f, float gap = .004f)
            {
                Freedom = freedom;
                Friction = friction;
                Decay = decay;
                Gap = gap;
            }
        }

        readonly Vertex[] vertices;

        internal ReadOnlySpan<Vertex> Vertices => vertices;
        public int VertexCount => vertices.Length;
        public Vertex this[int index] => vertices[index];
        public string Topology { get; }
        public float StretchResponse { get; }
        public float BendResponse { get; }

        public ClothProfile(Mesh source, Vertex[] vertices, float stretchResponse = 1f, float bendResponse = .125f)
        {
            if (vertices.Length != source.vertexCount)
                throw new ArgumentException("Expected one cloth sample per source vertex.", nameof(vertices));
            if (!(stretchResponse > 0 && stretchResponse <= 1))
                throw new ArgumentOutOfRangeException(nameof(stretchResponse));
            if (!(bendResponse >= 0 && bendResponse <= 1))
                throw new ArgumentOutOfRangeException(nameof(bendResponse));

            for (int i = 0; i < vertices.Length; ++i)
            {
                var v = vertices[i];
                if (!(v.Freedom >= 0 && v.Freedom <= 1) ||
                    !float.IsFinite(v.Friction) || v.Friction < 0 ||
                    !float.IsFinite(v.Decay) || v.Decay < 0 ||
                    !(v.Gap >= 0 && v.Gap < .035f))
                    throw new ArgumentException($"Invalid cloth sample at vertex {i}.", nameof(vertices));
            }

            this.vertices = (Vertex[])vertices.Clone();
            Topology = Fingerprint(source.triangles);
            StretchResponse = stretchResponse;
            BendResponse = bendResponse;
        }

        public bool Matches(int vertexCount, int[] triangles) =>
            vertexCount == VertexCount && Fingerprint(triangles) == Topology;

        static string Fingerprint(int[] triangles)
        {
            var bytes = new byte[triangles.Length * sizeof(int)];
            if (BitConverter.IsLittleEndian)
                Buffer.BlockCopy(triangles, 0, bytes, 0, bytes.Length);
            else
                for (int i = 0; i < triangles.Length; ++i)
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * sizeof(int)), triangles[i]);
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant();
        }
    }
}
