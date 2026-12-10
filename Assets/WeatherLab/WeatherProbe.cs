using UnityEngine;
using UnityEngine.Rendering;

public sealed class WeatherProbe : MonoBehaviour
{
    public ComputeShader solver;
    public bool mapMode;
    public bool showWind = true;
    [Range(30,88)] public float pitch = 46;
    [Range(0,360)] public float heading = 20;
    [Range(1,3)] public float zoom = 1;
    public bool paused;
    public bool pixelStyle;
    public bool scaleStudy;
    public bool rebuildStudy;
    public bool regionalStudy;
    public bool cycleStudy;
    [Range(.01f,.2f)] public float spread=.12f;
    public int cycleLayer;
    public bool cycleOverview;
    static readonly string[] CycleViews={"云图","水汽","云水","潜在覆盖","净凝结","可见覆盖"};
    RenderTexture cycleMemory,nextCycle;
    public bool stormEnabled=true;
    [Range(.25f,1.25f)] public float stormScale=.55f;
    [Range(.65f,1.8f)] public float influence=1;
    [Range(.125f,1)] public float weatherRate=.25f;
    public bool revealDetail=true;
    public bool fracturedLight=true;
    public bool wispy;
    public bool flowDebris=true;
    [Range(0,2)] public int shadingMode=2;
    public int shapeSeed=7;
    RenderTexture state, advected, divergence, pressure, scratch, coverage, preview;
    ComputeShader gpu;
    RenderTexture tracer, tracerNext;
    RenderTexture offsetField, offsetNext;
    Vector2 viewCenter=new Vector2(.5f,.5f), grabPoint;
    bool dragging;
    int transport;
    int drift, driftStep;
    float accumulator, clock, frameMs;
    int seed, advect, div, jacobi, project, reconstruct, draw;
    string failure;

    static RenderTexture Make(int width,int height,RenderTextureFormat format,bool mip=false)
    {
        var texture = new RenderTexture(width,height,0,format,RenderTextureReadWrite.Linear)
        {enableRandomWrite=true,useMipMap=mip,autoGenerateMips=false, filterMode=mip?FilterMode.Trilinear:FilterMode.Bilinear, wrapMode=TextureWrapMode.Clamp};
        if (!texture.Create()) throw new System.InvalidOperationException("RenderTexture allocation: "+format);
        return texture;
    }

    void OnEnable()
    {
        try
        {
            if (!SystemInfo.supportsComputeShaders || !solver) throw new System.InvalidOperationException("Compute shader unavailable");
            gpu=Instantiate(solver);
            SetRegion();
            seed=gpu.FindKernel("Seed"); advect=gpu.FindKernel("Advect"); div=gpu.FindKernel("Divergence");
            jacobi=gpu.FindKernel("Jacobi"); project=gpu.FindKernel("Project");
            reconstruct=gpu.FindKernel("Coverage"); draw=gpu.FindKernel("View");
            state=Make(128,128,RenderTextureFormat.ARGBHalf);
            state.wrapMode=TextureWrapMode.Repeat;
            if(cycleStudy){
                cycleMemory=Make(128,128,RenderTextureFormat.ARGBFloat);
                nextCycle=Make(128,128,RenderTextureFormat.ARGBFloat);
                cycleMemory.wrapMode=nextCycle.wrapMode=TextureWrapMode.Repeat;
                Bind(seed,"NextCycle",cycleMemory);
            }
            advected=Make(128,128,RenderTextureFormat.ARGBHalf);
            pressure=Make(128,128,RenderTextureFormat.RFloat);
            scratch=Make(128,128,RenderTextureFormat.RFloat);
            divergence=Make(128,128,RenderTextureFormat.RFloat);
            if(rebuildStudy){
                transport=gpu.FindKernel("Transport");
                offsetField=Make(128,128,RenderTextureFormat.RGFloat);
                offsetNext=Make(128,128,RenderTextureFormat.RGFloat);
                offsetField.wrapMode=offsetNext.wrapMode=TextureWrapMode.Repeat;
            }
            coverage=Make(1024,1024,RenderTextureFormat.RFloat);
            if(pixelStyle){
                drift=gpu.FindKernel("Drift");driftStep=0;
                tracer=Make(512,512,RenderTextureFormat.RFloat,scaleStudy);tracerNext=Make(512,512,RenderTextureFormat.RFloat,scaleStudy);
                tracer.wrapMode=tracerNext.wrapMode=scaleStudy?TextureWrapMode.Clamp:TextureWrapMode.Repeat;
            }
            var previous=RenderTexture.active;
            RenderTexture.active=pressure; GL.Clear(false,true,Color.clear); RenderTexture.active=previous;
            gpu.SetFloat("Heading",heading*Mathf.Deg2Rad);
            clock=0;
            Bind(seed,"Result",state); Run(seed);
            for(int step=0;step<(scaleStudy?48:16);step++) Tick(1);
            Reconstruct();
        }
        catch(System.Exception error){failure=error.Message;Debug.LogException(error,this);}
    }

