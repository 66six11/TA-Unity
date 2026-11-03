using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelGIOptimization
    {
        const string Report="Library/PixelGI-optimization.txt";
        static PixelGIOptimization(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            const string request="Library/PixelGI.optimize-request";
            if(!File.Exists(request)||EditorApplication.isCompiling||EditorApplication.isUpdating||EditorApplication.isPlayingOrWillChangePlaymode)return;
            File.Delete(request);try{Run();}catch(Exception e){File.WriteAllText(Report,e.ToString());Debug.LogException(e);}
        }
        [MenuItem("Tools/TA/Pixel Render/GI/Optimize and Verify GI")]
        public static void Run()
        {
            foreach(string name in new[]{"Hidden/TA/PixelSSGI","Hidden/TA/PixelToonLighting"})
            {
                var shader=Shader.Find(name);var m=new Material(shader);
                try{for(int i=0;i<m.passCount;i++)ShaderUtil.CompilePass(m,i,true);}finally{UnityEngine.Object.DestroyImmediate(m);}
                Require(!ShaderUtil.ShaderHasError(shader),"Shader compilation failed: "+name);
            }
            Fixtures();
            const string path="Assets/PixelRender/PixelRenderDemo.unity";
            var preview=EditorSceneManager.OpenPreviewScene(path);
            try
            {
                var pixel=Find(preview);var gi=pixel.GetComponent<PixelScreenSpaceGI>();Configure(gi);pixel.RenderNow();
                var baseline=PixelGIDemo.Read(gi.IndirectDiffuse);float energy=0;
                foreach(var c in baseline){Require(float.IsFinite(c.r+c.g+c.b)&&c.r>=0&&c.g>=0&&c.b>=0,"Invalid GI");energy+=c.r+c.g+c.b;}
                Require(energy>.01f,"No GI after optimization");pixel.RenderNow();var repeat=PixelGIDemo.Read(gi.IndirectDiffuse);
                for(int i=0;i<baseline.Length;i++)Require(baseline[i]==repeat[i],"History dependence introduced");
                var black=new Texture2D(pixel.Albedo.width,pixel.Albedo.height,TextureFormat.RGBAHalf,false,true);
                try
                {
                    black.SetPixels(new Color[black.width*black.height]);black.Apply();gi.externalRadiance=black;pixel.RenderNow();
                    foreach(var c in PixelGIDemo.Read(gi.IndirectDiffuse))Require(c.r==0&&c.g==0&&c.b==0,"Black source generated energy");
                }
                finally{gi.externalRadiance=null;UnityEngine.Object.DestroyImmediate(black);}
                gi.giHeight=45;pixel.RenderNow();Require(gi.IndirectDiffuse.height==45,"GI resize failed");
                gi.enabled=false;Require(!gi.RawGI&&!gi.IndirectDiffuse,"GI buffers leaked");gi.enabled=true;pixel.RenderNow();Require(gi.IndirectDiffuse,"GI re-enable failed");
            }
            finally{EditorSceneManager.ClosePreviewScene(preview);}
            var scene=SceneManager.GetSceneByPath(path);if(!scene.IsValid()||!scene.isLoaded)scene=EditorSceneManager.OpenScene(path,OpenSceneMode.Additive);
            var camera=Find(scene);var settings=camera.GetComponent<PixelScreenSpaceGI>();Undo.RecordObject(settings,"Optimize GI quality");Configure(settings);camera.RenderNow();
            const string images="Assets/PixelRender/Preview/GIOptimized";Directory.CreateDirectory(images);
            PixelGIDemo.Write(settings.RawGI,images+"/RawGI.png");PixelGIDemo.Write(settings.IndirectDiffuse,images+"/FilteredGI.png");PixelGIDemo.Write(camera.Output,images+"/Composite.png");
            EditorUtility.SetDirty(settings);EditorSceneManager.MarkSceneDirty(scene);EditorSceneManager.SaveScene(scene);AssetDatabase.Refresh();
            File.WriteAllText(Report,"PASS: SSGI and lighting shaders compile.\nPASS: synthetic large-step crossing recovered by refinement; beyond-radius surface rejected.\nPASS: depth/normal splits do not mix in joint bilateral reconstruction or spatial denoising.\nPASS: finite nonnegative cottage GI; black input zero; deterministic repeat; resize/release/re-enable.\nApplied: 24 rays, 64 steps, 5 refinement steps, 0.12 thickness; GI resolution and lighting unchanged.\n");
        }
        static void Configure(PixelScreenSpaceGI gi)
        {gi.rayCount=24;gi.raySteps=64;gi.refinementSteps=5;gi.thickness=.12f;gi.filterDepthSigma=.15f;gi.reconstructionDepthSigma=.15f;gi.spatialDenoise=true;}
        static PixelCamera Find(Scene scene)
        {foreach(var root in scene.GetRootGameObjects()){var p=root.GetComponentInChildren<PixelCamera>();if(p)return p;}return null;}
        static void Fixtures()
        {
            const int w=32;var m=new Material(Shader.Find("Hidden/TA/PixelSSGI"));var previous=RenderTexture.active;
            var depth=new Texture2D(w,w,TextureFormat.RGBAFloat,false,true);var normal=new Texture2D(w,w,TextureFormat.RGBAFloat,false,true);
            var color=new Texture2D(w,w,TextureFormat.RGBAFloat,false,true);var albedo=new Texture2D(w,w,TextureFormat.RGBAFloat,false,true);
            var low=new Texture2D(4,4,TextureFormat.RGBAFloat,false,true);
            var output=new RenderTexture(w,w,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear);output.Create();
            foreach(var t in new Texture[]{depth,normal,color,albedo,low,output}){t.filterMode=FilterMode.Point;t.wrapMode=TextureWrapMode.Clamp;}
            try
            {
                var d=new Color[w*w];var n=new Color[w*w];var c=new Color[w*w];var a=new Color[w*w];
                for(int i=0;i<a.Length;i++)a[i]=Color.white;albedo.SetPixels(a);albedo.Apply();
                var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Ortho(-4,4,-4,4,.1f,10),true);
                m.SetMatrix("_Projection",projection);m.SetMatrix("_InverseProjection",projection.inverse);m.SetMatrix("_WorldToView",Matrix4x4.identity);
                m.SetTexture("_DepthBuffer",depth);m.SetTexture("_NormalBuffer",normal);m.SetTexture("_Radiance",color);m.SetTexture("_AlbedoBuffer",albedo);
                m.SetVector("_InformationSize",new Vector4(w,w,1f/w,1f/w));m.SetVector("_GIStep",new Vector4(1f/w,1f/w,0,0));
                m.SetInt("_RayCount",1);m.SetInt("_RaySteps",8);m.SetFloat("_Radius",5);m.SetFloat("_Thickness",.01f);m.SetFloat("_Bias",.04f);
                int center=16*w+16;
                for(int i=0;i<d.Length;i++){d[i]=new Color(4,0,0,1);n[i]=new Color(0,0,1,1);c[i]=Color.white;}
                d[center]=new Color(2,0,0,1);n[center]=new Color(0,0,-1,1);c[center]=Color.black;
                Set(depth,d);Set(normal,n);Set(color,c);m.SetInt("_RefinementSteps",0);Graphics.Blit(color,output,m,0);
                float coarse=PixelGIDemo.Read(output)[center].r;m.SetInt("_RefinementSteps",8);Graphics.Blit(color,output,m,0);float refined=PixelGIDemo.Read(output)[center].r;
                Require(coarse==0&&refined>.5f,"Crossing refinement fixture failed: "+coarse+" -> "+refined);
                for(int i=0;i<d.Length;i++)if(i!=center)d[i].r=8;Set(depth,d);Graphics.Blit(color,output,m,0);Require(PixelGIDemo.Read(output)[center].r==0,"Out-of-radius radiance hit");
                m.SetFloat("_View",0);m.SetVector("_GITextureSize",new Vector4(4,4,.25f,.25f));m.SetFloat("_GIUpsampleSigma",.15f);m.SetFloat("_FilterSigma",.15f);
                var small=new Color[16];for(int y=0;y<4;y++)for(int x=0;x<4;x++)small[y*4+x]=x<2?Color.red:Color.blue;Set(low,small);m.SetTexture("_FilteredGI",low);m.SetTexture("_RawGI",color);
                for(int mode=0;mode<2;mode++)
                {
                    for(int y=0;y<w;y++)for(int x=0;x<w;x++)
                    {int i=y*w+x;bool left=x<16;d[i]=new Color(mode==0&&!left?8:2,0,0,1);n[i]=mode==1&&!left?new Color(1,0,0,1):new Color(0,0,1,1);c[i]=left?Color.red:Color.blue;}
                    Set(depth,d);Set(normal,n);Set(color,c);
                    foreach(int pass in new[]{1,2})
                    {
                        Graphics.Blit(color,output,m,pass);var result=PixelGIDemo.Read(output);
                        for(int y=0;y<w;y++)for(int x=0;x<w;x++)Require(x<16?result[y*w+x].b==0:result[y*w+x].r==0,"Reconstruction/denoise crossed surface boundary");
                        Require(result[8*w+8].r>.9f&&result[8*w+24].b>.9f,"Valid constant GI lost");
                    }
                }
            }
            finally{RenderTexture.active=previous;foreach(var t in new UnityEngine.Object[]{depth,normal,color,albedo,low,m})UnityEngine.Object.DestroyImmediate(t);output.Release();UnityEngine.Object.DestroyImmediate(output);}
        }
        static void Set(Texture2D texture,Color[] values){texture.SetPixels(values);texture.Apply();}
        static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
    }
}
