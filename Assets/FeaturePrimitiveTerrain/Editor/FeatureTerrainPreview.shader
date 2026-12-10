Shader "Hidden/TA/Feature Terrain Preview"
{
    SubShader
    {
        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "UnityCG.cginc"

            struct Attributes
            {
                float4 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 normalWS : TEXCOORD0;
                half3 color : COLOR;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = UnityObjectToClipPos(input.positionOS);
                output.normalWS = UnityObjectToWorldNormal(input.normalOS);
                output.color = input.color.rgb;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half3 n = normalize(input.normalWS);
                half key = saturate(dot(n, normalize(half3(-0.55, 0.74, -0.38))));
                half fill = saturate(dot(n, normalize(half3(0.65, 0.38, 0.60))));
                return half4(input.color * (0.46 + 0.56 * key + 0.13 * fill), 1);
            }
            ENDHLSL
        }
    }
}
