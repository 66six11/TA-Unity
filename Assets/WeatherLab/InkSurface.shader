Shader "Hidden/WeatherLab/InkSurface" {
 SubShader { Pass {
 Cull Off ZWrite On ZTest LEqual
 HLSLPROGRAM
 #pragma target 4.5
 #pragma vertex Vert
 #pragma fragment Frag
 #include "UnityCG.cginc"
 sampler2D _Ink,_Fluid;
 float4x4 _SurfaceVP;
 float _Flat,_Bands;
 struct Vary {float4 pos:SV_POSITION;float2 uv:TEXCOORD0;float3 world:TEXCOORD1;};
 float mass(float2 uv,float wet){
 float2 delta=uv-float2(.55,.53);
 return saturate(wet*.94+.62*exp(-dot(delta,delta)*72));}
 Vary Vert(float4 vertex:POSITION){
 Vary output;float2 uv=vertex.xz;float wet=tex2Dlod(_Fluid,float4(uv,0,0)).z;
 float2 delta=uv-float2(.55,.53);
 float elevation=.07*mass(uv,wet)+.093*exp(-dot(delta,delta)*94);
 float3 world=float3(uv.x,elevation*(1-_Flat),uv.y);
 output.pos=mul(_SurfaceVP,float4(world,1));output.world=world;output.uv=uv;return output;}
 half4 Frag(Vary input):SV_Target{
 float ink=tex2D(_Ink,input.uv).r;
 float wet=tex2D(_Fluid,input.uv).z;
 float cover=mass(input.uv,wet);
 clip(cover+(ink-.5)*.24-.37);
 float3 normal=normalize(cross(ddx(input.world),ddy(input.world)));
 normal*=normal.y<0?-1:1;
 float broad=dot(normal,normalize(float3(-.48,.73,.47)));
 float light=.72+(broad-.72)*.54+(ink-.5)*1.4*_Bands;
 float3 color=light<.35?float3(.17,.21,.36):light<.63?float3(.40,.44,.60):light<.88?float3(.67,.74,.82):float3(.97,.90,.75);
 return half4(color,1);}
 ENDHLSL
 } }
}
