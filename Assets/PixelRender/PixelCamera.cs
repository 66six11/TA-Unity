using UnityEngine;
using UnityEngine.Rendering;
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
        public BufferView view;
        public LayerMask captureLayers = 1 << 29;
        [Header("Camera pixel alignment")]
        [Tooltip("Quantize orthographic render-view XY translation to the final output pixel grid. The Camera Transform is unchanged. Perspective and oblique projections bypass alignment.")]
        public bool cameraPixelSnap=true;
        [Tooltip("Apply render-only origin alignment to Pixel Snap Group components and their child renderers. Standard orthographic projections only.")]
        public bool objectPixelSnap=true;
        public PixelFrameData Frame { get; private set; }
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
        public RenderTexture Connectivity { get; private set; }
        public bool RigidPresentationActive { get; private set; }
        readonly Dictionary<PixelSnapGroup,Matrix4x4> groupOffsets=new Dictionary<PixelSnapGroup,Matrix4x4>();
        public int UnsupportedMaterials { get; private set; }
        CommandBuffer commands;
        Material preview;
        Material connectivityMaterial;
        int captureMask;
        float previousAspect;
        Camera source;
        Camera display;
        RenderTexture previous;
        void OnEnable()
        {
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
            EnsureTargets();
            RenderPipelineManager.endCameraRendering += RenderInformation;
        }
        void LateUpdate() { EnsureTargets(); }
        public void EnsureTargets()
        {
            if(!source || !isActiveAndEnabled) return;
            int height = Mathf.Clamp(verticalResolution, 32, 540);
            int width = Mathf.RoundToInt(height * 16f / 9f);
            int infoH = height*InformationScale, infoW = width*InformationScale;
            if (Output && Albedo && Output.IsCreated() && Albedo.IsCreated() && Output.width == width && Output.height == height && Albedo.height==infoH && Albedo.width==infoW) return;
            Release();
            Albedo = Target("Pixel Albedo",infoW,infoH,RenderTextureFormat.ARGBHalf,24);
            WorldNormal = Target("Pixel World Normal",infoW,infoH,RenderTextureFormat.ARGBHalf);
            LinearDepth = Target("Pixel Linear Depth",infoW,infoH,RenderTextureFormat.ARGBFloat);
            Radiance = Target("Pixel source radiance (emission)",infoW,infoH,RenderTextureFormat.ARGBHalf);
            Output = Target("Pixel output",width,height,RenderTextureFormat.ARGB32,24);
            Connectivity = Target("Pixel four-way connectivity",width,height,RenderTextureFormat.ARGBHalf);
            source.targetTexture = Output;
            source.aspect = 16f / 9f;
        }
        static RenderTexture Target(string label,int w,int h,RenderTextureFormat format,int depth=0)
        {
            var rt = new RenderTexture(w,h,depth,format,RenderTextureReadWrite.Linear) { name=label, filterMode=FilterMode.Point, wrapMode=TextureWrapMode.Clamp, antiAliasing=1, useMipMap=false, hideFlags=HideFlags.HideAndDontSave };
            rt.Create(); return rt;
        }
        void RenderInformation(ScriptableRenderContext context,Camera camera)
        {
            if(camera==source) RenderNow();
        }
        // Also used by the offline validator. No GPU readback in the frame loop.
        public void RenderNow()
        {
            if(!isActiveAndEnabled || commands==null) return;
            EnsureTargets();
            if(!preview || !Albedo || !Output) return;
            var animationClock=GetComponent<PixelAnimationClock>();
            RigidPresentationActive=animationClock && animationClock.IsRunning;
            Frame=new PixelFrameData(source,Output.width,Output.height,cameraPixelSnap);
            commands.Clear();
            commands.SetGlobalMatrix("_PixelCaptureVP",Frame.ViewProjection);
            commands.SetGlobalMatrix("_PixelCaptureView",Frame.View);
            commands.SetRenderTarget(new RenderTargetIdentifier[]{Albedo,WorldNormal,LinearDepth,Radiance},Albedo.depthBuffer);
            RecordGeometry(animationClock);
            var trail=GetComponent<PixelSubpixelTrail>();
            bool active=trail&&trail.Prepare(this,source);
            bool composed=active&&trail.HasGenerations;
            if(composed)
            {
                trail.SaveScene(commands,this);
                RecordShading();trail.SaveOutput(commands,this);
                trail.RecordResolve(commands,this,source.backgroundColor.linear);
            }
            RecordShading(!composed);
            if(composed)trail.ProtectBody(commands,this);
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
            // GI is traced from the immutable scene once. Residual surfaces receive that field
            // through the composite, but never become GI sources or contaminate its history.
            if(hasGI && updateGI) gi.Record(commands,this,source,lit ? lighting.DirectRadiance : null,!lit);
            else if(hasGI && !lit)gi.Present(commands,this);
            if(lit) lighting.RecordComposite(commands,this,source,hasGI ? gi.IndirectDiffuse : null);
            return lit ? lighting : null;
        }
        void RecordGeometry(PixelAnimationClock clock)
        {
            commands.SetViewport(new Rect(0,0,Albedo.width,Albedo.height));
            commands.ClearRenderTarget(true,true,Color.clear);
            groupOffsets.Clear();
            UnsupportedMaterials=0;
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
                var materials=renderer.sharedMaterials;
                for(int i=0;i<materials.Length;i++)
                {
                    var material=materials[i];if(!material)continue;
                    int pass=material.FindPass("PixelSurface");
                    if(pass<0){UnsupportedMaterials++;continue;}
                    commands.DrawRenderer(renderer,material,i,pass);
                }
            }
            commands.SetGlobalMatrix("_PixelObjectSnap",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidDelta",Matrix4x4.identity);
            commands.SetGlobalMatrix("_PixelRigidNormal",Matrix4x4.identity);
            commands.SetGlobalFloat("_PixelSurfaceId",0);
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
        void OnGUI()
        {
            if (!Output) return;
            GUI.depth = 100;
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.blackTexture);
            float scale = Mathf.Min((float)Screen.width / Output.width, (float)Screen.height / Output.height);
            if (scale >= 1) scale = Mathf.Floor(scale);
            float w = Output.width * scale, h = Output.height * scale;
            GUI.DrawTexture(new Rect((Screen.width-w)/2, (Screen.height-h)/2, w, h), Output, ScaleMode.StretchToFill, false);
        }
        void OnDisable()
        {
            RenderPipelineManager.endCameraRendering -= RenderInformation;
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
            if (source && source.targetTexture == Output) source.targetTexture = previous;
            ReleaseTarget(Output); ReleaseTarget(Albedo); ReleaseTarget(WorldNormal); ReleaseTarget(LinearDepth);
            ReleaseTarget(Radiance); Radiance=null;
            ReleaseTarget(Connectivity); Connectivity=null;
            Output = Albedo = WorldNormal = LinearDepth = null;
        }
        static void ReleaseTarget(RenderTexture rt) { if(rt) { rt.Release(); Dispose(rt); } }
        static void Dispose(Object obj) { if(!obj) return; if(Application.isPlaying) Destroy(obj); else DestroyImmediate(obj); }
    }
}
