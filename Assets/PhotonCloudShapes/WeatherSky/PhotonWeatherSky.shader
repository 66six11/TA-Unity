Shader "Skybox/Photon Weather"
{
    Properties
    {
        _Coverage ("Cloud cover", Range(0,1)) = 0.7
        _Stratus ("Layered shape", Range(0,1)) = 0.25
        _Base ("Cloud base (world metres)", Range(50,3500)) = 700
        _Depth ("Layer thickness (metres)", Range(80,3000)) = 900
        _Scale ("Horizontal cloud size", Range(0.25,5)) = 1
        _Detail ("Worley erosion", Range(0,2)) = 0.7
        _Extinction ("Optical density", Range(0.001,0.12)) = 0.032
        _Storm ("Storm darkening", Range(0,1)) = 0
        _Deck ("Continuous cloud floor", Range(0,0.85)) = 0
        _Wind ("Wind speed (metres/sec)", Range(0,80)) = 10
        _WindAngle ("Wind heading (degrees)", Range(0,360)) = 30
        [Toggle] _Animate ("Animate weather", Float) = 1
        _Phase ("Preview time (seconds)", Range(0,600)) = 0
        _Offset ("Map offset (X, Z metres)", Vector) = (0,0,0,0)
        [IntRange] _Steps ("Ray samples", Range(16,128)) = 64
        [HideInInspector] _Map ("Coverage", 2D) = "white" {}
        [HideInInspector] _Bubbly ("Bubbly", 3D) = "" {}
        [HideInInspector] _Swirley ("Swirley", 3D) = "" {}
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            struct Varyings { float4 clip : SV_POSITION; float3 ray : TEXCOORD0; };
            Varyings vert(float4 vertex : POSITION)
            {
                Varyings o;
                o.clip = UnityObjectToClipPos(vertex);
                o.ray = vertex.xyz;
                return o;
            }
            sampler2D _Map;
            sampler3D _Bubbly, _Swirley;
            float _Coverage, _Stratus, _Base, _Depth, _Scale, _Detail, _Extinction;
            float _Storm, _Deck, _Wind, _WindAngle;
            float _Animate, _Phase, _Steps;
            float4 _Offset;
            static const float3 sun = float3(-0.52,0.58,0.627);

            float dampen(float x) { x = saturate(x); return x*(2-x); }
            // Photon v1.4 low-layer coverage, vertical shaping and two-frequency erosion.
            float density(float3 p, float h, float2 offset)
            {
                if (h<=0 || h>=1 || _Coverage<=0) return 0;
                float2 xz = (p.xz + offset)*3;
                float region = tex2Dlod(_Map,float4(xz*0.000002/_Scale,0,0)).r;
                float shape = tex2Dlod(_Map,float4(xz*0.000027/_Scale,0,0)).a;
                h -= _Storm*0.22*(1-shape);
                if (h<=0) return 0;
                float lo = max(0,_Coverage-0.25), hi = min(1,_Coverage*1.3);
                float cover = lerp(lo,hi,region);
                float cu = saturate((shape-1+cover)/max(cover,0.0001));
                float st = smoothstep(0.9-lo,1,2*region*hi)*(0.5+saturate((shape-0.3)/0.3));
                float d = lerp(cu,st/(1+st),_Stratus) + _Deck*(0.55+0.45*shape);
                d *= lerp(1,dampen(saturate(2*h)*saturate(h/0.1)*saturate((1-h)/0.6)),_Stratus);
                d = (d-smoothstep(0.2,1,h)*(0.6-0.3*_Stratus))*smoothstep(0,0.2,h);
                if (d<=0) return 0;
                float3 pos=float3(xz.x,p.y*2,xz.y);
                float a=tex3Dlod(_Bubbly,float4(pos*0.0009,0)).r;
                float b=tex3Dlod(_Swirley,float4(pos*0.005,0)).r;
                d -= _Detail*0.65*a*a*dampen(1-d);
                d -= _Detail*b*b*dampen(1-d)*(0.6+0.2*smoothstep(0.85,1,1-h)-0.35*smoothstep(0.05,0.5,h));
                d=max(0,d);
                float sharp=lerp(1,5,h);
                return d*(1+sharp)/(1+d*sharp)*(0.1+0.9*smoothstep(0.2,0.7,h));
            }
            // One slab spans the whole world. A distance fade merges it into horizon haze.
            bool cloudInterval(float y,float dy,out float start,out float end)
            {
                start=0; end=40000;
                if(abs(dy)<0.00001) return y>=_Base && y<=_Base+_Depth;
                float a=(_Base-y)/dy, b=(_Base+_Depth-y)/dy;
                start=max(0,min(a,b)); end=min(end,max(a,b));
                return end>start;
            }
            float4 frag(Varyings i) : SV_Target
            {
                float3 ray=normalize(i.ray);
                float time=_Phase+_Time.y*_Animate;
                float angle=radians(_WindAngle);
                float2 offset=_Offset.xy+float2(cos(angle),sin(angle))*_Wind*time;
                float elevation=saturate(ray.y);
                float3 horizon=lerp(float3(0.69,0.81,0.93),float3(0.27,0.31,0.36),_Storm);
                float3 zenith=lerp(float3(0.16,0.42,0.76),float3(0.095,0.13,0.18),_Storm);
                float3 sky=lerp(horizon,zenith,pow(elevation,0.48));
                float sundot=saturate(dot(sun,ray));
                sky+=float3(1,0.91,0.72)*(0.18*pow(sundot,12)+smoothstep(0.9998,0.99996,sundot))*(1-_Storm);
                sky=lerp(horizon,sky,smoothstep(0,0.07,elevation));
                sky=lerp(sky,horizon*0.70,smoothstep(0,0.22,-ray.y));


                float start,end;
                float transmit=1;
                float3 clouds=0;
                if(cloudInterval(_WorldSpaceCameraPos.y,ray.y,start,end))
                {
                    float stride=(end-start)/_Steps;
                    float jitter=frac(52.9829189*frac(dot(floor(i.clip.xy),float2(0.06711056,0.00583715))));
                    [loop] for(int j=0;j<(int)_Steps && transmit>0.015;j++)
                    {
                        float t=start+(j+jitter)*stride;
                        float3 p=_WorldSpaceCameraPos+ray*t;
                        float h=(p.y-_Base)/_Depth;
                        float d=density(p,h,offset);
                        if(d<0.0001) continue;
                        float lightDistance=_Depth*0.14;
                        float obstruction=density(p+sun*lightDistance,h+sun.y*0.14,offset);
                        float light=saturate(0.23+0.68*h+0.43*exp(-obstruction*8)-0.19*d);
                        float3 shade=lerp(float3(0.39,0.49,0.64),float3(1.06,1.03,0.97),light);
                        float mass = tex2Dlod(_Map,float4((p.xz+offset)*0.000027/_Scale,0,0)).a;
                        shade*=lerp(1,0.18+0.24*light+0.42*(1-mass),_Storm);

                        shade=lerp(shade,horizon,1-exp(-t*0.000049));
                        float alpha=1-exp(-d*_Extinction*stride*(1-smoothstep(25000,40000,t)));
                        clouds+=transmit*alpha*shade;
                        transmit*=1-alpha;
                    }
                }
                float3 color=clouds+transmit*sky;
                #ifndef UNITY_COLORSPACE_GAMMA
                    color=GammaToLinearSpace(color);
                #endif
                return float4(color,1);
            }
            ENDCG
        }
    }
    CustomEditor "PhotonWeatherInspector"
}


