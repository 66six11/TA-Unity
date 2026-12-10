using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelObjectAlignmentSetup
    {
        static PixelObjectAlignmentSetup(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            const string persist="Library/PixelObject.persist-request";
            if(!EditorApplication.isPlaying&&!EditorApplication.isPlayingOrWillChangePlaymode&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&File.Exists(persist))
            {try{File.Delete(persist);IntegrateSample();}catch(Exception e){Debug.LogException(e);}return;}
            const string request="Library/PixelObject.align-request";
            if(!File.Exists(request)||EditorApplication.isCompiling||EditorApplication.isUpdating||(!EditorApplication.isPlaying&&EditorApplication.isPlayingOrWillChangePlaymode))return;
            try{File.Delete(request);Run();}catch(Exception e){File.WriteAllText("Library/PixelObject-alignment.txt",e.ToString());Debug.LogException(e);}
        }
        [MenuItem("Tools/TA/Pixel Render/Objects/Add Snap Group to Selection")]
        public static void AddSelected()
        {
            foreach(var go in Selection.gameObjects)if(go.scene.IsValid()&&!go.GetComponent<PixelSnapGroup>())Undo.AddComponent<PixelSnapGroup>(go);
        }
        [MenuItem("Tools/TA/Pixel Render/Objects/Integrate and Verify Origin Alignment")]
        public static void Run()
        {
            var shader=Shader.Find("TA/PixelRender/Toon");var material=new Material(shader);
            try{ShaderUtil.CompilePass(material,0,true);Require(!ShaderUtil.ShaderHasError(shader),"Capture shader compilation failed");}finally{UnityEngine.Object.DestroyImmediate(material);}
            Fixture();
            int count=IntegrateSample();
            File.WriteAllText("Library/PixelObject-alignment.txt","PASS: shader compiles; grouped transforms/property blocks unchanged; uniform matrix translation preserves vertex distances and view depth.\nPASS: two-child group within-cell MRT/lighting/outline invariance; cross-cell exactly one output pixel; disabled group and camera switch bypass.\nPASS: explicit shared anchor; tilted orthographic view alignment; perspective bypass.\nEnabled object alignment on sample camera; actor groups attached="+count+". Other scene hierarchy/settings preserved.\n");
        }
        static int IntegrateSample()
        {
            const string path="Assets/PixelRender/PixelRenderDemo.unity";
            var scene=SceneManager.GetSceneByPath(path);if(!scene.IsValid()||!scene.isLoaded)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            PixelCamera pixel=null;int count=0;
            foreach(var root in scene.GetRootGameObjects())
            {
                if(!pixel)pixel=root.GetComponentInChildren<PixelCamera>();
                if(root.name=="Sphere"||root.name=="Subpixel Motion Demo")
                {if(!root.GetComponent<PixelSnapGroup>())Undo.AddComponent<PixelSnapGroup>(root);count++;}
            }
            Require(pixel,"Missing sample camera");Undo.RecordObject(pixel,"Enable object pixel alignment");pixel.objectPixelSnap=true;pixel.RenderNow();
            if(!EditorApplication.isPlaying){EditorUtility.SetDirty(pixel);EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);}
            else File.WriteAllText("Library/PixelObject.persist-request","Reapply group components after Unity restores the edit scene.");
            return count;
        }
        static void Fixture()
        {
            var scene=EditorSceneManager.NewPreviewScene();Material material=null;
            try
            {
                var go=new GameObject("Object snap camera");go.SetActive(false);SceneManager.MoveGameObjectToScene(go,scene);var camera=go.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=3;go.transform.position=new Vector3(0,0,-6);
                var pixel=go.AddComponent<PixelCamera>();pixel.followViewport=false;pixel.verticalResolution=64;pixel.informationScale=3;
                var lightSettings=go.AddComponent<PixelToonLighting>();
                var root=new GameObject("Actor group");SceneManager.MoveGameObjectToScene(root,scene);var group=root.AddComponent<PixelSnapGroup>();root.transform.rotation=Quaternion.Euler(7,17,9);root.transform.localScale=new Vector3(1.1f,.9f,1.2f);
                material=new Material(Shader.Find("TA/PixelRender/Toon"));material.SetColor("_BaseColor",new Color(.7f,.4f,.2f));
                var child=Cube(root.transform,material,new Vector3(-.7f,0,0));Cube(root.transform,material,new Vector3(.7f,.13f,0));
                var block=new MaterialPropertyBlock();block.SetFloat("_AlignmentValidation",123);child.GetComponent<Renderer>().SetPropertyBlock(block);
                var lamp=new GameObject("Point light");SceneManager.MoveGameObjectToScene(lamp,scene);lamp.transform.position=new Vector3(-1,2,-3);var light=lamp.AddComponent<Light>();light.type=LightType.Point;light.range=15;light.intensity=3;light.cullingMask=1<<29;
                go.SetActive(true);pixel.RenderNow();var step=pixel.Frame.PixelWorldSize;
                root.transform.position=new Vector3(.1f*step.x,.1f*step.y,0);pixel.RenderNow();
                var targets=new[]{pixel.Albedo,pixel.WorldNormal,pixel.LinearDepth,pixel.Connectivity,lightSettings.DirectRadiance,pixel.Output};
                var baseline=new Color[targets.Length][];for(int i=0;i<targets.Length;i++)baseline[i]=PixelGIDemo.Read(targets[i]);
                root.transform.position=new Vector3(.4f*step.x,.4f*step.y,0);var matrix=root.transform.localToWorldMatrix;var childMatrix=child.transform.localToWorldMatrix;pixel.RenderNow();
                Require(MatrixError(matrix,root.transform.localToWorldMatrix)==0&&MatrixError(childMatrix,child.transform.localToWorldMatrix)==0,"Object transform modified");
                child.GetComponent<Renderer>().GetPropertyBlock(block);Require(block.GetFloat("_AlignmentValidation")==123,"Renderer property block overwritten");
                for(int i=0;i<targets.Length;i++)Require(Difference(baseline[i],PixelGIDemo.Read(targets[i]))<.001f,"Within-cell group changed: "+targets[i].name);
                var correction=group.RenderOffset(pixel.Frame);Vector3 a=childMatrix.MultiplyPoint3x4(Vector3.zero),b=childMatrix.MultiplyPoint3x4(Vector3.one);
                Require(Mathf.Abs(Vector3.Distance(a,b)-Vector3.Distance(correction.MultiplyPoint3x4(a),correction.MultiplyPoint3x4(b)))<1e-5f,"Matrix distorted mesh");
                var before=pixel.Frame.View.MultiplyPoint3x4(root.transform.position);var after=pixel.Frame.View.MultiplyPoint3x4(correction.MultiplyPoint3x4(root.transform.position));Require(Mathf.Abs(before.z-after.z)<1e-5f,"View depth changed");
                root.transform.position=new Vector3(.6f*step.x,.4f*step.y,0);pixel.RenderNow();
                Require(ShiftError(baseline[0],PixelGIDemo.Read(pixel.Albedo),pixel.Albedo.width,pixel.Albedo.height,3)<.001f,"Cross-cell object did not shift exactly one output pixel");
                group.enabled=false;Require(MatrixError(group.RenderOffset(pixel.Frame),Matrix4x4.identity)==0,"Disabled group still snaps");group.enabled=true;
                root.transform.position=new Vector3(.1f*step.x,.1f*step.y,0);pixel.objectPixelSnap=false;pixel.RenderNow();var unsnapped=PixelGIDemo.Read(pixel.Albedo);
                root.transform.position=new Vector3(.4f*step.x,.4f*step.y,0);pixel.RenderNow();Require(Difference(unsnapped,PixelGIDemo.Read(pixel.Albedo))>.01f,"Camera bypass still snaps objects");pixel.objectPixelSnap=true;
                var anchor=new GameObject("Shared pivot");SceneManager.MoveGameObjectToScene(anchor,scene);anchor.transform.position=new Vector3(.23f,.17f,0);group.anchor=anchor.transform;
                camera.transform.rotation=Quaternion.Euler(21,37,5);pixel.RenderNow();correction=group.RenderOffset(pixel.Frame);var aligned=pixel.Frame.View.MultiplyPoint3x4(correction.MultiplyPoint3x4(anchor.transform.position));
                Require(Mathf.Abs(aligned.x/step.x-Mathf.Round(aligned.x/step.x))<1e-4f&&Mathf.Abs(aligned.y/step.y-Mathf.Round(aligned.y/step.y))<1e-4f,"Shared pivot not aligned in tilted view");
                camera.orthographic=false;pixel.RenderNow();Require(MatrixError(group.RenderOffset(pixel.Frame),Matrix4x4.identity)==0,"Perspective alignment should bypass");
            }
            finally{EditorSceneManager.ClosePreviewScene(scene);if(material)UnityEngine.Object.DestroyImmediate(material);}
        }
        static GameObject Cube(Transform parent,Material material,Vector3 position)
        {var go=GameObject.CreatePrimitive(PrimitiveType.Cube);SceneManager.MoveGameObjectToScene(go,parent.gameObject.scene);go.layer=29;go.transform.SetParent(parent,false);go.transform.localPosition=position;go.transform.localScale=new Vector3(1.37f,1.63f,1);go.GetComponent<Renderer>().sharedMaterial=material;return go;}
        static float MatrixError(Matrix4x4 a,Matrix4x4 b){float error=0;for(int i=0;i<16;i++)error=Mathf.Max(error,Mathf.Abs(a[i]-b[i]));return error;}
        static float Difference(Color[] a,Color[] b){float error=0;for(int i=0;i<a.Length;i++)error=Mathf.Max(error,Mathf.Abs(a[i].r-b[i].r),Mathf.Abs(a[i].g-b[i].g),Mathf.Abs(a[i].b-b[i].b),Mathf.Abs(a[i].a-b[i].a));return error;}
        static float ShiftError(Color[] a,Color[] b,int width,int height,int dx)
        {float error=0;for(int y=6;y<height-6;y++)for(int x=6;x<width-6-dx;x++){var u=a[y*width+x];var v=b[y*width+x+dx];error=Mathf.Max(error,Mathf.Abs(u.r-v.r),Mathf.Abs(u.g-v.g),Mathf.Abs(u.b-v.b),Mathf.Abs(u.a-v.a));}return error;}
        static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    }
}
