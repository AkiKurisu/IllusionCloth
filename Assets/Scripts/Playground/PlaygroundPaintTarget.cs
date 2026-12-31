using System;
using Illusion.Cloth.Painter;
using UnityEngine;

namespace Illusion.Cloth.Playground
{
    /// <summary>Previews painted weights on the running scene. Saved weights last until the scene changes.</summary>
    sealed class PlaygroundPaintTarget : IClothPaintTarget
    {
        readonly ClothPlaygroundController playground;

        public PlaygroundPaintTarget(ClothPlaygroundController playground, string garment, Mesh mesh, Vector3[] positions)
        {
            this.playground = playground;
            Garment = garment;
            Mesh = mesh;
            Positions = positions;
            Original = playground.Profile;
        }

        public bool Active { get; private set; } = true;
        public string Wearer => "";
        public string Garment { get; }
        public Mesh Mesh { get; }
        public Vector3[] Positions { get; }
        public ClothProfile Original { get; private set; }
        public bool HasSaved => false;

        public void Preview(ClothProfile profile) => playground.Profile = profile;

        public void Save(ClothProfile profile, bool replaceConfirmed) => playground.Profile = Original = profile;

        public bool TryComplete() => true;

        public void Dispose()
        {
            if (!Active) return;
            Active = false;
            playground.Profile = Original;
        }
    }
}
