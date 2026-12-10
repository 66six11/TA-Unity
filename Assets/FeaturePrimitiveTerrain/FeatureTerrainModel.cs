using System;
using System.Collections.Generic;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    public enum TerrainStage { Base, Blend, Replace }

    // Each node returns one height f and one influence alpha on the XZ plane.
    public sealed class FeatureTerrainModel
    {
        public const float MinX = -380f;
        public const float MaxX = 380f;
        public const float MinZ = -340f;
        public const float MaxZ = 640f;

        public readonly struct Sample
        {
            public readonly float Height;
            public readonly float Weight;

            public Sample(float height, float weight)
            {
                Height = height;
                Weight = weight;
            }
        }

        public readonly struct FieldPreview
        {
            public readonly Rect Extent;
            public readonly Func<Vector2, Sample> Evaluate;

            internal FieldPreview(Rect extent, Func<Vector2, Sample> evaluate)
            {
                Extent = extent;
                Evaluate = evaluate;
            }
        }

        public static FieldPreview PreviewPlain(Vector4 settings) =>
            new(Rect.MinMaxRect(MinX, MinZ, MaxX, MaxZ), new Plain(settings).Evaluate);

        public static FieldPreview PreviewUpland(Transform space, TerrainUpland upland)
        {
            var shape = new TerrainUpland.Shape(space, upland);
            return new FieldPreview(shape.Extent, new Upland(shape).Evaluate);
        }

        public static FieldPreview PreviewRiver(TerrainRiver settings, List<Vector3> spine)
        {
            if (spine.Count < 2)
                return default;
            var shape = new TerrainRiver.Shape(settings);
            Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
            Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
            foreach (Vector3 point in spine)
            {
                Vector2 p = TerrainRiver.XZ(point);
                min = Vector2.Min(min, p);
                max = Vector2.Max(max, p);
            }
            Vector2 padding = Vector2.one * shape.SearchRadius;
            min = Vector2.Max(min - padding, new Vector2(MinX, MinZ));
            max = Vector2.Min(max + padding, new Vector2(MaxX, MaxZ));
            if (max.x <= min.x || max.y <= min.y)
                return default;
            return new FieldPreview(Rect.MinMaxRect(min.x, min.y, max.x, max.y), new River(spine, shape).Evaluate);
        }

        private abstract class Node
        {
            public abstract Sample Evaluate(Vector2 point);
        }

        private sealed class Plain : Node
        {
            private readonly Vector4 settings;

            public Plain(Vector4 settings) => this.settings = settings;

            public override Sample Evaluate(Vector2 point)
            {
                float height = settings.x + settings.y * point.y
                    + settings.z * Mathf.PerlinNoise(point.x * 0.007f + 28f, point.y * 0.008f + 12f)
                    + settings.w * Mathf.PerlinNoise(point.x * 0.035f + 4f, point.y * 0.035f + 66f);
                return new Sample(height, 1f);
            }
        }

        // A disc has a point skeleton. A ridge uses the same profile around a segment.
        private sealed class Upland : Node
        {
            private readonly Vector2 start;
            private readonly Vector2 end;
            private readonly float radius;
            private readonly float height;
            private readonly float weight;
            private readonly float seed;
            private readonly float roughness;
            private readonly float spanLengthSquared;
            private readonly float radiusSquared;
            private readonly Vector2 span;

            public Upland(TerrainUpland.Shape shape)
            {
                start = shape.Start;
                span = shape.End - start;
                spanLengthSquared = span.sqrMagnitude;
                radius = shape.Radius;
                radiusSquared = radius * radius;
                height = shape.Height;
                weight = shape.Weight;
                roughness = shape.Roughness;
                seed = shape.Seed;
            }

            public override Sample Evaluate(Vector2 point)
            {
                float t = spanLengthSquared > 0f
                    ? Mathf.Clamp01(Vector2.Dot(point - start, span) / spanLengthSquared)
                    : 0f;
                float distanceSquared = (point - (start + t * span)).sqrMagnitude;
                if (distanceSquared >= radiusSquared)
                    return default;

                float distance = Mathf.Sqrt(distanceSquared);
                float profile = Mathf.Pow(1f - distance / radius, 0.82f);
                float x = point.x - start.x + 500f;
                float z = point.y - start.y + 500f;
                float folds = 1f - Mathf.Abs(2f * Mathf.PerlinNoise(x * 0.032f + seed, z * 0.027f) - 1f);
                float detail = Mathf.PerlinNoise(x * 0.088f, z * 0.076f + seed) - 0.5f;
                return new Sample(34f + profile * (height + roughness * (38f * (folds - 0.65f) + 10f * detail)),
                    weight * Falloff(distance / radius));
            }
        }

        private sealed class Blend : Node
        {
            private readonly Node[] children;

            public Blend(params Node[] children) => this.children = children;

            public override Sample Evaluate(Vector2 point)
            {
                float weightedHeight = 0f;
                float weight = 0f;
                foreach (Node child in children)
                {
                    Sample sample = child.Evaluate(point);
                    weightedHeight += sample.Height * sample.Weight;
                    weight += sample.Weight;
                }
                return weight > 0f ? new Sample(weightedHeight / weight, weight) : default;
            }
        }

        private sealed class Image : Node
        {
            private readonly TerrainImageFeature.Shape shape;

            public Image(TerrainImageFeature.Shape shape) => this.shape = shape;

            public override Sample Evaluate(Vector2 point) => shape.Evaluate(point);
        }

        private sealed class Replace : Node
        {
            private readonly Node ground;
            private readonly Node feature;

            public Replace(Node ground, Node feature)
            {
                this.ground = ground;
                this.feature = feature;
            }

            public override Sample Evaluate(Vector2 point)
            {
                Sample a = ground.Evaluate(point);
                Sample b = feature.Evaluate(point);
                return new Sample(Mathf.Lerp(a.Height, b.Height, b.Weight), a.Weight);
            }
        }

        private sealed class River : Node
        {
            private const float Core = 1.04f;
            private const float BinSize = 8f;
            private static readonly int BinCount = Mathf.CeilToInt((MaxZ - MinZ) / BinSize);
            private readonly Vector3[] spine;
            private readonly TerrainRiver.Shape shape;
            private readonly float searchRadius;
            private readonly List<int>[] segmentsByZ = new List<int>[BinCount];
            private readonly Vector2[] xBoundsByZ = new Vector2[BinCount];

            public int Rows => spine.Length;

            public River(List<Vector3> spine, TerrainRiver.Shape shape)
            {
                this.spine = spine.ToArray();
                this.shape = shape;
                searchRadius = shape.SearchRadius;

                for (int i = 0; i < spine.Count - 1; i++)
                {
                    float from = Mathf.Min(spine[i].z, spine[i + 1].z) - searchRadius;
                    float to = Mathf.Max(spine[i].z, spine[i + 1].z) + searchRadius;
                    if (to < MinZ || from > MaxZ)
                        continue;
                    float minX = Mathf.Min(spine[i].x, spine[i + 1].x) - searchRadius;
                    float maxX = Mathf.Max(spine[i].x, spine[i + 1].x) + searchRadius;
                    for (int bin = Bin(from); bin <= Bin(to); bin++)
                    {
                        if (segmentsByZ[bin] == null)
                        {
                            segmentsByZ[bin] = new List<int>();
                            xBoundsByZ[bin] = new Vector2(minX, maxX);
                        }
                        else
                        {
                            Vector2 bounds = xBoundsByZ[bin];
                            xBoundsByZ[bin] = new Vector2(Mathf.Min(bounds.x, minX), Mathf.Max(bounds.y, maxX));
                        }
                        segmentsByZ[bin].Add(i);
                    }
                }
            }

            private int Bin(float z) => Mathf.Clamp(Mathf.FloorToInt((z - MinZ) / BinSize), 0, segmentsByZ.Length - 1);

            public override Sample Evaluate(Vector2 point)
            {
                int bin = Bin(point.y);
                List<int> candidates = segmentsByZ[bin];
                Vector2 bounds = xBoundsByZ[bin];
                if (candidates == null || point.x < bounds.x || point.x > bounds.y)
                    return default;

                float bestDistance = searchRadius * searchRadius;
                Vector3 nearest = default;
                bool found = false;
                foreach (int i in candidates)
                {
                    Vector3 a = spine[i];
                    Vector3 b = spine[i + 1];
                    if (point.x < Mathf.Min(a.x, b.x) - searchRadius || point.x > Mathf.Max(a.x, b.x) + searchRadius)
                        continue;
                    Vector2 start = TerrainRiver.XZ(a);
                    Vector2 span = TerrainRiver.XZ(b) - start;
                    float spanSquared = span.sqrMagnitude;
                    if (spanSquared <= 0.000001f)
                        continue;
                    float t = Mathf.Clamp01(Vector2.Dot(point - start, span) / spanSquared);
                    float distance = (point - start - t * span).sqrMagnitude;
                    if (distance < bestDistance)
                    {
                        bestDistance = distance;
                        nearest = Vector3.Lerp(a, b, t);
                        found = true;
                    }
                }
                if (!found)
                    return default;

                float r = Mathf.Sqrt(bestDistance) / WidthAt(nearest.z);
                float weight = Falloff(Mathf.Max(0f, (r - Core) / (shape.BankReach - Core)));
                float section = Mathf.SmoothStep(-shape.Depth, shape.BankHeight, Mathf.InverseLerp(0.28f, 1.19f, r));
                return new Sample(nearest.y + section, weight);
            }

            private float WidthAt(float z) => shape.Width * (1f + shape.WidthVariation * Mathf.Sin(z * 0.027f + 0.4f));

            public void WaterRow(int row, out Vector3 left, out Vector3 right)
            {
                Vector3 center = spine[row];
                Vector3 prev = spine[Mathf.Max(0, row - 1)];
                Vector3 next = spine[Mathf.Min(spine.Length - 1, row + 1)];
                Vector2 tangent = TerrainRiver.XZ(next - prev).normalized;
                if (tangent == Vector2.zero)
                    tangent = TerrainRiver.XZ(next - center).normalized;
                Vector3 edge = new Vector3(tangent.y, 0f, -tangent.x) * (WidthAt(center.z) * 1.18f);
                left = center - edge;
                right = center + edge;
            }
        }

        private readonly Node ground;
        private readonly Node blended;
        private readonly Node carved;
        private readonly River river;

        internal FeatureTerrainModel(Vector4 plainSettings, IReadOnlyList<TerrainUpland.Shape> uplands,
            IReadOnlyList<TerrainImageFeature.Shape> images, TerrainRiver.Shape riverSettings, List<Vector3> spine)
        {
            ground = new Plain(plainSettings);
            var children = new List<Node>(uplands.Count + images.Count + 1) { ground };
            foreach (TerrainUpland.Shape feature in uplands)
                children.Add(new Upland(feature));
            foreach (TerrainImageFeature.Shape feature in images)
                children.Add(new Image(feature));
            blended = new Blend(children.ToArray());
            if (spine.Count >= 2)
                river = new River(spine, riverSettings);
            carved = river == null ? blended : new Replace(blended, river);
        }

        public int WaterRows => river?.Rows ?? 0;

        public Sample Evaluate(TerrainStage stage, Vector2 point) => stage switch
        {
            TerrainStage.Base => ground.Evaluate(point),
            TerrainStage.Blend => blended.Evaluate(point),
            _ => carved.Evaluate(point)
        };

        public void WaterRow(int row, out Vector3 left, out Vector3 right) => river.WaterRow(row, out left, out right);

        // Wyvill falloff, with compact support on the unit interval.
        private static float Falloff(float normalizedDistance)
        {
            float t = Mathf.Clamp01(normalizedDistance);
            float x = 1f - t * t;
            return x * x * x;
        }
    }
}
