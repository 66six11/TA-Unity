using UnityEditor;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [CustomEditor(typeof(TerrainImageFeature))]
    internal sealed class TerrainImageFeatureEditor : Editor
    {
        private const string ExamplePath = "Assets/FeaturePrimitiveTerrain/ImageFeatures/Crater Image Feature.prefab";

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var feature = (TerrainImageFeature)target;
            var terrain = feature.GetComponentInParent<FeatureTerrainDemo>();
            if (!terrain)
                EditorGUILayout.HelpBox("Place this object under a Terrain Construction Tree to affect the terrain.", MessageType.Info);
            if (!feature.heightMap)
                EditorGUILayout.HelpBox("Assign a grayscale height map to define the feature.", MessageType.Info);
            else
                CheckTexture(feature.heightMap);
            CheckTexture(feature.weightMap);

        }

        public override bool RequiresConstantRepaint() => true;

        private static void CheckTexture(Texture2D texture)
        {
            if (!texture)
                return;
            if (!texture.isReadable)
                EditorGUILayout.HelpBox($"Enable Read/Write on '{texture.name}' to sample it.", MessageType.Warning);
            if (texture.isDataSRGB)
                EditorGUILayout.HelpBox($"For linear height or weight values, turn off sRGB on '{texture.name}'.", MessageType.Info);
        }

        private void OnSceneGUI()
        {
            var feature = (TerrainImageFeature)target;
            feature.GetWorldFootprint(out Vector3 corner, out Vector3 u, out Vector3 v);
            using (new Handles.DrawingScope(new Color(0.78f, 0.65f, 1f)))
                Handles.DrawAAPolyLine(2f, corner, corner + u, corner + u + v, corner + v, corner);
        }

        internal static void AddExample(FeatureTerrainDemo terrain)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(ExamplePath);
            if (!prefab)
            {
                Debug.LogWarning("The crater image feature prefab was not found.", terrain);
                return;
            }

            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, terrain.transform);
            Undo.RegisterCreatedObjectUndo(instance, "Add Image Terrain Feature");
            Selection.activeGameObject = instance;
            EditorApplication.QueuePlayerLoopUpdate();
        }
    }
}
