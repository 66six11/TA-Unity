Shader "TA/Mesh Cloud/Bump Noise Cloud"
{
    Properties
    {
        [NoScaleOffset] _NoiseVolume ("3D Perlin Noise", 3D) = "" {}
        _NoiseSize ("World Units Per Noise Tile", Float) = 64
        _DistantNoiseScale ("Distant Noise Tile Multiplier", Range(1, 4)) = 1.4
        _DistanceRange ("Distance LOD Start / End", Vector) = (80, 620, 0, 0)
        _NearThickness ("Near Shell Thickness Multiplier", Range(0, 1)) = 0.48
        _CutoffRange ("Inner / Outer Noise Cutoff", Vector) = (0.27, 0.77, 0, 0)
        _CutoffPower ("Cutoff Curve Power", Range(0.2, 4)) = 0.72
        _NoiseEdgeWidth ("Noise Edge Softness", Range(0, 0.15)) = 0.045
        _ShadowFade ("Shadow Fade Start / End", Vector) = (100, 110, 0, 0)
        _DepthFadeDistance ("Opaque Intersection Fade Distance", Float) = 0
        _ShadeColor ("Shade", Color) = (0.36, 0.49, 0.68, 1)
        _SunColor ("Sunlit", Color) = (1, 0.97, 0.89, 1)
        _Backscatter ("Backscatter", Range(0, 1)) = 0.55
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" "Queue" = "Transparent" }

        Pass
        {
            Name "BumpNoiseShell"
            Tags { "LightMode" = "UniversalForwardOnly" }
            Cull Back
            ZWrite On
            Blend SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 3.5
            #pragma target 4.5 _LIVE_CLOUD_MESH
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma multi_compile_instancing
            #pragma multi_compile_local _ _LIVE_CLOUD_MESH
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            #if defined(_LIVE_CLOUD_MESH)
                #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
                #include "UnityIndirect.cginc"
                float4x4 _LiveObjectToWorld;
                float4x4 _LiveWorldToObject;
                float _LiveShellThickness;
            #endif

            TEXTURE3D(_NoiseVolume);
            SAMPLER(sampler_NoiseVolume);

            CBUFFER_START(UnityPerMaterial)
                float _NoiseSize;
                float _DistantNoiseScale;
                float4 _DistanceRange;
                float _NearThickness;
                float4 _CutoffRange;
                float _CutoffPower;
                float _NoiseEdgeWidth;
                float4 _ShadowFade;
                float _DepthFadeDistance;
                half4 _ShadeColor;
                half4 _SunColor;
                half _Backscatter;
            CBUFFER_END

            float4 _NoiseOffset;
            UNITY_INSTANCING_BUFFER_START(Shells)
                UNITY_DEFINE_INSTANCED_PROP(float4, _Shell)
            UNITY_INSTANCING_BUFFER_END(Shells)

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                #if defined(_LIVE_CLOUD_MESH)
                    uint instanceID : SV_InstanceID;
                #else
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                #endif
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 noisePosition : TEXCOORD1;
                half3 normalWS : TEXCOORD2;
                nointerpolation half fraction : TEXCOORD3;
                float eyeDistance : TEXCOORD4;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                #if defined(_LIVE_CLOUD_MESH)
                    InitIndirectDrawArgs(0);
                    #if defined(UNITY_STEREO_INSTANCING_ENABLED)
                        uint instance = GetIndirectInstanceID(unity_InstanceID);
                    #else
                        uint instance = GetIndirectInstanceID(input.instanceID);
                    #endif
                    float fraction = instance / max(1.0, GetIndirectInstanceCount() - 1.0);
                    float2 shell = float2(fraction * _LiveShellThickness, fraction);
                    float3 baseWS = mul(_LiveObjectToWorld, float4(input.positionOS, 1)).xyz;
                #else
                    float2 shell = UNITY_ACCESS_INSTANCED_PROP(Shells, _Shell).xy;
                    float3 baseWS = TransformObjectToWorld(input.positionOS);
                #endif
                float distanceToEye = IsPerspectiveProjection()
                    ? distance(baseWS, GetCameraPositionWS())
                    : abs(TransformWorldToView(baseWS).z);
                float distanceBlend = smoothstep(_DistanceRange.x, max(_DistanceRange.x + 1, _DistanceRange.y), distanceToEye);
                float push = shell.x * lerp(_NearThickness, 1, distanceBlend);
                float3 positionOS = input.positionOS + SafeNormalize(input.normalOS) * push;
                output.eyeDistance = distanceToEye;
                #if defined(_LIVE_CLOUD_MESH)
                    output.positionWS = mul(_LiveObjectToWorld, float4(positionOS, 1)).xyz;
                    output.normalWS = SafeNormalize(mul(input.normalOS, (float3x3)_LiveWorldToObject));
                #else
                    output.positionWS = TransformObjectToWorld(positionOS);
                    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                #endif
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.noisePosition = output.positionWS / (max(_NoiseSize, 0.01) * lerp(1, _DistantNoiseScale, distanceBlend));
                output.fraction = shell.y;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half layer = input.fraction;
                half3 normal = normalize(input.normalWS);
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half facingView = saturate(dot(normal, view));
                half opacity = 1;
                if (layer > 0)
                {
                    float noise = SAMPLE_TEXTURE3D(_NoiseVolume, sampler_NoiseVolume,
                        input.noisePosition + _NoiseOffset.xyz).r;
                    float cutoff = lerp(_CutoffRange.x, _CutoffRange.y, pow(layer, _CutoffPower));
                    float density = noise - cutoff;
                    float edge = max(_NoiseEdgeWidth, clamp(fwidth(density) * 0.5, 0.001, 0.15));
                    opacity = smoothstep(-edge, edge, density);
                    // Low view angles expose the gaps between shells. Taper the outer layers there.
                    opacity *= lerp(1, smoothstep(0, 0.35, facingView), smoothstep(0, 0.4, layer));
                    clip(opacity - 0.001);
                }

                if (_DepthFadeDistance > 0)
                {
                    float rawDepth = SampleSceneDepth(GetNormalizedScreenSpaceUV(input.positionCS));
                    float sceneDepth = IsPerspectiveProjection()
                        ? LinearEyeDepth(rawDepth, _ZBufferParams) : LinearDepthToEyeDepth(rawDepth);
                    float cloudDepth = -TransformWorldToView(input.positionWS).z;
                    opacity *= saturate((sceneDepth - cloudDepth) / _DepthFadeDistance);
                    clip(opacity - 0.001);
                }

                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half facingLight = saturate(dot(normal, sun.direction));
                half diffuse = pow(facingLight, 2 - layer);
                half smoothView = pow(facingView, 2 - layer);
                half3 backlitDirection = sun.direction + normal * _Backscatter;
                half backscatter = saturate(dot(view, -backlitDirection));
                backscatter = saturate(pow(backscatter, 2 + layer * 2) * 1.5);
                half shadowFade = saturate((input.eyeDistance - _ShadowFade.x) /
                    max(_ShadowFade.y - _ShadowFade.x, 0.001));
                half shadow = lerp(sun.shadowAttenuation, 1, shadowFade);
                half viewLight = smoothView * 0.5;
                half sunLight = shadow * saturate(diffuse + backscatter) * (1 - facingView * 0.5);
                half finalLight = saturate(viewLight + sunLight * Luminance(sun.color));
                return half4(lerp(_ShadeColor.rgb, _SunColor.rgb, finalLight), opacity);
            }
            ENDHLSL
        }
    }
}
