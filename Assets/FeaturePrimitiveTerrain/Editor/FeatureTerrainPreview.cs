using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [CustomPreview(typeof(GameObject))]
    public sealed class FeatureTerrainPreview : ObjectPreview
    {
        private const int Resolution = 129;
        private static readonly GUIContent ElementTitle = new("Terrain Element");
        private static readonly GUIContent BaseTitle = new("Base Terrain");
        private static readonly string[] Modes = { "Height", "Influence" };
        private static readonly Color HeightLow = new(0.27f, 0.47f, 0.39f);
        private static readonly Color HeightHigh = new(0.96f, 0.80f, 0.51f);
        private static readonly Color InfluenceLow = new(0.15f, 0.24f, 0.38f);
        private static readonly Color InfluenceHigh = new(0.42f, 0.90f, 0.96f);
        private static readonly Color Background = new(0.085f, 0.105f, 0.13f);
        private const float MinimumWeight = 0.001f;

        private readonly List<Vector3> points = new();
        private readonly List<Vector3> spine = new();
        private PreviewRenderUtility renderer;
        private Material material;
        private Mesh surface;
        private int mode;
        private int cachedMode;
        private int cachedSignature;
        private bool cached;
        private bool hasSurface;
        private double refreshedAt;
        private Vector2 orbit = new(32f, 34f);
        private float zoom = 1f;
        private string info;

        public override bool HasPreviewGUI()
        {
            if (m_Targets?.Length != 1 || target is not GameObject go || !go)
                return false;

            return go.TryGetComponent<TerrainImageFeature>(out _) || go.TryGetComponent<TerrainUpland>(out _)
                || go.TryGetComponent<TerrainRiver>(out _) || go.TryGetComponent<FeatureTerrainDemo>(out _);
        }

        public override GUIContent GetPreviewTitle() =>
            target is GameObject go && go && go.TryGetComponent<FeatureTerrainDemo>(out _) ? BaseTitle : ElementTitle;

        public override void OnPreviewSettings()
        {
            if (GetPreviewTitle() == ElementTitle)
                mode = EditorGUILayout.Popup(mode, Modes, EditorStyles.toolbarPopup, GUILayout.Width(80f));
        }

        public override string GetInfoString() => info ?? string.Empty;

        public override void OnInteractivePreviewGUI(Rect rect, GUIStyle background)
        {
            HandleInput(rect);
            OnPreviewGUI(rect, background);
        }

        public override void OnPreviewGUI(Rect rect, GUIStyle background)
        {
            if (Event.current.type != EventType.Repaint || rect.width < 2f || rect.height < 2f
                || target is not GameObject go || !go)
                return;

            Refresh(go);
            if (!hasSurface || !EnsureRenderer())
            {
                EditorGUI.DrawRect(rect, Background);
                EditorGUI.LabelField(rect, "No surface to preview", EditorStyles.centeredGreyMiniLabel);
                return;
            }

            renderer.BeginPreview(rect, background);
            ConfigureCamera(rect);
            renderer.DrawMesh(surface, Matrix4x4.identity, material, 0);
            renderer.Render(allowScriptableRenderPipeline: false, updatefov: false);
            renderer.EndAndDrawPreview(rect);
        }

        private void HandleInput(Rect rect)
        {
            Event evt = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive, rect);
            switch (evt.GetTypeForControl(id))
            {
                case EventType.MouseDown when evt.button == 0 && rect.Contains(evt.mousePosition):
                    GUIUtility.hotControl = id;
                    if (evt.clickCount == 2)
                    {
                        orbit = new Vector2(32f, 34f);
                        zoom = 1f;
                    }
                    evt.Use();
                    break;
                case EventType.MouseDrag when GUIUtility.hotControl == id:
                    orbit.x += evt.delta.x * 0.55f;
                    orbit.y = Mathf.Clamp(orbit.y + evt.delta.y * 0.55f, 7f, 86f);
                    GUI.changed = true;
                    evt.Use();
                    break;
                case EventType.MouseUp when GUIUtility.hotControl == id:
                    GUIUtility.hotControl = 0;
                    evt.Use();
                    break;
                case EventType.ScrollWheel when rect.Contains(evt.mousePosition):
                    zoom = Mathf.Clamp(zoom * Mathf.Exp(evt.delta.y * 0.065f), 0.22f, 3f);
                    GUI.changed = true;
                    evt.Use();
                    break;
            }
        }

        private void Refresh(GameObject go)
        {
            var terrain = go.GetComponentInParent<FeatureTerrainDemo>();
            Transform space = terrain ? terrain.transform : go.transform;
            if (go.TryGetComponent<TerrainImageFeature>(out var image))
            {
                var imageField = image.GetPreview(space, out int signature);
                if (NeedsSample(HashCode.Combine(go, signature), mode))
                    BuildSurface(imageField, mode == 1);
            }
            else if (go.TryGetComponent<TerrainUpland>(out var upland))
            {
                var hash = new HashCode();
                hash.Add(go);
                hash.Add(space.InverseTransformPoint(upland.transform.position));
                hash.Add(space.InverseTransformPoint(upland.EndPosition));
                hash.Add(upland.radius);
                hash.Add(upland.height);
                hash.Add(upland.weight);
                hash.Add(upland.roughness);
                hash.Add(upland.seed);
                if (NeedsSample(hash.ToHashCode(), mode))
                    BuildSurface(FeatureTerrainModel.PreviewUpland(space, upland), mode == 1);
            }
            else if (go.TryGetComponent<TerrainRiver>(out var river))
            {
                river.ReadControlPoints(space, points);
                var hash = new HashCode();
                hash.Add(go);
                hash.Add(river.width);
                hash.Add(river.depth);
                hash.Add(river.bankHeight);
                hash.Add(river.bankReach);
                hash.Add(river.widthVariation);
                foreach (Vector3 point in points)
                    hash.Add(point);
                if (NeedsSample(hash.ToHashCode(), mode))
                {
                    TerrainRiver.SampleSpine(points, spine);
                    BuildSurface(FeatureTerrainModel.PreviewRiver(river, spine), mode == 1);
                }
            }
            else if (terrain && NeedsSample(HashCode.Combine(go, terrain.BaseSettings), 0))
                BuildSurface(FeatureTerrainModel.PreviewPlain(terrain.BaseSettings), false);
        }

        private bool NeedsSample(int signature, int displayMode)
        {
            double now = EditorApplication.timeSinceStartup;
            if (cached && cachedMode == displayMode && (cachedSignature == signature || now - refreshedAt < 1.0 / 15.0))
                return false;
            cachedSignature = signature;
            cachedMode = displayMode;
            cached = true;
            refreshedAt = now;
            return true;
        }

        private void BuildSurface(FeatureTerrainModel.FieldPreview field, bool influence)
        {
            hasSurface = false;
            info = null;
            Rect extent = field.Extent;
            float span = Mathf.Max(extent.width, extent.height);
            if (field.Evaluate == null || span <= 0f)
                return;

            int columns = Mathf.Max(3, Mathf.RoundToInt(extent.width / span * (Resolution - 1)) + 1);
            int rows = Mathf.Max(3, Mathf.RoundToInt(extent.height / span * (Resolution - 1)) + 1);
            int count = columns * rows;
            var samples = new FeatureTerrainModel.Sample[count];
            var vertices = new Vector3[count];
            var colors = new Color[count];
            var triangles = new List<int>((columns - 1) * (rows - 1) * 6);
            float minHeight = float.PositiveInfinity;
            float maxHeight = float.NegativeInfinity;
            float maxWeight = 0f;

            for (int row = 0; row < rows; row++)
            {
                float z = Mathf.Lerp(extent.yMin, extent.yMax, (float)row / (rows - 1));
                for (int column = 0; column < columns; column++)
                {
                    float x = Mathf.Lerp(extent.xMin, extent.xMax, (float)column / (columns - 1));
                    int i = row * columns + column;
                    var sample = field.Evaluate(new Vector2(x, z));
                    samples[i] = sample;
                    vertices[i] = new Vector3((x - extent.center.x) / span, 0f, (z - extent.center.y) / span);
                    if (sample.Weight <= MinimumWeight)
                        continue;
                    minHeight = Mathf.Min(minHeight, sample.Height);
                    maxHeight = Mathf.Max(maxHeight, sample.Height);
                    maxWeight = Mathf.Max(maxWeight, sample.Weight);
                }
            }
            if (maxWeight <= MinimumWeight)
                return;

            bool hasBounds = false;
            Bounds bounds = default;
            for (int i = 0; i < count; i++)
            {
                var sample = samples[i];
                if (sample.Weight <= MinimumWeight)
                    continue;

                vertices[i].y = (sample.Height - minHeight) / span;
                float t = influence ? sample.Weight / maxWeight : Mathf.InverseLerp(minHeight, maxHeight, sample.Height);
                colors[i] = influence ? Color.Lerp(InfluenceLow, InfluenceHigh, Mathf.Sqrt(t)) : Color.Lerp(HeightLow, HeightHigh, t);
                if (!hasBounds)
                {
                    bounds = new Bounds(vertices[i], Vector3.zero);
                    hasBounds = true;
                }
                else
                    bounds.Encapsulate(vertices[i]);
            }

            for (int row = 0; row < rows - 1; row++)
            {
                for (int column = 0; column < columns - 1; column++)
                {
                    int a = row * columns + column;
                    int b = a + columns;
                    AddFace(triangles, samples, a, b, a + 1);
                    AddFace(triangles, samples, a + 1, b, b + 1);
                }
            }
            if (triangles.Count == 0)
                return;

            surface ??= new Mesh { name = "Terrain Preview Surface", hideFlags = HideFlags.HideAndDontSave };
            surface.Clear();
            surface.vertices = vertices;
            surface.colors = colors;
            surface.SetTriangles(triangles, 0, false);
            surface.RecalculateNormals();
            surface.bounds = bounds;
            hasSurface = true;
            info = influence ? $"Weight 0–{maxWeight:F2}" : $"Height {minHeight:F1}–{maxHeight:F1}";
        }

        private static void AddFace(List<int> indices, FeatureTerrainModel.Sample[] samples, int a, int b, int c)
        {
            if (samples[a].Weight <= MinimumWeight || samples[b].Weight <= MinimumWeight || samples[c].Weight <= MinimumWeight)
                return;
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        private bool EnsureRenderer()
        {
            if (renderer != null)
                return true;
            Shader shader = Shader.Find("Hidden/TA/Feature Terrain Preview");
            if (!shader || !shader.isSupported)
                return false;

            material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            renderer = new PreviewRenderUtility();
            var camera = renderer.camera;
            camera.orthographic = true;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Background;
            camera.nearClipPlane = 0.01f;
            return true;
        }

        private void ConfigureCamera(Rect rect)
        {
            var camera = renderer.camera;
            float radius = Mathf.Max(0.01f, surface.bounds.extents.magnitude);
            float distance = radius * 4f + 1f;
            var rotation = Quaternion.Euler(orbit.y, orbit.x, 0f);
            camera.transform.SetPositionAndRotation(surface.bounds.center - rotation * Vector3.forward * distance, rotation);
            camera.farClipPlane = distance + radius * 2f;
            camera.orthographicSize = radius * 1.12f * zoom / Mathf.Min(1f, rect.width / rect.height);
        }

        public override void Cleanup()
        {
            renderer?.Cleanup();
            if (material)
                UnityEngine.Object.DestroyImmediate(material);
            if (surface)
                UnityEngine.Object.DestroyImmediate(surface);
            renderer = null;
            material = null;
            surface = null;
            base.Cleanup();
        }
    }

    [CustomEditor(typeof(FeatureTerrainDemo))]
    internal sealed class FeatureTerrainDemoEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            if (GUILayout.Button("Add Image Feature"))
                TerrainImageFeatureEditor.AddExample((FeatureTerrainDemo)target);
        }
    }
}
