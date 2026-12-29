using System;
using UnityEngine;

namespace Illusion.Cloth.Verification
{
    public struct CoreCapsuleData
    {
        public Vector3 A;
        public float RadiusA;
        public Vector3 B;
        public float RadiusB;
    }

    public sealed class CapsuleSurface
    {
        const int Sides = 32;
        const int CapSteps = 8;
        const int BodySteps = 8;
        const int Rings = 2 * CapSteps + BodySteps - 1;
        const int Stride = Rings * Sides + 2;

        public readonly Vector3[] Vertices;
        public readonly int[] Triangles;

        readonly Vector3[] radial = new Vector3[Sides];

        public CapsuleSurface(int count)
        {
            Vertices = new Vector3[count * Stride];
            Triangles = new int[count * Rings * Sides * 6];
            int index = 0;
            for (int c = 0; c < count; c++)
            {
                int start = c * Stride;
                for (int side = 0; side < Sides; side++)
                {
                    int a = start + 1 + side;
                    int b = start + 1 + (side + 1) % Sides;
                    Face(start, b, a);
                    for (int ring = 1; ring < Rings; ring++)
                    {
                        Face(a, b, a + Sides);
                        Face(b, b + Sides, a + Sides);
                        a += Sides;
                        b += Sides;
                    }
                    Face(a, b, start + Stride - 1);
                }
            }

            void Face(int a, int b, int c)
            {
                Triangles[index++] = a;
                Triangles[index++] = b;
                Triangles[index++] = c;
            }
        }

        public void Update(CoreCapsuleData[] capsules)
        {
            if (capsules.Length != Vertices.Length / Stride)
                throw new ArgumentException("Capsule count must match the surface topology.", nameof(capsules));

            int index = 0;
            foreach (var cap in capsules)
            {
                Vector3 delta = cap.B - cap.A;
                bool sphere = delta.sqrMagnitude <= 1e-10f;
                Vector3 axis = sphere ? Vector3.up : delta.normalized;
                Vector3 reference = Mathf.Abs(axis.x) < .99f ? Vector3.right : Vector3.up;
                Vector3 y = Vector3.Cross(axis, reference).normalized;
                Vector3 x = Vector3.Cross(y, axis);
                for (int i = 0; i < Sides; i++)
                {
                    float angle = i * (2f * Mathf.PI / Sides);
                    radial[i] = x * Mathf.Cos(angle) + y * Mathf.Sin(angle);
                }

                Vertices[index++] = cap.A - axis * cap.RadiusA;
                for (int ring = 1; ring <= Rings; ring++)
                {
                    Vector3 center;
                    float radius;
                    if (!sphere && ring >= CapSteps && ring <= CapSteps + BodySteps)
                    {
                        float t = (ring - CapSteps) / (float)BodySteps;
                        center = Vector3.Lerp(cap.A, cap.B, t);
                        radius = Mathf.Lerp(cap.RadiusA, cap.RadiusB, t);
                    }
                    else
                    {
                        bool end = !sphere && ring > CapSteps + BodySteps;
                        float latitude = sphere ? ring / (Rings + 1f) - .5f
                            : (ring - CapSteps - (end ? BodySteps : 0)) / (2f * CapSteps);
                        float r = end ? cap.RadiusB : cap.RadiusA;
                        center = (end ? cap.B : cap.A) + axis * (r * Mathf.Sin(latitude * Mathf.PI));
                        radius = r * Mathf.Cos(latitude * Mathf.PI);
                    }
                    for (int i = 0; i < Sides; i++)
                        Vertices[index++] = center + radial[i] * radius;
                }
                Vertices[index++] = sphere ? cap.A + axis * cap.RadiusA : cap.B + axis * cap.RadiusB;
            }
        }
    }
}
