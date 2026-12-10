Shader "TA/Large World Mesh Cloud"
{
    Properties
    {
        _TopColor("Sunlit Cloud", Color) = (0.98, 0.97, 0.91, 1)
        _BodyColor("Cloud Body", Color) = (0.50, 0.62, 0.83, 1)
        _BaseColor("Cloud Base", Color) = (0.24, 0.34, 0.58, 1)
        _RimColor("Forward Scattering", Color) = (1, 0.87, 0.64, 1)
        [Toggle] _ToonCloud("Toon Lighting", Float) = 1
        _AmbientColor("Toon Ambient", Color) = (0.50, 0.62, 0.79, 1)
        _AtmosphereColor("Distance Color", Color) = (0.41, 0.60, 0.77, 1)
        _DirectThreshold("Sunlit Threshold", Range(0, 1)) = 0.55
        _CombinedThreshold("Midtone Threshold", Range(0, 2)) = 0.79
        _DitherEnergy("Checkerboard Energy Offset", Range(0, 0.2)) = 0
        _DitherPixelSize("Checkerboard Pixel Size", Range(1, 8)) = 2
        _AtmosphereStart("Distance Fade Start", Float) = 510
        _AtmosphereEnd("Distance Fade End", Float) = 870
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Global Cloud Triangles"
            Tags { "LightMode"="UniversalForwardOnly" }
            Cull Back
            ZWrite On

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_fog

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawArgs
            #include "UnityIndirect.cginc"

            CBUFFER_START(UnityPerMaterial)
                float4 _TopColor;
                float4 _BodyColor;
                float4 _BaseColor;
                float4 _RimColor;
                float4 _AmbientColor;
                float4 _AtmosphereColor;
                float _ToonCloud;
                float _DirectThreshold;
                float _CombinedThreshold;
                float _DitherEnergy;
                float _DitherPixelSize;
                float _AtmosphereStart;
                float _AtmosphereEnd;
            CBUFFER_END

            struct CloudVertex { float3 position; float3 normal; };
            struct CloudTriangle { CloudVertex a, b, c; };
            StructuredBuffer<CloudTriangle> _CloudTriangles;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half fog : TEXCOORD2;
            };

            Varyings Vertex(uint vertexID : SV_VertexID)
            {
                InitIndirectDrawArgs(0);
                vertexID = GetIndirectVertexID(vertexID);
                CloudTriangle face = _CloudTriangles[vertexID / 3];
                uint corner = vertexID % 3;
                CloudVertex v = face.a;
                if (corner == 1) v = face.b;
                if (corner == 2) v = face.c;
                Varyings output;
                output.positionCS = TransformWorldToHClip(v.position);
                output.positionWS = v.position;
                output.normalWS = v.normal;
                output.fog = ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half3 BlendPalette(half3 a, half3 b, half weight)
            {
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return lerp(a, b, weight);
                #else
                    return SRGBToLinear(lerp(LinearToSRGB(a), LinearToSRGB(b), weight));
                #endif
            }

            half FilteredBand(float energy, float threshold)
            {
                float width = max(fwidth(energy) * 0.5, 0.001);
                return smoothstep(threshold - width, threshold + width, energy);
            }

            half3 ToonColor(Varyings input, half3 normal, half cosineToSun)
            {
                // The clipmap stores triangles. Estimate light exposure from its field normals.
                float diffuse = saturate(0.5 + 0.5 * cosineToSun);
                float skyOcclusion = 1 - saturate(0.5 + 0.5 * normal.y);
                float sunOcclusion = 1 - diffuse;
                float sunDepth = 1.4 * sunOcclusion * sunOcclusion + 0.35 * skyOcclusion;
                float skyDepth = 2 * skyOcclusion * skyOcclusion;
                float direct = diffuse * exp2(-sunDepth * 0.57);
                float ambient = 0.56 * exp2(-skyDepth * 0.38);

                half midtone = FilteredBand(direct + ambient, _CombinedThreshold);
                half sunlit = FilteredBand(direct, _DirectThreshold);
                if (_DitherEnergy > 0)
                {
                    float2 pixel = floor(input.positionCS.xy / max(1, round(_DitherPixelSize)));
                    float shift = _DitherEnergy * fmod(pixel.x + pixel.y, 2);
                    midtone = step(_CombinedThreshold, direct + ambient - 2 * shift);
                    sunlit = step(_DirectThreshold, direct - shift);
                }
                half3 color = BlendPalette(_AmbientColor.rgb, _TopColor.rgb, lerp(0.4 * midtone, 1, sunlit));

                float depth = -TransformWorldToView(input.positionWS).z;
                float range = max(_AtmosphereEnd - _AtmosphereStart, 0.001);
                float fade = saturate((depth - _AtmosphereStart) / range);
                half atmosphereBand = min(floor(fade * fade * 4), 3) * 0.25;
                return BlendPalette(color, _AtmosphereColor.rgb, atmosphereBand);
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                half3 normal = SafeNormalize(input.normalWS);
                Light sun = GetMainLight();
                half cosineToSun = dot(normal, sun.direction);
                if (_ToonCloud > 0.5)
                    return half4(MixFog(ToonColor(input, normal, cosineToSun), input.fog), 1);

                half underside = smoothstep(-0.8h, 0.35h, normal.y);
                half3 body = lerp(_BaseColor.rgb, _BodyColor.rgb, underside);
                half lit = saturate(0.40h + 0.50h * cosineToSun + 0.15h * saturate(normal.y));
                half3 color = lerp(body, _TopColor.rgb, smoothstep(0, 1, lit));
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half rim = pow(1 - saturate(dot(normal, view)), 3);
                color += rim * smoothstep(-0.5h, 0.7h, cosineToSun) * _RimColor.rgb * 0.23h;
                return half4(MixFog(color, input.fog), 1);
            }
            ENDHLSL
        }
    }
}
