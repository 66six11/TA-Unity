using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace TA.FeaturePrimitiveTerrain
{
    [CustomEditor(typeof(TerrainUpland))]
    internal sealed class TerrainUplandEditor : Editor
    {
        public override bool RequiresConstantRepaint() => true;

        private void OnSceneGUI()
        {
            var upland = (TerrainUpland)target;
            var demo = upland.GetComponentInParent<FeatureTerrainDemo>();
            if (!demo)
                return;

            Transform space = demo.transform;
            Vector3 center = space.InverseTransformPoint(upland.transform.position);
            Vector3 end = space.InverseTransformPoint(upland.EndPosition);
            end.y = center.y;
            float radius = Mathf.Max(1f, upland.radius);
            Vector3 centerWorld = space.TransformPoint(center);
            Vector3 endWorld = space.TransformPoint(end);
            float size = HandleUtility.GetHandleSize(centerWorld) * 0.09f;

            using (new Handles.DrawingScope(new Color(0.95f, 0.68f, 0.23f), space.localToWorldMatrix))
            {
                Handles.DrawWireDisc(center, Vector3.up, radius);
                if (upland.skeleton == TerrainUpland.SkeletonType.Ridge)
                {
                    Handles.DrawWireDisc(end, Vector3.up, radius);
                    Handles.DrawLine(center, end);
                }
                Handles.DrawLine(center, center + Vector3.up * upland.height);
            }

            using (new Handles.DrawingScope(new Color(0.95f, 0.68f, 0.23f)))
            {
                Vector3 radiusHandle = space.TransformPoint(center + Vector3.right * radius);
                Vector3 heightHandle = space.TransformPoint(center + Vector3.up * upland.height);
                Handles.Label(radiusHandle, "Radius");
                Handles.Label(heightHandle, "Height");
                EditorGUI.BeginChangeCheck();
                radiusHandle = Handles.Slider(radiusHandle, space.right, size, Handles.DotHandleCap, 0f);
                heightHandle = Handles.Slider(heightHandle, space.up, size, Handles.DotHandleCap, 0f);
                if (upland.skeleton == TerrainUpland.SkeletonType.Ridge)
                {
                    Handles.Label(endWorld, "Ridge End");
                    endWorld = Handles.Slider2D(endWorld, space.up, space.right, space.forward,
                        size, Handles.RectangleHandleCap, Vector2.zero);
                }
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(upland, "Edit Terrain Upland");
                    upland.radius = Mathf.Max(1f, space.InverseTransformPoint(radiusHandle).x - center.x);
                    upland.height = Mathf.Max(0f, space.InverseTransformPoint(heightHandle).y - center.y);
                    if (upland.skeleton == TerrainUpland.SkeletonType.Ridge)
                    {
                        Vector3 localEnd = upland.transform.InverseTransformPoint(endWorld);
                        upland.ridgeEnd = new Vector2(localEnd.x, localEnd.z);
                    }
                    PrefabUtility.RecordPrefabInstancePropertyModifications(upland);
                    EditorApplication.QueuePlayerLoopUpdate();
                }
            }
        }
    }

    [CustomEditor(typeof(TerrainRiver))]
    internal sealed class TerrainRiverEditor : Editor
    {
        private readonly List<Vector3> points = new();
        private readonly List<Vector3> spine = new();

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var river = (TerrainRiver)target;
            EditorGUILayout.HelpBox(
                "Drag the cyan control points in Scene view. Select a control point in the Hierarchy to edit water elevation (Y).",
                MessageType.Info);
            if (GUILayout.Button("Append Control Point"))
                AppendControlPoint(river);
        }

        public override bool RequiresConstantRepaint() => true;

        private void OnSceneGUI()
        {
            var river = (TerrainRiver)target;
            var demo = river.GetComponentInParent<FeatureTerrainDemo>();
            if (!demo)
                return;

            Transform space = demo.transform;
            river.ReadControlPoints(space, points);
            TerrainRiver.SampleSpine(points, spine);
            using (new Handles.DrawingScope(new Color(0.25f, 0.86f, 1f), space.localToWorldMatrix))
            {
                for (int i = 1; i < spine.Count; i++)
                    Handles.DrawLine(spine[i - 1], spine[i], 2f);
            }

            using (new Handles.DrawingScope(new Color(0.25f, 0.86f, 1f)))
            {
                foreach (Transform point in river.transform)
                {
                    if (!point.gameObject.activeInHierarchy)
                        continue;
                    Vector3 position = point.position;
                    float size = HandleUtility.GetHandleSize(position) * 0.08f;
                    Handles.Label(position + space.up * size, point.name);
                    EditorGUI.BeginChangeCheck();
                    Vector3 moved = Handles.Slider2D(position, space.up, space.right, space.forward,
                        size, Handles.CircleHandleCap, Vector2.zero);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(point, "Move River Control Point");
                        point.position = moved;
                        PrefabUtility.RecordPrefabInstancePropertyModifications(point);
                        EditorApplication.QueuePlayerLoopUpdate();
                    }
                }
            }
        }

        private static void AppendControlPoint(TerrainRiver river)
        {
            Transform parent = river.transform;
            int count = parent.childCount;
            Vector3 position = count == 0 ? new Vector3(0f, 10f, 0f) : parent.GetChild(count - 1).localPosition;
            Vector3 direction = count < 2 ? Vector3.forward : position - parent.GetChild(count - 2).localPosition;
            var point = new GameObject("Control Point");
            point.transform.SetParent(parent, false);
            point.transform.localPosition = count == 0 ? position : position + direction.normalized * 30f;
            Undo.RegisterCreatedObjectUndo(point, "Add River Control Point");
            Selection.activeGameObject = point;
            EditorApplication.QueuePlayerLoopUpdate();
        }
    }
}
