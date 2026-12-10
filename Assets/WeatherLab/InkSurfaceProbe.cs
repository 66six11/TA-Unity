using UnityEngine;
using UnityEngine.Rendering;

public sealed class InkSurfaceProbe : MonoBehaviour
{
    public ComputeShader solver;
    public Shader surface;
    public bool paused, flat;
    [Range(0,2)] public float bands=1;
    [Range(32,85)] public float pitch=46;
    RenderTexture state, advected, pressure, scratch, divergence, ink, next, preview;
    ComputeShader gpu;
    Material material;
    Mesh mesh;
    CommandBuffer commands;
    int seed,advect,div,jacobi,project,dye,age;
    float accumulator;
    string failure;
    static RenderTexture Target(int size,RenderTextureFormat format,bool mip=false){
        var target=new RenderTexture(size,size,0,format,RenderTextureReadWrite.Linear){
            enableRandomWrite=true,useMipMap=mip,autoGenerateMips=false,
            filterMode=mip?FilterMode.Trilinear:FilterMode.Bilinear,wrapMode=TextureWrapMode.Repeat};
        if(!target.Create())throw new System.InvalidOperationException("Weather texture allocation failed");
        return target;
    }
    static Mesh Grid(){
        const int cells=128;int side=cells+1;
        var vertices=new Vector3[side*side];var indices=new int[cells*cells*6];
        for(int row=0;row<side;row++)for(int col=0;col<side;col++){
            int index=row*side+col;vertices[index]=new Vector3((float)col/cells,0,(float)row/cells);
            if(row==cells||col==cells)continue;
            int start=(row*cells+col)*6;
            indices[start]=index;indices[start+1]=index+side;indices[start+2]=index+1;
            indices[start+3]=index+1;indices[start+4]=index+side;indices[start+5]=index+side+1;
        }
        return new Mesh{name="Cloud height field",vertices=vertices,triangles=indices};
    }
    void OnEnable(){
        try{
            gpu=Instantiate(solver);material=new Material(surface);mesh=Grid();
            commands=new CommandBuffer{name="Pixel cloud surface"};
            seed=gpu.FindKernel("Seed");advect=gpu.FindKernel("Advect");div=gpu.FindKernel("Divergence");
            jacobi=gpu.FindKernel("Jacobi");project=gpu.FindKernel("Project");dye=gpu.FindKernel("Ink");
            state=Target(128,RenderTextureFormat.ARGBHalf);advected=Target(128,RenderTextureFormat.ARGBHalf);
            pressure=Target(128,RenderTextureFormat.RFloat);scratch=Target(128,RenderTextureFormat.RFloat);
            divergence=Target(128,RenderTextureFormat.RFloat);
            ink=Target(512,RenderTextureFormat.RFloat,true);next=Target(512,RenderTextureFormat.RFloat,true);
            preview=new RenderTexture(480,270,24,RenderTextureFormat.ARGB32){filterMode=FilterMode.Point,antiAliasing=1};
            preview.Create();
            var previous=RenderTexture.active;RenderTexture.active=pressure;GL.Clear(false,true,Color.clear);RenderTexture.active=previous;
            age=0;gpu.SetFloat("Heading",.35f);Bind(seed,"Result",state);Run(seed);
            for(int step=0;step<64;step++)Tick();
            Draw();
        }catch(System.Exception error){failure=error.Message;Debug.LogException(error,this);}
    }
    void Bind(int kernel,string slot,RenderTexture value)=>gpu.SetTexture(kernel,slot,value);
    void Run(int kernel)=>gpu.Dispatch(kernel,16,16,1);
    void Tick(){
        Bind(advect,"State",state);Bind(advect,"Result",advected);Run(advect);
        Bind(div,"State",advected);Bind(div,"Scalar",divergence);Run(div);
        Bind(jacobi,"Div",divergence);
        for(int iteration=0;iteration<10;iteration++){
            Bind(jacobi,"Pressure",pressure);Bind(jacobi,"Scalar",scratch);Run(jacobi);(pressure,scratch)=(scratch,pressure);}
        Bind(project,"State",advected);Bind(project,"Pressure",pressure);Bind(project,"Result",state);Run(project);
        gpu.SetInt("Age",age++);Bind(dye,"Previous",ink);Bind(dye,"State",state);Bind(dye,"Scalar",next);
        gpu.Dispatch(dye,64,64,1);(ink,next)=(next,ink);
    }
    void Draw(){
        ink.GenerateMips();material.SetTexture("_Ink",ink);material.SetTexture("_Fluid",state);
        material.SetFloat("_Bands",bands);material.SetFloat("_Flat",flat?1:0);
        var rotation=Quaternion.Euler(flat?90:pitch,0,0);
        var focus=new Vector3(.54f,flat?0:.055f,.52f);
        var eye=focus-rotation*Vector3.forward*.71f;
        var view=Matrix4x4.Scale(new Vector3(1,1,-1))*Matrix4x4.TRS(eye,rotation,Vector3.one).inverse;
        var projection=GL.GetGPUProjectionMatrix(Matrix4x4.Perspective(40,480f/270,.01f,3),true);
        material.SetMatrix("_SurfaceVP",projection*view);
        commands.Clear();commands.SetRenderTarget(preview);
        commands.ClearRenderTarget(true,true,new Color(.045f,.12f,.16f));
        commands.DrawMesh(mesh,Matrix4x4.identity,material);Graphics.ExecuteCommandBuffer(commands);
    }
    void Update(){
        if(failure!=null)return;
        if(!paused)accumulator+=Mathf.Min(.2f,Time.deltaTime)*12;
        while(accumulator>=1){Tick();accumulator--;}Draw();
    }
    void OnGUI(){
        if(preview)GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),preview,ScaleMode.ScaleToFit);
        GUILayout.BeginArea(new Rect(10,10,220,180),GUI.skin.box);
        GUILayout.Label(failure??"云面实验 · 480 × 270");
        paused=GUILayout.Toggle(paused,"暂停天气");flat=GUILayout.Toggle(flat,"俯视平面");
        GUILayout.Label("旋纹浓淡");bands=GUILayout.HorizontalSlider(bands,0,2);
        GUILayout.Label("云面俯角");pitch=GUILayout.HorizontalSlider(pitch,32,85);GUILayout.EndArea();
    }
    void OnDisable(){
        commands?.Release();
        foreach(var item in new[]{state,advected,pressure,scratch,divergence,ink,next,preview})
            if(item){item.Release();Destroy(item);}
        Destroy(mesh);Destroy(material);Destroy(gpu);
    }
}
