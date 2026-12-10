using UnityEngine;

public sealed class CloudCycleProbe : MonoBehaviour
{
    public ComputeShader solver;
    [Range(.01f,.20f)] public float spread=.12f;
    public bool paused;
    public int layer;
    public float speed=1;
    ComputeShader gpu;
    RenderTexture air,nextAir,memory,nextMemory,preview;
    int init,step,draw;
    float clock,accumulator;
    static readonly string[] Labels={"云图","水汽","云水","潜在覆盖","净凝结","可见覆盖"};
    static RenderTexture Target(int width,int height,RenderTextureFormat format){
        var target=new RenderTexture(width,height,0,format,RenderTextureReadWrite.Linear){enableRandomWrite=true,
            wrapMode=TextureWrapMode.Repeat,filterMode=FilterMode.Bilinear};
        if(!target.Create())throw new System.InvalidOperationException("Weather GPU allocation failed");
        return target;
    }
    void OnEnable(){
        gpu=Instantiate(solver);init=gpu.FindKernel("Init");step=gpu.FindKernel("Step");draw=gpu.FindKernel("Draw");
        air=Target(128,128,RenderTextureFormat.ARGBFloat);nextAir=Target(128,128,RenderTextureFormat.ARGBFloat);
        memory=Target(128,128,RenderTextureFormat.ARGBFloat);nextMemory=Target(128,128,RenderTextureFormat.ARGBFloat);
        preview=Target(480,270,RenderTextureFormat.ARGBHalf);preview.filterMode=FilterMode.Point;
        Restart();
    }
    void Restart(){
        clock=accumulator=0;gpu.SetTexture(init,"NextAir",air);gpu.SetTexture(init,"NextMemory",memory);gpu.Dispatch(init,16,16,1);
    }
    void Tick(){
        clock+=.1f;gpu.SetFloat("Clock",clock);gpu.SetFloat("Spread",spread);
        gpu.SetTexture(step,"Air",air);gpu.SetTexture(step,"Memory",memory);
        gpu.SetTexture(step,"NextAir",nextAir);gpu.SetTexture(step,"NextMemory",nextMemory);gpu.Dispatch(step,16,16,1);
        (air,nextAir)=(nextAir,air);(memory,nextMemory)=(nextMemory,memory);
    }
    void Update(){
        if(!paused)accumulator+=Mathf.Min(.2f,Time.deltaTime)*speed;
        while(accumulator>=.1f){Tick();accumulator-=.1f;}
        gpu.SetFloat("Clock",clock);gpu.SetInt("Layer",layer);
        gpu.SetTexture(draw,"Air",air);gpu.SetTexture(draw,"Memory",memory);gpu.SetTexture(draw,"Image",preview);
        gpu.Dispatch(draw,60,34,1);
    }
    void OnGUI(){
        GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),preview,ScaleMode.ScaleToFit);
        GUILayout.BeginArea(new Rect(10,10,285,270),GUI.skin.box);
        GUILayout.Label($"天气演化实验  {clock:F1}s  ·  橙点为观测岛");
        layer=GUILayout.SelectionGrid(layer,Labels,3);
        paused=GUILayout.Toggle(paused,"暂停");GUILayout.Label($"格内湿度差异 {spread:F2}");
        spread=GUILayout.HorizontalSlider(spread,.01f,.20f);
        GUILayout.Label($"时间倍率 {speed:F1}×");speed=GUILayout.HorizontalSlider(speed,1,6);
        if(GUILayout.Button("同一初始条件重播"))Restart();
        GUILayout.Label("净凝结：青色生云 / 橙色消散");GUILayout.EndArea();
    }
    void OnDisable(){
        foreach(var target in new[]{air,nextAir,memory,nextMemory,preview})if(target){target.Release();Destroy(target);}
        Destroy(gpu);
    }
}
