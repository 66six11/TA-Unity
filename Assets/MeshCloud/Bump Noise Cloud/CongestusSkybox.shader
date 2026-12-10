Shader "TA/Mesh Cloud/Congestus Skybox"
{
    Properties
    {
        _Zenith ("Zenith", Color) = (0.15, 0.29, 0.55, 1)
        _Horizon ("Horizon", Color) = (0.49, 0.74, 0.89, 1)
        _BelowHorizon ("Below Horizon", Color) = (0.26, 0.48, 0.66, 1)
        [HDR] _SunGlow ("Sun Glow", Color) = (0.51, 0.86, 1, 1)
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _Zenith;
                half4 _Horizon;
                half4 _BelowHorizon;
                half4 _SunGlow;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 direction : TEXCOORD0;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.direction = TransformObjectToWorldDir(input.positionOS, false);
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 direction = normalize(input.direction);
                float elevation = direction.y;
                half3 sky = lerp(_Horizon.rgb, _Zenith.rgb, smoothstep(0, 0.43, elevation));
                sky = lerp(sky, _BelowHorizon.rgb, smoothstep(0, 0.5, -elevation));

                Light sun = GetMainLight();
                float alignment = saturate(dot(direction, sun.direction));
                float halo = pow(alignment, 94) * 0.31 + pow(alignment, 420) * 0.35;
                float disc = smoothstep(0.99974, 0.99991, alignment);
                return half4(sky + (halo * _SunGlow.rgb + disc) * sun.color, 1);
            }
            ENDHLSL
        }
    }
}
