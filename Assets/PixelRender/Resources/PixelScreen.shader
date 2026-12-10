Shader "Hidden/TA/PixelScreen"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            TEXTURE2D(_PixelImage);
            float4 _PixelMapping,_PixelImageSize;
            struct Varyings { float4 position:SV_POSITION; };
            Varyings Vert(uint id:SV_VertexID)
            {
                Varyings o;o.position=GetFullScreenTriangleVertexPosition(id);return o;
            }
            float4 Frag(Varyings i):SV_Target
            {
                int2 pixel=int2(floor((i.position.xy-_PixelMapping.xy)/_PixelMapping.z));
                pixel=clamp(pixel,0,int2(_PixelImageSize.xy)-1);
                return LOAD_TEXTURE2D(_PixelImage,pixel);
            }
            ENDHLSL
        }
        Pass
        {
            Name "Palette"
            ZTest Always ZWrite Off Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment PaletteFragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Color.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            TEXTURE2D(_PaletteLut);
            float _PaletteResolution;
            float _LuminanceStepsPerStop;

            half4 PaletteFragment(Varyings input):SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                half4 source=SAMPLE_TEXTURE2D_X(_BlitTexture,sampler_PointClamp,input.texcoord);
                if(_LuminanceStepsPerStop>0)
                {
                    float luminance=dot(source.rgb,float3(.2126,.7152,.0722));
                    if(luminance<=0) return source;
                    float exposure=log2(luminance);
                    float band=floor(exposure*_LuminanceStepsPerStop+.5)/_LuminanceStepsPerStop;
                    return half4(source.rgb*exp2(band-exposure),source.a);
                }
                float3 rgb=clamp(LinearToSRGB(max(source.rgb,0)),.001,.999);
                float2 uv=float2((rgb.r+floor(rgb.b*_PaletteResolution))/_PaletteResolution,1-rgb.g);
                half3 color=SAMPLE_TEXTURE2D(_PaletteLut,sampler_PointClamp,uv).rgb;
                return half4(color,source.a);
            }
            ENDHLSL
        }
    }
}
