using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

public static class WeatherSmoke
{
    public static void Run()
    {
        var shader=AssetDatabase.LoadAssetAtPath<ComputeShader>("Assets/WeatherLab/WeatherLab.compute");
        var host=new GameObject("Weather smoke");
        host.SetActive(false);
        var probe=host.AddComponent<WeatherProbe>();
        probe.solver=shader;
        try
        {
            var flags=System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance;
            typeof(WeatherProbe).GetMethod("OnEnable",flags).Invoke(probe,null);
            typeof(WeatherProbe).GetMethod("Update",flags).Invoke(probe,null);
            foreach(string slot in new[]{"coverage","preview"})
            {
                var target=(RenderTexture)typeof(WeatherProbe).GetField(slot,flags).GetValue(probe);
                var request=AsyncGPUReadback.Request(target,0,TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                if(request.hasError)throw new System.Exception(slot+" readback failed");
                var pixels=request.GetData<Color>();
                float low=1,high=0;
                foreach(var pixel in pixels){if(float.IsNaN(pixel.r))throw new System.Exception("NaN");low=Mathf.Min(low,pixel.r);high=Mathf.Max(high,pixel.r);}
                if(high-low<.1f)throw new System.Exception(slot+" output flat");
                Debug.Log($"WEATHER_SMOKE {slot} {target.width}x{target.height} range {low:F3}..{high:F3} on {SystemInfo.graphicsDeviceName}");
            }
        }
        finally {Object.DestroyImmediate(host);}
    }
}
