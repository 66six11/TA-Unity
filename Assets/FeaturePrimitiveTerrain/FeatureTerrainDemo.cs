using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TA.FeaturePrimitiveTerrain
{
    [ExecuteAlways]
    public sealed class FeatureTerrainDemo : MonoBehaviour
    {
        [SerializeField] private TerrainStage stage = TerrainStage.Replace;
        [SerializeField, Range(193, 513)] private int resolution = 385;
        [SerializeField] private Transform uplandGroup;
        [SerializeField] private TerrainRiver river;
        [SerializeField] private MeshFilter ground;
        [SerializeField] private MeshFilter water;

        [Header("Base Terrain")]
        [SerializeField] private float baseElevation = 22f;
        [SerializeField] private float baseSlope = 0.013f;
        [SerializeField, Min(0f)] private float hillAmplitude = 14f;
        [SerializeField, Min(0f)] private float detailAmplitude = 2f;

        private readonly List<TerrainUpland> uplands = new();
        private readonly List<TerrainUpland.Shape> shapes = new();
        private Dictionary<TerrainUpland, TerrainUpland.Shape> previousUplands = new();
        private Dictionary<TerrainUpland, TerrainUpland.Shape> currentUplands = new();
        private readonly List<TerrainImageFeature> images = new();
        private readonly List<TerrainImageFeature.Shape> imageShapes = new();
        private Dictionary<TerrainImageFeature, TerrainImageFeature.Shape> previousImages = new();
        private Dictionary<TerrainImageFeature, TerrainImageFeature.Shape> currentImages = new();
        private List<Vector3> previousPoints = new();
        private List<Vector3> currentPoints = new();
        private List<Vector3> previousSpine = new();
        private List<Vector3> currentSpine = new();
        private TerrainRiver.Shape previousRiver;
        private Vector4 previousPlain;
        private TerrainStage previousStage;
        private FeatureTerrainGrid grid;
        private MeshFilter groundOwner;
        private MeshFilter waterOwner;
        private Mesh waterMesh;
        private FeatureTerrainModel pendingWater;
        private MeshFilter pendingWaterOwner;

        public Vector4 BaseSettings => new(baseElevation, baseSlope, hillAmplitude, detailAmplitude);

        private void OnEnable() => Update();

        private void Update()
        {
            if (grid?.IsUpdating == true)
            {
                if (!grid.IsReady)
                    return;
                CommitUpdate();
            }

            bool newGrid = false;
            if (grid != null && (!ground || grid.Resolution != resolution))
                ReleaseGround();
            if (ground && grid == null)
            {
                grid = new FeatureTerrainGrid(resolution);
                newGrid = true;
            }
            if (groundOwner != ground)
            {
                if (groundOwner && grid != null && groundOwner.sharedMesh == grid.Mesh)
                    groundOwner.sharedMesh = null;
                groundOwner = ground;
            }

            ReadUplands();
            ReadImages();
            currentPoints.Clear();
            TerrainRiver.Shape riverShape = default;
            if (stage == TerrainStage.Replace && river && river.enabled && river.gameObject.activeInHierarchy)
            {
                river.ReadControlPoints(transform, currentPoints);
                if (currentPoints.Count >= 2)
                    riverShape = new TerrainRiver.Shape(river);
            }

            bool pointsChanged = !EqualPoints(previousPoints, currentPoints);
            if (pointsChanged)
                TerrainRiver.SampleSpine(currentPoints, currentSpine);
            List<Vector3> spine = pointsChanged ? currentSpine : previousSpine;
            bool profileChanged = !riverShape.Equals(previousRiver);
            bool riverChanged = profileChanged || pointsChanged;

            Vector4 plain = BaseSettings;
            bool full = newGrid || !plain.Equals(previousPlain) || stage != previousStage;
            bool featuresChanged = false;
            if (grid != null)
            {
                grid.ClearDirtyRegions();
                if (!full)
                {
                    featuresChanged = MarkFeatureChanges(previousUplands, currentUplands, shape => shape.Extent)
                        | MarkFeatureChanges(previousImages, currentImages, shape => shape.Extent);
                    if (riverChanged)
                        MarkRiverChanges(spine, riverShape, profileChanged);
                }
            }

            bool updateGround = grid != null && (full || featuresChanged || riverChanged);
            bool updateWater = waterOwner != water || riverChanged || previousStage != stage;
            if (updateGround || updateWater)
            {
                var model = new FeatureTerrainModel(plain, shapes, imageShapes, riverShape, spine);
                bool queued = updateGround && grid.UpdateMesh(model, stage, full, immediate: newGrid);
                if (updateWater)
                {
                    if (queued)
                    {
                        pendingWater = model;
                        pendingWaterOwner = water;
                    }
                    else
                        UpdateWater(model, water);
                }
                if (queued)
                    WatchEditorUpdate();
            }
            if (ground && ground.sharedMesh != grid.Mesh)
                ground.sharedMesh = grid.Mesh;

            (previousUplands, currentUplands) = (currentUplands, previousUplands);
            (previousImages, currentImages) = (currentImages, previousImages);
            if (pointsChanged)
            {
                (previousPoints, currentPoints) = (currentPoints, previousPoints);
                (previousSpine, currentSpine) = (currentSpine, previousSpine);
            }
            previousRiver = riverShape;
            previousPlain = plain;
            previousStage = stage;
        }

        private void CommitUpdate()
        {
            StopWatchingEditor();
            try
            {
                grid.Commit();
                if (pendingWater != null)
                    UpdateWater(pendingWater, pendingWaterOwner);
            }
            catch (Exception error)
            {
                Debug.LogException(error, this);
                ReleaseGround();
                ReleaseWater();
            }
            finally
            {
                pendingWater = null;
                pendingWaterOwner = null;
            }
        }

        private void UpdateWater(FeatureTerrainModel model, MeshFilter owner)
        {
            ReleaseWater();
            waterOwner = owner;
            if (owner && model.WaterRows >= 2)
            {
                waterMesh = BuildWater(model);
                owner.sharedMesh = waterMesh;
            }
        }

        private void WatchEditorUpdate()
        {
#if UNITY_EDITOR
            if (!Application.isPlaying)
                UnityEditor.EditorApplication.update += OnEditorUpdate;
#endif
        }

        private void StopWatchingEditor()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= OnEditorUpdate;
#endif
        }

#if UNITY_EDITOR
        private void OnEditorUpdate()
        {
            if (grid?.IsReady != true)
                return;
            Update();
            UnityEditor.SceneView.RepaintAll();
            UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
        }
#endif

        private void ReadUplands()
        {
            uplands.Clear();
            shapes.Clear();
            currentUplands.Clear();
            if (stage == TerrainStage.Base || !uplandGroup)
                return;

            uplandGroup.GetComponentsInChildren(false, uplands);
            foreach (TerrainUpland upland in uplands)
            {
                if (!upland.enabled || !upland.gameObject.activeInHierarchy || upland.weight <= 0f)
                    continue;
                var shape = new TerrainUpland.Shape(transform, upland);
                currentUplands.Add(upland, shape);
                shapes.Add(shape);
            }
        }

        private void ReadImages()
        {
            images.Clear();
            imageShapes.Clear();
            currentImages.Clear();
            if (stage == TerrainStage.Base)
                return;

            GetComponentsInChildren(false, images);
            foreach (TerrainImageFeature image in images)
            {
                if (!image.enabled || image.GetComponentInParent<FeatureTerrainDemo>() != this)
                    continue;
                var shape = image.ReadShape(transform);
                if (!shape.IsValid)
                    continue;
                currentImages.Add(image, shape);
                imageShapes.Add(shape);
            }
        }

        private bool MarkFeatureChanges<TFeature, TShape>(Dictionary<TFeature, TShape> previous,
            Dictionary<TFeature, TShape> current, Func<TShape, Rect> extent) where TShape : struct, IEquatable<TShape>
        {
            bool changed = false;
            foreach (var entry in previous)
            {
                if (current.TryGetValue(entry.Key, out var shape) && shape.Equals(entry.Value))
                    continue;
                Rect area = extent(entry.Value);
                grid.Mark(area.min, area.max);
                changed = true;
            }
            foreach (var entry in current)
            {
                if (previous.TryGetValue(entry.Key, out var shape) && shape.Equals(entry.Value))
                    continue;
                Rect area = extent(entry.Value);
                grid.Mark(area.min, area.max);
                changed = true;
            }
            return changed;
        }

        private void MarkRiverChanges(List<Vector3> spine, TerrainRiver.Shape shape, bool profileChanged)
        {
            int first = 0;
            int oldEnd = Mathf.Max(0, previousSpine.Count - 1);
            int newEnd = Mathf.Max(0, spine.Count - 1);
            if (!profileChanged)
            {
                // Matching the suffix from the far end also handles a change in
                // the number of samples in one of the edited spline spans.
                while (first < oldEnd && first < newEnd && SameSegment(previousSpine, first, spine, first))
                    first++;
                while (oldEnd > first && newEnd > first && SameSegment(previousSpine, oldEnd - 1, spine, newEnd - 1))
                {
                    oldEnd--;
                    newEnd--;
                }
            }
            MarkRiverSegments(previousSpine, first, oldEnd, previousRiver.SearchRadius);
            MarkRiverSegments(spine, first, newEnd, shape.SearchRadius);
        }

        private void MarkRiverSegments(List<Vector3> spine, int first, int end, float radius)
        {
            Vector2 padding = Vector2.one * radius;
            for (int i = first; i < end; i++)
            {
                Vector2 a = TerrainRiver.XZ(spine[i]);
                Vector2 b = TerrainRiver.XZ(spine[i + 1]);
                grid.Mark(Vector2.Min(a, b) - padding, Vector2.Max(a, b) + padding);
            }
        }

        private static bool SameSegment(List<Vector3> a, int i, List<Vector3> b, int j) =>
            a[i].Equals(b[j]) && a[i + 1].Equals(b[j + 1]);

        private static bool EqualPoints(List<Vector3> a, List<Vector3> b)
        {
            if (a.Count != b.Count)
                return false;
            for (int i = 0; i < a.Count; i++)
            {
                if (!a[i].Equals(b[i]))
                    return false;
            }
            return true;
        }

        private static Mesh BuildWater(FeatureTerrainModel model)
        {
            int rows = model.WaterRows;
            var vertices = new Vector3[rows * 2];
            var uv = new Vector2[vertices.Length];
            Vector3 previous = default;
            float distance = 0f;
            for (int row = 0; row < rows; row++)
            {
                model.WaterRow(row, out vertices[row * 2], out vertices[row * 2 + 1]);
                Vector3 center = (vertices[row * 2] + vertices[row * 2 + 1]) * 0.5f;
                if (row > 0)
                    distance += Vector3.Distance(previous, center);
                previous = center;
                uv[row * 2] = new Vector2(0f, distance);
                uv[row * 2 + 1] = new Vector2(1f, distance);
            }

            Mesh mesh = CreateMesh("River Surface", vertices, FeatureTerrainGrid.GridTriangles(2, rows));
            mesh.uv = uv;
            mesh.uv2 = Array.ConvertAll(vertices, vertex => new Vector2(
                (vertex.x - FeatureTerrainModel.MinX) / (FeatureTerrainModel.MaxX - FeatureTerrainModel.MinX),
                (vertex.z - FeatureTerrainModel.MinZ) / (FeatureTerrainModel.MaxZ - FeatureTerrainModel.MinZ)));
            return mesh;
        }

        private static Mesh CreateMesh(string meshName, Vector3[] vertices, int[] triangles)
        {
            var mesh = new Mesh
            {
                name = meshName,
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertices.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            return mesh;
        }

        private void OnDisable()
        {
            StopWatchingEditor();
            pendingWater = null;
            pendingWaterOwner = null;
            ReleaseGround();
            ReleaseWater();
        }

        private void ReleaseGround()
        {
            if (grid == null)
                return;
            Mesh mesh = grid.Mesh;
            if (groundOwner && groundOwner.sharedMesh == mesh)
                groundOwner.sharedMesh = null;
            grid = null;
            Release(ref mesh);
        }

        private void ReleaseWater()
        {
            if (waterOwner && waterOwner.sharedMesh == waterMesh)
                waterOwner.sharedMesh = null;
            waterOwner = null;
            Release(ref waterMesh);
        }

        private static void Release(ref Mesh mesh)
        {
            if (!mesh)
                return;
            if (Application.isPlaying)
                Destroy(mesh);
            else
                DestroyImmediate(mesh);
            mesh = null;
        }
    }
}
