using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using System.Collections.Generic;

namespace TA.PixelRender
{
    [ExecuteAlways, RequireComponent(typeof(Camera))]
    public sealed class PixelCamera : MonoBehaviour
    {
        public enum BufferView { Outlined, WorldNormal, LinearDepth, Coverage, Albedo, OutlineMask, Connectivity, TrailCoverage }
        [Tooltip("Information width/height = final output width/height multiplied by this integer. Odd scales have a unique central sample.")]
        [Range(1,7)] public int informationScale = 3;
        public int InformationScale => Mathf.Clamp(informationScale,1,7);
        [Range(32,540)] public int verticalResolution = 180;
        [Tooltip("Match the Game viewport and camera framing. Vertical Resolution is the approximate pixel density; integer screen pixels may adjust the actual buffer dimensions.")]
        public bool followViewport=true;
        public int ScreenPixelScale { get; private set; }=1;
        Vector2 captureProjectionScale=Vector2.one;
        public BufferView view;
        public LayerMask captureLayers = 1 << 29;
        [Header("Camera pixel alignment")]
        [Tooltip("Quantize orthographic render-view XY translation to the final output pixel grid. The Camera Transform is unchanged. Perspective and oblique projections bypass alignment.")]
        public bool cameraPixelSnap=true;
        [Tooltip("Apply render-only origin alignment to Pixel Snap Group components and their child renderers. Standard orthographic projections only.")]
        public bool objectPixelSnap=true;
        public PixelFrameData Frame { get; private set; }
        // Optional atmosphere/background passes composite on Output before transparent materials read it.
        public event System.Action<CommandBuffer, PixelCamera> BeforeTransparency;
        [Header("Sloane-style connectivity outline")]
        public bool outlineEnabled = true;
        [Min(0.001f)] public float connectivityThreshold = 0.05f;
        public bool solidOutlineColor;
        public Color outlineTint = new Color(0.2f,0.2f,0.2f,1);
        public RenderTexture Output { get; private set; }
        public RenderTexture Albedo { get; private set; }
        public RenderTexture WorldNormal { get; private set; }
        public RenderTexture LinearDepth { get; private set; }
        public RenderTexture Radiance { get; private set; }
        public RenderTexture BakedGI { get; private set; }
        const int SurfaceTargetCount=5;
        static readonly Vector4[] probeCoefficients=new Vector4[7];
        public RenderTexture Connectivity { get; private set; }
        public bool RigidPresentationActive { get; private set; }
        readonly Dictionary<PixelSnapGroup,Matrix4x4> groupOffsets=new Dictionary<PixelSnapGroup,Matrix4x4>();
        readonly List<TransparentDraw> transparentDraws=new List<TransparentDraw>();

        struct TransparentDraw
        {
            public Renderer renderer;
            public Material material;
            public Matrix4x4 offset,pose;
            public int submesh,pass,queue;
            public float depth;
        }

