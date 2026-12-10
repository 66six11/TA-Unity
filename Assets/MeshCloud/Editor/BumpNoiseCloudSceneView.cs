using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.MeshCloud
{
    [InitializeOnLoad]
    static class BumpNoiseCloudSceneView
    {
        const string CongestusPath = "Assets/MeshCloud/Bump Noise Cloud/Photon Congestus Bump Noise.unity";
        const string IsometricPath = "Assets/MeshCloud/Bump Noise Cloud/Isometric Cloud Sea Bump Noise.unity";
        const string SpacetimePath = "Assets/MeshCloud/Bump Noise Cloud/Isometric Cloud Sea 4D Slice.unity";
        const string MenuPath = "Tools/Mesh Cloud/Match Bump Noise Cloud Scene View to Main Camera";
        const string MatchedInSession = "TA.MeshCloud.BumpNoiseCloudSceneView.Matched";

        static BumpNoiseCloudSceneView()
        {
            EditorSceneManager.sceneOpened += OnSceneOpened;
            if (!SessionState.GetBool(MatchedInSession, false))
                EditorApplication.delayCall += MatchMainCamera;
        }

        static void OnSceneOpened(Scene scene, OpenSceneMode mode)
        {
            if (IsDemoScene(scene) && mode == OpenSceneMode.Single)
                EditorApplication.delayCall += MatchMainCamera;
        }

        static bool IsDemoScene(Scene scene) => scene.path is CongestusPath or IsometricPath or SpacetimePath;

        [MenuItem(MenuPath, true)]
        static bool CanMatchMainCamera() =>
            !EditorApplication.isPlayingOrWillChangePlaymode &&
            IsDemoScene(SceneManager.GetActiveScene()) &&
            SceneView.lastActiveSceneView != null && Camera.main != null;

        [MenuItem(MenuPath)]
        static void MatchMainCamera()
        {
            if (!CanMatchMainCamera()) return;

            Camera source = Camera.main;
            SceneView view = SceneView.lastActiveSceneView;
            view.in2DMode = false;
            view.cameraMode = SceneView.GetBuiltinCameraMode(DrawCameraMode.Textured);
            view.sceneLighting = true;
            view.sceneViewState.fxEnabled = true;
            view.sceneViewState.showSkybox = true;
            view.sceneViewState.showImageEffects = true;
            view.showGrid = false;

            float aspect = Mathf.Clamp(view.camera.aspect, 0.01f, 1f);
            float verticalHalfAngle = source.fieldOfView * 0.5f * Mathf.Deg2Rad;
            float halfAngle = Mathf.Atan(Mathf.Tan(verticalHalfAngle) * aspect);
            view.cameraSettings.fieldOfView = halfAngle * 2f * Mathf.Rad2Deg;
            view.cameraSettings.dynamicClip = false;
            view.cameraSettings.nearClip = source.nearClipPlane;
            view.cameraSettings.farClip = source.farClipPlane;

            // Scene view stores the orbit pivot and zoom radius rather than the camera position.
            const float OrbitDistance = 100f;
            float size = source.orthographic ? source.orthographicSize * aspect : OrbitDistance * Mathf.Sin(halfAngle);
            float distance = source.orthographic ? size * 2f : OrbitDistance;
            Transform pose = source.transform;
            view.LookAt(pose.position + pose.forward * distance, pose.rotation, size, source.orthographic, true);
            SessionState.SetBool(MatchedInSession, true);
            view.Repaint();
        }
    }
}
