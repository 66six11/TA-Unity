using System;
using System.IO;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace TA.PixelRender.Editor
{
    [InitializeOnLoad]
    public static class PixelTrailValidation
    {
        static PixelTrailValidation(){EditorApplication.update+=Poll;}
        static void Poll()
        {
            if(EditorApplication.isCompiling||EditorApplication.isUpdating)return;
            if(!EditorApplication.isPlaying&&!EditorApplication.isPlayingOrWillChangePlaymode&&File.Exists("Library/PixelTrail.persist-request"))
            {
                var pending=SceneManager.GetSceneByPath(File.ReadAllText("Library/PixelTrail.persist-request").Trim());
                if(pending.IsValid()&&pending.isLoaded)
                {
                    bool changed=false;
                    foreach(var root in pending.GetRootGameObjects())
                    foreach(var demo in root.GetComponentsInChildren<PixelMotionDemo>(true))
                        if(!demo.GetComponent<PixelTrailEmitter>()){Undo.AddComponent<PixelTrailEmitter>(demo.gameObject);changed=true;}
                    if(changed)EditorSceneManager.MarkSceneDirty(pending);
                    File.Delete("Library/PixelTrail.persist-request");
                }
            }
            if(File.Exists("Library/PixelTrail.migrate-request"))
            {
                string settings=File.ReadAllText("Library/PixelTrail.migrate-request");
                File.Delete("Library/PixelTrail.migrate-request");
                if(EditorApplication.isPlaying)File.WriteAllText("Library/PixelTrail.persist-request",SceneManager.GetActiveScene().path);
                foreach(var root in SceneManager.GetActiveScene().GetRootGameObjects())
                {
                    foreach(var camera in root.GetComponentsInChildren<PixelCamera>())
                    {
                        var effect=camera.GetComponent<PixelSubpixelTrail>();if(!effect)effect=camera.gameObject.AddComponent<PixelSubpixelTrail>();
                        if(settings.TrimStart().StartsWith("{"))JsonUtility.FromJsonOverwrite(settings,effect);
                    }
                    foreach(var actor in root.GetComponentsInChildren<PixelRigidAnimation>())
                        if(!actor.GetComponent<PixelTrailEmitter>())actor.gameObject.AddComponent<PixelTrailEmitter>();
                }
                File.WriteAllText("Library/PixelTrail-migration.txt","PASS: live camera/emitters migrated without stopping Play or saving the scene.\n");
            }
            if(File.Exists("Library/PixelTrail.inspect-request"))
            {
                File.Delete("Library/PixelTrail.inspect-request");var report=new System.Text.StringBuilder();
                report.AppendLine("Play="+Application.isPlaying);
                foreach(var root in SceneManager.GetActiveScene().GetRootGameObjects())
                {
                    foreach(var emitter in root.GetComponentsInChildren<PixelTrailEmitter>(true))report.AppendLine("Emitter="+emitter.name+" enabled="+emitter.isActiveAndEnabled);
                    foreach(var pixel in root.GetComponentsInChildren<PixelCamera>())
                    {
                        var effect=pixel.GetComponent<PixelSubpixelTrail>();
                        report.AppendLine("Camera="+pixel.name+" view="+pixel.view+" effect="+(effect?effect.enabled.ToString():"missing")+" supported="+(effect&&effect.CameraSupported)+" generations="+(effect?effect.GenerationCount:0)+" published="+(effect?effect.PublishedCount:0));
                        if(effect&&effect.LatestDepth)
                        {
                            int covered=0;foreach(var c in Read(effect.LatestDepth))if(c.a>.5f)covered++;
                            report.AppendLine("Latest cached coverage="+covered);
                        }
                        if(pixel.Output)
                        {
                            int visible=0;foreach(var c in Read(pixel.Output))if(c.r>.001f||c.g>.001f||c.b>.001f)visible++;
                            report.AppendLine("Output nonblack="+visible);Directory.CreateDirectory("Library/TextureTrailPreview");PixelGIDemo.Write(pixel.Output,"Library/TextureTrailPreview/LiveScene.png");
                        }
                    }
                }
                File.WriteAllText("Library/PixelTrail-live.txt",report.ToString());
            }
            if(!File.Exists("Library/PixelTrail.validate-request"))return;
            File.Delete("Library/PixelTrail.validate-request");
            try{Run();}catch(Exception e){File.WriteAllText("Library/PixelTrail-validation.txt",e.ToString());Debug.LogException(e);}
        }
        static void Require(bool condition,string message){if(!condition)throw new Exception(message);}
        static Color[] Read(RenderTexture rt)=>PixelGIDemo.Read(rt);
        static float Error(Color[] a,Color[] b){Require(a.Length==b.Length,"Texture size mismatch");float error=0;for(int i=0;i<a.Length;i++)for(int c=0;c<4;c++)error=Mathf.Max(error,Mathf.Abs(a[i][c]-b[i][c]));return error;}
        static int Residuals(Color[] colors){int count=0;foreach(var c in colors)if(c.r>.01f&&c.b>.01f)count++;return count;}
        [MenuItem("Tools/TA/Pixel Render/Trail/Validate Texture Cache")]
        public static void Run()
        {
            var scene=EditorSceneManager.NewPreviewScene();Material material=null;
            try
            {
                var go=new GameObject("Independent trail validation");go.SetActive(false);SceneManager.MoveGameObjectToScene(go,scene);
                var camera=go.AddComponent<Camera>();camera.orthographic=true;camera.orthographicSize=3;camera.backgroundColor=Color.blue;go.transform.position=new Vector3(0,0,-6);
                var pixel=go.AddComponent<PixelCamera>();pixel.verticalResolution=64;pixel.informationScale=3;pixel.outlineEnabled=false;
                var trail=go.AddComponent<PixelSubpixelTrail>();trail.updateRate=2;trail.lifetimeFrames=2;trail.previewInEditMode=true;trail.SampleTimeOverride=0;
                var lighting=go.AddComponent<PixelToonLighting>();lighting.ambientColor=Color.white;lighting.ambientIntensity=1;lighting.directIntensity=0;lighting.toneMapping=false;lighting.connectivityAA=false;
                var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);SceneManager.MoveGameObjectToScene(cube,scene);cube.layer=29;cube.transform.localScale=new Vector3(.16f,.6f,.1f);
                material=new Material(Shader.Find("TA/PixelRender/Toon"));Require(material&&material.FindPass("PixelSurface")>=0,"Body surface shader/pass missing");material.SetColor("_BaseColor",Color.red);cube.GetComponent<Renderer>().sharedMaterial=material;
                var emitter=cube.AddComponent<PixelTrailEmitter>();emitter.teleportDistance=100;cube.AddComponent<PixelSnapGroup>();go.SetActive(true);
                // No PixelAnimationClock exists. Publication and lifetime belong to the effect.
                cube.transform.position=Vector3.left*.28125f;pixel.RenderNow();
                cube.transform.position=Vector3.right*.28125f;trail.SampleTimeOverride=.5;pixel.RenderNow();
                Require(!pixel.RigidPresentationActive&&trail.GenerationCount==1,"Trail requires an animation clock");
                Require(Residuals(Read(pixel.Albedo))>0,"Cached trail missing from pre-light albedo");
                int published=trail.PublishedCount;var cached=Read(trail.LatestDepth);var stable=Read(pixel.Output);var albedo=Read(pixel.Albedo);
                for(int y=0;y<pixel.Output.height;y++)for(int x=0;x<pixel.Output.width;x++)
                {
                    int c=(y*pixel.InformationScale+pixel.InformationScale/2)*pixel.Albedo.width+x*pixel.InformationScale+pixel.InformationScale/2;
                    if(albedo[c].r>.01f&&albedo[c].b>.01f)Require(stable[y*pixel.Output.width+x].r>.01f,"Non-body residual was erased by an oversized protection mask");
                }
                trail.SampleTimeOverride=.75;pixel.RenderNow();Require(trail.PublishedCount==published&&Error(cached,Read(trail.LatestDepth))==0,"Generation was rewritten while alive");Require(Error(stable,Read(pixel.Output))<.0001f,"Trail changed inside publication interval");
                trail.SampleTimeOverride=1;pixel.RenderNow();Require(trail.GenerationCount==1&&Error(cached,Read(trail.LatestDepth))==0,"Old generation attributes changed at next tick");
                // Attributes remain immutable; temporal classes may step only at the effect tick.
                stable=Read(pixel.Output);
                // Camera offset sampling moves the output, never the stored texture.
                float step=pixel.Frame.PixelWorldSize.x;camera.transform.position+=Vector3.right*(step*2);pixel.RenderNow();
                Require(Error(cached,Read(trail.LatestDepth))==0&&trail.PublishedCount==published,"Camera movement republished history");
                Require(Error(stable,Read(pixel.Output))>.01f,"Trail/scene failed to move with camera");
                ShiftMatches(stable,Read(pixel.Output),pixel.Output.width,pixel.Output.height,2,0);
                camera.transform.position=new Vector3(0,0,-6);pixel.RenderNow();Require(Error(stable,Read(pixel.Output))<.0001f,"Camera round trip changed pixels");
                camera.transform.position+=Vector3.up*(step*2);pixel.RenderNow();ShiftMatches(stable,Read(pixel.Output),pixel.Output.width,pixel.Output.height,0,2);
                camera.transform.position=new Vector3(0,0,-6);pixel.RenderNow();
                var oldDepth=Read(pixel.LinearDepth);camera.transform.position+=Vector3.forward*.5f;pixel.RenderNow();var shiftedDepth=Read(pixel.LinearDepth);
                Require(Error(cached,Read(trail.LatestDepth))==0,"Axial camera movement rewrote cache");
                for(int k=0;k<oldDepth.Length;k++)if(oldDepth[k].a>.5f)Require(Mathf.Abs(oldDepth[k].r-shiftedDepth[k].r-.5f)<.002f,"Axial camera offset failed to update eye depth");
                camera.transform.position=new Vector3(0,0,-6);
                trail.SampleTimeOverride=1.5;pixel.RenderNow();Require(trail.GenerationCount==0,"Generation did not expire exactly at its own effect tick");
                // Frame holding remains functional with the trail disabled.
                var clock=go.AddComponent<PixelAnimationClock>();clock.previewInEditMode=true;clock.presentationRate=2;clock.SampleTimeOverride=2;
                var actor=cube.AddComponent<PixelRigidAnimation>();trail.enabled=false;cube.transform.position=Vector3.zero;pixel.RenderNow();var held=Read(pixel.Albedo);
                clock.SampleTimeOverride=2.25;cube.transform.position=Vector3.right*.2f;pixel.RenderNow();Require(Error(held,Read(pixel.Albedo))<.0001f,"Animation clock depends on trail component");
                clock.enabled=false;pixel.RenderNow();Require(Error(held,Read(pixel.Albedo))>.01f,"Animation clock bypass failed");
                // Fast linear motion and coarse rotation budgets must still publish coverage.
                trail.enabled=true;trail.ResetHistory();trail.SampleTimeOverride=3;cube.transform.position=Vector3.left*.8f;pixel.RenderNow();
                trail.SampleTimeOverride=3.5;cube.transform.position=Vector3.right*.8f;pixel.RenderNow();Require(trail.GenerationCount==1&&Residuals(Read(pixel.Albedo))>0,"Long motion segment dropped");
                int iw=pixel.Albedo.width,ih=pixel.Albedo.height;var path=Read(pixel.Albedo);Require(path[(ih/2)*iw+iw/2].a>.5f,"Fast trajectory midpoint is empty");
                trail.ResetHistory();trail.maxSubdivisions=1;trail.SampleTimeOverride=4;cube.transform.position=Vector3.zero;cube.transform.rotation=Quaternion.identity;pixel.RenderNow();
                trail.SampleTimeOverride=4.5;cube.transform.rotation=Quaternion.Euler(0,0,80);pixel.RenderNow();Require(trail.GenerationCount==1,"Curvature budget dropped entire path");
                // Foreground depth occludes the history, and actual body pixels are identical.
                var wall=GameObject.CreatePrimitive(PrimitiveType.Cube);SceneManager.MoveGameObjectToScene(wall,scene);wall.layer=29;wall.transform.position=new Vector3(0,0,-1);wall.transform.localScale=new Vector3(3,3,.1f);wall.GetComponent<Renderer>().sharedMaterial=material;
                trail.enabled=false;pixel.RenderNow();var foreground=Read(pixel.Output);trail.enabled=true;trail.SampleTimeOverride=5;cube.transform.position=Vector3.left*.3f;pixel.RenderNow();trail.SampleTimeOverride=5.5;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();Require(Error(foreground,Read(pixel.Output))<.0001f,"Trail leaked through foreground");UnityEngine.Object.DestroyImmediate(wall);
                pixel.outlineEnabled=true;lighting.connectivityAA=true;trail.enabled=false;pixel.RenderNow();var baseOut=Read(pixel.Output);var baseDepth=Read(pixel.LinearDepth);trail.enabled=true;
                trail.SampleTimeOverride=6;cube.transform.position=Vector3.left*.3f;pixel.RenderNow();trail.SampleTimeOverride=6.5;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();
                trail.enabled=false;pixel.RenderNow();baseOut=Read(pixel.Output);baseDepth=Read(pixel.LinearDepth);trail.enabled=true;trail.SampleTimeOverride=7;cube.transform.position=Vector3.left*.3f;pixel.RenderNow();trail.SampleTimeOverride=7.5;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();
                var result=Read(pixel.Output);int s=pixel.InformationScale,w=pixel.Output.width;
                for(int y=0;y<pixel.Output.height;y++)for(int x=0;x<w;x++)if(baseDepth[(y*s+s/2)*pixel.Albedo.width+x*s+s/2].a>.5)Require(baseOut[y*w+x]==result[y*w+x],"Displayed body was modified");
                // Only displayed body pixels are protected; outlines and neighbors are deliberately excluded.
                trail.enabled=false;pixel.RenderNow();baseOut=Read(pixel.Output);baseDepth=Read(pixel.LinearDepth);
                var gi=go.AddComponent<PixelScreenSpaceGI>();gi.giHeight=32;gi.rayCount=4;gi.raySteps=8;
                pixel.RenderNow();baseOut=Read(pixel.Output);var originalGI=Read(gi.IndirectDiffuse);
                trail.enabled=true;trail.SampleTimeOverride=8;cube.transform.position=Vector3.left*.3f;pixel.RenderNow();trail.SampleTimeOverride=8.5;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();result=Read(pixel.Output);
                Require(Error(originalGI,Read(gi.IndirectDiffuse))<.00001f,"Cached residual contaminated GI input");
                for(int y=0;y<pixel.Output.height;y++)for(int x=0;x<w;x++)
                {
                    int index=y*w+x;bool protect=baseDepth[(y*s+s/2)*pixel.Albedo.width+x*s+s/2].a>.5;
                    if(protect)Require(baseOut[index]==result[index],"Original body output changed with cached trail and GI");
                }
                Directory.CreateDirectory("Library/TextureTrailPreview");PixelGIDemo.Write(pixel.Output,"Library/TextureTrailPreview/Composite.png");PixelGIDemo.Write(trail.LatestDepth,"Library/TextureTrailPreview/CachedDepth.png");
                // Independently configurable rates; toggling body holding does not clear the effect.
                gi.enabled=false;trail.ResetHistory();trail.updateRate=4;clock.presentationRate=1;clock.enabled=true;actor.ResetHistory();
                clock.SampleTimeOverride=10;trail.SampleTimeOverride=10;cube.transform.position=Vector3.left*.3f;pixel.RenderNow();
                clock.SampleTimeOverride=10.25;trail.SampleTimeOverride=10.25;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();
                Require(actor.TryGetFrame(10,out var independentlyHeld)&&independentlyHeld.position.x<0&&trail.GenerationCount==1,"Effect rate was coupled to animation rate");
                clock.enabled=false;pixel.RenderNow();Require(trail.GenerationCount==1,"Disabling clock cleared independent cache");
                // A feature never visible at the body's point sample must not create a conservative-only halo.
                trail.ResetHistory();trail.updateRate=2;pixel.informationScale=1;pixel.outlineEnabled=false;lighting.connectivityAA=false;
                cube.transform.localScale=Vector3.one*.01f;cube.transform.rotation=Quaternion.identity;
                trail.SampleTimeOverride=12;cube.transform.position=new Vector3(-.28125f,-.140625f,0);pixel.RenderNow();
                trail.SampleTimeOverride=12.5;cube.transform.position=new Vector3(.28125f,.140625f,0);pixel.RenderNow();
                foreach(var c in Read(trail.LatestDepth))Require(c.a<.5f,"Invisible subpixel geometry generated a trail");
                // A visible thin diagonal trajectory must stay connected through sampled body footprints.
                trail.ResetHistory();cube.transform.localScale=Vector3.one*(step*1.1f);
                trail.SampleTimeOverride=13;cube.transform.position=new Vector3(-.28125f,-.140625f,0);pixel.RenderNow();
                trail.SampleTimeOverride=13.5;cube.transform.position=new Vector3(.28125f,.140625f,0);pixel.RenderNow();
                Require(Components(Read(trail.LatestDepth),trail.LatestDepth.width,trail.LatestDepth.height)==1,"Sampled thin trajectory is missing or disconnected");
                // ABC: A always on top. Older B is red/closer, newer C green/farther.
                // One class merges by newest selection; two classes never blend B and C together.
                trail.ResetHistory();trail.updateRate=2;trail.lifetimeFrames=2;trail.colorLevels=1;trail.strength=.45f;
                cube.transform.localScale=new Vector3(.16f,.6f,.1f);material.SetColor("_BaseColor",Color.red);
                trail.SampleTimeOverride=14;cube.transform.position=new Vector3(-.6f,0,-.2f);pixel.RenderNow();
                trail.SampleTimeOverride=14.5;cube.transform.position=new Vector3(.6f,0,-.2f);pixel.RenderNow();
                material.SetColor("_BaseColor",Color.green);trail.SampleTimeOverride=15;cube.transform.position=new Vector3(0,0,.2f);pixel.RenderNow();
                var oneClass=Read(pixel.Albedo);int middleY=pixel.Albedo.height/2,centerX=pixel.Albedo.width/2;
                Color oldOnly=oneClass[middleY*pixel.Albedo.width+centerX-4],overlap=oneClass[middleY*pixel.Albedo.width+centerX+4];
                Require(Mathf.Abs(oldOnly.r-.225f)<.003f&&oldOnly.g<.001f,"One-class strength changed with history count");
                Require(overlap.r<.001f&&Mathf.Abs(overlap.g-.225f)<.003f,"Same class did not keep newest colour or mixed historical colours");
                trail.colorLevels=2;pixel.RenderNow();var twoClasses=Read(pixel.Albedo);
                oldOnly=twoClasses[middleY*pixel.Albedo.width+centerX-4];overlap=twoClasses[middleY*pixel.Albedo.width+centerX+4];
                Require(Mathf.Abs(oldOnly.r-.15f)<.003f&&oldOnly.g<.001f,"Older class strength incorrect");
                Require(overlap.r<.001f&&Mathf.Abs(overlap.g-.30f)<.003f,"Different temporal classes blended or older depth displaced newer class");
                var body=twoClasses[middleY*pixel.Albedo.width+centerX];Require(body.r<.001f&&body.g>.999f&&body.b<.001f,"A body did not remain above B/C");
                // Exact horizontal footprint union at odd/even scales, with and without held body poses.
                for(int informationScale=1;informationScale<=4;informationScale++)
                {
                trail.ResetHistory();trail.lifetimeFrames=1;pixel.informationScale=informationScale;
                clock.enabled=informationScale%2==0;clock.presentationRate=1;clock.SampleTimeOverride=18;actor.ResetHistory();
                cube.transform.rotation=Quaternion.Euler(0,0,27);cube.transform.localScale=new Vector3(.3f,.5f,.1f);
                trail.SampleTimeOverride=18;cube.transform.position=new Vector3(-.6f,.112f,0);pixel.RenderNow();
                var footprint=Read(pixel.LinearDepth);int outputWidth=pixel.Output.width,outputHeight=pixel.Output.height,infoScale=pixel.InformationScale;
                var minX=new int[outputHeight];var maxX=new int[outputHeight];
                for(int y=0;y<outputHeight;y++)
                {
                    minX[y]=outputWidth;maxX[y]=-1;
                    for(int x=0;x<outputWidth;x++)if(footprint[(y*infoScale+infoScale/2)*pixel.LinearDepth.width+x*infoScale+infoScale/2].a>.5f){minX[y]=Mathf.Min(minX[y],x);maxX[y]=x;}
                }
                trail.SampleTimeOverride=18.5;clock.SampleTimeOverride=18.25;cube.transform.position=new Vector3(.6f,.112f,0);pixel.RenderNow();
                var horizontal=Read(trail.LatestDepth);int cacheWidth=trail.LatestDepth.width,cacheHeight=trail.LatestDepth.height;
                int dx=Mathf.RoundToInt(.6f/step)-Mathf.RoundToInt(-.6f/step),padding=trail.cacheMargin;
                for(int y=0;y<cacheHeight;y++)for(int x=0;x<cacheWidth;x++)
                {
                    int row=y-padding,column=x-padding;
                    bool expected=row>=0&&row<outputHeight&&maxX[row]>=0&&column>=minX[row]&&column<=maxX[row]+dx;
                    Require((horizontal[y*cacheWidth+x].a>.5f)==expected,"Horizontal path differed from the exact union of body pixels at scale "+informationScale+" with clock="+clock.enabled);
                }
                }
                clock.enabled=false;
                // Subpixel translations that snap to the same pose must not allocate new generations.
                trail.ResetHistory();trail.lifetimeFrames=1;pixel.informationScale=4;cube.transform.rotation=Quaternion.Euler(0,0,27);cube.transform.localScale=new Vector3(.3f,.5f,.1f);
                trail.SampleTimeOverride=20;cube.transform.position=Vector3.right*(step*.1f);pixel.RenderNow();
                for(int k=1;k<=8;k++)
                {
                    trail.SampleTimeOverride=20+k*.5;cube.transform.position=Vector3.right*(step*(.1f+k*.04f));pixel.RenderNow();
                    Require(trail.GenerationCount==0,"Translation within the same snapped cell published a trail");
                }
                trail.SampleTimeOverride=24.5;cube.transform.position=Vector3.right*(step*.6f);pixel.RenderNow();Require(trail.GenerationCount==1,"Slow accumulated pixel crossing was lost");
                trail.SampleTimeOverride=25;pixel.RenderNow();Require(trail.GenerationCount==0,"Stationary history survived expiry");
                trail.SampleTimeOverride=25.5;cube.transform.position=Vector3.right*(step*.64f);pixel.RenderNow();Require(trail.GenerationCount==0,"Post-stop same-cell jitter republished history");
                pixel.view=PixelCamera.BufferView.TrailCoverage;pixel.RenderNow();foreach(var c in Read(pixel.Output))Require(c.r==0&&c.g==0&&c.b==0,"Stopped trail canvas did not clear");pixel.view=PixelCamera.BufferView.Outlined;
                // GPU compares against the last verified reference, so sub-threshold depth motion accumulates.
                trail.ResetHistory();cube.transform.rotation=Quaternion.identity;cube.transform.position=Vector3.zero;trail.SampleTimeOverride=30;pixel.RenderNow();
                for(int k=1;k<=3;k++)
                {
                    trail.SampleTimeOverride=30+k*.5;cube.transform.position=Vector3.forward*(k*.0002f);pixel.RenderNow();
                    if(trail.LatestDepth)foreach(var c in Read(trail.LatestDepth))Require(c.a<.5f,"GPU accepted a sub-threshold depth change");
                    AsyncGPUReadback.WaitAllRequests(); // Validation only: exercise asynchronous acknowledgement and resource cleanup.
                    Require(trail.GenerationCount==0,"Rejected candidate was not pruned after acknowledgement");
                }
                trail.SampleTimeOverride=32;cube.transform.position=Vector3.forward*.0014f;pixel.RenderNow();Require(trail.LatestDepth,"Accumulated depth change did not create a candidate");
                bool depthAccepted=false;foreach(var c in Read(trail.LatestDepth))depthAccepted|=c.a>.5f;Require(depthAccepted,"Slow depth motion was discarded by per-sample thresholds");
                AsyncGPUReadback.WaitAllRequests();Require(trail.GenerationCount==1&&trail.PublishedCount==1,"Accepted candidate was not acknowledged");
                trail.SampleTimeOverride=32.5;cube.transform.position=Vector3.forward*.0016f;pixel.RenderNow();
                AsyncGPUReadback.WaitAllRequests();Require(trail.GenerationCount==0,"Accepted reference did not advance: subsequent depth jitter republished history");
                // Intermediate excursion must count even when endpoints return to the same position.
                trail.ResetHistory();trail.SampleTimeOverride=34;cube.transform.position=Vector3.zero;pixel.RenderNow();
                trail.SampleTimeOverride=34.2;cube.transform.position=Vector3.right*.3f;pixel.RenderNow();
                trail.SampleTimeOverride=34.5;cube.transform.position=Vector3.zero;pixel.RenderNow();Require(trail.LatestDepth,"Out-and-back motion was collapsed to identical endpoints");
                bool excursion=false;foreach(var c in Read(trail.LatestDepth))excursion|=c.a>.5f;Require(excursion,"Intermediate changed pose failed activity detection");
                // Camera model/resolution changes invalidate the translation-only cache.
                camera.orthographicSize=4;pixel.RenderNow();Require(trail.GenerationCount==0,"Zoom did not invalidate cache");
                camera.orthographic=false;pixel.RenderNow();Require(!trail.CameraSupported&&!trail.HasGenerations,"Perspective was accepted by offset-only path");camera.orthographic=true;pixel.verticalResolution=80;pixel.RenderNow();Require(pixel.Output.height==80,"Resize failed");
                Require(typeof(PixelAnimationClock).GetField("lifetimeFrames")==null&&typeof(PixelAnimationClock).GetField("edgeLifetimeFrames")==null,"Trail settings still live on animation clock");
                File.WriteAllText("Library/PixelTrail-validation.txt","PASS: independent trail works without PixelAnimationClock; frame holding works without trail; different rates and clock toggles preserve independence.\nPASS: immutable attribute generation, held colour within ticks, exact XY camera shifts and round-trip, measured axial depth adjustment, exact expiry.\nPASS: long translation, adaptive rotation, foreground depth, unchanged displayed body only with GI and AA (outline excluded); GI input isolation; sampled thin-path connectivity; camera model/zoom invalidation and resize.\nPASS: ABC temporal classes: one class keeps newest colour at fixed strength; two classes remain separate, newer class wins overlap even if older is physically closer; body A always on top.\n");
                File.AppendAllText("Library/PixelTrail-validation.txt","PASS: effective-motion-v1: snapped-cell jitter rejected; slow pixel crossing retained; stopped canvas empty; GPU rejects sub-threshold changes and retains accumulated depth; intermediate excursion detected.\n");
                File.AppendAllText("Library/PixelTrail-validation.txt","PASS: pixel-route-v2: exact horizontal union of body point samples at information scales 1/2/3/4, with and without held body poses; no extra Y rows or missing path pixels; asynchronous acceptance/rejection cleanup verified.\n");
            }
            finally{EditorSceneManager.ClosePreviewScene(scene);if(material)UnityEngine.Object.DestroyImmediate(material);}
        }
        static void ShiftMatches(Color[] before,Color[] after,int width,int height,int dx,int dy)
        {
            for(int y=3;y<height-3;y++)for(int x=3;x<width-3;x++)
            {
                var a=before[(y+dy)*width+x+dx];var b=after[y*width+x];
                for(int c=0;c<3;c++)Require(Mathf.Abs(a[c]-b[c])<.005f,"Camera offset is inconsistent with the scene on axis "+dx+","+dy);
            }
        }
        static int Components(Color[] data,int width,int height)
        {
            var visited=new bool[data.Length];var queue=new System.Collections.Generic.Queue<int>();int count=0;
            for(int i=0;i<data.Length;i++)
            {
                if(data[i].a<.5f||visited[i])continue;count++;visited[i]=true;queue.Enqueue(i);
                while(queue.Count>0)
                {
                    int v=queue.Dequeue(),x=v%width,y=v/width;
                    for(int dy=-1;dy<=1;dy++)for(int dx=-1;dx<=1;dx++)
                    {
                        int nx=x+dx,ny=y+dy;if(nx<0||ny<0||nx>=width||ny>=height)continue;int n=ny*width+nx;
                        if(!visited[n]&&data[n].a>.5f){visited[n]=true;queue.Enqueue(n);}
                    }
                }
            }
            return count;
        }
    }
}
