using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelCameraAlignmentSetup
    {
        static PixelCameraAlignmentSetup(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            const string marker="Library/PixelCamera.align-request";
            if(!File.Exists(marker)||EditorApplication.isCompiling||EditorApplication.isUpdating||EditorApplication.isPlayingOrWillChangePlaymode)return;
            File.Delete(marker);try{Run();}catch(Exception e){File.WriteAllText("Library/PixelCamera-alignment.txt",e.ToString());Debug.LogException(e);}
        }
        [MenuItem("Tools/TA/Pixel Render/Camera/Integrate and Verify Alignment")]
        public static void Run()
        {
            foreach(string name in new[]{"Hidden/TA/PixelBufferPreview","Hidden/TA/PixelConnectivityOutline","Hidden/TA/PixelToonLighting"})
            {
                var shader=Shader.Find(name);Require(shader,"Missing shader: "+name);var material=new Material(shader);
                try{for(int pass=0;pass<material.passCount;pass++)ShaderUtil.CompilePass(material,pass,true);}finally{UnityEngine.Object.DestroyImmediate(material);}
                Require(!ShaderUtil.ShaderHasError(shader),"Shader compilation failed: "+name);
            }
            Fixture();
            const string path="Assets/PixelRender/PixelRenderDemo.unity";
            var scene=SceneManager.GetSceneByPath(path);if(!scene.IsValid()||!scene.isLoaded)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            PixelCamera pixel=null;foreach(var root in scene.GetRootGameObjects()){pixel=root.GetComponentInChildren<PixelCamera>();if(pixel)break;}
            Require(pixel,"Missing sample camera");Undo.RecordObject(pixel,"Enable camera pixel alignment");pixel.cameraPixelSnap=true;pixel.informationScale=3;pixel.RenderNow();
            EditorUtility.SetDirty(pixel);EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);
            File.WriteAllText("Library/PixelCamera-alignment.txt","PASS: fixed camera transform/logical matrices; render inverses; rotated view XY grid and unchanged Z/rotation.\nPASS: within-cell Albedo/Normal/Depth/Connectivity/DirectRadiance/GI/Composite invariant with point lighting; nonzero direct and bounced energy.\nPASS: 1x/2x/3x/5x capture dimensions; cross-cell XY/diagonal/negative movement preserves shifted surface, depth, connectivity, AA and composite with GI disabled.\nPASS: threshold produces one output pixel; disabled and perspective bypass; resize/zoom update pixel size.\nEnabled Camera Pixel Snap and 3x information scale on sample camera; other camera/light/GI settings preserved.\n");
        }
        static void Fixture()
        {
            var scene=EditorSceneManager.NewPreviewScene();Material material=null;
            try
            {
                var go=new GameObject("Alignment fixture camera");go.SetActive(false);SceneManager.MoveGameObjectToScene(go,scene);
                var camera=go.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=3;camera.nearClipPlane=.1f;camera.farClipPlane=30;
                var pixel=go.AddComponent<PixelCamera>();pixel.followViewport=false;pixel.verticalResolution=64;pixel.informationScale=3;
                var lighting=go.AddComponent<PixelToonLighting>();lighting.giIntensity=0;lighting.connectivityAA=true;
                var gi=go.AddComponent<PixelScreenSpaceGI>();gi.giHeight=32;gi.rayCount=16;gi.raySteps=64;gi.radius=8;
                material=new Material(Shader.Find("TA/PixelRender/Toon"));material.SetColor("_BaseColor",new Color(.7f,.5f,.3f));material.SetColor("_EmissionColor",new Color(.12f,.06f,.02f));
                Cube(scene,material,new Vector3(0,0,1),new Vector3(1.5f,1.5f,1.5f));
                var floor=Cube(scene,material,new Vector3(0,-1.5f,2),new Vector3(9,.25f,9));floor.transform.rotation=Quaternion.Euler(-25,0,0);
                var wall=Cube(scene,material,new Vector3(2,0,2),new Vector3(.25f,5,7));wall.transform.rotation=Quaternion.Euler(0,-25,0);
                var lightObject=new GameObject("Fixture point light");SceneManager.MoveGameObjectToScene(lightObject,scene);var light=lightObject.AddComponent<Light>();light.type=LightType.Point;light.range=15;light.intensity=5;light.cullingMask=1<<29;light.transform.position=new Vector3(-1,2,-2);
                go.transform.position=new Vector3(0,0,-6);go.SetActive(true);pixel.RenderNow();
                var step=pixel.Frame.PixelWorldSize;
                camera.transform.position=new Vector3(.1f*step.x,.1f*step.y,-6);pixel.RenderNow();
                var frame=pixel.Frame;var targets=new[]{pixel.Albedo,pixel.WorldNormal,pixel.LinearDepth,pixel.Connectivity,lighting.DirectRadiance,gi.IndirectDiffuse,pixel.Output};
                var baseline=new Color[targets.Length][];for(int i=0;i<targets.Length;i++)baseline[i]=PixelGIDemo.Read(targets[i]);
                float direct=0,bounce=0;foreach(var c in baseline[4])direct+=c.r+c.g+c.b;foreach(var c in baseline[5])bounce+=c.r+c.g+c.b;
                Require(direct>1&&bounce>.001f,"Lighting/GI fixture has no energy: "+direct+", "+bounce);
                camera.transform.position=new Vector3(.4f*step.x,.4f*step.y,-6);var logical=camera.worldToCameraMatrix;var position=camera.transform.position;var rotation=camera.transform.rotation;pixel.RenderNow();
                Require(camera.transform.position==position&&camera.transform.rotation==rotation&&camera.worldToCameraMatrix==logical,"Logical camera changed");
                Require(MatrixError(frame.View,pixel.Frame.View)<1e-6f,"Within-cell view changed");
                for(int i=0;i<targets.Length;i++)Require(Difference(baseline[i],PixelGIDemo.Read(targets[i]))<1e-6f,"Within-cell target changed: "+targets[i].name);
                Require(MatrixError(pixel.Frame.View*pixel.Frame.InverseView,Matrix4x4.identity)<1e-5f,"View inverse mismatch");
                Require(MatrixError(pixel.Frame.GPUProjection*pixel.Frame.InverseGPUProjection,Matrix4x4.identity)<1e-5f,"Projection inverse mismatch");
                var oldClip=frame.ViewProjection.MultiplyPoint(Vector3.zero);camera.transform.position=new Vector3(.6f*step.x,.4f*step.y,-6);pixel.RenderNow();var newClip=pixel.Frame.ViewProjection.MultiplyPoint(Vector3.zero);
                Require(Mathf.Abs(Mathf.Abs(newClip.x-oldClip.x)*.5f*pixel.Output.width-1)<1e-4f,"Threshold did not move one output pixel");
                TranslationEquivariance(pixel,camera,lighting,gi,light);
                pixel.cameraPixelSnap=false;pixel.RenderNow();Require(!pixel.Frame.CameraSnapped&&MatrixError(pixel.Frame.View,camera.worldToCameraMatrix)<1e-6f,"Disabled snap changed view");
                camera.transform.rotation=Quaternion.Euler(21,37,5);pixel.cameraPixelSnap=true;pixel.RenderNow();
                var snap=pixel.Frame;logical=camera.worldToCameraMatrix;
                for(int row=0;row<4;row++)for(int column=0;column<4;column++)if(!(column==3&&(row==0||row==1)))Require(Mathf.Abs(snap.View[row,column]-logical[row,column])<1e-6f,"Snap changed rotation/Z");
                Require(Mathf.Abs(snap.View.m03/step.x-Mathf.Round(snap.View.m03/step.x))<1e-4f&&Mathf.Abs(snap.View.m13/step.y-Mathf.Round(snap.View.m13/step.y))<1e-4f,"Rotated camera not aligned in view XY");
                pixel.verticalResolution=96;pixel.RenderNow();Require(pixel.Frame.PixelWorldSize.y<step.y,"Resize did not update grid");
                camera.orthographicSize=6;pixel.RenderNow();Require(Mathf.Abs(pixel.Frame.PixelWorldSize.y-12f/96)<1e-5f,"Zoom did not update grid");
                camera.orthographic=false;pixel.RenderNow();Require(!pixel.Frame.CameraSnapped&&MatrixError(pixel.Frame.View,camera.worldToCameraMatrix)<1e-6f,"Perspective view was snapped");
            }
            finally{EditorSceneManager.ClosePreviewScene(scene);if(material)UnityEngine.Object.DestroyImmediate(material);}
        }
        static void TranslationEquivariance(PixelCamera pixel,Camera camera,PixelToonLighting lighting,PixelScreenSpaceGI gi,Light light)
        {
            gi.enabled=false;light.type=LightType.Directional;light.transform.rotation=Quaternion.Euler(35,-30,0);
            foreach(var orientation in new[]{Quaternion.identity,Quaternion.Euler(21,37,5)})
            foreach(int scale in new[]{1,2,3,5})
            {
                camera.transform.rotation=orientation;
                pixel.informationScale=scale;camera.transform.position=orientation*new Vector3(0,0,-6);pixel.RenderNow();
                Require(pixel.Albedo.width==pixel.Output.width*scale&&pixel.Albedo.height==pixel.Output.height*scale,"Noninteger capture dimensions");
                var step=pixel.Frame.PixelWorldSize;
                var targets=new[]{pixel.Albedo,pixel.WorldNormal,pixel.LinearDepth,pixel.Connectivity,lighting.AAConnectivity,pixel.Output};
                var baseline=new Color[targets.Length][];for(int i=0;i<targets.Length;i++)baseline[i]=PixelGIDemo.Read(targets[i]);
                foreach(var move in new[]{Vector2Int.right,Vector2Int.up,new Vector2Int(1,1),Vector2Int.left})
                {
                    camera.transform.position=orientation*new Vector3(move.x*step.x,move.y*step.y,-6);pixel.RenderNow();
                    for(int i=0;i<targets.Length;i++)
                    {
                        int factor=i<3?scale:1;
                        float error=ShiftError(baseline[i],PixelGIDemo.Read(targets[i]),targets[i].width,targets[i].height,-move.x*factor,-move.y*factor,4*factor);
                        Require(error<(i==2?.0001f:.005f),"Cross-cell mismatch: scale="+scale+" move="+move+" buffer="+targets[i].name+" maxError="+error);
                    }
                }
            }
            camera.transform.rotation=Quaternion.identity;pixel.informationScale=3;camera.transform.position=new Vector3(.6f*pixel.Frame.PixelWorldSize.x,.4f*pixel.Frame.PixelWorldSize.y,-6);pixel.RenderNow();
        }
        static float ShiftError(Color[] original,Color[] moved,int width,int height,int dx,int dy,int margin)
        {
            float error=0;
            for(int y=margin;y<height-margin;y++)for(int x=margin;x<width-margin;x++)
            {
                var a=original[y*width+x];var b=moved[(y+dy)*width+x+dx];
                error=Mathf.Max(error,Mathf.Abs(a.r-b.r),Mathf.Abs(a.g-b.g),Mathf.Abs(a.b-b.b),Mathf.Abs(a.a-b.a));
            }
            return error;
        }
        static GameObject Cube(Scene scene,Material material,Vector3 position,Vector3 scale)
        {var go=GameObject.CreatePrimitive(PrimitiveType.Cube);SceneManager.MoveGameObjectToScene(go,scene);go.layer=29;go.transform.position=position;go.transform.localScale=scale;go.GetComponent<Renderer>().sharedMaterial=material;return go;}
        static float MatrixError(Matrix4x4 a,Matrix4x4 b){float error=0;for(int i=0;i<16;i++)error=Mathf.Max(error,Mathf.Abs(a[i]-b[i]));return error;}
        static float Difference(Color[] a,Color[] b)
        {if(a.Length!=b.Length)return float.PositiveInfinity;float error=0;for(int i=0;i<a.Length;i++){Require(float.IsFinite(b[i].r+b[i].g+b[i].b+b[i].a),"Invalid buffer value");error=Mathf.Max(error,Mathf.Abs(a[i].r-b[i].r),Mathf.Abs(a[i].g-b[i].g),Mathf.Abs(a[i].b-b[i].b),Mathf.Abs(a[i].a-b[i].a));}return error;}
        static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    }
}
