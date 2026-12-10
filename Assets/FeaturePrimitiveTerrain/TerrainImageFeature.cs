using System;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [DisallowMultipleComponent]
    [AddComponentMenu("TA/Terrain Image Feature")]
    public sealed class TerrainImageFeature : MonoBehaviour
    {
        [Tooltip("The red channel defines elevation, from 0 to 1.")]
        public Texture2D heightMap;
        [Tooltip("Optional red-channel mask. Black has zero influence.")]
        public Texture2D weightMap;
        [Tooltip("Footprint dimensions on the local XZ plane, before transform scale.")]
        public Vector2 size = new(180f, 180f);
        [Tooltip("Vertical difference between black and white. Transform Y is the height of black.")]
        public float heightScale = 88f;
        [Min(0f)] public float weight = 5f;
        [Range(0f, 0.5f)] public float edgeFade = 0.18f;

        private TextureCache heightCache;
        private TextureCache weightCache;

        public void GetWorldFootprint(out Vector3 corner, out Vector3 axisU, out Vector3 axisV)
        {
            axisU = transform.TransformVector(Vector3.right * Mathf.Max(0.01f, size.x));
            axisV = transform.TransformVector(Vector3.forward * Mathf.Max(0.01f, size.y));
            corner = transform.position - 0.5f * (axisU + axisV);
        }

        public FeatureTerrainModel.FieldPreview GetPreview(Transform terrainSpace, out int signature)
        {
            Shape shape = ReadShape(terrainSpace);
            signature = shape.GetHashCode();
            return shape.IsValid ? new FeatureTerrainModel.FieldPreview(shape.Extent, shape.Evaluate) : default;
        }

        internal Shape ReadShape(Transform terrainSpace)
        {
            TextureSamples heights = heightCache.Read(heightMap, this);
            TextureSamples mask = weightCache.Read(weightMap, this);
            if (heights == null || (weightMap && mask == null))
                return default;

            GetWorldFootprint(out Vector3 corner, out Vector3 axisU, out Vector3 axisV);
            Vector3 center = terrainSpace.InverseTransformPoint(transform.position);
            return new Shape(TerrainRiver.XZ(terrainSpace.InverseTransformPoint(corner)),
                TerrainRiver.XZ(terrainSpace.InverseTransformVector(axisU)),
                TerrainRiver.XZ(terrainSpace.InverseTransformVector(axisV)),
                center.y, heightScale, Mathf.Max(0f, weight), Mathf.Clamp(edgeFade, 0f, 0.5f), heights, mask);
        }

        internal readonly struct Shape : IEquatable<Shape>
        {
            private readonly Vector2 corner;
            private readonly Vector2 axisU;
            private readonly Vector2 axisV;
            private readonly float inverseDeterminant;
            private readonly float baseHeight;
            private readonly float heightScale;
            private readonly float weight;
            private readonly float edgeFade;
            private readonly TextureSamples heights;
            private readonly TextureSamples mask;

            public Rect Extent { get; }
            public bool IsValid => heights != null && weight > 0f && inverseDeterminant != 0f;

            public Shape(Vector2 corner, Vector2 axisU, Vector2 axisV, float baseHeight, float heightScale,
                float weight, float edgeFade, TextureSamples heights, TextureSamples mask)
            {
                this.corner = corner;
                this.axisU = axisU;
                this.axisV = axisV;
                float determinant = Cross(axisU, axisV);
                inverseDeterminant = Mathf.Abs(determinant) > 0.000001f ? 1f / determinant : 0f;
                this.baseHeight = baseHeight;
                this.heightScale = heightScale;
                this.weight = weight;
                this.edgeFade = edgeFade;
                this.heights = heights;
                this.mask = mask;
                Vector2 min = corner + Vector2.Min(axisU, Vector2.zero) + Vector2.Min(axisV, Vector2.zero);
                Vector2 max = corner + Vector2.Max(axisU, Vector2.zero) + Vector2.Max(axisV, Vector2.zero);
                Extent = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
            }

            public FeatureTerrainModel.Sample Evaluate(Vector2 point)
            {
                if (point.x < Extent.xMin || point.x > Extent.xMax || point.y < Extent.yMin || point.y > Extent.yMax)
                    return default;

                Vector2 p = point - corner;
                float u = Cross(p, axisV) * inverseDeterminant;
                float v = Cross(axisU, p) * inverseDeterminant;
                if (u < 0f || u > 1f || v < 0f || v > 1f)
                    return default;

                float edge = Mathf.Min(Mathf.Min(u, 1f - u), Mathf.Min(v, 1f - v));
                float alpha = weight * (mask?.Sample(u, v) ?? 1f);
                if (edgeFade > 0f)
                    alpha *= Mathf.SmoothStep(0f, 1f, edge / edgeFade);
                if (alpha <= 0f)
                    return default;
                return new FeatureTerrainModel.Sample(baseHeight + heightScale * heights.Sample(u, v), alpha);
            }

            public bool Equals(Shape other) =>
                (corner, axisU, axisV, baseHeight, heightScale, weight, edgeFade, heights, mask)
                    .Equals((other.corner, other.axisU, other.axisV, other.baseHeight, other.heightScale,
                        other.weight, other.edgeFade, other.heights, other.mask));

            public override bool Equals(object obj) => obj is Shape other && Equals(other);

            public override int GetHashCode() =>
                (corner, axisU, axisV, baseHeight, heightScale, weight, edgeFade, heights, mask).GetHashCode();

            private static float Cross(Vector2 a, Vector2 b) => a.x * b.y - a.y * b.x;
        }

        // Texture APIs run on the main thread. A worker only sees an immutable copy.
        private struct TextureCache
        {
            private Texture2D source;
            private uint updateCount;
            private Vector2Int dimensions;
            private Hash128 contentHash;
            private TextureSamples samples;

            public TextureSamples Read(Texture2D texture, TerrainImageFeature owner)
            {
                if (!texture || !texture.isReadable)
                {
                    this = default;
                    return null;
                }

                var size = new Vector2Int(texture.width, texture.height);
                var hash = default(Hash128);
#if UNITY_EDITOR
                hash = texture.imageContentsHash;
#endif
                uint revision = texture.updateCount;
                if (source == texture && updateCount == revision && dimensions == size && contentHash == hash)
                    return samples;

                source = texture;
                updateCount = revision;
                dimensions = size;
                contentHash = hash;
                try
                {
                    samples = new TextureSamples(texture.GetPixels(0), size.x, size.y);
                }
                catch (UnityException error)
                {
                    Debug.LogWarning($"Cannot read terrain image '{texture.name}'. {error.Message}", owner);
                    samples = null;
                }
                return samples;
            }
        }

        internal sealed class TextureSamples
        {
            private readonly float[] pixels;
            private readonly int width;
            private readonly int height;

            public TextureSamples(Color[] colors, int width, int height)
            {
                this.width = width;
                this.height = height;
                pixels = new float[colors.Length];
                for (int i = 0; i < colors.Length; i++)
                    pixels[i] = Mathf.Clamp01(colors[i].r);
            }

            public float Sample(float u, float v)
            {
                float x = u * (width - 1);
                float y = v * (height - 1);
                int x0 = (int)x;
                int y0 = (int)y;
                int x1 = Mathf.Min(x0 + 1, width - 1);
                int y1 = Mathf.Min(y0 + 1, height - 1);
                float lower = Mathf.LerpUnclamped(pixels[y0 * width + x0], pixels[y0 * width + x1], x - x0);
                float upper = Mathf.LerpUnclamped(pixels[y1 * width + x0], pixels[y1 * width + x1], x - x0);
                return Mathf.LerpUnclamped(lower, upper, y - y0);
            }
        }
    }
}
