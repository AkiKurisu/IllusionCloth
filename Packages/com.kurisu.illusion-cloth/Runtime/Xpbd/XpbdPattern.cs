using UnityEngine;

namespace Illusion.Cloth
{
    public sealed class XpbdPattern
    {
        public struct Link
        {
            public int A, B;
            public float Length, Response;
        }

        // Two triangles sharing the edge from A to B. C completes the triangle wound along that edge and D the other.
        internal struct Fold
        {
            public int A, B, C, D;
            public int Link;
            public float Response;
        }

        public struct Particle
        {
            public Vector3 Rest;
            public int Source;
            public float Freedom, Radius, Decay, Friction, Gap;
        }

        public readonly Particle[] Particles;
        public readonly Link[] Links;
        public readonly int[] BodyFaces, Faces;
        public readonly float[] Weights, Gaps;
        public readonly Vector3[] Rest;
        public readonly float Spacing;
        internal readonly int[] SurfaceRoots;
        internal int[] Islands, Weld;
        internal Fold[] Folds = System.Array.Empty<Fold>();
        internal Vector2Int[] Stitches = System.Array.Empty<Vector2Int>();

        public XpbdPattern(int vertices, int particles, int links, int[] bodyFaces, int[] faces, float spacing)
            : this(new int[vertices], particles, links, bodyFaces, faces, spacing)
        {
            for (int i = 0; i < vertices; ++i) SurfaceRoots[i] = i;
        }

        internal XpbdPattern(int[] surfaceRoots, int particles, int links, int[] bodyFaces, int[] faces, float spacing)
        {
            SurfaceRoots = surfaceRoots;
            int vertices = surfaceRoots.Length;
            Particles = new Particle[particles];
            Links = new Link[links];
            BodyFaces = bodyFaces;
            Faces = faces;
            Rest = new Vector3[vertices];
            Weights = new float[vertices];
            Gaps = new float[vertices];
            Spacing = spacing;
        }
    }
}
