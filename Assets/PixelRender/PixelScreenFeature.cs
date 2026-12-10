using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RenderGraphModule.Util;
using UnityEngine.Rendering.Universal;

namespace TA.PixelRender
{
    // Runs only on the generated display camera.
    public sealed class PixelScreenFeature : ScriptableRendererFeature
    {
        internal static int FindRendererIndex(UniversalRenderPipelineAsset pipeline)
        {
            if (!pipeline) return -1;
            var renderers = pipeline.rendererDataList;
            for (int i = 0; i < renderers.Length; i++)
            {
                var renderer = renderers[i];
                if (!renderer || renderer.name != "PixelDisplayRenderer") continue;
                foreach (var feature in renderer.rendererFeatures)
                    if (feature is PixelScreenFeature && feature.isActive) return i;
            }
            return -1;
        }

        Material material;
        ScreenPass pass;
        public override void Create()
        {
            pass?.Release();
            CoreUtils.Destroy(material);
            var shader=Resources.Load<Shader>("PixelScreen");
            material=shader?CoreUtils.CreateEngineMaterial(shader):null;
            pass=new ScreenPass{renderPassEvent=RenderPassEvent.BeforeRenderingPostProcessing,requiresIntermediateTexture=true};
        }
        public override void AddRenderPasses(ScriptableRenderer renderer,ref RenderingData data)
        {
            var camera=data.cameraData.camera;
            var owner=camera.GetComponentInParent<PixelCamera>();
            if(!material||!owner||!owner.isActiveAndEnabled||owner.DisplayCamera!=camera||!owner.Output)return;
            pass.owner=owner;pass.material=material;renderer.EnqueuePass(pass);
        }
        protected override void Dispose(bool disposing){pass?.Release();CoreUtils.Destroy(material);}
        static Vector4 PixelMapping(PixelCamera owner,RenderTextureDescriptor target)
        {
            int width=owner.Output.width,height=owner.Output.height;
            int zoom=owner.followViewport ? owner.ScreenPixelScale :
                Mathf.Max(1,Mathf.CeilToInt(Mathf.Max((float)target.width/width,(float)target.height/height)));
            return new Vector4(Mathf.Floor((target.width-width*zoom)*.5f),
                Mathf.Floor((target.height-height*zoom)*.5f),zoom,0);
        }
        sealed class ScreenPass:ScriptableRenderPass
        {
            public PixelCamera owner;public Material material;
            sealed class Data{public Material material;public TextureHandle source;public Vector4 mapping;public Vector4 size;}
            public override void RecordRenderGraph(RenderGraph graph,ContextContainer frame)
            {
                var resources=frame.Get<UniversalResourceData>();var camera=frame.Get<UniversalCameraData>();
                var source=RTHandles.Alloc(owner.Output);
                // The imported wrapper is released after recording; it does not own the RT.
                var input=graph.ImportTexture(source);
                int sw=owner.Output.width,sh=owner.Output.height;
                var lut=owner.screenPaletteLut;
                int luminanceSteps=Mathf.Clamp(owner.luminanceStepsPerStop,0,8);
                if(luminanceSteps>0 || (lut && lut.height>1 && lut.width==lut.height*lut.height))
                {
                    var descriptor=graph.GetTextureDesc(input);
                    descriptor.name="Pixel color quantization output";
                    descriptor.clearBuffer=false;
                    var mapped=graph.CreateTexture(descriptor);
                    var properties=new MaterialPropertyBlock();
                    properties.SetFloat("_LuminanceStepsPerStop",luminanceSteps);
                    if(luminanceSteps==0)
                    {
                        properties.SetTexture("_PaletteLut",lut);
                        properties.SetFloat("_PaletteResolution",lut.height);
                    }
                    var parameters=new RenderGraphUtils.BlitMaterialParameters(input,mapped,material,1)
                    {
                        propertyBlock=properties
                    };
                    graph.AddBlitPass(parameters,passName:"Pixel: color quantization on lighting grid");
                    input=mapped;
                }
                using(var builder=graph.AddRasterRenderPass<Data>("Pixel: integer upscale before screen Bloom",out var data))
                {
                    data.material=material;data.source=input;
                    data.mapping=PixelMapping(owner,camera.cameraTargetDescriptor);
                    data.size=new Vector4(sw,sh,0,0);
                    builder.UseTexture(input,AccessFlags.Read);builder.SetRenderAttachment(resources.activeColorTexture,0);
                    builder.SetRenderFunc(static(Data d,RasterGraphContext context)=>
                    {
                        var props=new MaterialPropertyBlock();props.SetTexture("_PixelImage",d.source);
                        props.SetVector("_PixelMapping",d.mapping);props.SetVector("_PixelImageSize",d.size);
                        context.cmd.DrawProcedural(Matrix4x4.identity,d.material,0,MeshTopology.Triangles,3,1,props);
                    });
                }
                // Retain the wrapper until the next recording, after the previous graph executed.
                previous?.Release();previous=source;
            }
            RTHandle previous;
            public void Release(){previous?.Release();previous=null;}
        }
    }
}
