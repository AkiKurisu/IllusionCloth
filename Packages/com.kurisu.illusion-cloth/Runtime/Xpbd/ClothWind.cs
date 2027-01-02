using System;
using UnityEngine;

namespace Illusion.Cloth
{
    public readonly struct ClothWind : IEquatable<ClothWind>
    {
        /// <summary>World-space push of the steady wind, in metres per second squared.</summary>
        public readonly Vector3 Acceleration;

        /// <summary>How far the strength swings around the steady wind, from 0 to 1.</summary>
        public readonly float Gust;

        /// <summary>Strength of the crosswise ripples relative to the steady wind.</summary>
        public readonly float Flutter;

        public ClothWind(Vector3 acceleration, float gust = .5f, float flutter = .6f)
        {
            Acceleration = acceleration;
            Gust = gust;
            Flutter = flutter;
        }

        public bool Equals(ClothWind other) =>
            Acceleration == other.Acceleration && Gust == other.Gust && Flutter == other.Flutter;

        public override bool Equals(object obj) => obj is ClothWind other && Equals(other);

        public override int GetHashCode() => HashCode.Combine(Acceleration, Gust, Flutter);
    }
}