    void Bind(int kernel,string slot,RenderTexture data)=>gpu.SetTexture(kernel,slot,data);
    void SetRegion(){
        if(!regionalStudy)return;
        gpu.SetFloat("StormOn",stormEnabled?1:0);gpu.SetFloat("StormScale",stormScale);gpu.SetFloat("Influence",influence);
    }
    void Run(int kernel)=>gpu.Dispatch(kernel,16,16,1);
    void Tick(float rate)
    {
        if(rebuildStudy){gpu.SetFloat("WeatherRate",rate);gpu.SetFloat("Clock",clock);}
        if(cycleStudy){
            gpu.SetFloat("Spread",spread);Bind(advect,"CycleMemory",cycleMemory);Bind(advect,"NextCycle",nextCycle);
        }
        Bind(advect,"State",state); Bind(advect,"Result",advected); Run(advect);
        if(cycleStudy)(cycleMemory,nextCycle)=(nextCycle,cycleMemory);
        Bind(div,"State",advected); Bind(div,"Scalar",divergence); Run(div);
        Bind(jacobi,"Div",divergence);
        for(int iteration=0;iteration<16;iteration++)
        {
            Bind(jacobi,"Pressure",pressure);Bind(jacobi,"Scalar",scratch);Run(jacobi);
            (pressure,scratch)=(scratch,pressure);
        }
        Bind(project,"Pressure",pressure);Bind(project,"State",advected);Bind(project,"Result",state);Run(project);
        if(pixelStyle){
            if(rebuildStudy){
                gpu.SetInt("DriftStep",driftStep);
                Bind(transport,"State",state);Bind(transport,"Offsets",offsetField);Bind(transport,"NextOffsets",offsetNext);
                Run(transport);(offsetField,offsetNext)=(offsetNext,offsetField);
            }
            gpu.SetInt("ShapeSeed",shapeSeed);gpu.SetInt("DriftStep",driftStep++);
            Bind(drift,"State",state);Bind(drift,"Tracer",tracer);Bind(drift,"Scalar",tracerNext);
            gpu.Dispatch(drift,64,64,1);(tracer,tracerNext)=(tracerNext,tracer);
        }
        clock+=.1f*rate;
    }
    void Reconstruct()
    {
        if(scaleStudy)tracer.GenerateMips();
        gpu.SetFloat("Clock",clock); Bind(reconstruct,"State",state);Bind(reconstruct,"Scalar",coverage);
        gpu.Dispatch(reconstruct,128,128,1);
    }
    void Update()
    {
        if(failure!=null)return;
        SetRegion();
        frameMs=Mathf.Lerp(frameMs,Time.unscaledDeltaTime*1000,.08f);
        gpu.SetFloat("Heading",heading*Mathf.Deg2Rad);
        if(!paused) accumulator+=Mathf.Min(.3f,Time.deltaTime);
        if(accumulator>=.1f)
        {
            while(accumulator>=.1f){Tick(rebuildStudy?weatherRate:1);accumulator-=.1f;}
            Reconstruct();
        }
        int width=Mathf.Max(1,Screen.width/2),height=Mathf.Max(1,Screen.height/2);
        if(pixelStyle)
        {
            int scale=Mathf.Max(1,Mathf.CeilToInt(Screen.height/270f));
            width=Mathf.Max(1,Screen.width/scale);height=Mathf.Max(1,Screen.height/scale);
            gpu.SetInt("ShadingMode",shadingMode);gpu.SetInt("ShapeSeed",shapeSeed);
            gpu.SetInt("FracturedLight",fracturedLight?1:0);
            gpu.SetInt("Wispy",wispy?1:0);
            gpu.SetInt("FlowDebris",flowDebris?1:0);Bind(draw,"Tracer",tracer);
            if(rebuildStudy){Bind(draw,"Offsets",offsetField);gpu.SetInt("Reveal",revealDetail?1:0);
                gpu.SetVector("ViewCenter",new Vector4(viewCenter.x,viewCenter.y,0,0));}
        }
        if(!preview || preview.width!=width || preview.height!=height)
        {Drop(preview);preview=Make(width,height,RenderTextureFormat.ARGBHalf);
         if(pixelStyle)preview.filterMode=FilterMode.Point;}
        if(cycleStudy){Bind(draw,"CycleMemory",cycleMemory);gpu.SetInt("CycleLayer",cycleOverview?6:cycleLayer);}
        gpu.SetInt("MapMode",mapMode?1:0);gpu.SetInt("ShowWind",showWind?1:0);
        gpu.SetFloat("Aspect",(float)width/height);gpu.SetFloat("Pitch",pitch*Mathf.Deg2Rad);gpu.SetFloat("Zoom",zoom);
        Bind(draw,"State",state);Bind(draw,"Map",coverage);Bind(draw,"Result",preview);
        gpu.Dispatch(draw,(width+7)/8,(height+7)/8,1);
    }
    Vector2 PlaneOffset(Vector2 mouse,float magnification)
    {
        float tilt=Mathf.SmoothStep(0,1,Mathf.InverseLerp(1,6,magnification));
        float sine=Mathf.Sin(Mathf.Lerp(90,pitch,tilt)*Mathf.Deg2Rad);
        float aspect=preview?(float)preview.width/preview.height:(float)Screen.width/Screen.height;
        return new Vector2((mouse.x/Screen.width-.5f)*aspect,(.5f-mouse.y/Screen.height)/sine)/magnification;
    }
    void Navigate(Rect panel)
    {
        var input=Event.current;
        int control=GUIUtility.GetControlID(72493,FocusType.Passive);
        bool available=!panel.Contains(input.mousePosition)&&GUIUtility.hotControl==0;
        if(available && input.type==EventType.ScrollWheel){
            Vector2 anchor=viewCenter+PlaneOffset(input.mousePosition,zoom);
            zoom=Mathf.Clamp(zoom*Mathf.Pow(2,-input.delta.y*.12f),1,64);
            viewCenter=anchor-PlaneOffset(input.mousePosition,zoom);
            input.Use();
        }else if(available && input.type==EventType.MouseDown && input.button==2){
            grabPoint=viewCenter+PlaneOffset(input.mousePosition,zoom);
            GUIUtility.hotControl=control;dragging=true;input.Use();
        }else if(dragging && GUIUtility.hotControl==control){
            if(input.type==EventType.MouseDrag){
                viewCenter=grabPoint-PlaneOffset(input.mousePosition,zoom);input.Use();
            }else if(input.rawType==EventType.MouseUp || input.type==EventType.Ignore){
                dragging=false;GUIUtility.hotControl=0;
                if(input.type==EventType.MouseUp)input.Use();
            }
        }
    }
    void OnGUI()
    {
        if(preview && !(cycleStudy && cycleOverview))GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),preview);
        var panel=new Rect(10,10,270,cycleStudy?540:regionalStudy?445:pixelStyle?365:245);
        if(cycleStudy && cycleOverview && preview){
            GUI.Box(new Rect(0,0,Screen.width,Screen.height),GUIContent.none);
            float left=Mathf.Min(285,Screen.width*.45f);
            float ratio=Mathf.Min((Screen.width-left)/preview.width,(float)Screen.height/preview.height);
            var display=new Rect(left,(Screen.height-preview.height*ratio)*.5f,preview.width*ratio,preview.height*ratio);
            GUI.DrawTexture(display,preview);
            for(int index=0;index<6;index++){
                var label=new Rect(display.x+index%3*display.width/3,display.y+index/3*display.height/2,70,23);
                if(GUI.Button(label,CycleViews[index])){cycleLayer=index;cycleOverview=false;}
            }
        }
        if(rebuildStudy && !(cycleStudy && cycleOverview))Navigate(panel);
        GUILayout.BeginArea(panel,GUI.skin.box);
        GUILayout.Label(failure??$"Weather Lab | frame {frameMs:F1} ms");
        if(scaleStudy){
            if(cycleStudy){
                DrawCycleSelector();
                GUILayout.Label($"格内湿度差异 {spread:F2}");spread=GUILayout.HorizontalSlider(spread,.01f,.2f);
            }
            if(regionalStudy){
                stormEnabled=GUILayout.Toggle(stormEnabled,"局部风暴");
                GUILayout.Label($"风暴半径 {stormScale:F2}×");stormScale=GUILayout.HorizontalSlider(stormScale,.25f,1.25f);
                GUILayout.Label($"外围风场范围 {influence:F2}×");influence=GUILayout.HorizontalSlider(influence,.65f,1.8f);
            }
            paused=GUILayout.Toggle(paused,"暂停 / 固定天气对照");
            GUILayout.Label($"观察尺度 {zoom:F2}×：全图 → 风暴近景");
            if(rebuildStudy){
                zoom=Mathf.Pow(2,GUILayout.HorizontalSlider(Mathf.Log(zoom,2),0,6));
                revealDetail=GUILayout.Toggle(revealDetail,"按像素尺度重建云缘");
                GUILayout.Label($"天气演化速度 {weatherRate:F2}×");
                weatherRate=GUILayout.HorizontalSlider(weatherRate,.125f,1);
                GUILayout.Label("中键拖动 · 滚轮围绕指针缩放");
                if(GUILayout.Button("重置全图")){viewCenter=new Vector2(.5f,.5f);zoom=1;}
            }else zoom=GUILayout.HorizontalSlider(zoom,1,5);
            GUILayout.Label($"近景俯角 {pitch:F0}°");pitch=GUILayout.HorizontalSlider(pitch,32,88);
            GUILayout.Label($"背景风向 {heading:F0}°");heading=GUILayout.HorizontalSlider(heading,0,360);
            GUILayout.EndArea();return;
        }
        mapMode=GUILayout.Toggle(mapMode,"地图模式（关闭看体积云）");
        showWind=GUILayout.Toggle(showWind,"地图风向箭头");paused=GUILayout.Toggle(paused,"暂停天气");
        GUILayout.Label($"俯角 {pitch:F0}°");pitch=GUILayout.HorizontalSlider(pitch,30,88);
        GUILayout.Label($"风向 {heading:F0}°");heading=GUILayout.HorizontalSlider(heading,0,360);
        GUILayout.Label($"缩放 {zoom:F1}×");zoom=GUILayout.HorizontalSlider(zoom,1,3);
        if(pixelStyle)
        {
            shadingMode=GUILayout.Toolbar(shadingMode,new[]{"剪影","两色","四档"});
            fracturedLight=GUILayout.Toggle(fracturedLight,"柱腰明暗碎边");
            wispy=GUILayout.Toggle(wispy,"片絮云形");
            if(wispy)flowDebris=GUILayout.Toggle(flowDebris,"流场细屑");
            if(GUILayout.Button($"更换云形种子  {shapeSeed}"))shapeSeed=(shapeSeed+1)%1024;
        }
        GUILayout.EndArea();
    }
    static void Drop(RenderTexture texture){if(texture){texture.Release();Destroy(texture);}}
    void DrawCycleSelector()
    {
        var input=Event.current;
        if(input.type==EventType.KeyDown && !input.alt && !input.control && !input.command){
            int digit=(int)input.keyCode-(int)KeyCode.Alpha1;
            if(digit>=0 && digit<CycleViews.Length){cycleLayer=digit;cycleOverview=false;input.Use();}
        }
        cycleOverview=GUILayout.Toggle(cycleOverview,"六图总览（同一模拟时刻）");
        cycleLayer=Mathf.Clamp(cycleLayer,0,CycleViews.Length-1);
        GUILayout.Label($"当前视图：{CycleViews[cycleLayer]}  ·  快捷键 1–6");
        var area=GUILayoutUtility.GetRect(0,48,GUILayout.ExpandWidth(true));
        for(int index=0;index<CycleViews.Length;index++){
            float width=area.width/3;
            var cell=new Rect(area.x+index%3*width,area.y+index/3*24,width-2,22);
            if(input.type==EventType.MouseDown && input.button==0 && cell.Contains(input.mousePosition)){
                cycleLayer=index;cycleOverview=false;input.Use();
            }
            if(input.type==EventType.Repaint)
                GUI.skin.button.Draw(cell,CycleViews[index],cell.Contains(input.mousePosition),false,cycleLayer==index,false);
        }
    }
    void OnDisable()
    {
        Drop(state);Drop(advected);Drop(divergence);Drop(pressure);Drop(scratch);Drop(coverage);Drop(preview);
        Drop(tracer);Drop(tracerNext);
        Drop(offsetField);Drop(offsetNext);
        Drop(cycleMemory);Drop(nextCycle);
        if(gpu)Destroy(gpu);
    }
}
