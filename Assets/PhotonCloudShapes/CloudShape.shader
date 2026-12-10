Shader "TA/Photon Cloud Shapes"
{
    Properties
    {
        _Coverage ("Coverage", Range(0,1)) = 0.65
        _Stratus ("Cumulus to stratus", Range(0,1)) = 0
        _Size ("Cloud group size", Range(0.2,4)) = 1
        _Detail ("Worley erosion", Range(0,2)) = 1
        _Thickness ("Layer thickness", Range(0.08,1)) = 0.75
        _Offset ("Weather map offset (XZ meters)", Vector) = (0,0,0,0)
        _Opacity ("Density gain", Range(1,100)) = 42
        [IntRange] _Steps ("Ray steps", Range(24,160)) = 80
        [NoScaleOffset] _Map ("Coverage noise", 2D) = "white" {}
        [NoScaleOffset] _Bubbly ("Bubbly", 3D) = "" {}
        [NoScaleOffset] _Swirley ("Swirley", 3D) = "" {}
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" "DisableBatching"="True" }
        Pass
        {
            Cull Front ZWrite Off ZTest Always Blend One OneMinusSrcAlpha
            CGPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            sampler2D _Map;
            sampler3D _Bubbly, _Swirley;
            float _Coverage, _Stratus, _Size, _Detail, _Thickness, _Opacity, _Steps;
            float4 _Offset;
            struct Varyings { float4 clip : SV_POSITION; float3 pos : TEXCOORD0; };
            Varyings vert(float4 vertex : POSITION)
            {
                Varyings o;
                o.clip = UnityObjectToClipPos(vertex);
                o.pos = vertex.xyz;
                return o;
            }
            float dampen(float x) { return saturate(x)*(2-saturate(x)); }
            // Low-layer coverage, altitude profile and Worley erosion adapted from Photon v1.4.
            float density(float3 p, out float h)
            {
                h = (p.y + 0.5)/_Thickness;
                if (h >= 1) return 0;
                float2 xz = p.xz*12000 + _Offset.xy;
                float region = tex2Dlod(_Map,float4(xz*0.000002/_Size,0,0)).r;
                float shape = tex2Dlod(_Map,float4(xz*0.000027/_Size,0,0)).a;
                float lo = max(0,_Coverage-0.25), hi = min(1,_Coverage*1.3);
                float cover = lerp(lo,hi,region);
                float cu = saturate((shape-1+cover)/max(cover,0.0001));
                float st = smoothstep(0.9-lo,1,2*region*hi)*(0.5+saturate((shape-0.3)/0.3));
                float d = lerp(cu,st/(1+st),_Stratus);
                d *= lerp(1,dampen(saturate(2*h)*saturate(h/0.1)*saturate((1-h)/0.6)),_Stratus);
                d = (d-smoothstep(0.2,1,h)*(0.6-0.3*_Stratus))*smoothstep(0,0.2,h);
                d -= 0.65*smoothstep(0.30,0.49,length(p.xz));
                if (d <= 0) return 0;
                float3 pos = float3(xz.x, (p.y+0.5)*2200, xz.y);
                float a = tex3Dlod(_Bubbly,float4(pos*0.0009,0)).r;
                float b = tex3Dlod(_Swirley,float4(pos*0.005,0)).r;
                d -= _Detail*0.65*a*a*dampen(1-d);
                d -= _Detail*b*b*dampen(1-d)*(0.6+0.2*smoothstep(0.85,1,1-h)-0.35*smoothstep(0.05,0.5,h));
                d = max(0,d);
                float sharp = lerp(1,5,h);
                return d*(1+sharp)/(1+d*sharp)*(0.1+0.9*smoothstep(0.2,0.7,h))
                    *smoothstep(0,0.09,0.5-max(abs(p.x),abs(p.z)));
            }
            float4 frag(Varyings i) : SV_Target
            {
                float3 camera = mul(unity_WorldToObject,float4(_WorldSpaceCameraPos,1)).xyz;
                float3 dir = normalize(i.pos-camera);
                if (unity_OrthoParams.w > 0.5)
                    dir = normalize(mul((float3x3)unity_WorldToObject,-UNITY_MATRIX_V[2].xyz));
                float3 inv = (step(0,dir)*2-1)/max(abs(dir),0.000001);
                float3 distances = max((i.pos+0.5)*inv,(i.pos-0.5)*inv);
                float lengthInBox = min(distances.x,min(distances.y,distances.z));
                if (unity_OrthoParams.w < 0.5) lengthInBox=min(lengthInBox,length(i.pos-camera));
                float stride = max(0,lengthInBox)/_Steps;
                float3 p = i.pos-dir*(lengthInBox-0.5*stride);
                float4 cloud = 0;
                [loop] for(int j=0;j<(int)_Steps && cloud.a<0.995;j++,p+=dir*stride)
                {
                    float h;
                    float d = density(p,h);
                    float alpha = (1-cloud.a)*(1-exp(-d*stride*_Opacity));
                    cloud += float4(lerp(float3(0.38,0.44,0.53),float3(1,1,1),saturate(h*1.4)),1)*alpha;
                }
                return cloud;
            }
            ENDCG
        }
    }
}


