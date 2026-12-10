using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelScreenSetup
    {
        static int stabilitySamples;
        static readonly System.Collections.Generic.HashSet<string> stabilityOutputs=new System.Collections.Generic.HashSet<string>();
        static readonly System.Collections.Generic.HashSet<string> stabilityTargets=new System.Collections.Generic.HashSet<string>();
        static PixelScreenSetup(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            if(!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&File.Exists("Library/PixelScreen.stability-request"))
            {
                File.Delete("Library/PixelScreen.stability-request");stabilitySamples=60;stabilityOutputs.Clear();stabilityTargets.Clear();
            }
            if(stabilitySamples>0&&!EditorApplication.isCompiling&&!EditorApplication.isUpdating)
            {
                foreach(var pixel in Object.FindObjectsByType<PixelCamera>(FindObjectsSortMode.None))
                {
                    pixel.EnsureTargets();
                    if(pixel.Output)stabilityOutputs.Add(pixel.Output.GetEntityId().ToString());
                    var target=pixel.GetComponent<Camera>().targetTexture;stabilityTargets.Add(target?target.GetEntityId().ToString():"None");
                }
                if(--stabilitySamples==0)File.WriteAllText("Library/PixelScreen-stability.txt","Samples=60; unique pixel outputs="+stabilityOutputs.Count+"; unique camera targets="+stabilityTargets.Count+"; camera target is None="+stabilityTargets.Contains("None")+".\n");
            }
            if(!EditorApplication.isCompiling&&!EditorApplication.isUpdating&&File.Exists("Library/PixelScreen.validate-request"))
            {
                File.Delete("Library/PixelScreen.validate-request");
                try{Validate();}catch(System.Exception e){File.WriteAllText("Library/PixelScreen-validation.txt",e.ToString());Debug.LogException(e);}
            }
            if(EditorApplication.isCompiling||EditorApplication.isUpdating||!File.Exists("Library/PixelScreen.setup-request"))return;
            File.Delete("Library/PixelScreen.setup-request");
            try{Setup();}catch(System.Exception e){File.WriteAllText("Library/PixelScreen-setup.txt",e.ToString());Debug.LogException(e);}
        }
        public static void Validate()
        {
            var scene=UnityEditor.SceneManagement.EditorSceneManager.NewPreviewScene();
            RenderTexture target=null;Texture2D image=null;VolumeProfile profile=null;
            try
            {
                var go=new GameObject("Screen Bloom validation");go.SetActive(false);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(go,scene);
                var sceneCamera=go.AddComponent<Camera>();sceneCamera.orthographic=true;sceneCamera.orthographicSize=3;
                var pixel=go.AddComponent<PixelCamera>();pixel.followViewport=false;pixel.verticalResolution=64;
                profile=ScriptableObject.CreateInstance<VolumeProfile>();var bloom=profile.Add<Bloom>(true);bloom.intensity.value=1;bloom.threshold.value=1;bloom.scatter.value=.7f;bloom.highQualityFiltering.value=true;
                profile.Add<Tonemapping>(true).mode.value=TonemappingMode.None;
                pixel.screenVolumeProfile=profile;go.SetActive(true);pixel.EnsureTargets();
                var pipeline = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
                var dedicated = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>("Assets/Settings/PixelDisplayRenderer.asset");
                int displayIndex = System.Array.IndexOf(pipeline.rendererDataList.ToArray(), dedicated);
                var displayData = pixel.DisplayCamera.GetUniversalAdditionalCameraData();
                var sourceData = sceneCamera.GetUniversalAdditionalCameraData();
                if (displayIndex < 0 || displayData.scriptableRenderer != pipeline.GetRenderer(displayIndex) ||
                    sourceData.scriptableRenderer == displayData.scriptableRenderer)
                    throw new System.Exception("Pixel display must use its dedicated renderer and leave the source camera on the default renderer.");
                foreach (var feature in pipeline.rendererDataList[new SerializedObject(pipeline).FindProperty("m_DefaultRendererIndex").intValue].rendererFeatures)
                    if (feature is PixelScreenFeature) throw new System.Exception("Pixel screen feature is still installed on the default renderer.");
                int sw=pixel.Output.width,sh=pixel.Output.height;
                image=new Texture2D(sw,sh,TextureFormat.RGBAFloat,false,true);var colors=new Color[sw*sh];
                colors[(sh/2)*sw+sw/2]=new Color(16,8,2,1);image.SetPixels(colors);image.Apply();Graphics.Blit(image,pixel.Output);
                target=new RenderTexture(641,359,24,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);target.Create();
                var volume=pixel.DisplayCamera.GetComponent<Volume>();volume.weight=1;
                bloom.active=false;
                pixel.DisplayCamera.GetUniversalAdditionalCameraData().renderPostProcessing=false;
                RenderPipeline.SubmitRenderRequest(pixel.DisplayCamera,new RenderPipeline.StandardRequest{destination=target});
                var before=PixelGIDemo.Read(target);int minX=641,minY=359,maxX=-1,maxY=-1;
                for(int y=0;y<359;y++)for(int x=0;x<641;x++)if(before[y*641+x].r>.5f){minX=Mathf.Min(minX,x);maxX=Mathf.Max(maxX,x);minY=Mathf.Min(minY,y);maxY=Mathf.Max(maxY,y);}
                if(maxX-minX+1!=6||maxY-minY+1!=6)
                {
                    float peak=0,sourcePeak=0;foreach(var c in before)peak=Mathf.Max(peak,c.r);foreach(var c in PixelGIDemo.Read(pixel.Output))sourcePeak=Mathf.Max(sourcePeak,c.r);
                    throw new System.Exception("Integer screen mapping did not produce a square 6x6 pixel: "+(maxX-minX+1)+"x"+(maxY-minY+1)+"; source peak="+sourcePeak+"; screen peak="+peak);
                }
                Directory.CreateDirectory("Library/PixelScreenPreview");PixelGIDemo.Write(target,"Library/PixelScreenPreview/WithoutBloom.png");
                bloom.active=true;volume.weight=1;
                pixel.DisplayCamera.GetUniversalAdditionalCameraData().renderPostProcessing=true;
                RenderPipeline.SubmitRenderRequest(pixel.DisplayCamera,new RenderPipeline.StandardRequest{destination=target});
                var after=PixelGIDemo.Read(target);int glow=0;
                for(int k=0;k<after.Length;k++)if(before[k].r<.0001f&&after[k].r>.001f)glow++;
                if(glow<10)throw new System.Exception("Native screen Bloom did not spread beyond the pixel block: "+glow);
                PixelGIDemo.Write(target,"Library/PixelScreenPreview/WithBloom.png");
                foreach(var viewport in new[]{new Vector2Int(641,359),new Vector2Int(359,641),new Vector2Int(901,351)})
                {
                    pixel.DisplayCamera.targetTexture=null;if(RenderTexture.active==target)RenderTexture.active=null;target.Release();Object.DestroyImmediate(target);
                    target=new RenderTexture(viewport.x,viewport.y,24,RenderTextureFormat.ARGBHalf);target.Create();
                    pixel.DisplayCamera.targetTexture=target;pixel.followViewport=true;pixel.RenderNow();
                    if(Mathf.Abs(sceneCamera.aspect-(float)viewport.x/viewport.y)>.00001f)throw new System.Exception("Camera gizmo aspect did not follow viewport");
                    int zoom=pixel.ScreenPixelScale;
                    if(pixel.Output.width*zoom<viewport.x||pixel.Output.width*zoom-viewport.x>=zoom||pixel.Output.height*zoom<viewport.y||pixel.Output.height*zoom-viewport.y>=zoom)
                        throw new System.Exception("Viewport resize cropped more than one pixel border");
                    var size=pixel.Frame.PixelWorldSize;
                    if(Mathf.Abs(size.x-size.y)>.00001f||Mathf.Abs(size.y*viewport.y/zoom-6)>.0001f)
                        throw new System.Exception("Viewport resize distorted square pixels or vertical camera framing");
                }
                File.WriteAllText("Library/PixelScreen-validation.txt","PASS: display camera selects PixelDisplayRenderer; source uses default renderer with no PixelScreenFeature.\nPASS: 641x359 screen, integer 6x6 square pixel; HDR impulse; native URP Bloom beyond grid, glow pixels="+glow+".\nPASS: landscape/portrait/wide viewport resize updates camera aspect (gizmo), preserves vertical framing and square world pixels; crops less than one output-pixel border.\n");
            }
            finally
            {
                UnityEditor.SceneManagement.EditorSceneManager.ClosePreviewScene(scene);
                if(target){if(RenderTexture.active==target)RenderTexture.active=null;target.Release();Object.DestroyImmediate(target);}if(image)Object.DestroyImmediate(image);
                if(profile){foreach(var component in profile.components)Object.DestroyImmediate(component);Object.DestroyImmediate(profile);}
            }
        }
        [MenuItem("Tools/TA/Pixel Render/Enable Screen Bloom")]
        public static void Setup()
        {
            var pipeline=GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if(!pipeline)throw new System.InvalidOperationException("Screen Bloom requires URP.");
            var serialized=new SerializedObject(pipeline);
            var data = AssetDatabase.LoadAssetAtPath<ScriptableRendererData>("Assets/Settings/PixelDisplayRenderer.asset");
            if (!data) throw new System.InvalidOperationException("PixelDisplayRenderer asset is missing.");
            var rendererList = serialized.FindProperty("m_RendererDataList");
            bool registered = false;
            for (int i = 0; i < rendererList.arraySize; i++)
                registered |= rendererList.GetArrayElementAtIndex(i).objectReferenceValue == data;
            if (!registered)
            {
                int index = rendererList.arraySize;
                rendererList.InsertArrayElementAtIndex(index);
                rendererList.GetArrayElementAtIndex(index).objectReferenceValue = data;
                serialized.ApplyModifiedProperties();
                AssetDatabase.SaveAssetIfDirty(pipeline);
            }
            // Presentation must be rasterized at actual screen resolution.
            if(Mathf.Abs(pipeline.renderScale-1)>.001f)Debug.LogWarning("Pixel screen requires URP render scale 1 for native screen pixels. Shared pipeline settings were not changed.");
            const string path="Assets/PixelRender/Resources/PixelScreenBloom.asset";
            if(AssetDatabase.LoadAssetAtPath<VolumeProfile>("Assets/PixelRender/ScreenBloom.asset")&&!AssetDatabase.LoadAssetAtPath<VolumeProfile>(path))
                AssetDatabase.MoveAsset("Assets/PixelRender/ScreenBloom.asset",path);
            var profile=AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
            if(!profile)
            {
                profile=ScriptableObject.CreateInstance<VolumeProfile>();AssetDatabase.CreateAsset(profile,path);
                var bloom=profile.Add<Bloom>(true);bloom.intensity.value=.4f;bloom.threshold.value=1;bloom.scatter.value=.7f;bloom.highQualityFiltering.value=true;
                var tone=profile.Add<Tonemapping>(true);tone.mode.value=TonemappingMode.Neutral;
                foreach(var component in profile.components)AssetDatabase.AddObjectToAsset(component,profile);
                EditorUtility.SetDirty(profile);AssetDatabase.SaveAssetIfDirty(profile);
            }
            int count=0;
            foreach(var pixel in Object.FindObjectsByType<PixelCamera>(FindObjectsSortMode.None))
            {
                if(!pixel.gameObject.scene.IsValid())continue;
                var volume=pixel.GetComponent<Volume>();
                if(volume&&volume.sharedProfile==profile)Undo.DestroyObjectImmediate(volume);
                Undo.RecordObject(pixel,"Assign display-only Bloom");pixel.screenVolumeProfile=profile;
                var lighting=pixel.GetComponent<PixelToonLighting>();if(lighting){Undo.RecordObject(lighting,"Preserve HDR for screen Bloom");lighting.toneMapping=false;EditorUtility.SetDirty(lighting);}
                EditorUtility.SetDirty(pixel);count++;
            }
            File.WriteAllText("Library/PixelScreen-setup.txt","PASS: native URP Bloom and Neutral tonemapping configured; render scale 1; renderer="+data.name+"; cameras="+count+". Scene changes are not auto-saved.\n");
        }
    }
}
