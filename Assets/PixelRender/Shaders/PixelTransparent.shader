Shader "TA/PixelRender/Transparent"
{
    Properties
    {
        _BaseMap("Texture", 2D) = "white" {}
        _BaseColor("Tint and opacity", Color) = (0.55,0.82,1,0.35)
        _ReflectionCube("Glass environment", Cube) = "" {}
        _GlassReflection("Glass reflection strength", Range(0,1)) = 0
        _Roughness("Glass roughness", Range(0,1)) = 0
        _EdgeRefractionPixels("Edge refraction distance (pixels)", Range(0,12)) = 0
        _EdgeDepthThreshold("Edge depth threshold (world units)", Float) = 0.12
        _EdgeReflection("Edge reflection boost", Range(0,1)) = 0
        _RefractionPixels("Refraction distance (pixels)", Range(0,24)) = 0
        _RefractionIOR("Refraction IOR", Range(1,2.5)) = 1.45
        [HDR] _EmissionColor("Emission", Color) = (0,0,0,0)
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Blend SrcAlpha OneMinusSrcAlpha
        ColorMask RGB
        Cull Back
        ZWrite Off

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);
        TEXTURECUBE(_ReflectionCube);
        SAMPLER(sampler_ReflectionCube);
        CBUFFER_START(UnityPerMaterial)
        float4 _BaseMap_ST;
        float4 _BaseColor;
        float4 _EmissionColor;
        float _GlassReflection,_Roughness,_RefractionPixels,_RefractionIOR;
        float _EdgeRefractionPixels,_EdgeReflection,_EdgeDepthThreshold;
        CBUFFER_END

        struct Attributes
        {
            float4 positionOS:POSITION;
            float2 uv:TEXCOORD0;
            float3 normalOS:NORMAL;
        };
        struct Varyings
        {
            float4 positionCS:SV_POSITION;
            float2 uv:TEXCOORD0;
            float eyeDepth:TEXCOORD1;
            float3 positionWS:TEXCOORD2;
            float3 normalWS:TEXCOORD3;
        };
        float DielectricF0()
        {
            float ior=max(1,_RefractionIOR);
            float ratio=(ior-1)/(ior+1);
            return ratio*ratio;
        }

        float Fresnel(float cosine)
        {
            float grazing=1-saturate(cosine);
            return lerp(DielectricF0(),1,grazing*grazing*grazing*grazing*grazing);
        }

        float4 SurfaceColor(Varyings input,float3 viewDir,float4 texel,float edge,float3 directSpecular)
        {
            float3 tint=texel.rgb*_BaseColor.rgb+_EmissionColor.rgb;
            float opacity=saturate(texel.a*_BaseColor.a);
            if(_GlassReflection<=0) return float4(tint,opacity);

            float3 normal=normalize(input.normalWS);
            float fresnel=Fresnel(dot(normal,viewDir));
            float reflectance=lerp(fresnel,1,edge*_EdgeReflection)*_GlassReflection*saturate(texel.a);
            float transmission=opacity*(1-reflectance);
            float alpha=reflectance+transmission;
            float roughness=saturate(_Roughness);
            float mip=6*roughness*(1.7-.7*roughness);
            float3 reflection=SAMPLE_TEXTURECUBE_LOD(_ReflectionCube,sampler_ReflectionCube,
                reflect(-viewDir,normal),mip).rgb;
            reflection/=1+roughness*roughness*roughness*roughness;
            // Convert the combined premultiplied terms to the pass's straight-alpha blend.
            return float4((reflection*reflectance+tint*transmission+directSpecular*saturate(texel.a))/max(alpha,1e-5),alpha);
        }
            TEXTURE2D(_PixelOpaqueDepth);
            TEXTURE2D(_PixelTransparentBackground);
            float4 _PixelTransparentSize;
            float4x4 _PixelTransparentVP,_PixelCaptureView,_PixelObjectSnap,_PixelRigidDelta,_PixelRigidNormal;
            float4 _PixelTransparentCamera;
            float3 _PixelTransparentViewAxis;
            int _PixelTransparentScale;

            Varyings PixelVertex(Attributes input)
            {
                Varyings output;
                float4 world=mul(_PixelObjectSnap,mul(_PixelRigidDelta,
                    float4(TransformObjectToWorld(input.positionOS.xyz),1)));
                output.positionCS=mul(_PixelTransparentVP,world);
                output.eyeDepth=-mul(_PixelCaptureView,world).z;
                output.positionWS=world.xyz;
                output.normalWS=mul((float3x3)_PixelRigidNormal,TransformObjectToWorldNormal(input.normalOS));
                output.uv=TRANSFORM_TEX(input.uv,_BaseMap);
                return output;
            }

            TEXTURE2D(_PixelTransparentMask);
            int _PixelTransparentId,_PixelTransparentLayer;

            float4 PixelOpaqueDepth(int2 pixel)
            {
                return LOAD_TEXTURE2D(_PixelOpaqueDepth,pixel*_PixelTransparentScale+_PixelTransparentScale/2);
            }
            void ClipOpaque(Varyings input)
            {
                float4 depth=PixelOpaqueDepth(int2(input.positionCS.xy));
                if(depth.a>.5) clip(depth.r-input.eyeDepth+.001);
            }
            float DepthEdge(int2 pixel,float centerDepth)
            {
                float2 glass=LOAD_TEXTURE2D(_PixelTransparentMask,pixel).rg;
                float threshold=max(_EdgeDepthThreshold,.001);
                float4 opaque=PixelOpaqueDepth(pixel);
                if(glass.r>0)
                {
                    float gap=glass.g-opaque.r;
                    if(opaque.a>.5 && gap>.001)
                    {
                        // A negative edge bends the sample away from the occluding object.
                        return glass.r==_PixelTransparentId && gap<=threshold ? -1 : 0;
                    }
                    return glass.g-centerDepth>threshold;
                }
                return opaque.a<=.5 || opaque.r-centerDepth>threshold;
            }
            float GlassEdge(int2 pixel,float eyeDepth,out float2 outward)
            {
                outward=0;
                if(_EdgeRefractionPixels<=0 && _EdgeReflection<=0) return 0;
                float2 center=LOAD_TEXTURE2D(_PixelTransparentMask,pixel).rg;
                if(center.r!=_PixelTransparentId || abs(center.g-eyeDepth)>.001) return 0;
                int2 last=int2(_PixelTransparentSize.xy)-1;
                float left=DepthEdge(max(pixel-int2(1,0),0),center.g);
                float right=DepthEdge(min(pixel+int2(1,0),last),center.g);
                float up=DepthEdge(max(pixel-int2(0,1),0),center.g);
                float down=DepthEdge(min(pixel+int2(0,1),last),center.g);
                outward=float2(right-left,down-up);
                return saturate(abs(left)+abs(right)+abs(up)+abs(down));
            }
        ENDHLSL

        Pass
        {
            Name "PixelTransparent"
            Tags { "LightMode"="PixelTransparent" }
            ZTest Always
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PixelVertex
            #pragma fragment PixelFragment

            #include "../Resources/PixelLights.hlsl"

            float3 GlassDirect(float3 position,float3 normal,float3 viewDir)
            {
                float noV=max(saturate(dot(normal,viewDir)),.001);
                float alpha=max(_Roughness*_Roughness,.01);
                float a2=alpha*alpha;
                float3 result=0;
                uint layer=1u << (uint)_PixelTransparentLayer;
                [loop] for(int j=0;j<_LightCount;j++)
                {
                    if(!AffectsLayer(j,layer)) continue;
                    float3 lightDir;
                    float attenuation;
                    SampleLight(j,position,lightDir,attenuation);
                    float noL=saturate(dot(normal,lightDir));
                    if(noL<=0 || attenuation<=0) continue;
                    float3 halfDir=SafeNormalize(lightDir+viewDir);
                    float noH=saturate(dot(normal,halfDir));
                    float d=(noH*a2-noH)*noH+1;
                    float distribution=a2/(PI*d*d);
                    float visibility=.5/max(noL*sqrt(noV*noV*(1-a2)+a2)
                        +noV*sqrt(noL*noL*(1-a2)+a2),.001);
                    result+=_LightColors[j].rgb*(attenuation*noL*distribution*visibility*Fresnel(dot(viewDir,halfDir)));
                }
                return result*_GlassReflection;
            }
            void AddTransmissionTap(int2 pixel,float eyeDepth,inout float3 color,inout float weight)
            {
                pixel=clamp(pixel,0,int2(_PixelTransparentSize.xy)-1);
                float4 depth=PixelOpaqueDepth(pixel);
                if(depth.a>.5 && depth.r<eyeDepth-.001) return;
                color+=LOAD_TEXTURE2D(_PixelTransparentBackground,pixel).rgb;
                weight+=1;
            }

            float4 PixelFragment(Varyings input):SV_Target
            {
                int2 pixel=int2(input.positionCS.xy);
                ClipOpaque(input);
                float3 viewDir=_PixelTransparentCamera.w>.5 ? _PixelTransparentViewAxis :
                    SafeNormalize(_PixelTransparentCamera.xyz-input.positionWS);
                float4 texel=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,input.uv);
                float2 outward;
                float edge=GlassEdge(pixel,input.eyeDepth,outward);
                float3 normal=normalize(input.normalWS);
                float3 directSpecular=_GlassReflection>0 ? GlassDirect(input.positionWS,normal,viewDir) : 0;
                float4 surface=SurfaceColor(input,viewDir,texel,edge,directSpecular);
                int blurRadius=(int)round(saturate(_Roughness)*8);
                if(texel.a<=0 || (blurRadius<=0 && _RefractionPixels<=0 && edge*_EdgeRefractionPixels<=0))
                    return surface;

                float3 incident=-viewDir;
                float3 transmitted=refract(incident,normal,1/max(1,_RefractionIOR));
                float2 shift=mul((float3x3)_PixelCaptureView,transmitted-incident).xy*_RefractionPixels;
                #if UNITY_UV_STARTS_AT_TOP
                    shift.y=-shift.y;
                #endif
                shift+=outward*_EdgeRefractionPixels;
                int2 refractedPixel=clamp(pixel+int2(round(shift)),0,int2(_PixelTransparentSize.xy)-1);
                if(blurRadius<=0 && all(refractedPixel==pixel)) return surface;
                float4 refractedDepth=PixelOpaqueDepth(refractedPixel);
                // A screen-space ray must not pull an opaque foreground object through the glass.
                if(refractedDepth.a>.5 && refractedDepth.r<input.eyeDepth-.001)
                {
                    if(blurRadius<=0) return surface;
                    refractedPixel=pixel;
                }

                float3 background=LOAD_TEXTURE2D(_PixelTransparentBackground,refractedPixel).rgb;
                if(blurRadius>0)
                {
                    float weight=4;
                    background*=weight;
                    AddTransmissionTap(refractedPixel+int2(blurRadius,0),input.eyeDepth,background,weight);
                    AddTransmissionTap(refractedPixel-int2(blurRadius,0),input.eyeDepth,background,weight);
                    AddTransmissionTap(refractedPixel+int2(0,blurRadius),input.eyeDepth,background,weight);
                    AddTransmissionTap(refractedPixel-int2(0,blurRadius),input.eyeDepth,background,weight);
                    background/=weight;
                }
                float refractedWeight=(1-surface.a)*saturate(texel.a);
                float alpha=surface.a+refractedWeight;
                return float4((surface.rgb*surface.a+background*refractedWeight)/max(alpha,1e-5),alpha);
            }
            ENDHLSL
        }

        Pass
        {
            Name "PixelTransparentMask"
            Tags { "LightMode"="PixelTransparentMask" }
            Blend Off
            ColorMask RG
            ZTest LEqual
            ZWrite On
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex PixelVertex
            #pragma fragment MaskFragment

            float2 MaskFragment(Varyings input):SV_Target
            {
                // Keep glass depth behind opaque pixels to detect contact on the visible side.
                clip(SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,input.uv).a-.001);
                return float2(_PixelTransparentId,input.eyeDepth);
            }
            ENDHLSL
        }

        Pass
        {
            Name "Forward"
            Tags { "LightMode"="UniversalForward" }
            ZTest LEqual
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex ForwardVertex
            #pragma fragment ForwardFragment
            Varyings ForwardVertex(Attributes input)
            {
                Varyings output;
                output.positionWS=TransformObjectToWorld(input.positionOS.xyz);
                output.normalWS=TransformObjectToWorldNormal(input.normalOS);
                output.positionCS=TransformWorldToHClip(output.positionWS);
                output.uv=TRANSFORM_TEX(input.uv,_BaseMap);
                output.eyeDepth=0;
                return output;
            }
            float4 ForwardFragment(Varyings input):SV_Target
            {
                float4 texel=SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,input.uv);
                return SurfaceColor(input,GetWorldSpaceNormalizeViewDir(input.positionWS),texel,0,0);
            }
            ENDHLSL
        }
    }
}
