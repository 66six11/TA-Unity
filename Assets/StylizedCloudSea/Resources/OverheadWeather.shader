Shader "Hidden/OverheadWeather"
{
 Properties { _MainTex ("Source", 2D) = "white" {} }
 SubShader
 {
 Cull Off ZWrite Off ZTest Always
 CGINCLUDE
 #include "UnityCG.cginc"
 sampler2D _MainTex;
 sampler2D _WeatherField;
 float _FieldSize;
 float4 _Cursor;
 float4 _ScreenInverse;
 float4 _Wind,_Storm,_Brush,_View,_Params;
 float hash(float2 cell){return frac(sin(dot(cell,float2(127.1,311.7)))*43758.5453);}
 float noise(float2 pos,float period){
 float2 cell=floor(pos), blend=frac(pos); blend=blend*blend*(3-2*blend);
 float2 base=frac(cell/period)*period, neighbor=fmod(base+1,period);
 return lerp(lerp(hash(base),hash(float2(neighbor.x,base.y)),blend.x),
 lerp(hash(float2(base.x,neighbor.y)),hash(neighbor),blend.x),blend.y);}
 float shape(float2 pos){return .54*noise(pos*8,8)+.3*noise(pos*16,16)+.16*noise(pos*40,40);}
 float2 offset(float2 pos,float2 origin){return frac(pos-origin+.5)-.5;}
 float ringSpeed(float ring){return .88/(1+.64*ring);}
 float2 flow(float2 pos){float2 radial=offset(pos,_Storm.xy);
 float vortex=(1-smoothstep(.7,1.15,length(radial)/_Storm.z))*_Storm.w;
 return lerp(_Wind.xy,float2(-radial.y,radial.x)*ringSpeed(min(4,length(radial)/_Storm.z*4))-radial*.045,vortex);}
 float4 init(v2f_img input):SV_Target{
 float2 pos=input.pos.xy/_FieldSize;
 float clear=1-smoothstep(.065,.15,length(offset(pos,float2(.28,.41))));
 float deck=1-smoothstep(.075,.17,length(offset(pos,float2(.77,.64))));
 return float4(shape(pos),.55,deck-clear,deck);}
 float4 stepField(v2f_img input):SV_Target{
 float2 pos=input.pos.xy/_FieldSize, upstream=pos-flow(pos)*_Params.x;
 float2 field=tex2D(_MainTex,upstream).rg;
 float paint=(1-smoothstep(0,_Brush.z,length(offset(pos,_Brush.xy))))*_Brush.w;
 float2 region=tex2D(_MainTex,pos).ba;
 float strength=saturate(abs(paint));
 if(_Params.z<.5) region.x=lerp(region.x,sign(paint),strength);
 else if(_Params.z<1.5) region.y=lerp(region.y,sign(paint),strength);
 field.x=lerp(field.x,shape(upstream),_Params.x*.035);
 return float4(saturate(field),region);}
 float ringBillows(float2 radial,float radius,float ring){
 float phase=_Params.y*ringSpeed(ring)+2.8*radius+.24*sin(radius*10-ring);
 float sine,cosine; sincos(phase,sine,cosine);
 float2 spun=float2(dot(radial,float2(cosine,sine)),dot(radial,float2(-sine,cosine)));
 return .66*noise(spun*5+12,32)+.34*noise(spun*13+7,32);}
 float4 cloud(float2 pos){
 float4 field=tex2D(_WeatherField,pos);
 float2 radial=offset(pos,_Storm.xy)/_Storm.z;
 float radius=length(radial),ring=min(4,radius*4);
 float lumps=.5;
 if(_Storm.w>0 && radius<1.3)
 lumps=lerp(ringBillows(radial,radius,floor(ring)),ringBillows(radial,radius,min(4,floor(ring)+1)),smoothstep(0,1,frac(ring)));
 float envelope=(1-smoothstep(.50,1.1,radius+.33*(.5-lumps)))*_Storm.w;
 float speed=length(_Wind.xy);
 float2 axis=speed>.00001?_Wind.xy/max(.00001,speed):float2(1,0);
 float spread=saturate(speed/.018);
 float2 crown=float2((dot(radial,axis)-.68*spread)/( .76+.65*spread),dot(radial,float2(-axis.y,axis.x))/.67);
 float filaments=noise(crown*float2(4,15)-float2(_Params.y*speed*4,0)+17,32);
 float cap=(1-smoothstep(.59,1.06,length(crown)+.25*(.5-filaments)))*_Storm.w;
 float base=(field.r-.34)*2.1;
 float top=lerp(base,.52+.50*lumps,envelope);
 float2 drift=pos-_Wind.xy*_Params.y;
 float grain=lerp(noise(drift*96,96),lumps,envelope);
 top=lerp(top,.82+.17*grain,saturate(field.b));
 top=saturate(top+(grain-.5)*.10)*(1-saturate(-field.b));
 float mass=lerp(.54,1.65,saturate(max(field.a,field.b)))*(1-saturate(-field.a));
 return float4(top,mass,filaments,cap*(1-saturate(-field.b)));}
 float4 render(v2f_img input):SV_Target{
 float2 screenUV=input.pos.xy*_ScreenInverse.xy;
 #if UNITY_UV_STARTS_AT_TOP
 screenUV.y=1-screenUV.y;
 #endif
 float2 pos=_View.xy+(screenUV-.5)*_View.zw;
 float4 sampleCloud=cloud(pos);
 float4 sunCloud=cloud(pos+float2(-.014,.01));
 float blocker=sunCloud.x;
 float3 color=float3(.085,.19,.27);
 for(int layer=0;layer<12;layer++){
 float h=(layer+.5)/12;
 float density=saturate((sampleCloud.x-h)*8)*sampleCloud.y;
 float upper=smoothstep(.69,.83,h)*(1-smoothstep(.9,1,h));
 density+=upper*sampleCloud.w*(.32+.78*sampleCloud.z)*sampleCloud.y;
 float light=exp(-max(0,blocker-h)*3-upper*.18-sunCloud.w*saturate((.92-h)*3)*.9);
 color=lerp(color,lerp(float3(.31,.40,.51),float3(1,.965,.88),light),1-exp(-density*.95));}
 if(_Params.w>.5){
 float2 grid=pos*24, local=frac(grid)-.5;
 float2 vel=flow((floor(grid)+.5)/24);
 float2 dir=vel/max(.0001,length(vel));
 float along=dot(local,dir),side=abs(dot(local,float2(-dir.y,dir.x)));
 float mark=max(step(side,.022)*step(abs(along),.25),step(abs(side-(.25-along)*.65),.025)*step(.07,along)*step(along,.25));
 color=lerp(color,float3(.12,.93,.81),mark*step(.0001,length(vel)));}
 float edge=abs(length(pos-_Cursor.xy)-_Cursor.z);
 float outline=(1-smoothstep(0,max(fwidth(pos.x),fwidth(pos.y))*1.6,edge))*_Cursor.w;
 return float4(lerp(color,float3(.22,.96,.82),outline),1);}
 ENDCG
 Pass {
 CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment init
 ENDCG
 }
 Pass {
 CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment stepField
 ENDCG
 }
 Pass {
 CGPROGRAM
 #pragma target 3.0
 #pragma vertex vert_img
 #pragma fragment render
 ENDCG
 }
 }
}
