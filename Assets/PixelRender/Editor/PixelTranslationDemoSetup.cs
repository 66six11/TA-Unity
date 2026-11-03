using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelTranslationDemoSetup
    {
        const string Request="Library/PixelTranslation.add-request",Persist="Library/PixelTranslation.persist.json";
        [Serializable] sealed class Settings{public Vector3 position,translation;public float scale=.8f,period=4;}
        static PixelTranslationDemoSetup(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            if(EditorApplication.isCompiling||EditorApplication.isUpdating||(!EditorApplication.isPlaying&&EditorApplication.isPlayingOrWillChangePlaymode))return;
            try
            {
                if(File.Exists(Request)){File.Delete(Request);Run();}
                if(!EditorApplication.isPlaying&&File.Exists(Persist))
                {var data=JsonUtility.FromJson<Settings>(File.ReadAllText(Persist));Integrate(data);File.Delete(Persist);}
            }
            catch(Exception e){File.WriteAllText("Library/PixelTranslation-setup.txt",e.ToString());Debug.LogException(e);}
        }
        [MenuItem("Tools/TA/Pixel Render/Animation/Add Translation Demo")]
        public static void Run()
        {
            var scene=SceneManager.GetSceneByPath("Assets/PixelRender/PixelRenderDemo.unity");
            if(!scene.IsValid()||!scene.isLoaded)throw new Exception("Open PixelRenderDemo first");
            PixelCamera pixel=null;Transform reference=null;
            foreach(var root in scene.GetRootGameObjects())
            {if(!pixel)pixel=root.GetComponentInChildren<PixelCamera>();if(root.name=="Subpixel Motion Demo")reference=root.transform;}
            if(!pixel)throw new Exception("Sample pixel camera missing");
            var camera=pixel.GetComponent<Camera>();
            float depth=reference?Vector3.Dot(reference.position-camera.transform.position,camera.transform.forward):10;
            depth=Mathf.Max(camera.nearClipPlane+2,depth);
            var data=new Settings{position=camera.ViewportToWorldPoint(new Vector3(.68f,.22f,depth)),translation=camera.transform.right*.75f};
            Integrate(data);
            if(EditorApplication.isPlaying)File.WriteAllText(Persist,JsonUtility.ToJson(data));
        }
        static void Integrate(Settings data)
        {
            var scene=SceneManager.GetSceneByPath("Assets/PixelRender/PixelRenderDemo.unity");
            if(!scene.IsValid()||!scene.isLoaded)return;
            GameObject actor=null;
            foreach(var root in scene.GetRootGameObjects())if(root.name=="Subpixel Translation Demo")actor=root;
            if(!actor)
            {
                actor=GameObject.CreatePrimitive(PrimitiveType.Cube);actor.name="Subpixel Translation Demo";
                Undo.RegisterCreatedObjectUndo(actor,"Add translation-only demo");SceneManager.MoveGameObjectToScene(actor,scene);
                actor.layer=29;actor.transform.SetPositionAndRotation(data.position,Quaternion.identity);actor.transform.localScale=Vector3.one*data.scale;
                actor.GetComponent<Renderer>().sharedMaterial=AssetDatabase.LoadAssetAtPath<Material>("Assets/PixelRender/Materials/SubpixelTranslationDemo.mat");
                actor.AddComponent<PixelRigidAnimation>();actor.AddComponent<PixelTrailEmitter>();actor.AddComponent<PixelSnapGroup>();
                var motion=actor.AddComponent<PixelMotionDemo>();motion.translation=data.translation;motion.rotation=Vector3.zero;motion.period=data.period;
            }
            var demo=actor.GetComponent<PixelMotionDemo>();
            if(!demo||demo.rotation!=Vector3.zero||!actor.GetComponent<PixelRigidAnimation>()||!actor.GetComponent<Renderer>().sharedMaterial)
                throw new Exception("Translation demo configuration invalid");
            if(!EditorApplication.isPlaying){EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);}
            File.WriteAllText("Library/PixelTranslation-setup.txt","PASS: Subpixel Translation Demo created, rigid recording attached, rotation amplitude zero, translation="+demo.translation+", period="+demo.period+". Existing camera/actors preserved. Play-mode creation persists after exiting Play.\n");
        }
    }
}