        public int UnsupportedMaterials { get; private set; }
        CommandBuffer commands;
        Material preview;
        Material connectivityMaterial;
        int captureMask;
        float previousAspect;
        Camera source;
        Camera display;
        UniversalAdditionalCameraData displayData;
        public Camera DisplayCamera => display;
        [Tooltip("URP post-processing profile used only by the pixel display camera.")]
        public VolumeProfile screenVolumeProfile;
        [Tooltip("Optional sRGB palette LUT. An N×N×N cube is stored as an N² by N strip.")]
        public Texture2D screenPaletteLut;
        [Tooltip("Luminance bands per exposure stop. Zero disables quantization. When enabled, this takes precedence over the palette LUT.")]
        [Range(0,8)] public int luminanceStepsPerStop;
        Volume screenVolume;
        RenderTexture previous;
        void OnEnable()
        {
            if(SystemInfo.supportedRenderTargetCount<SurfaceTargetCount)
            {
                Debug.LogError("Pixel Camera requires five simultaneous render targets for baked GI.",this);
                enabled=false;
                return;
            }
            source = GetComponent<Camera>(); previous = source.targetTexture;
            captureMask = source.cullingMask; previousAspect = source.aspect;
            source.cullingMask = 0;
            commands = new CommandBuffer { name = "Pixel surface information" };
            var shader = Resources.Load<Shader>("PixelBufferPreview");
            if(shader) preview = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            else Debug.LogError("Missing PixelBufferPreview shader",this);
            var connectivityShader=Resources.Load<Shader>("PixelConnectivityOutline");
            if(connectivityShader) connectivityMaterial=new Material(connectivityShader) { hideFlags=HideFlags.HideAndDontSave };
            else Debug.LogError("Missing PixelConnectivityOutline shader",this);
            var go = new GameObject("Pixel display") { hideFlags = HideFlags.HideAndDontSave };
            go.transform.SetParent(transform, false);
            display = go.AddComponent<Camera>();
            display.cullingMask = 0;
            display.clearFlags = CameraClearFlags.SolidColor;
            display.backgroundColor = Color.black;
            display.depth = source.depth + 1;
            display.allowHDR=true;
            display.allowMSAA=false;
            displayData=display.GetUniversalAdditionalCameraData();
            SelectDisplayRenderer();
            displayData.renderPostProcessing=true;
            displayData.antialiasing=AntialiasingMode.None;
            displayData.volumeLayerMask=source.GetUniversalAdditionalCameraData().volumeLayerMask;
            displayData.volumeTrigger=source.transform;
            screenVolume=go.AddComponent<Volume>();screenVolume.isGlobal=true;screenVolume.priority=1000;screenVolume.weight=0;
            screenVolume.sharedProfile=screenVolumeProfile?screenVolumeProfile:Resources.Load<VolumeProfile>("PixelScreenBloom");
            EnsureTargets();
            RenderPipelineManager.endCameraRendering += RenderInformation;
            RenderPipelineManager.beginCameraRendering += BeginDisplay;
        }
        void LateUpdate() { EnsureTargets(); }
        public void EnsureTargets()
        {
            if(!source || !isActiveAndEnabled) return;
            display.rect=source.rect;display.targetDisplay=source.targetDisplay;display.depth=source.depth+1;
            int height = Mathf.Clamp(verticalResolution, 32, 540);
            int width = Mathf.RoundToInt(height * 16f / 9f);
            captureProjectionScale=Vector2.one;
            if(followViewport)
            {
                int viewportW=Mathf.Max(1,display.pixelWidth),viewportH=Mathf.Max(1,display.pixelHeight);
#if UNITY_EDITOR
                if(!Application.isPlaying&&!display.targetTexture)
                {
                    // pixelWidth/Screen.width can describe the Scene camera preview
                    // during editor repaints. Only the Game view defines presentation.
                    var gameSize=UnityEditor.Handles.GetMainGameViewSize();
                    viewportW=Mathf.Max(1,Mathf.RoundToInt(gameSize.x*source.rect.width));
                    viewportH=Mathf.Max(1,Mathf.RoundToInt(gameSize.y*source.rect.height));
                }
#endif
                ScreenPixelScale=Mathf.Max(1,Mathf.RoundToInt((float)viewportH/height));
                width=Mathf.CeilToInt((float)viewportW/ScreenPixelScale);
                height=Mathf.CeilToInt((float)viewportH/ScreenPixelScale);
                source.aspect=(float)viewportW/viewportH;
                // Capture only a subpixel border beyond the camera frustum. Integer
                // presentation crops this border, keeping the visible vertical FOV.
                captureProjectionScale=new Vector2((float)viewportW/(width*ScreenPixelScale),(float)viewportH/(height*ScreenPixelScale));
            }
            else source.aspect=16f/9f;
            int infoH = height*InformationScale, infoW = width*InformationScale;
            if (Output && Albedo && Output.IsCreated() && Albedo.IsCreated() && BakedGI && BakedGI.IsCreated() && Output.width == width && Output.height == height && Albedo.height==infoH && Albedo.width==infoW) return;
            Release();
            Albedo = Target("Pixel Albedo",infoW,infoH,RenderTextureFormat.ARGBHalf,24);
            WorldNormal = Target("Pixel World Normal",infoW,infoH,RenderTextureFormat.ARGBHalf);
            LinearDepth = Target("Pixel Linear Depth",infoW,infoH,RenderTextureFormat.ARGBFloat);
            Radiance = Target("Pixel source radiance (emission)",infoW,infoH,RenderTextureFormat.ARGBHalf);
            BakedGI = Target("Pixel baked diffuse irradiance",infoW,infoH,RenderTextureFormat.ARGBHalf);
            Output = Target("Pixel output HDR",width,height,RenderTextureFormat.ARGBHalf);
            Connectivity = Target("Pixel four-way connectivity",width,height,RenderTextureFormat.ARGBHalf);
        }
        static RenderTexture Target(string label,int w,int h,RenderTextureFormat format,int depth=0)
        {
            var rt = new RenderTexture(w,h,depth,format,RenderTextureReadWrite.Linear) { name=label, filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp, antiAliasing=1, useMipMap=false, hideFlags=HideFlags.HideAndDontSave };
            rt.Create(); return rt;
        }
        void RenderInformation(ScriptableRenderContext context,Camera camera)
        {
            // Editor camera previews temporarily redirect this Camera to their own RT.
            // They must not resize the Game buffers or alter the Inspector's target.
            if(camera==source && camera.targetTexture==previous) RenderNow();
            if(camera==display&&screenVolume)screenVolume.weight=0;
        }
        void BeginDisplay(ScriptableRenderContext context,Camera camera)
        {
            if (camera == display) SelectDisplayRenderer();
            if(screenVolume){screenVolume.sharedProfile=screenVolumeProfile?screenVolumeProfile:Resources.Load<VolumeProfile>("PixelScreenBloom");screenVolume.weight=camera==display?1:0;}
        }
        void SelectDisplayRenderer()
        {
            displayData.SetRenderer(PixelScreenFeature.FindRendererIndex(GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset));
        }
        // Also used by the offline validator. No GPU readback in the frame loop.
        public void RenderNow()
        {
            if(!isActiveAndEnabled || commands==null) return;
            EnsureTargets();
            if(!preview || !Albedo || !Output) return;
            var animationClock=GetComponent<PixelAnimationClock>();
            RigidPresentationActive=animationClock && animationClock.IsRunning;
            Frame=new PixelFrameData(source,Output.width,Output.height,cameraPixelSnap,captureProjectionScale);
            commands.Clear();
            commands.SetGlobalMatrix("_PixelCaptureVP",Frame.ViewProjection);
            commands.SetGlobalMatrix("_PixelCaptureView",Frame.View);
            commands.SetRenderTarget(new RenderTargetIdentifier[]{Albedo,WorldNormal,LinearDepth,Radiance,BakedGI},Albedo.depthBuffer);
            RecordGeometry(animationClock);
            var trail=GetComponent<PixelSubpixelTrail>();
            bool active=trail&&trail.Prepare(this,source,RigidPresentationActive?animationClock:null);
            bool composed=active&&trail.HasGenerations;
            commands.SetGlobalFloat("_PixelTrailOutlineActive",0);
            if(composed)
            {
                trail.SaveScene(commands,this);
                RecordShading();trail.SaveOutput(commands,this);
                trail.RecordResolve(commands,this,source.backgroundColor.linear);
            }
            // Resolve binds the immutable scene depth. Only the second shading pass
            // treats visible residuals as coverage regions rather than static surfaces.
            commands.SetGlobalFloat("_PixelTrailOutlineActive",composed?1:0);
            var lighting=RecordShading(!composed);
            if(composed)trail.ProtectBody(commands,this);
            if(view==BufferView.Outlined && (!lighting || lighting.view==PixelToonLighting.LightingView.Composite))
            {
                var standaloneGI=lighting ? null : GetComponent<PixelScreenSpaceGI>();
                if(!standaloneGI || !standaloneGI.isActiveAndEnabled || standaloneGI.view==PixelScreenSpaceGI.GIView.Off)
                {
                    BeforeTransparency?.Invoke(commands, this);
                    RecordTransparency(lighting);
                }
            }
            commands.SetGlobalFloat("_PixelTrailOutlineActive",0);
            if(view==BufferView.TrailCoverage)
            {
                if(active)trail.RecordDebug(commands,this);
                else {commands.SetRenderTarget(Output);commands.ClearRenderTarget(false,true,Color.black);}
            }
            Graphics.ExecuteCommandBuffer(commands);
        }
        PixelToonLighting RecordShading(bool updateGI=true)
        {
            preview.SetTexture("_AlbedoBuffer",Albedo); preview.SetTexture("_NormalBuffer",WorldNormal); preview.SetTexture("_DepthBuffer",LinearDepth);
            preview.SetVector("_InformationSize",new Vector4(Albedo.width,Albedo.height,1f/Albedo.width,1f/Albedo.height));
            preview.SetVector("_OutputSize",new Vector4(Output.width,Output.height,1f/Output.width,1f/Output.height));
            preview.SetInt("_SamplingScale",InformationScale);
            preview.SetFloat("_BufferView",view==BufferView.Albedo ? 0 : (int)view);
            preview.SetVector("_DepthRange",new Vector4(source.nearClipPlane,source.farClipPlane,0,0));
            preview.SetColor("_Background",source.backgroundColor.linear);
            if(connectivityMaterial)
            {
                connectivityMaterial.SetTexture("_AlbedoBuffer",Albedo);
                connectivityMaterial.SetTexture("_NormalBuffer",WorldNormal);
                connectivityMaterial.SetTexture("_DepthBuffer",LinearDepth);
                connectivityMaterial.SetTexture("_Connectivity",Connectivity);
                connectivityMaterial.SetVector("_InformationSize",new Vector4(Albedo.width,Albedo.height,1f/Albedo.width,1f/Albedo.height));
                connectivityMaterial.SetVector("_PixelStep",new Vector4(1f/Output.width,1f/Output.height,0,0));
                connectivityMaterial.SetInt("_ConnectivitySteps",InformationScale);
                connectivityMaterial.SetInt("_SamplingScale",InformationScale);
                connectivityMaterial.SetVector("_OutputSize",new Vector4(Output.width,Output.height,1f/Output.width,1f/Output.height));
                connectivityMaterial.SetMatrix("_CaptureInverseProjection",Frame.InverseGPUProjection);
                connectivityMaterial.SetMatrix("_CaptureWorldToView",Frame.View);
                connectivityMaterial.SetFloat("_Threshold",Mathf.Max(0.001f,connectivityThreshold));
                connectivityMaterial.SetFloat("_Enabled",outlineEnabled ? 1 : 0);
                connectivityMaterial.SetFloat("_SolidColor",solidOutlineColor ? 1 : 0);
                connectivityMaterial.SetColor("_OutlineTint",outlineTint.linear);
                connectivityMaterial.SetColor("_Background",source.backgroundColor.linear);
                connectivityMaterial.SetFloat("_View",(int)view);
                commands.Blit(Albedo,Connectivity,connectivityMaterial,0);
                if(view==BufferView.Outlined || (int)view>=5) commands.Blit(Albedo,Output,connectivityMaterial,1);
                else commands.Blit(Albedo,Output,preview);
            }
            else commands.Blit(Albedo,Output,preview);
            var lighting=GetComponent<PixelToonLighting>();
            bool lit=lighting && lighting.isActiveAndEnabled && lighting.RecordLighting(commands,this,source);
            var gi=GetComponent<PixelScreenSpaceGI>();
            bool hasGI=gi && gi.isActiveAndEnabled && gi.view!=PixelScreenSpaceGI.GIView.Off;
            // Keep the screen-space GI diagnostic available independently of baked lighting.
            if(hasGI && updateGI) gi.Record(commands,this,source,lit ? lighting.DirectRadiance : null,!lit);
            else if(hasGI && !lit)gi.Present(commands,this);
            if(lit) lighting.RecordComposite(commands,this,source);
            return lit ? lighting : null;
        }
        void RecordGeometry(PixelAnimationClock clock)
        {
            commands.SetViewport(new Rect(0,0,Albedo.width,Albedo.height));
            commands.ClearRenderTarget(true,true,Color.clear);
            groupOffsets.Clear();
            transparentDraws.Clear();
            UnsupportedMaterials=0;
            var lightmaps=LightmapSettings.lightmaps;
            foreach(var root in gameObject.scene.GetRootGameObjects())
            foreach(var renderer in root.GetComponentsInChildren<Renderer>())
            {
                if(!renderer.enabled || renderer.forceRenderingOff || !renderer.gameObject.activeInHierarchy || renderer.gameObject.scene!=gameObject.scene || (captureLayers.value & (1<<renderer.gameObject.layer))==0)continue;
                var actor=RigidPresentationActive && !(renderer is SkinnedMeshRenderer) ? renderer.GetComponentInParent<PixelRigidAnimation>() : null;
                Matrix4x4 pose=Matrix4x4.identity;
                bool animated=false;
                if(actor && actor.isActiveAndEnabled)
                {
                    actor.Capture(clock);
                    animated=actor.TryDelta(clock.FrameIndex,out pose);
                }
                var offset=Matrix4x4.identity;
                if(objectPixelSnap)
                {
                    var group=renderer.GetComponentInParent<PixelSnapGroup>();
                    if(animated&&actor.TryGetFrame(clock.FrameIndex,out var held))offset=AlignmentForRoot(renderer,actor,held.Matrix);
                    else if(group && !groupOffsets.TryGetValue(group,out offset)){offset=group.RenderOffset(Frame);groupOffsets.Add(group,offset);}
                }
                commands.SetGlobalMatrix("_PixelObjectSnap",offset);
                commands.SetGlobalMatrix("_PixelRigidDelta",pose);
                commands.SetGlobalMatrix("_PixelRigidNormal",pose.inverse.transpose);
                var emitter=renderer.GetComponentInParent<PixelTrailEmitter>();
                commands.SetGlobalFloat("_PixelSurfaceId",emitter?emitter.SurfaceId:0);
                commands.SetGlobalFloat("_PixelCaptureLayer",renderer.gameObject.layer);
                BindBakedGI(commands,renderer,lightmaps);
                var materials=renderer.sharedMaterials;
                for(int i=0;i<materials.Length;i++)
                {
                    var material=materials[i];if(!material)continue;
                    int pass=material.FindPass("PixelSurface");
                    if(pass<0)
                    {
                        int transparentPass=material.FindPass("PixelTransparent");
                        if(transparentPass<0){UnsupportedMaterials++;continue;}
                        var center=offset.MultiplyPoint3x4(pose.MultiplyPoint3x4(renderer.bounds.center));
                        transparentDraws.Add(new TransparentDraw
                        {
                            renderer=renderer,material=material,offset=offset,pose=pose,
                            submesh=i,pass=transparentPass,queue=material.renderQueue,
                            depth=-Frame.View.MultiplyPoint3x4(center).z
                        });
                        continue;
                    }
                    commands.DrawRenderer(renderer,material,i,pass);
                }
            }
            commands.SetGlobalMatrix("_PixelObjectSnap",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidDelta",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidNormal",Matrix4x4.identity);
            commands.SetGlobalFloat("_PixelSurfaceId",0);
        }
        static readonly int TransparentBackground=Shader.PropertyToID("_PixelTransparentBackground");

