using System;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [DisallowMultipleComponent]
    public sealed class TerrainUpland : MonoBehaviour
    {
        public enum SkeletonType { Disc, Ridge }

        public SkeletonType skeleton;
        public Vector2 ridgeEnd = new(80f, 60f);
        [Min(1f)] public float radius = 125f;
        [Min(0f)] public float height = 120f;
        [Min(0f)] public float weight = 3f;
        [Min(0f)] public float roughness = 1f;
        public float seed = 7f;

        public Vector3 EndPosition => skeleton == SkeletonType.Ridge
            ? transform.TransformPoint(new Vector3(ridgeEnd.x, 0f, ridgeEnd.y))
            : transform.position;

        internal readonly struct Shape : IEquatable<Shape>
        {
            public readonly Vector2 Start;
            public readonly Vector2 End;
            public readonly float Radius;
            public readonly float Height;
            public readonly float Weight;
            public readonly float Roughness;
            public readonly float Seed;

            public Shape(Transform space, TerrainUpland feature)
            {
                Start = TerrainRiver.XZ(space.InverseTransformPoint(feature.transform.position));
                End = TerrainRiver.XZ(space.InverseTransformPoint(feature.EndPosition));
                Radius = Mathf.Max(1f, feature.radius);
                Height = Mathf.Max(0f, feature.height);
                Weight = Mathf.Max(0f, feature.weight);
                Roughness = Mathf.Max(0f, feature.roughness);
                Seed = feature.seed;
            }

            public bool Equals(Shape other) =>
                (Start, End, Radius, Height, Weight, Roughness, Seed)
                    .Equals((other.Start, other.End, other.Radius, other.Height, other.Weight, other.Roughness, other.Seed));

            public override bool Equals(object obj) => obj is Shape other && Equals(other);
            public override int GetHashCode() => (Start, End, Radius, Height, Weight, Roughness, Seed).GetHashCode();

            public Rect Extent
            {
                get
                {
                    Vector2 padding = Vector2.one * Radius;
                    Vector2 min = Vector2.Min(Start, End) - padding;
                    Vector2 max = Vector2.Max(Start, End) + padding;
                    return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
                }
            }
        }
    }
}
