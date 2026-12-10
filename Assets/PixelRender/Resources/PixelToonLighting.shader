Shader "Hidden/TA/PixelToonLighting"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off
        HLSLINCLUDE
        #include "UnityCG.cginc"
        sampler2D _AlbedoBuffer,_NormalBuffer,_DepthBuffer,_Emission,_DirectRadiance,_BakedGI,_Connectivity,_AAConnectivity;
        samplerCUBE _EnvironmentReflection;
        float _EnvironmentIntensity,_EnvironmentMaxMip;
        float4 _InformationSize,_PixelStep,_Background,_OutlineTint;
        float4x4 _InverseProjection,_ViewToWorld,_WorldToView;
        float4 _OutputSize;
        float _AAThreshold,_AAStrength,_ConnectivityTolerance;
        #include "PixelLights.hlsl"
        int _MainLightIndex,_Bands,_View,_SamplingScale;
        #include "PixelSampling.hlsl"
        float _GIIntensity,_Exposure,_ToneMapping,_Outline,_SolidColor;
        float2 SampleUV(float2 uv) { return (floor(uv*_InformationSize.xy+.0001)+.5)*_InformationSize.zw; }
        float3 WorldPosition(float2 uv,float depth)
        {
            float2 clip=uv*2-1;
            #if UNITY_UV_STARTS_AT_TOP
                clip.y=-clip.y;
            #endif
            #if defined(UNITY_REVERSED_Z)
                float nearZ=1,farZ=0;
            #else
                float nearZ=UNITY_NEAR_CLIP_VALUE,farZ=1;
            #endif
            float4 a=mul(_InverseProjection,float4(clip,nearZ,1)),b=mul(_InverseProjection,float4(clip,farZ,1));
            float3 p=a.xyz/a.w,q=b.xyz/b.w;
            return mul(_ViewToWorld,float4(p+(q-p)*((-depth-p.z)/(q.z-p.z)),1)).xyz;
        }
        float3 Display(float3 color)
        {
            color=max(color*_Exposure,0);
            // Bounded HDR shoulder with exact black, applied after GI transport.
            return _ToneMapping>.5 ? color/(1+color) : color;
        }
        float2 MaterialProperties(float packed)
        {
            uint bits=(uint)max(0,round(packed)-1);
            return float2(bits&31u,bits>>5)/31.0;
        }
        // SloanePixelartURP: camera axis and palette step mapping shared by the lighting terms.
        float3 SurfaceViewDirection()
        {
            return mul((float3x3)_ViewToWorld,float3(0,0,1));
        }
        float PaletteStep(float value,float levels,float bias)
        {
            float level=floor(value*levels+bias);
            return saturate((level+level/(levels-1))/levels);
        }
        float3 Specular(float3 p,float3 viewDir,uint layer,float3 normal,float3 albedo,float2 physical)
        {
            float exponent=exp2(5*physical.y+1);
            float3 specularTint=lerp(float3(1,1,1),albedo,physical.x);
            float3 sum=0;
            [loop] for(int j=0;j<_LightCount;j++)
            {
                if(!AffectsLayer(j,layer)) continue;
                float3 direction;
                float attenuation;
                SampleLight(j,p,direction,attenuation);
                float3 halfVector=direction+viewDir;
                halfVector*=rsqrt(max(dot(halfVector,halfVector),1e-6));
                float noH=saturate(dot(normal,halfVector));
                float highlight=PaletteStep(pow(noH,exponent)*attenuation,2,0);
                sum+=highlight*_LightColors[j].rgb;
            }
            return sum*specularTint*physical.y;
        }
        float3 EnvironmentSpecular(float3 normal,float3 viewDir,float3 albedo,float2 physical,bool connectivityEdge)
        {
            float perceptualRoughness=1-physical.y;
            float mip=perceptualRoughness*(1.7-.7*perceptualRoughness)*_EnvironmentMaxMip;
            float3 direction=reflect(-viewDir,normal);
            float3 radiance=texCUBElod(_EnvironmentReflection,float4(direction,mip)).rgb;

            // SloanePixelartURP: two levels of N·V before Fresnel, with a one-level bias at AA edges.
            float noV=saturate(dot(normal,viewDir));
            float levelBias=connectivityEdge ? 1 : 0;
            float bandedNoV=PaletteStep(noV,2,levelBias);
            float grazing=1-bandedNoV;
            float reflectivity=lerp(.04,1,physical.x);
            float fresnel=grazing*grazing*grazing*grazing*(1-reflectivity);
            float3 baseSpecular=albedo*physical.x;
            float grazingTerm=saturate(physical.y+reflectivity);
            float3 reflectance=lerp(baseSpecular,grazingTerm,fresnel);
            float roughness=perceptualRoughness*perceptualRoughness;
            return radiance*reflectance*(_EnvironmentIntensity/(1+roughness*roughness));
        }
        ENDHLSL
        Pass
        {
            Name "DeferredToonLighting"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment frag
            float4 frag(v2f_img i):SV_Target
            {
                float2 uv=SampleUV(i.uv); float4 depth=tex2D(_DepthBuffer,uv);
                if(depth.a<.5) return 0;
                float4 surface=tex2D(_NormalBuffer,uv);
                float3 p=WorldPosition(uv,depth.r),n=normalize(surface.xyz),sum=0;
                float3 albedo=tex2D(_AlbedoBuffer,uv).rgb;
                float metallic=MaterialProperties(surface.a).x;
                uint layer=1u << (uint)round(depth.g);
                float connected=tex2D(_AAConnectivity,i.uv).g;
                [loop] for(int j=0;j<_LightCount;j++)
                {
                    if(!AffectsLayer(j,layer)) continue;
                    float3 l; float attenuation;
                    SampleLight(j,p,l,attenuation);
                    float levels=j==_MainLightIndex ? _Bands : 3;
                    float singleLevel=1/(levels-1);
                    float diffuse=pow(saturate(dot(n,l)*attenuation),1.0/2.2);
                    float band=PaletteStep(diffuse,levels,0);
                    if(connected<_AAThreshold && band>singleLevel)
                        band-=_AAStrength*singleLevel;
                    sum+=band*_LightColors[j].rgb;
                }
                return float4(albedo*(1-metallic)*sum+tex2D(_Emission,uv).rgb,1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "CompositeAndOutline"
            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert_img
            #pragma fragment frag
            float3 Shade(float2 uv)
            {
                float2 sample=PixelBlockCenterUV(uv,_OutputSize.xy,_InformationSize.zw,_SamplingScale);
                float4 albedo=tex2D(_AlbedoBuffer,sample);
                if(albedo.a<.5) return _View==0 || _View==1 || _View==5 ? _Background.rgb : 0;
                float3 direct=tex2D(_DirectRadiance,sample).rgb;
                if(_View==3) return Display(direct);
                float4 surface=tex2D(_NormalBuffer,sample);
                float2 physical=MaterialProperties(surface.a);
                float diffuseWeight=.96*(1-physical.x);
                float3 indirect=0;
                if(_View==0 || _View==2)
                    indirect=tex2D(_BakedGI,sample).rgb*albedo.rgb*(_GIIntensity*diffuseWeight);
                if(_View==2) return Display(indirect);
                bool hasDirectSpecular=_View!=5 && physical.y>0 && _LightCount>0;
                bool hasEnvironment=(_View==0 || _View==5) && _EnvironmentIntensity>0;
                float3 specular=0,environment=0;
                if(hasDirectSpecular || hasEnvironment)
                {
                    float4 depth=tex2D(_DepthBuffer,sample);
                    float3 position=WorldPosition(sample,depth.r);
                    float3 viewDir=SurfaceViewDirection();
                    float3 normal=normalize(surface.xyz);
                    // Resolved trail samples carry their temporal weight in emission alpha.
                    float weight=tex2D(_Emission,sample).a;
                    if(hasDirectSpecular)
                        specular=weight*Specular(position,viewDir,1u << (uint)round(depth.g),normal,albedo.rgb,physical);
                    if(hasEnvironment)
                    {
                        bool connectivityEdge=tex2D(_AAConnectivity,uv).g<_AAThreshold;
                        environment=weight*EnvironmentSpecular(normal,viewDir,albedo.rgb,physical,connectivityEdge);
                    }
                }
                if(_View==5) return Display(environment);
                return Display(direct+specular+(_View==0 ? indirect+environment : 0));
            }
            float4 frag(v2f_img i):SV_Target
            {
                float3 color=Shade(i.uv);
                if(_View==0 && _Outline>.5)
                {
                    float4 links=tex2D(_Connectivity,i.uv); float3 ink=0; float weight=0;
                    [unroll] for(int k=0;k<4;k++)
                    {
                        uint bits=(uint)round(links[k]);
                        if((bits&1)==0 && (bits&2)==0)
                        {
                            float2 dir=k==0 ? float2(1,0) : k==1 ? float2(-1,0) : k==2 ? float2(0,1) : float2(0,-1);
                            float2 uv=i.uv+dir*_PixelStep.xy;
                            if(tex2D(_AlbedoBuffer,PixelBlockCenterUV(uv,_OutputSize.xy,_InformationSize.zw,_SamplingScale)).a>.5)
                            { ink+=_SolidColor>.5 ? _OutlineTint.rgb : Shade(uv)*_OutlineTint.rgb; weight++; }
                        }
                    }
                    if(weight>0) color=ink/weight;
                }
                return float4(color,1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "LocalConnectivityForAA"
            HLSLPROGRAM
            #pragma target 4.0
            #pragma vertex vert_img
            #pragma fragment frag
            bool Linked(float4 a,float4 b,float3 pa,float3 pb,float3 na,float3 nb)
            {
                if(a.a<.5 || b.a<.5) return a.a<.5 && b.a<.5;
                float3 delta=pb-pa;
                float za=abs(mul((float3x3)_WorldToView,na).z),zb=abs(mul((float3x3)_WorldToView,nb).z);
                return abs(dot(na,delta))/max(za,.05)<=_ConnectivityTolerance || abs(dot(nb,delta))/max(zb,.05)<=_ConnectivityTolerance;
            }
            float4 frag(v2f_img input):SV_Target
            {
                float2 centerUV=PixelBlockCenterUV(input.uv,_OutputSize.xy,_InformationSize.zw,_SamplingScale);
                float4 center=tex2Dlod(_DepthBuffer,float4(centerUV,0,0));
                if(center.a<.5) return 0;
                float3 centerP=WorldPosition(centerUV,center.r),centerN=tex2Dlod(_NormalBuffer,float4(centerUV,0,0)).xyz;
                int2 size=int2(_SamplingScale,_SamplingScale);
                int count=size.x*size.y;
                float4 depths[64]; float3 points[64],normals[64]; int connected[64];
                float2 blockStart=PixelBlockStart(input.uv,_OutputSize.xy,_SamplingScale);
                int halfScale=_SamplingScale/2;
                int seed=halfScale*_SamplingScale+halfScale;
                [loop] for(int k=0;k<count;k++)
                {
                    int2 cell=int2(k%size.x,k/size.x);
                    float2 uv=(blockStart+cell+.5)*_InformationSize.zw;
                    depths[k]=tex2Dlod(_DepthBuffer,float4(uv,0,0));
                    points[k]=WorldPosition(uv,depths[k].r);
                    normals[k]=tex2Dlod(_NormalBuffer,float4(uv,0,0)).xyz;
                    connected[k]=0;
                }
                connected[seed]=Linked(center,depths[seed],centerP,points[seed],centerN,normals[seed]) ? 1 : 0;
                [loop] for(int iteration=0;iteration<count;iteration++)
                {
                    bool changed=false;
                    [loop] for(int k=0;k<count;k++)
                    {
                        if(connected[k]!=0) continue;
                        [unroll] for(int direction=0;direction<4;direction++)
                        {
                            int2 cell=int2(k%size.x,k/size.x);
                            cell+=direction==0 ? int2(1,0) : direction==1 ? int2(-1,0) : direction==2 ? int2(0,1) : int2(0,-1);
                            if(any(cell<0) || any(cell>=size)) continue;
                            int other=cell.y*size.x+cell.x;
                            if(connected[other]!=0 && Linked(depths[k],depths[other],points[k],points[other],normals[k],normals[other]))
                            { connected[k]=1;changed=true;break; }
                        }
                    }
                    if(!changed) break;
                }
                float total=0,visible=0;
                [loop] for(int k=0;k<count;k++)
                {
                    total+=connected[k];
                    visible+=(connected[k]!=0 || (depths[k].a>.5 && depths[k].r<center.r)) ? 1 : 0;
                }
                float ratio=visible/count;
                return float4(total/count,ratio,ratio<_AAThreshold ? 1 : 0,1);
            }
            ENDHLSL
        }
    }
}