        static readonly int TransparentMask=Shader.PropertyToID("_PixelTransparentMask");

        void RecordTransparency(PixelToonLighting lighting)
        {
            if(transparentDraws.Count==0) return;
            transparentDraws.Sort((a,b)=>
            {
                int queue=a.queue.CompareTo(b.queue);
                return queue!=0 ? queue : b.depth.CompareTo(a.depth);
            });

            int scale=InformationScale;
            // Match the opaque center sample, including the selected half-texel on even scales.
            float sampleOffset=(Mathf.Floor(scale*.5f)+.5f)/scale-.5f;
            var clipShift=Matrix4x4.Translate(new Vector3(-2*sampleOffset/Output.width,
                (SystemInfo.graphicsUVStartsAtTop ? 2 : -2)*sampleOffset/Output.height,0));
            commands.SetGlobalMatrix("_PixelTransparentVP",clipShift*Frame.ViewProjection);
            var position=Frame.InverseView.GetColumn(3);
            position.w=source.orthographic ? 1 : 0;
            commands.SetGlobalVector("_PixelTransparentCamera",position);
            commands.SetGlobalVector("_PixelTransparentViewAxis",Frame.InverseView.GetColumn(2));
            commands.SetGlobalTexture("_PixelOpaqueDepth",LinearDepth);
            commands.SetGlobalInt("_PixelTransparentScale",scale);
            // Read a stable opaque scene while writing the transparent result to Output.
            commands.GetTemporaryRT(TransparentBackground,Output.descriptor,FilterMode.Point);
            commands.CopyTexture(Output,new RenderTargetIdentifier(TransparentBackground));
            commands.SetGlobalTexture(TransparentBackground,new RenderTargetIdentifier(TransparentBackground));
            commands.SetGlobalVector("_PixelTransparentSize",new Vector4(Output.width,Output.height,0,0));
            if(lighting) lighting.BindTransparentLights(commands);
            else commands.SetGlobalInt("_LightCount",0);

            var maskDescriptor=Output.descriptor;
            maskDescriptor.colorFormat=RenderTextureFormat.RGFloat;
            maskDescriptor.depthBufferBits=24;
            commands.GetTemporaryRT(TransparentMask,maskDescriptor,FilterMode.Point);
            commands.SetRenderTarget(TransparentMask);
            commands.ClearRenderTarget(true,true,Color.clear);
            commands.SetViewport(new Rect(0,0,Output.width,Output.height));
            var ids=new Dictionary<Renderer,int>();
            foreach(var draw in transparentDraws)
            {
                if(!ids.TryGetValue(draw.renderer,out int id))
                {
                    id=ids.Count+1;
                    ids.Add(draw.renderer,id);
                }
                int maskPass=draw.material.FindPass("PixelTransparentMask");
                if(maskPass>=0) RecordTransparentDraw(draw,maskPass,id);
            }
            commands.SetGlobalTexture(TransparentMask,new RenderTargetIdentifier(TransparentMask));
            commands.SetRenderTarget(Output);
            commands.SetViewport(new Rect(0,0,Output.width,Output.height));
            foreach(var draw in transparentDraws)
                RecordTransparentDraw(draw,draw.pass,ids[draw.renderer]);
            commands.ReleaseTemporaryRT(TransparentMask);
            commands.ReleaseTemporaryRT(TransparentBackground);
            commands.SetGlobalMatrix("_PixelObjectSnap",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidDelta",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidNormal",Matrix4x4.identity);
        }
        void RecordTransparentDraw(TransparentDraw draw,int pass,int id)
        {
            commands.SetGlobalMatrix("_PixelObjectSnap",draw.offset);
            commands.SetGlobalMatrix("_PixelRigidDelta",draw.pose);
            commands.SetGlobalMatrix("_PixelRigidNormal",draw.pose.inverse.transpose);
            commands.SetGlobalInt("_PixelTransparentId",id);
            commands.SetGlobalInt("_PixelTransparentLayer",draw.renderer.gameObject.layer);
            commands.DrawRenderer(draw.renderer,draw.material,draw.submesh,pass);
        }

