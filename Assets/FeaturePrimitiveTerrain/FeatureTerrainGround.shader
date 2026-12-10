Shader "TA/Feature Primitive Terrain/Ground"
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
                float3 p = input.positionWS;
                half3 n = normalize(input.normalWS);
                float2 rockSpace = p.xz + p.y * float2(0.54, -0.71);
                float patch = Noise(rockSpace * 0.072);
                float grain = Noise(rockSpace * 0.42);
                float flecks = Noise(p.xz * 1.6);
                float slope = 1.0 - saturate(n.y);
                float stratum = sin(p.y * 0.95 + p.x * 0.048 + p.z * 0.09 + patch * 4.1);
                float stone = smoothstep(0.16, 0.5, slope + (grain - 0.5) * 0.14);
                float snow = smoothstep(103.0, 137.0, p.y + (patch - 0.5) * 30.0 - 44.0 * slope);
                float sand = (1.0 - smoothstep(13.5, 21.0, p.y - 0.015 * p.z + patch * 2.3))
                    * (1.0 - stone);

                half3 grass = lerp(half3(0.035, 0.090, 0.049), half3(0.24, 0.29, 0.100), patch);
                half3 rock = lerp(half3(0.13, 0.112, 0.099), half3(0.37, 0.315, 0.24), grain * 0.64 + 0.09 * stratum + 0.22);
                half3 color = lerp(grass * lerp(0.72, 1.19, flecks), half3(0.43, 0.35, 0.20), sand);
                color = lerp(lerp(color, rock, stone), half3(0.77, 0.86, 0.88), snow);

                half sun = saturate(dot(n, normalize(half3(-0.73, 0.65, -0.32))));
                color *= half3(0.42, 0.53, 0.62) + sun * half3(0.88, 0.77, 0.62);
                return half4(color, 1);
            }
            ENDHLSL
        }
    }
}
