using System.Collections.Generic;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [DisallowMultipleComponent]
    public sealed class TerrainRiver : MonoBehaviour
    {
        [Min(2f)] public float width = 18f;
        [Min(0.1f)] public float depth = 3.5f;
        [Min(0.1f)] public float bankHeight = 4.5f;
        [Range(1.2f, 3.5f)] public float bankReach = 1.76f;
        [Range(0f, 0.35f)] public float widthVariation = 0.14f;

        internal readonly struct Shape
        {
            public readonly float Width;
            public readonly float Depth;
            public readonly float BankHeight;
            public readonly float BankReach;
            public readonly float WidthVariation;
            public float SearchRadius => Width * (1f + WidthVariation) * BankReach;

            public Shape(TerrainRiver river)
            {
                Width = Mathf.Max(2f, river.width);
                Depth = Mathf.Max(0.1f, river.depth);
                BankHeight = Mathf.Max(0.1f, river.bankHeight);
                BankReach = Mathf.Clamp(river.bankReach, 1.2f, 3.5f);
                WidthVariation = Mathf.Clamp(river.widthVariation, 0f, 0.35f);
            }

            public bool Equals(Shape other) => (Width, Depth, BankHeight, BankReach, WidthVariation)
                .Equals((other.Width, other.Depth, other.BankHeight, other.BankReach, other.WidthVariation));
        }

        public void ReadControlPoints(Transform terrainSpace, List<Vector3> points)
        {
            points.Clear();
            foreach (Transform child in transform)
            {
                if (!child.gameObject.activeInHierarchy)
                    continue;
                Vector3 position = terrainSpace.InverseTransformPoint(child.position);
                if (points.Count > 0 && XZ(points[points.Count - 1]) == XZ(position))
                    points[points.Count - 1] = position;
                else
                    points.Add(position);
            }
        }

        // Sample a spline between the ordered control points. Each segment keeps
        // the elevation between its endpoint elevations.
        public static void SampleSpine(IReadOnlyList<Vector3> points, List<Vector3> spine)
        {
            spine.Clear();
            for (int i = 0; i + 1 < points.Count; i++)
            {
                Vector3 a = points[i];
                Vector3 b = points[i + 1];
                Vector2 start = XZ(a);
                Vector2 end = XZ(b);
                Vector2 delta = end - start;
                float length = delta.magnitude;
                if (length < 0.001f)
                    continue;

                Vector2 before = XZ(points[Mathf.Max(0, i - 1)]);
                Vector2 after = XZ(points[Mathf.Min(points.Count - 1, i + 2)]);
                Vector2 tangentA = (end - before).normalized * length;
                Vector2 tangentB = (after - start).normalized * length;
                int subdivisions = Mathf.Clamp(Mathf.CeilToInt(length / 5f), 2, 256);
                for (int step = 0; step < subdivisions; step++)
                {
                    float t = (float)step / subdivisions;
                    float smooth = t * t * (3f - 2f * t);
                    Vector2 p = start + delta * smooth
                        + tangentA * (t * (1f - t) * (1f - t))
                        - tangentB * (t * t * (1f - t));
                    spine.Add(new Vector3(p.x, Mathf.Lerp(a.y, b.y, t), p.y));
                }
            }
            if (spine.Count > 0)
                spine.Add(points[points.Count - 1]);
        }

        internal static Vector2 XZ(Vector3 point) => new(point.x, point.z);
    }
}
