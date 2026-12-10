using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class PhotonWeatherPreview
{
    public const string Folder = "Assets/PhotonCloudShapes/WeatherSky/";
    [MenuItem("Tools/Photon Clouds/Open Weather Sky")]
    public static void Open()
    {
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        EditorSceneManager.OpenScene(Folder + "Weather Sky.unity");
        Selection.activeObject = AssetDatabase.LoadAssetAtPath<Material>(Folder + "Weather Sky.mat");
        var view = SceneView.lastActiveSceneView;
        if (!view) return;
        var rotation = Quaternion.Euler(-19,25,0);
        view.sceneViewState.showSkybox = true;
        view.sceneViewState.alwaysRefresh = true;
        view.sceneViewState.fxEnabled = true;
        view.in2DMode = false;
        view.LookAt(new Vector3(0,80,0) + rotation * Vector3.forward * 12, rotation, 8, false, true);
        view.Repaint();
    }
}

