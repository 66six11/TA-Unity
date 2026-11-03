using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    public static class PixelSubpixelSetup
    {
        public static void Run()
        {
            const string path="Assets/PixelRender/PixelRenderDemo.unity";
            var scene=SceneManager.GetSceneByPath(path);if(!scene.IsValid()||!scene.isLoaded)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            PixelCamera pixel=null;foreach(var root in scene.GetRootGameObjects()){pixel=root.GetComponentInChildren<PixelCamera>();if(pixel)break;}
            if(!pixel)throw new System.Exception("Sample camera missing");
            var effect=pixel.GetComponent<PixelSubpixelTrail>();if(!effect)effect=Undo.AddComponent<PixelSubpixelTrail>(pixel.gameObject);
            Undo.RecordObject(effect,"Enable independent pixel trail");effect.enabled=true;effect.ResetHistory();pixel.RenderNow();
            foreach(var root in scene.GetRootGameObjects())foreach(var actor in root.GetComponentsInChildren<PixelRigidAnimation>())if(!actor.GetComponent<PixelTrailEmitter>())Undo.AddComponent<PixelTrailEmitter>(actor.gameObject);
            EditorUtility.SetDirty(effect);EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);AssetDatabase.SaveAssets();
        }
    }
}
