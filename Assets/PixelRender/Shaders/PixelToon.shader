Shader "TA/PixelRender/Toon"
{
    Properties
    {
        _BaseColor("Color", Color) = (1,1,1,1)
        [HDR] _EmissionColor("Emission radiance", Color) = (0,0,0,1)
        _BaseMap("Texture", 2D) = "white" {}
        [HideInInspector] _Cutoff("Cutoff", Float) = 0.5
        _Steps("Light bands", Range(2,6)) = 3
        _Metallic("Pixel metallic", Range(0,1)) = 0
        _Smoothness("Pixel smoothness", Range(0,1)) = 0
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" }
        Pass
        {
            Name "PixelSurface"
            Tags { "LightMode"="PixelSurface" }
            ZWrite On ZTest LEqual Cull Back
            HLSLPROGRAM
            #pragma target 3.5
            #pragma require mrt8
            #pragma vertex SurfaceVert
            #pragma fragment SurfaceFrag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/EntityLighting.hlsl"
            TEXTURE2D(_PixelLightmap);
            SAMPLER(sampler_PixelLightmap);
            TEXTURE2D(_PixelLightmapDirection);
            float4 _PixelLightmapST;
            float4 _PixelProbeSH[7];
            int _PixelBakedGIMode;
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _EmissionColor;
            float4 _BaseMap_ST;
            float _Cutoff;
            float _Steps;
            float _Metallic;
            float _Smoothness;
            CBUFFER_END
            float4x4 _PixelCaptureVP, _PixelCaptureView, _PixelObjectSnap;
            float4x4 _PixelRigidDelta, _PixelRigidNormal;
            float _PixelSurfaceId;
            float _PixelCaptureLayer;
            struct Input { float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 uv:TEXCOORD0; float2 lightmapUV:TEXCOORD1; };
            struct Surface { float4 positionCS:SV_POSITION; float3 normalWS:TEXCOORD0; float eyeDepth:TEXCOORD1; float2 uv:TEXCOORD2; float2 lightmapUV:TEXCOORD3; };
            struct Buffers { float4 albedo:SV_Target0; float4 normal:SV_Target1; float4 depth:SV_Target2; float4 radiance:SV_Target3; float4 bakedGI:SV_Target4; };
            Surface SurfaceVert(Input v)
            {
                Surface o;
                float3 world=mul(_PixelObjectSnap,mul(_PixelRigidDelta,float4(TransformObjectToWorld(v.positionOS.xyz),1))).xyz;
                o.positionCS=mul(_PixelCaptureVP,float4(world,1));
                o.normalWS=mul((float3x3)_PixelRigidNormal,TransformObjectToWorldNormal(v.normalOS));
                o.eyeDepth=-mul(_PixelCaptureView,float4(world,1)).z;
                o.uv=TRANSFORM_TEX(v.uv,_BaseMap);
                o.lightmapUV=v.lightmapUV*_PixelLightmapST.xy+_PixelLightmapST.zw;
                return o;
            }
            // Same baked-lightmap/SH split as URP SAMPLE_GI. Capture draws bind inputs explicitly.
            float3 SampleBakedGI(float2 uv,float3 normalWS)
            {
                const float4 identityST=float4(1,1,0,0);
                if(_PixelBakedGIMode==2)
                    return SampleDirectionalLightmap(TEXTURE2D_LIGHTMAP_ARGS(_PixelLightmap,sampler_PixelLightmap),
                        TEXTURE2D_LIGHTMAP_ARGS(_PixelLightmapDirection,sampler_PixelLightmap),uv,identityST,normalWS,true);
                if(_PixelBakedGIMode==1)
                    return SampleSingleLightmap(TEXTURE2D_LIGHTMAP_ARGS(_PixelLightmap,sampler_PixelLightmap),uv,identityST,true);
                return max(0,SampleSH9(_PixelProbeSH,normalWS));
            }
            Buffers SurfaceFrag(Surface i)
            {
                Buffers o;
                o.albedo=float4(_BaseColor.rgb*SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv).rgb,1);
                // Normal alpha carries two 5-bit material values in an exact half-float integer.
                // 0 is empty and 1 is the legacy/default matte surface.
                float2 materialBits=round(saturate(float2(_Metallic,_Smoothness))*31);
                o.normal=float4(normalize(i.normalWS),1+dot(materialBits,float2(1,32)));
                o.depth=float4(i.eyeDepth,_PixelCaptureLayer,_PixelSurfaceId,1);
                o.radiance=float4(_EmissionColor.rgb,1);
                o.bakedGI=float4(SampleBakedGI(i.lightmapUV,o.normal.xyz),1);
                return o;
            }
            ENDHLSL
        }
        Pass
        {
            Tags { "LightMode"="UniversalForward" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _EmissionColor;
            float4 _BaseMap_ST;
            float _Cutoff;
            float _Steps;
            float _Metallic;
            float _Smoothness;
            CBUFFER_END
            struct Attributes { float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 uv:TEXCOORD0; };
            struct Varyings { float4 positionCS:SV_POSITION; float3 positionWS:TEXCOORD0; float3 normalWS:TEXCOORD1; float2 uv:TEXCOORD2; };
            Varyings Vert(Attributes v)
            {
                Varyings o;
                o.positionWS=TransformObjectToWorld(v.positionOS.xyz);
                o.positionCS=TransformWorldToHClip(o.positionWS);
                o.normalWS=TransformObjectToWorldNormal(v.normalOS);
                o.uv=TRANSFORM_TEX(v.uv,_BaseMap);
                return o;
            }
            half4 Frag(Varyings i):SV_Target
            {
                Light sun=GetMainLight(TransformWorldToShadowCoord(i.positionWS));
                float diffuse=saturate(dot(normalize(i.normalWS),sun.direction))*sun.shadowAttenuation;
                float band=floor(diffuse*(_Steps-0.001))/(_Steps-1);
                float3 illumination=float3(0.28,0.34,0.48)+band*sun.color*0.72;
                half3 albedo=_BaseColor.rgb*SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,i.uv).rgb;
                return half4(albedo*illumination+_EmissionColor.rgb,1);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Meta"
            Tags { "LightMode"="Meta" }
            Cull Off
            HLSLPROGRAM
            #pragma vertex UniversalVertexMeta
            #pragma fragment FragMeta
            #pragma shader_feature EDITOR_VISUALIZATION
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/BRDF.hlsl"
            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);
            CBUFFER_START(UnityPerMaterial)
            float4 _BaseColor;
            float4 _EmissionColor;
            float4 _BaseMap_ST;
            float _Cutoff;
            float _Steps;
            float _Metallic;
            float _Smoothness;
            CBUFFER_END
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/UniversalMetaPass.hlsl"
            half4 FragMeta(Varyings input):SV_Target
            {
                half3 albedo=_BaseColor.rgb*SAMPLE_TEXTURE2D(_BaseMap,sampler_BaseMap,input.uv).rgb;
                half alpha=1;
                BRDFData brdf;
                InitializeBRDFData(albedo,_Metallic,half3(0,0,0),_Smoothness,alpha,brdf);
                MetaInput metaInput=(MetaInput)0;
                metaInput.Albedo=brdf.diffuse+brdf.specular*brdf.roughness*.5;
                metaInput.Emission=_EmissionColor.rgb;
                return UniversalFragmentMeta(input,metaInput);
            }
            ENDHLSL
        }
        UsePass "Universal Render Pipeline/Lit/ShadowCaster"
        UsePass "Universal Render Pipeline/Lit/DepthOnly"
    }
}
