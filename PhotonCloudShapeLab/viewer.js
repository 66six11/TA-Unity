"use strict";
const $ = id => document.getElementById(id);
const clamp = (x, a, b) => Math.min(b, Math.max(a, x));
const families = [
  {name:"低层积云 / 层云", latin:"CUMULUS · STRATUS", base:1200, depth:1200, span:12000, h:.62,
   weather:[.58,.83,.48,0], wind:[25,30], gain:1.7,
   stages:["平面覆盖","高度塑形","团块侵蚀","细纹侵蚀","最终密度"],
   notes:["R 通道给出区域覆盖率，A 通道划出云块。","覆盖率经过云底淡入、云顶削减和层云混合。","Bubbly 三维纹理削出团块间的空隙。","Swirley 三维纹理继续侵蚀稀薄的云缘。","边缘锐度随高度变化，低处的密度进一步减弱。"]},
  {name:"高积云 / 高层云", latin:"ALTOCUMULUS · ALTOSTRATUS", base:3200, depth:480, span:20000, h:.36,
   weather:[.48,.88,.82,0], wind:[25,60], detail:1.5,gain:1.7,
   stages:["平面覆盖","高度塑形","细纹侵蚀","边缘整形","最终密度"],
   notes:["混合高积云和高层云分支的平面覆盖。","加入二维细节，并按两个分支各自的高度曲线塑形。","三维 Swirley 噪声削去体内稀薄区域。","按高度和层云混合比例调整边缘对比。","最后的高度权重使云底更薄。"]},
  {name:"远方浓积云",latin:"CUMULUS CONGESTUS",base:400,depth:12800,span:24000,h:.25,
   center:[40000,0],weather:[.98,.66,1,0],wind:[25,30],gain:1.85,
   stages:["平面覆盖","云塔轮廓","大尺度侵蚀","小尺度侵蚀","最终密度"],
   notes:["从 A 通道构造基底，风偏移随高度增加。","云塔受到高度和 30–50 km 距离范围约束；初始视野位于距原点 40 km 处。","低频 Swirley 削去上部密度。","较细的一层 Swirley 继续处理轮廓。","按高度提升密度对比，并压低底部密度。"]},
  {name:"卷云 / 卷积云",latin:"CIRRUS · CIRROCUMULUS",base:6000,depth:0,span:48000,h:.5,
   weather:[.65,.8,.87,.63],wind:[40,90],gain:4,
   stages:["卷云基底","细节扣减","卷云分量","卷积云分量","最终密度"],
   notes:["Curl 梯度扭曲两组二维采样坐标，再用天气阈值筛选。","在同一点累加四个纹理频率，逐级扣减密度。","卷云分量经过三次方及高度权重。","另一分支用卷曲坐标、覆盖掩模和三个细节频率生成卷积云。","按原函数相加两个分量。水平预览初始取原绘制函数使用的中面。"]},
  {name:"夜光云",latin:"NOCTILUCENT",base:80000,depth:0,span:160000,h:.5,
   weather:[.5,.5,.5,0],wind:[0,0],gain:.55,
   stages:["低频底纹","四层细节","亮纹分量","亮纹叠加","最终密度"],
   notes:["在 80 km 薄层上用卷曲坐标采样 G 通道。","将四个不同尺度的细节叠到底纹上。","用另外两次采样提取亮纹。","加入高次幂亮纹并平方，得到天气权重之前的形状。","按世界日期的出现权重和强度缩放。部分日期的权重为零。"]}
];
let layer=0, stage=4, section=false, playing=false, dirty=true, last=0;
let state, center, controls=[], thumbs=[];
const gl=$("map").getContext("webgl2",{alpha:false,antialias:false,depth:false,stencil:false});
const vertexSource = `#version 300 es
void main(){
    vec2 p=vec2((gl_VertexID<<1)&2, gl_VertexID&2);
    gl_Position=vec4(p*2.0-1.0,0,1);
}`;
function compile(type,source){
  const shader=gl.createShader(type);
  gl.shaderSource(shader,source); gl.compileShader(shader);
  if(!gl.getShaderParameter(shader,gl.COMPILE_STATUS)) throw Error(gl.getShaderInfoLog(shader));
  return shader;
}
const uniforms={};
function bytes(base64){return Uint8Array.from(atob(base64),v=>v.charCodeAt(0));}
async function startRenderer(){
  if(!gl) throw Error("当前浏览器未提供 WebGL 2，请用启用了图形加速的 Edge 或 Chrome 打开。");
  const program=gl.createProgram();
  gl.attachShader(program,compile(gl.VERTEX_SHADER,vertexSource));
  gl.attachShader(program,compile(gl.FRAGMENT_SHADER,densityShader));
  gl.linkProgram(program);
  if(!gl.getProgramParameter(program,gl.LINK_STATUS)) throw Error(gl.getProgramInfoLog(program));
  gl.useProgram(program);
  for(let i=0;i<gl.getProgramParameter(program,gl.ACTIVE_UNIFORMS);i++){
    const name=gl.getActiveUniform(program,i).name;
    uniforms[name]=gl.getUniformLocation(program,name);
  }
  const bitmap=await createImageBitmap(new Blob([bytes(photonTextures.noise)],{type:"image/png"}),
    {premultiplyAlpha:"none",colorSpaceConversion:"none",imageOrientation:"from-image"});
  const bindings=[["noisetex",gl.TEXTURE_2D],["SAMPLER_WORLEY_BUBBLY",gl.TEXTURE_3D],["SAMPLER_WORLEY_SWIRLEY",gl.TEXTURE_3D]];
  for(const [i,[name,target]] of bindings.entries()){
    gl.activeTexture(gl.TEXTURE0+i); gl.bindTexture(target,gl.createTexture());
    gl.texParameteri(target,gl.TEXTURE_MIN_FILTER,gl.LINEAR);gl.texParameteri(target,gl.TEXTURE_MAG_FILTER,gl.LINEAR);
    gl.texParameteri(target,gl.TEXTURE_WRAP_S,gl.REPEAT);gl.texParameteri(target,gl.TEXTURE_WRAP_T,gl.REPEAT);
    if(i===0) gl.texImage2D(target,0,gl.RGBA8,gl.RGBA,gl.UNSIGNED_BYTE,bitmap);
    else {
      gl.texParameteri(target,gl.TEXTURE_WRAP_R,gl.REPEAT);
      gl.texImage3D(target,0,gl.R8,64,64,64,0,gl.RED,gl.UNSIGNED_BYTE,bytes(i===1?photonTextures.bubbly:photonTextures.swirley));
    }
    gl.uniform1i(uniforms[name],i);
  }
  bitmap.close();
  if(gl.getError()!==gl.NO_ERROR) throw Error("原包纹理上传失败。");
}
function addControl(group,key,label,min,max,step,display){
  const row=document.createElement("div");row.className="control";
  const tag=document.createElement("label"), out=document.createElement("output"),input=document.createElement("input");
  input.type="range";input.id=key;tag.htmlFor=key;tag.textContent=label;tag.append(out);
  Object.assign(input,{min,max,step,value:state[key]});row.append(tag,input);$(group+"Controls").append(row);
  function sync(){input.value=state[key];out.textContent=display(state[key]);}
  input.oninput=()=>{state[key]=+input.value;sync();dirty=true;};
  controls.push(sync);sync();
}
const fixed=x=>x.toFixed(2), meter=x=>Math.round(x)+" m",mult=x=>x.toFixed(2)+"×";
function buildControls(){
  for(const k of ["view","weather","shape"]) $(k+"Controls").replaceChildren();
  controls=[];
  const f=families[layer], volume=layer<3, night=layer===4;
  if(!night && !section) addControl("view","sliceHeight","相对切片高度",0,1,.005,x=>Math.round(x*100)+"%");
  addControl("view","span","视野宽度",1000,200000,100,x=>(x/1000).toFixed(1)+" km");
  addControl("view","gain","密度显示增益",.1,10,.05,mult);
  if(night){
    addControl("weather","worldDay","世界日期",0,120,1,x=>"Day "+x);
    addControl("shape","nightAmount","夜光云强度",0,2,.01,mult);
  }else{
    addControl("weather","temperature","气温指数",0,1,.01,fixed);
    addControl("weather","humidity","湿度指数",0,1,.01,fixed);
    addControl("weather","weatherWind","天气风力",0,1,.01,fixed);
    if(layer===3){
      addControl("weather","rainStrength","降雨指数",0,1,.01,fixed);
      addControl("weather","day_factor","日照因子",0,1,.01,fixed);
      addControl("shape","curlAmount","卷曲强度",0,2,.01,mult);
    }
    addControl("shape","coverageScale",layer===3?"卷云覆盖":"覆盖倍率",.05,2,.01,mult);
    addControl("shape","cloudSize",layer===3?"卷云尺度":"云形尺度",.1,3,.01,mult);
    if(layer===3){
      addControl("shape","ccCoverage","卷积云覆盖",0,2,.01,mult);
      addControl("shape","ccSize","卷积云尺度",.1,3,.01,mult);
      addControl("shape","ccCurl","卷积云卷曲",0,2,.01,mult);
    }
    addControl("shape","detail",layer===3?"卷积云侵蚀":"细节侵蚀",0,3,.01,mult);
    if(volume){
      addControl("shape","baseHeight","云底高度",100,10000,10,meter);
      addControl("shape","thickness","云层厚度",50,Math.max(f.depth*2,6000),10,meter);
    }
    addControl("shape","windSpeed","纹理移速",0,100,.5,x=>x.toFixed(1)+" m/s");
    addControl("shape","windAngle","风向",0,360,1,x=>x+"°");
  }
}
function selectStage(i){
  stage=i;const f=families[layer];$("title").textContent=f.stages[i];$("explain").textContent=f.notes[i];
  thumbs.forEach((t,k)=>t.button.setAttribute("aria-pressed",k===i));dirty=true;
}
function resetCenter(){
  center=[...(families[layer].center || [0,0])];dirty=true;
}
function setPlane(vertical){
  section=vertical&&layer!==4;
  $("plan").setAttribute("aria-pressed",!section);$("section").setAttribute("aria-pressed",section);
  buildControls();dirty=true;
}
function resetFamily(index){
  layer=index;const f=families[layer];
  const [temperature,humidity,weatherWind,rainStrength]=f.weather;
  state={temperature,humidity,weatherWind,rainStrength,baseHeight:f.base,thickness:f.depth,span:f.span,
    sliceHeight:f.h,gain:f.gain,windSpeed:f.wind[0],windAngle:f.wind[1],cloudSize:1,detail:f.detail||1,
    coverageScale:1,ccCoverage:1,ccSize:1,ccCurl:1,day_factor:1,worldDay:6,nightAmount:1,curlAmount:1,world_age:0};
  resetCenter();setPlaying(false);$("time").value=0;$("rate").value="1";
  $("latin").textContent=f.latin;
  $("section").disabled=layer===4;$("play").disabled=layer===4;$("time").disabled=layer===4;$("rate").disabled=layer===4;
  $("gallery").replaceChildren();
  thumbs=f.stages.map((label,i)=>{
    const button=document.createElement("button"),thumb=document.createElement("canvas"),name=document.createElement("span");
    thumb.width=180;thumb.height=100;thumb.setAttribute("aria-hidden","true");name.textContent=label;button.append(thumb,name);
    button.onclick=()=>selectStage(i);$("gallery").append(button);
    return {button,thumb,ctx:thumb.getContext("2d")};
  });
  setPlane(section);selectStage(4);
}
function setPlaying(v){playing=v;$("play").textContent=v?"暂停":"播放";}
function configureUniforms(){
  gl.uniform1i(uniforms.layer,layer);gl.uniform1i(uniforms.section,Number(section));
  gl.uniform2f(uniforms.center,...center);
  for(const [name,value] of Object.entries(state)){
    if(name==="worldDay") gl.uniform1i(uniforms[name],value);
    else gl.uniform1f(uniforms[name],value);
  }
}
function drawPass(index,w,h){
  gl.viewport(0,0,w,h);gl.uniform2f(uniforms.frameSize,w,h);
  gl.uniform1i(uniforms.stage,index);gl.drawArrays(gl.TRIANGLES,0,3);
}
function render(){
  const canvas=$("map"),rect=canvas.getBoundingClientRect(),dpr=Math.min(1.5,window.devicePixelRatio||1);
  const w=Math.max(1,Math.round(rect.width*dpr)),h=Math.max(1,Math.round(rect.height*dpr));
  if(canvas.width!==w||canvas.height!==h){canvas.width=w;canvas.height=h;}
  configureUniforms();
  const tw=Math.min(w,180),th=Math.max(1,Math.round(tw*h/w));
  thumbs.forEach(({thumb,ctx},i)=>{
    if(thumb.width!==tw||thumb.height!==th){thumb.width=tw;thumb.height=th;}
    drawPass(i,tw,th);ctx.drawImage(canvas,0,h-th,tw,th,0,0,tw,th);
  });
  drawPass(stage,w,h);
  const bar=10**Math.floor(Math.log10(state.span*.23));
  const length=[5,2,1].map(v=>v*bar).find(v=>v<=state.span*.23);
  $("scale").style.width=(length/state.span*rect.width)+"px";
  $("scale").textContent=length>=1000?(length/1000)+" km":length+" m";
  $("position").textContent=section&&layer===3?"卷云形状函数 · h = 0–1":section?"Z "+Math.round(center[1])+" m · "+Math.round(state.baseHeight)+"–"+Math.round(state.baseHeight+state.thickness)+" m":
    "Y "+Math.round(state.baseHeight+state.sliceHeight*state.thickness).toLocaleString()+" m";
  $("clock").textContent=state.world_age.toFixed(1)+" s";
}
function frame(now){
  if(playing){
    state.world_age=Math.min(3600,state.world_age+Math.min(.12,(now-last)/1000)*Number($("rate").value));
    if(state.world_age===3600)setPlaying(false);
    $("time").value=state.world_age;dirty=true;
  }
  last=now;if(dirty){render();dirty=false;}
  requestAnimationFrame(frame);
}
const canvas=$("map");
let drag=null;
canvas.onpointerdown=e=>{canvas.focus();drag=[e.clientX,e.clientY];canvas.setPointerCapture(e.pointerId);};
canvas.onpointermove=e=>{
  if(!drag)return;
  const m=state.span/canvas.clientWidth;
  center[0]-=(e.clientX-drag[0])*m;
  if(!section)center[1]+=(e.clientY-drag[1])*m;
  drag=[e.clientX,e.clientY];dirty=true;
};
canvas.onlostpointercapture=()=>drag=null;
canvas.onwheel=e=>{
  e.preventDefault();state.span=clamp(state.span*Math.exp(clamp(e.deltaY,-240,240)*.0018),1000,200000);
  controls.forEach(fn=>fn());dirty=true;
};
canvas.onkeydown=e=>{
  const step=state.span*.04;
  const offsets={ArrowLeft:[-step,0],ArrowRight:[step,0],ArrowUp:[0,step],ArrowDown:[0,-step]};
  if(offsets[e.key]){e.preventDefault();center=center.map((n,i)=>n+offsets[e.key][i]);dirty=true;}
};
window.addEventListener("keydown",e=>{
  if(e.code==="Space"&&!e.repeat&&["BODY","CANVAS"].includes(e.target.tagName)&&layer!==4){
    e.preventDefault();$("play").click();
  }
});
$("plan").onclick=()=>setPlane(false);$("section").onclick=()=>setPlane(true);
$("reset").onclick=()=>resetFamily(layer);$("centerView").onclick=resetCenter;
$("time").oninput=e=>{setPlaying(false);state.world_age=Number(e.target.value);dirty=true;};
$("play").onclick=()=>{if(state.world_age>=3600)state.world_age=0;setPlaying(!playing);dirty=true;};
families.forEach((f,i)=>$("layer").add(new Option(f.name,i)));
$("layer").onchange=e=>resetFamily(+e.target.value);
new ResizeObserver(()=>dirty=true).observe(canvas);
canvas.addEventListener("webglcontextlost",event=>{
  event.preventDefault();$("error").hidden=false;$("error").textContent="图形上下文已丢失。请刷新页面恢复。";setPlaying(false);
});
resetFamily(0);
startRenderer().then(()=>requestAnimationFrame(frame)).catch(err=>{
  $("error").hidden=false;$("error").textContent=err.message;console.error(err);
});