        internal Matrix4x4 AlignmentForRoot(Renderer renderer,PixelRigidAnimation actor,Matrix4x4 root)
        {
            if(!objectPixelSnap)return Matrix4x4.identity;
            var group=renderer.GetComponentInParent<PixelSnapGroup>();if(!group)return Matrix4x4.identity;
            var pivot=group.anchor?group.anchor:group.transform;
            Vector3 origin=pivot.position;
            if(actor&&(pivot==actor.transform||pivot.IsChildOf(actor.transform)))origin=root.MultiplyPoint3x4(actor.RelativeMatrix(pivot).MultiplyPoint3x4(Vector3.zero));
            return group.RenderOffset(Frame,origin);
        }
        internal static void BindBakedGI(CommandBuffer cmd,Renderer renderer,LightmapData[] lightmaps)
        {
            int index=renderer.lightmapIndex;
            var lightmap=index>=0 && index<lightmaps.Length ? lightmaps[index] : null;
            if(lightmap!=null && lightmap.lightmapColor)
            {
                cmd.SetGlobalTexture("_PixelLightmap",lightmap.lightmapColor);
                bool directional=LightmapSettings.lightmapsMode==LightmapsMode.CombinedDirectional && lightmap.lightmapDir;
                if(directional) cmd.SetGlobalTexture("_PixelLightmapDirection",lightmap.lightmapDir);
                cmd.SetGlobalVector("_PixelLightmapST",renderer.lightmapScaleOffset);
                cmd.SetGlobalInt("_PixelBakedGIMode",directional ? 2 : 1);
                return;
            }

            var probe=RenderSettings.ambientProbe;
            var anchor=renderer.probeAnchor;
            if(renderer.lightProbeUsage!=LightProbeUsage.Off && LightmapSettings.lightProbes)
                LightProbes.GetInterpolatedProbe(anchor ? anchor.position : renderer.bounds.center,renderer,out probe);
            for(int channel=0;channel<3;channel++)
            {
                probeCoefficients[channel]=new Vector4(probe[channel,3],probe[channel,1],probe[channel,2],probe[channel,0]-probe[channel,6]);
                probeCoefficients[channel+3]=new Vector4(probe[channel,4],probe[channel,5],3*probe[channel,6],probe[channel,7]);
            }
            probeCoefficients[6]=new Vector4(probe[0,8],probe[1,8],probe[2,8],1);
            cmd.SetGlobalVectorArray("_PixelProbeSH",probeCoefficients);
            cmd.SetGlobalInt("_PixelBakedGIMode",0);
        }
        void OnDisable()
        {
            RenderPipelineManager.endCameraRendering -= RenderInformation;
            RenderPipelineManager.beginCameraRendering -= BeginDisplay;
            if (source) { source.targetTexture = previous; source.cullingMask=captureMask; source.aspect=previousAspect; }
            Release();
            commands?.Release(); commands=null;
            Dispose(preview); preview=null;
            Dispose(connectivityMaterial); connectivityMaterial=null;
            if (display)
            {
                if (Application.isPlaying) Destroy(display.gameObject); else DestroyImmediate(display.gameObject);
            }
        }
        void Release()
        {
            GetComponent<PixelSubpixelTrail>()?.ResetHistory();
            groupOffsets.Clear();
            ReleaseTarget(Output); ReleaseTarget(Albedo); ReleaseTarget(WorldNormal); ReleaseTarget(LinearDepth);
            ReleaseTarget(Radiance); Radiance=null;
            ReleaseTarget(BakedGI); BakedGI=null;
            ReleaseTarget(Connectivity); Connectivity=null;
            Output = Albedo = WorldNormal = LinearDepth = null;
        }
        static void ReleaseTarget(RenderTexture rt) { if(rt) { if(RenderTexture.active==rt)RenderTexture.active=null;rt.Release(); Dispose(rt); } }
        static void Dispose(Object obj) { if(!obj) return; if(Application.isPlaying) Destroy(obj); else DestroyImmediate(obj); }
    }
}
