using System;
using UnityEngine;

namespace Illusion.Cloth.Painter
{
    /// <summary>The garment that a <see cref="ClothPainter"/> edits. Closing the painter disposes it and drops an unsaved preview.</summary>
    public interface IClothPaintTarget : IDisposable
    {
        /// <summary>False once the garment is gone, which closes the painter.</summary>
        bool Active { get; }

        string Wearer { get; }
        string Garment { get; }

        Mesh Mesh { get; }

        /// <summary>One position per source vertex, in the pose shown for painting.</summary>
        Vector3[] Positions { get; }

        ClothProfile Original { get; }

        /// <summary>Asks for confirmation before <see cref="Save"/> replaces an existing profile.</summary>
        bool HasSaved { get; }

        void Preview(ClothProfile profile);

        void Save(ClothProfile profile, bool replaceConfirmed);

        /// <summary>Applies a requested profile once it is fitted. Returns true when nothing is pending.</summary>
        bool TryComplete();
    }
}
