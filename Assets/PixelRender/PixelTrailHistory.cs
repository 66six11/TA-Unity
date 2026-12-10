using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace TA.PixelRender
{
    // Owns immutable per-generation attribute textures. No RGB feedback or animation-clock dependency.
    sealed class PixelTrailHistory : IDisposable
    {
        struct Pose
        {
            public Vector3 p,s;public Quaternion r;
            public Matrix4x4 Matrix => Matrix4x4.TRS(p,r,s);
            public static Pose Read(Transform t)=>new Pose{p=t.position,r=t.rotation,s=t.lossyScale};
            public static Matrix4x4 Between(Pose a,Pose b,float t)=>Matrix4x4.TRS(Vector3.Lerp(a.p,b.p,t),Quaternion.Slerp(a.r,b.r,t),Vector3.Lerp(a.s,b.s,t));
        }
        struct Piece{public Pose a,b;public double ta,tb;}
        sealed class Input
        {
            // verified advances only after GPU acceptance; pathAnchor also tracks unacknowledged publications.
            // Keeping them separate preserves slow motion without replaying already scheduled paths.
            public PixelTrailEmitter emitter;public Pose last,verified,pathAnchor;public double time,verifiedTime,pathTime;public Transform parent;
            public long verifiedFrame=long.MinValue,pathFrame=long.MinValue;
            public readonly List<Piece> pending=new List<Piece>();
        }
        sealed class Generation
        {
            public readonly RenderTexture[] data=new RenderTexture[5];
            public PixelFrameData frame;public long born,expire;
            public ComputeBuffer activity;
            public bool readbackPending,alive=true;
        }
        readonly Dictionary<Renderer,Input> inputs=new Dictionary<Renderer,Input>();
        readonly List<Renderer> seen=new List<Renderer>(),removed=new List<Renderer>();
        readonly List<Generation> generations=new List<Generation>();
        readonly RenderTexture[] basis=new RenderTexture[5],ping=new RenderTexture[5];
        readonly RenderTexture[] before=new RenderTexture[5],after=new RenderTexture[5];
        readonly MaterialPropertyBlock properties=new MaterialPropertyBlock(),rendererProperties=new MaterialPropertyBlock();
        CommandBuffer capture;
        Material resolve;
        ComputeShader activityShader;
        Mesh fullscreen;
        RenderTexture baseline,protectedOutput;
        Matrix4x4 projection,orientation;
        long lastFrame=long.MinValue;
        double lastTime;
        double presentationTime;
        PixelAnimationClock presentationClock;
        int width,height,scale,cacheScale,margin,rate,lifetime;
        int epoch;
        public int Count=>generations.Count;
        public int PublishedCount{get;private set;}
        public RenderTexture LatestDepth=>Count>0?generations[Count-1].data[2]:null;
        static RenderTexture Target(string name,int w,int h,int index,int depth=0,bool randomWrite=false)
        {
            var rt=new RenderTexture(w,h,depth,index==2?RenderTextureFormat.ARGBFloat:RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
            {name=name,filterMode=FilterMode.Point,wrapMode=TextureWrapMode.Clamp,enableRandomWrite=randomWrite,hideFlags=HideFlags.HideAndDontSave};rt.Create();return rt;
        }
        static bool Equal(Matrix4x4 a,Matrix4x4 b){for(int k=0;k<16;k++)if(Mathf.Abs(a[k]-b[k])>1e-6f)return false;return true;}
        public void Prepare(PixelCamera surface,PixelSubpixelTrail settings,PixelAnimationClock clock)
        {
            var orient=surface.Frame.View;orient.m03=orient.m13=orient.m23=0;
            int nextRate=Mathf.Clamp(clock?clock.presentationRate:settings.updateRate,1,60),nextMargin=Mathf.Clamp(settings.cacheMargin,0,64),nextLifetime=Mathf.Clamp(settings.lifetimeFrames,0,4);
            double now=clock?clock.SampleTime:settings.SampleTime;
            long tick=clock?clock.FrameAt(now):settings.FrameIndex;
            int nextCacheScale=settings.highResolutionHistory?surface.InformationScale:1;
            if(!ReferenceEquals(presentationClock,clock)||width!=surface.Output.width||height!=surface.Output.height||scale!=surface.InformationScale||cacheScale!=nextCacheScale||margin!=nextMargin||rate!=nextRate||lifetime!=nextLifetime||now<lastTime||!Equal(projection,surface.Frame.GPUProjection)||!Equal(orientation,orient))
            {
                Dispose();width=surface.Output.width;height=surface.Output.height;scale=surface.InformationScale;margin=nextMargin;rate=nextRate;lifetime=nextLifetime;
                cacheScale=nextCacheScale;
                projection=surface.Frame.GPUProjection;orientation=orient;Initialize(surface);
                presentationClock=clock;
            }
            for(int i=Count-1;i>=0;i--)if(tick>=generations[i].expire){ReleaseGeneration(generations[i]);generations.RemoveAt(i);}
            seen.Clear();
            foreach(var root in surface.gameObject.scene.GetRootGameObjects())
            foreach(var renderer in root.GetComponentsInChildren<MeshRenderer>())
            {
                if(!renderer.enabled||renderer.forceRenderingOff||!renderer.gameObject.activeInHierarchy||(surface.captureLayers.value&(1<<renderer.gameObject.layer))==0)continue;
                var emitter=renderer.GetComponentInParent<PixelTrailEmitter>();if(!emitter||!emitter.isActiveAndEnabled)continue;
                var pose=Pose.Read(emitter.transform);var actual=emitter.transform.localToWorldMatrix;
                if(pose.s.x<=0||pose.s.y<=0||pose.s.z<=0||!EqualApprox(pose.Matrix,actual,.001f))continue;
                seen.Add(renderer);
                if(!inputs.TryGetValue(renderer,out var input))
                {inputs.Add(renderer,new Input{emitter=emitter,last=pose,verified=pose,pathAnchor=pose,time=now,verifiedTime=now,pathTime=now,parent=emitter.transform.parent});continue;}
                if(input.emitter!=emitter||input.parent!=emitter.transform.parent||Vector3.Distance(input.last.p,pose.p)>emitter.teleportDistance||Quaternion.Angle(input.last.r,pose.r)>emitter.teleportAngle)
                {input.pending.Clear();input.verified=input.pathAnchor=pose;input.verifiedTime=input.pathTime=now;input.verifiedFrame=input.pathFrame=tick;ClearGenerations();}
                else if(now>input.time&&!EqualApprox(input.last.Matrix,pose.Matrix,0)&&
                    (!EqualApprox(AlignedMatrix(surface,renderer,emitter,input.last.Matrix),AlignedMatrix(surface,renderer,emitter,pose.Matrix),.000001f)||
                     (ShapeChanged(input.last,pose)&&!EqualApprox(AlignedMatrix(surface,renderer,emitter,input.verified.Matrix),AlignedMatrix(surface,renderer,emitter,pose.Matrix),.000001f))))
                {
                    var piece=new Piece{a=input.last,b=pose,ta=input.time,tb=now};
                    // Bound input memory without introducing a gap: merge the newest interval on overflow.
                    if(input.pending.Count<128)input.pending.Add(piece);
                    else {piece.a=input.pending[127].a;piece.ta=input.pending[127].ta;input.pending[127]=piece;}
                }
                input.emitter=emitter;input.last=pose;input.time=now;input.parent=emitter.transform.parent;
            }
            removed.Clear();foreach(var item in inputs)if(!seen.Contains(item.Key))removed.Add(item.Key);
            foreach(var key in removed)inputs.Remove(key);
            if(lastFrame!=long.MinValue&&tick!=lastFrame)
            {
                bool hasMotion=false;foreach(var input in inputs.Values)hasMotion|=input.pending.Count>0;
                double start=clock?presentationTime:(double)(tick-1)/rate;
                double duration=clock?now-start:1.0/rate;
                if(hasMotion)Publish(surface,settings,tick,start,duration);
                foreach(var input in inputs.Values)input.pending.Clear();
            }
            if(tick!=lastFrame)presentationTime=now;
            lastFrame=tick;lastTime=now;
        }
        static bool EqualApprox(Matrix4x4 a,Matrix4x4 b,float tolerance){for(int i=0;i<16;i++)if(Mathf.Abs(a[i]-b[i])>tolerance)return false;return true;}
        static bool ShapeChanged(Pose a,Pose b)
        {
            var ma=a.Matrix;var mb=b.Matrix;
            for(int row=0;row<3;row++)for(int column=0;column<3;column++)if(ma[row,column]!=mb[row,column])return true;
            return false;
        }
        static Matrix4x4 AlignedMatrix(PixelCamera surface,Renderer renderer,PixelTrailEmitter emitter,Matrix4x4 root)
        {
            var offset=Matrix4x4.identity;var group=surface.objectPixelSnap?renderer.GetComponentInParent<PixelSnapGroup>():null;
            if(group)
            {
                var anchor=group.anchor?group.anchor:group.transform;var origin=anchor.position;
                if(anchor==emitter.transform||anchor.IsChildOf(emitter.transform))origin=root.MultiplyPoint3x4(PixelTrailEmitter.RelativeMatrix(emitter.transform,anchor).MultiplyPoint3x4(Vector3.zero));
                offset=group.RenderOffset(surface.Frame,origin);
            }
            return offset*root*PixelTrailEmitter.RelativeMatrix(emitter.transform,renderer.transform);
        }
        void Initialize(PixelCamera surface)
        {
            capture=new CommandBuffer{name="Publish immutable pixel trail generation"};
            var shader=Resources.Load<Shader>("PixelTrailResolve");if(shader)resolve=new Material(shader){hideFlags=HideFlags.HideAndDontSave};
            activityShader=Resources.Load<ComputeShader>("PixelTrailActivity");
            int cw=(width+margin*2)*cacheScale,ch=(height+margin*2)*cacheScale;
            for(int i=0;i<5;i++){before[i]=Target("Trail reference pose "+i,cw,ch,i,i==0?24:0);after[i]=Target("Trail candidate pose "+i,cw,ch,i,i==0?24:0);}
            fullscreen=new Mesh{name="Pixel trail fullscreen",hideFlags=HideFlags.HideAndDontSave};
            fullscreen.vertices=new[]{new Vector3(-1,-1,0),new Vector3(-1,3,0),new Vector3(3,-1,0)};fullscreen.triangles=new[]{0,1,2};fullscreen.UploadMeshData(true);
            for(int i=0;i<5;i++){basis[i]=Target("Trail immutable scene "+i,surface.Albedo.width,surface.Albedo.height,i,i==0?24:0);ping[i]=Target("Trail resolved attributes "+i,surface.Albedo.width,surface.Albedo.height,i,i==0?24:0);}
            baseline=Target("Trail baseline output",width,height,0);protectedOutput=Target("Trail protected output",width,height,0);
        }
        void RecordPose(PixelCamera surface,Renderer renderer,Input input,Mesh mesh,Matrix4x4 matrix,RenderTexture[] targets,Matrix4x4 referenceProjection)
        {
            capture.SetRenderTarget(Ids(targets),targets[0].depthBuffer);capture.ClearRenderTarget(true,true,Color.clear);
            capture.SetGlobalMatrix("_PixelCaptureVP",referenceProjection*surface.Frame.View);capture.SetGlobalMatrix("_PixelCaptureView",surface.Frame.View);
            capture.SetGlobalMatrix("_PixelObjectSnap",Matrix4x4.identity);capture.SetGlobalMatrix("_PixelRigidDelta",Matrix4x4.identity);capture.SetGlobalMatrix("_PixelRigidNormal",Matrix4x4.identity);
            capture.SetGlobalFloat("_PixelSurfaceId",input.emitter.SurfaceId);capture.SetGlobalFloat("_PixelCaptureLayer",renderer.gameObject.layer);
            PixelCamera.BindBakedGI(capture,renderer,LightmapSettings.lightmaps);
            var materials=renderer.sharedMaterials;renderer.GetPropertyBlock(rendererProperties);
            for(int sub=0;sub<Mathf.Min(materials.Length,mesh.subMeshCount);sub++)
            {
                var material=materials[sub];if(!material)continue;int pass=material.FindPass("PixelSurface");if(pass<0)continue;
                renderer.GetPropertyBlock(properties,sub);capture.DrawMesh(mesh,matrix,material,sub,pass,properties.isEmpty?rendererProperties:properties);
            }
        }
        void Publish(PixelCamera surface,PixelSubpixelTrail settings,long tick,double start,double duration)
        {
            if(!activityShader)return;
            int w=(width+margin*2)*cacheScale,h=(height+margin*2)*cacheScale,version=epoch;
            var gen=new Generation{born=tick,expire=tick+lifetime,frame=surface.Frame,activity=new ComputeBuffer(Mathf.Max(1,seen.Count),sizeof(uint))};
            for(int i=0;i<5;i++)gen.data[i]=Target("Trail generation "+tick+" attribute "+i,w,h,i,0,true);
            capture.Clear();capture.SetViewport(new Rect(0,0,w,h));
            foreach(var target in gen.data){capture.SetRenderTarget(target);capture.ClearRenderTarget(false,true,Color.clear);}
            // Extend the selected history grid with an output-pixel margin. Full resolution
            // matches the live MRT; output resolution gets a selected-centre bias below.
            var referenceProjection=projection;
            for(int j=0;j<4;j++){referenceProjection[0,j]*=(float)(width*cacheScale)/w;referenceProjection[1,j]*=(float)(height*cacheScale)/h;}
            if(cacheScale!=scale)
            {
                // Match the live selected information sample, including even scales.
                float sampleOffset=(Mathf.Floor(scale*.5f)+.5f)/scale-.5f;
                referenceProjection.m03-=2*sampleOffset/w;
                referenceProjection.m13+=(SystemInfo.graphicsUVStartsAtTop?1:-1)*2*sampleOffset/h;
            }
            int clearKernel=activityShader.FindKernel("Clear"),compareKernel=activityShader.FindKernel("Compare"),accumulateKernel=activityShader.FindKernel("Accumulate");
            capture.SetComputeBufferParam(activityShader,clearKernel,"_Activity",gen.activity);capture.SetComputeIntParam(activityShader,"_Count",Mathf.Max(1,seen.Count));
            capture.DispatchCompute(activityShader,clearKernel,(Mathf.Max(1,seen.Count)+63)/64,1,1);
            capture.SetComputeBufferParam(activityShader,compareKernel,"_Activity",gen.activity);capture.SetComputeIntParams(activityShader,"_Size",w,h);
            capture.SetComputeFloatParam(activityShader,"_DepthThreshold",Mathf.Max(.00001f,settings.motionDepthThreshold));
            capture.SetComputeFloatParam(activityShader,"_NormalCosine",Mathf.Cos(Mathf.Clamp(settings.motionNormalAngle,.01f,10)*Mathf.Deg2Rad));
            capture.SetComputeFloatParam(activityShader,"_ColorThreshold",Mathf.Max(.00001f,settings.motionColorThreshold));
            string[] attributes={"Albedo","Normal","Depth"};
            for(int i=0;i<3;i++){capture.SetComputeTextureParam(activityShader,compareKernel,"_Before"+attributes[i],before[i]);capture.SetComputeTextureParam(activityShader,compareKernel,"_After"+attributes[i],after[i]);}
            capture.SetComputeBufferParam(activityShader,accumulateKernel,"_Activity",gen.activity);
            string[] cacheNames={"Albedo","Normal","Depth","Emission","BakedGI"};
            for(int i=0;i<5;i++)
            {
                capture.SetComputeTextureParam(activityShader,accumulateKernel,"_Sample"+cacheNames[i],after[i]);
                capture.SetComputeTextureParam(activityShader,accumulateKernel,"_Cache"+cacheNames[i],gen.data[i]);
            }
            bool drawn=false;
            seen.Sort((a,b)=>string.CompareOrdinal(a.GetEntityId().ToString(),b.GetEntityId().ToString()));
            var acknowledgements=new List<(Renderer renderer,Input input,Pose pose,double time,int flag)>();
            for(int index=0;index<seen.Count;index++)
            {
                var renderer=seen[index];var input=inputs[renderer];var filter=renderer.GetComponent<MeshFilter>();var mesh=filter?filter.sharedMesh:null;
                if(!mesh||input.pending.Count==0)continue;
                var pieces=new List<Piece>(input.pending);
                if(!EqualApprox(AlignedMatrix(surface,renderer,input.emitter,input.pathAnchor.Matrix),AlignedMatrix(surface,renderer,input.emitter,pieces[0].a.Matrix),.000001f))
                    pieces.Insert(0,new Piece{a=input.pathAnchor,b=pieces[0].a,ta=input.pathTime,tb=pieces[0].ta});
                var reference=AlignedMatrix(surface,renderer,input.emitter,input.verified.Matrix);
                RecordPose(surface,renderer,input,mesh,reference,before,referenceProjection);
                capture.SetComputeIntParam(activityShader,"_Index",index);
                var samples=new List<(Matrix4x4 matrix,float phase)>();
                foreach(var piece in pieces)
                {
                    int divisions=SampleDivisions(surface,renderer,input.emitter,mesh,piece,settings.maxSubdivisions,cacheScale);
                    for(int j=0;j<=divisions;j++)
                    {
                        float fraction=(float)j/divisions;
                        var matrix=AlignedMatrix(surface,renderer,input.emitter,Pose.Between(piece.a,piece.b,fraction));
                        double time=piece.ta+(piece.tb-piece.ta)*fraction;
                        float phase=Mathf.Clamp01((float)((time-start)/duration));
                        if(samples.Count>0&&EqualApprox(samples[samples.Count-1].matrix,matrix,.000001f))samples[samples.Count-1]=(matrix,phase);
                        else samples.Add((matrix,phase));
                    }
                }
                foreach(var sample in samples)
                {
                    RecordPose(surface,renderer,input,mesh,sample.matrix,after,referenceProjection);
                    capture.DispatchCompute(activityShader,compareKernel,(w+7)/8,(h+7)/8,1);
                }
                // Accumulate only already rasterized body pixels. Never fill swept geometry or dilate coverage.
                foreach(var sample in samples)
                {
                    RecordPose(surface,renderer,input,mesh,sample.matrix,after,referenceProjection);
                    capture.SetComputeFloatParam(activityShader,"_Phase",sample.phase);
                    capture.DispatchCompute(activityShader,accumulateKernel,(w+7)/8,(h+7)/8,1);drawn=true;
                }
                acknowledgements.Add((renderer,input,input.last,input.time,index));
                input.pathAnchor=input.last;input.pathTime=input.time;input.pathFrame=tick;
            }
            Graphics.ExecuteCommandBuffer(capture);
            if(!drawn){ReleaseGeneration(gen);return;}
            generations.Add(gen);gen.readbackPending=true;
            AsyncGPUReadback.Request(gen.activity,request=>
            {
                try
                {
                    if(version!=epoch||request.hasError)return;
                    var flags=request.GetData<uint>();bool effective=false;
                    foreach(var ack in acknowledgements)
                    {
                        bool valid=flags[ack.flag]!=0;effective|=valid;
                        if(!ack.renderer||!inputs.TryGetValue(ack.renderer,out var current)||!ReferenceEquals(current,ack.input))continue;
                        if(valid&&tick>=current.verifiedFrame){current.verified=ack.pose;current.verifiedTime=ack.time;current.verifiedFrame=tick;}
                        else if(!valid&&current.pathFrame==tick){current.pathAnchor=current.verified;current.pathTime=current.verifiedTime;}
                    }
                    if(effective)PublishedCount++;
                    else if(gen.alive){generations.Remove(gen);ReleaseGeneration(gen);}
                }
                finally{gen.readbackPending=false;gen.activity?.Release();gen.activity=null;}
            });
        }
        static int SampleDivisions(PixelCamera surface,Renderer renderer,PixelTrailEmitter emitter,Mesh mesh,Piece piece,int angularBudget,int historyScale)
        {
            var relative=PixelTrailEmitter.RelativeMatrix(emitter.transform,renderer.transform);var bounds=mesh.bounds;float radius=0;
            for(int corner=0;corner<8;corner++)
            {
                var offset=Vector3.Scale(bounds.extents,new Vector3((corner&1)==0?-1:1,(corner&2)==0?-1:1,(corner&4)==0?-1:1));
                radius=Mathf.Max(radius,relative.MultiplyPoint3x4(bounds.center+offset).magnitude);
            }
            var delta=surface.Frame.View.MultiplyVector(piece.b.p-piece.a.p);var pixel=surface.Frame.PixelWorldSize;
            float translation=Mathf.Max(Mathf.Abs(delta.x)/pixel.x,Mathf.Abs(delta.y)/pixel.y);
            float angle=Quaternion.Angle(piece.a.r,piece.b.r),maxScale=Mathf.Max(piece.a.s.x,piece.a.s.y,piece.a.s.z,piece.b.s.x,piece.b.s.y,piece.b.s.z);
            float deformation=radius*(angle*Mathf.Deg2Rad*maxScale+(piece.b.s-piece.a.s).magnitude)/Mathf.Min(pixel.x,pixel.y);
            int angular=Mathf.Clamp(Mathf.CeilToInt(angle/10),1,Mathf.Clamp(angularBudget,1,32));
            // Keep the continuous path within half a history pixel before origin alignment.
            // The angular quality budget never caps the sampling required for coverage.
            return Mathf.Max(angular,Mathf.CeilToInt(2*historyScale*(translation+deformation)));
        }
        static RenderTargetIdentifier[] Ids(RenderTexture[] textures)=>new RenderTargetIdentifier[]{textures[0],textures[1],textures[2],textures[3]};
        static RenderTexture[] Current(PixelCamera s)=>new[]{s.Albedo,s.WorldNormal,s.LinearDepth,s.Radiance,s.BakedGI};
        public void SaveScene(CommandBuffer cmd,PixelCamera s){var current=Current(s);for(int i=0;i<5;i++)cmd.CopyTexture(current[i],basis[i]);}
        public void SaveOutput(CommandBuffer cmd,PixelCamera s){cmd.CopyTexture(s.Output,baseline);}
        void Globals(CommandBuffer cmd,PixelCamera s)
        {
            cmd.SetGlobalVector("_TrailInfo",new Vector4(s.Albedo.width,s.Albedo.height,1f/s.Albedo.width,1f/s.Albedo.height));
            cmd.SetGlobalVector("_TrailOutput",new Vector4(width,height,1f/width,1f/height));cmd.SetGlobalInt("_TrailScale",scale);
            cmd.SetGlobalInt("_TrailCacheScale",cacheScale);
            cmd.SetGlobalTexture("_TrailBaseDepth",basis[2]);cmd.SetGlobalTexture("_TrailBaseAlbedo",basis[0]);
        }
        public void Resolve(CommandBuffer cmd,PixelCamera s,PixelSubpixelTrail settings,Color background)
        {
            if(!resolve)return;Globals(cmd,s);var current=Current(s);
            cmd.SetGlobalColor("_TrailBackground",background);cmd.SetGlobalFloat("_TrailStrength",Mathf.Clamp01(settings.strength));
            cmd.SetGlobalInt("_TrailLevels",Mathf.Clamp(settings.colorLevels,1,4));cmd.SetGlobalInt("_TrailBoundary",Mathf.Clamp(settings.boundaryWidth,0,4));cmd.SetGlobalFloat("_TrailTolerance",Mathf.Max(.001f,settings.depthTolerance));
            foreach(var gen in generations)
            {
                var delta=s.Frame.View*gen.frame.InverseView;Vector3 translation=delta.GetColumn(3);
                var projected=projection*new Vector4(translation.x,translation.y,0,0);
                var shift=new Vector2(Mathf.Round(projected.x*width*cacheScale*.5f),Mathf.Round(projected.y*height*cacheScale*.5f));
                if(SystemInfo.graphicsUVStartsAtTop)shift.y=-shift.y;
                cmd.SetGlobalVector("_TrailOffset",new Vector4(shift.x,shift.y,-translation.z,margin*cacheScale));
                cmd.SetGlobalVector("_TrailGenerationAge",new Vector4(lastFrame-gen.born,lifetime,0,0));
                cmd.SetGlobalVector("_TrailCacheSize",new Vector4(gen.data[0].width,gen.data[0].height,1f/gen.data[0].width,1f/gen.data[0].height));
                string[] names={"Albedo","Normal","Depth","Emission","BakedGI"};
                for(int i=0;i<5;i++){cmd.SetGlobalTexture("_TrailCurrent"+names[i],current[i]);cmd.SetGlobalTexture("_TrailCache"+names[i],gen.data[i]);}
                cmd.SetRenderTarget(Ids(ping),ping[0].depthBuffer);cmd.DrawMesh(fullscreen,Matrix4x4.identity,resolve,0,0);
                for(int i=0;i<5;i++)cmd.CopyTexture(ping[i],current[i]);
            }
        }
        public void Protect(CommandBuffer cmd,PixelCamera s)
        {
            if(!resolve)return;Globals(cmd,s);cmd.SetGlobalTexture("_TrailBaseline",baseline);cmd.SetGlobalTexture("_TrailFinal",s.Output);
            cmd.SetGlobalTexture("_TrailNewLinks",s.Connectivity);cmd.SetGlobalTexture("_TrailResolvedDepth",s.LinearDepth);cmd.SetGlobalFloat("_TrailOutline",s.outlineEnabled?1:0);
            cmd.Blit(s.Output,protectedOutput,resolve,1);cmd.CopyTexture(protectedOutput,s.Output);
        }
        public void DebugView(CommandBuffer cmd,PixelCamera s)
        {
            if(!resolve||Count==0){cmd.SetRenderTarget(s.Output);cmd.ClearRenderTarget(false,true,Color.black);return;}Globals(cmd,s);cmd.SetGlobalTexture("_TrailResolvedDepth",s.LinearDepth);
            cmd.Blit(s.LinearDepth,s.Output,resolve,2);
        }
        static void ReleaseGeneration(Generation gen)
        {
            gen.alive=false;Release(gen.data);
            if(!gen.readbackPending){gen.activity?.Release();gen.activity=null;}
        }
        void ClearGenerations(){foreach(var gen in generations)ReleaseGeneration(gen);generations.Clear();}
        public void Dispose()
        {
            epoch++;ClearGenerations();inputs.Clear();seen.Clear();removed.Clear();Release(basis);Release(ping);Release(before);Release(after);
            Release(baseline);Release(protectedOutput);baseline=protectedOutput=null;
            Destroy(fullscreen);Destroy(resolve);fullscreen=null;resolve=null;capture?.Release();capture=null;lastFrame=long.MinValue;width=height=0;PublishedCount=0;
        }
        static void Release(RenderTexture[] data){for(int i=0;i<data.Length;i++){Release(data[i]);data[i]=null;}}
        static void Release(RenderTexture rt){if(!rt)return;if(RenderTexture.active==rt)RenderTexture.active=null;rt.Release();Destroy(rt);}
        static void Destroy(UnityEngine.Object obj){if(!obj)return;if(Application.isPlaying)UnityEngine.Object.Destroy(obj);else UnityEngine.Object.DestroyImmediate(obj);}
    }
}
