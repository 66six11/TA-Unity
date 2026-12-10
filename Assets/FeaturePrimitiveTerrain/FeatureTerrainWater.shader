Shader "TA/Feature Primitive Terrain/Water"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }
        Pass
        {
            Tags { "LightMode" = "UniversalForwardOnly" }
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "FeatureTerrainLook.hlsl"

            half4 Frag(Varyings input) : SV_Target
            {
                clip(min(input.terrainUV, 1.0 - input.terrainUV));
                float3 p = input.positionWS;
                float2 flow = float2(input.uv.x * 7.0, input.uv.y * 0.3 + _Time.y * 1.8);
                float ripple = Noise(flow) * 0.68 + Noise(flow * 3.1) * 0.32;
                float bank = smoothstep(0.19, 0.34, abs(input.uv.x - 0.5));
                float grazing = pow(1.0 - saturate(GetWorldSpaceNormalizeViewDir(p).y), 3.0);
                half3 color = lerp(half3(0.013, 0.19, 0.18), half3(0.09, 0.46, 0.34), bank);
                color = lerp(color, half3(0.31, 0.64, 0.73), grazing * 0.63);
                color *= lerp(0.78, 1.22, ripple);
                color += half3(0.26, 0.39, 0.40) * smoothstep(0.72, 0.90, ripple);
                return half4(color, 1);
            }
            ENDHLSL
        }
    }
}
