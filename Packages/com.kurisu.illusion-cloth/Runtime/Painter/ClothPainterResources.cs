using Ceres.DataDriven;
using UnityEngine;
using UnityEngine.UIElements;

namespace Illusion.Cloth.Painter
{
    public sealed class ClothPainterResources : ScriptableObject
    {
        public StyleSheet theme;
        public VisualTreeAsset layout;
        public Shader map;
        public DataTable[] texts;
    }
}
