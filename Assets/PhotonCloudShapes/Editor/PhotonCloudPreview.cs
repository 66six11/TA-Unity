using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class PhotonCloudPreview
{
    const string Root = "Assets/PhotonCloudShapes/";

    [MenuItem("Tools/Photon Clouds/Open Shape Comparison")]
    public static void Open()
    {
        const string scenePath = Root + "Shape Comparison.unity";
        if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return;
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(scenePath))
            EditorSceneManager.OpenScene(scenePath);
        else
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            Create("Sparse Cumulus", -15, 0.67f, 0, 0.82f);
            Create("Broken Stratocumulus", 0, 0.78f, 0.42f, 0.69f);
            Create("Overcast Stratus", 15, 1, 1, 0.38f);
            var camera = new GameObject("Comparison Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.rotation = Quaternion.Euler(20, 0, 0);
            camera.transform.position = -camera.transform.forward * 40;
            camera.orthographic = true;
            camera.orthographicSize = 15;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.19f, 0.32f, 0.46f);
            EditorSceneManager.SaveScene(scene, scenePath);
        }
        if (SceneView.lastActiveSceneView)
            SceneView.lastActiveSceneView.LookAt(Vector3.zero, Quaternion.Euler(20,0,0), 25);
    }

    static void Create(string label, float x, float coverage, float stratus, float thickness)
    {
        string path = Root + label + ".mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!material)
        {
            material = new Material(AssetDatabase.LoadAssetAtPath<Shader>(Root + "CloudShape.shader"));
            material.SetTexture("_Map", AssetDatabase.LoadAssetAtPath<Texture2D>(Root + "Coverage.png"));
            material.SetTexture("_Bubbly", AssetDatabase.LoadAssetAtPath<Texture3D>(Root + "Bubbly.photonvolume"));
            material.SetTexture("_Swirley", AssetDatabase.LoadAssetAtPath<Texture3D>(Root + "Swirley.photonvolume"));
            material.SetFloat("_Coverage", coverage);
            material.SetFloat("_Stratus", stratus);
            material.SetFloat("_Thickness", thickness);
            AssetDatabase.CreateAsset(material, path);
        }
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        Object.DestroyImmediate(box.GetComponent<Collider>());
        box.name = label;
        box.transform.position = Vector3.right * x;
        box.transform.localScale = new Vector3(14, 4, 14);
        box.GetComponent<MeshRenderer>().sharedMaterial = material;
    }
}

