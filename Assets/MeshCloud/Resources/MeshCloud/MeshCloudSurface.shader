Shader "TA/Mesh Cloud Surface"
{
    Properties
    {
        _TopColor ("Sunlit Cloud", Color) = (0.98, 0.95, 0.88, 1)
        _BodyColor ("Cloud Body", Color) = (0.50, 0.62, 0.83, 1)
        _BaseColor ("Cloud Base", Color) = (0.24, 0.34, 0.58, 1)
        _RimColor ("Forward Scattering", Color) = (1, 0.87, 0.64, 1)
        [Toggle] _ToonCloud ("Toon Lighting", Float) = 1
        _AmbientColor ("Toon Ambient", Color) = (0.46, 0.57, 0.75, 1)
        _AtmosphereColor ("Distance Color", Color) = (0.44, 0.66, 0.83, 1)
        _DirectThreshold ("Sunlit Threshold", Range(0, 1)) = 0.52
        _CombinedThreshold ("Midtone Threshold", Range(0, 2)) = 0.79
        _DitherEnergy ("Checkerboard Energy Offset", Range(0, 0.2)) = 0.07
        _DitherPixelSize ("Checkerboard Pixel Size", Range(1, 8)) = 2
        _AtmosphereStart ("Distance Fade Start", Float) = 23
        _AtmosphereEnd ("Distance Fade End", Float) = 57
        [HideInInspector] _LodTint ("LOD Tint", Color) = (1, 1, 1, 1)
        [HideInInspector] _ShowLod ("Show LOD", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "RenderType"="Opaque" "Queue"="Geometry" }
        Pass
        {
            Name "Cloud Surface"
            Tags { "LightMode"="UniversalForwardOnly" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_fog
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            TEXTURE3D(_CloudDensity);
            SAMPLER(sampler_CloudDensity);

            CBUFFER_START(UnityPerMaterial)
                half4 _TopColor;
                half4 _BodyColor;
                half4 _BaseColor;
                half4 _RimColor;
                half4 _LodTint;
                half4 _AmbientColor;
                half4 _AtmosphereColor;
                float4 _InverseFieldSize;
                float _ShapeScale;
                float _ShowLod;
                float _ToonCloud;
                float _DirectThreshold;
                float _CombinedThreshold;
                float _DitherEnergy;
                float _DitherPixelSize;
                float _AtmosphereStart;
                float _AtmosphereEnd;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float transition : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                half3 normalWS : TEXCOORD1;
                half3 cloudData : TEXCOORD2;
                float3 positionOS : TEXCOORD3;
                half3 normalOS : TEXCOORD4;
            };

            Varyings Vertex(Attributes input)
            {
                Varyings output;
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS);
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.positionOS = input.positionOS;
                output.normalOS = input.normalOS;
                output.cloudData = half3(dot(input.normalOS, float3(0, 1, 0)), input.transition,
                    ComputeFogFactor(position.positionCS.z));
                return output;
            }

            // Probe the same scalar field that generated this surface.
            float CloudOpticalDepth(float3 start, float3 direction, int samples)
            {
                float3 stride = direction * (_ShapeScale * 1.5);
                float opticalDepth = 0;
                [unroll(5)]
                for (int i = 0; i < samples; i++)
                {
                    float3 p = start + stride * (i + 0.5);
                    float3 uv = p * _InverseFieldSize.xyz + 0.5;
                    float density = SAMPLE_TEXTURE3D_LOD(_CloudDensity, sampler_CloudDensity, uv, 0).r;
                    opticalDepth += saturate(-density);
                }
                return opticalDepth;
            }

            half3 BlendPalette(half3 a, half3 b, half weight)
            {
                #if defined(UNITY_COLORSPACE_GAMMA)
                    return lerp(a, b, weight);
                #else
                    return SRGBToLinear(lerp(LinearToSRGB(a), LinearToSRGB(b), weight));
                #endif
            }

            half3 ToonColor(Varyings input, half3 normal, half3 lightDirection)
            {
                float3 outward = SafeNormalize(input.normalOS);
                float3 start = input.positionOS - outward * (_ShapeScale * 0.45);
                float3 toSun = TransformWorldToObjectDir(lightDirection);
                float sunDepth = CloudOpticalDepth(start, toSun, 5);
                float skyDepth = CloudOpticalDepth(start, float3(0, 1, 0), 3);
                float diffuse = saturate(0.5 + 0.5 * dot(normal, lightDirection));
                float direct = diffuse * exp2(-sunDepth * 0.57);
                float ambient = 0.56 * exp2(-skyDepth * 0.38);

                float2 pixel = floor(input.positionCS.xy / max(1, round(_DitherPixelSize)));
                float shift = _DitherEnergy * fmod(pixel.x + pixel.y, 2);
                direct -= shift;
                ambient -= shift;
                half band = direct > _DirectThreshold ? 1 : (direct + ambient > _CombinedThreshold ? 0.4 : 0);
                half3 color = BlendPalette(_AmbientColor.rgb, _TopColor.rgb, band);

                float depth = -TransformWorldToView(input.positionWS).z;
                float range = max(_AtmosphereEnd - _AtmosphereStart, 0.001);
                float fade = saturate((depth - _AtmosphereStart) / range);
                half atmosphereBand = min(floor(fade * fade * 4), 3) * 0.25;
                return BlendPalette(color, _AtmosphereColor.rgb, atmosphereBand);
            }

            half4 Fragment(Varyings input) : SV_Target
            {
                half3 normal = SafeNormalize(input.normalWS);
                half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                Light sun = GetMainLight();
                half light = dot(normal, sun.direction);
                half underside = smoothstep(-0.8h, 0.35h, input.cloudData.x);
                half3 body = lerp(_BaseColor.rgb, _BodyColor.rgb, underside);
                half lit = saturate(0.40h + 0.50h * light + 0.15h * saturate(normal.y));
                half3 color = lerp(body, _TopColor.rgb, smoothstep(0, 1, lit));
                half rim = pow(1 - saturate(dot(normal, view)), 3);
                color += rim * smoothstep(-0.5h, 0.7h, light) * _RimColor.rgb * 0.23h;
                [branch]
                if (_ToonCloud > 0.5 && _ShapeScale > 0)
                    color = ToonColor(input, normal, sun.direction);

                half3 diagnostic = lerp(_LodTint.rgb, half3(1, 0.48, 0.12), input.cloudData.y);
                color = lerp(color, lerp(color, diagnostic, 0.72h), _ShowLod);
                return half4(MixFog(color, input.cloudData.z), 1);
            }
            ENDHLSL
        }
    }
}
