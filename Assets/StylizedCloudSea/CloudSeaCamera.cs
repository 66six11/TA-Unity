using UnityEngine;

namespace TA.StylizedCloudSea
{
    [RequireComponent(typeof(Camera))]
    public sealed class CloudSeaCamera : MonoBehaviour
    {
        [Range(0,360)] public float windDegrees = 20;
        [Range(0,2)] public float windSpeed = 1;
        [Range(.04f,.35f)] public float stormRadius = .18f;
        [Range(.01f,.15f)] public float brushRadius = .05f;
        public bool stormEnabled = true;
        Material weather;
        RenderTexture current, next;
        Vector2 storm = new Vector2(.56f,.52f), center = Vector2.one * .5f, brush;
        float zoom = 1, elapsed;
        int mode;
        bool arrows;
        readonly string[] modes = { "晴空 / 厚云", "局部厚度", "风暴" };

        void OnEnable()
        {
            weather = new Material(Resources.Load<Shader>("OverheadWeather"));
            current = Target(512,512);
            next = Target(512,512);
            weather.SetFloat("_FieldSize",current.width);
            Graphics.Blit(null,current,weather,0);
        }

        static RenderTexture Target(int width,int height)
        {
            var target = new RenderTexture(width,height,0,RenderTextureFormat.ARGBHalf);
            target.wrapMode = TextureWrapMode.Repeat;
            target.filterMode = FilterMode.Bilinear;
            target.Create();
            return target;
        }

        Vector2 Span => new Vector2((float)Screen.width/Screen.height,1) * (Mathf.Min(.65f,(float)Screen.height/Screen.width)/zoom);

        void ClampCenter()
        {
            var half = Span * .5f;
            center = new Vector2(Mathf.Clamp(center.x,half.x,1-half.x),Mathf.Clamp(center.y,half.y,1-half.y));
        }

        void Advance(float delta, float paint)
        {
            weather.SetVector("_Brush",new Vector4(brush.x,brush.y,brushRadius,paint));
            weather.SetVector("_Params",new Vector4(delta,elapsed,mode,arrows?1:0));
            Graphics.Blit(current,next,weather,1);
            (current,next)=(next,current);
        }

        void Update()
        {
            float delta = Mathf.Min(Time.deltaTime,.05f);
            elapsed += delta;
            float angle = windDegrees*Mathf.Deg2Rad;
            weather.SetVector("_Wind",new Vector4(Mathf.Cos(angle),Mathf.Sin(angle),0,0)*windSpeed*.018f);
            weather.SetVector("_Storm",new Vector4(storm.x,storm.y,stormRadius,stormEnabled?1:0));
            Advance(delta,0);
        }

        void OnGUI()
        {
            var panel = new Rect(12,12,310,222);
            var input = Event.current;
            var mouse = input.mousePosition;
            ClampCenter();
            Vector2 point = center + Vector2.Scale(Span,new Vector2(mouse.x/Screen.width-.5f,.5f-mouse.y/Screen.height));
            if(input.type==EventType.Repaint)
            {
                weather.SetTexture("_WeatherField",current);
                weather.SetVector("_ScreenInverse",new Vector4(1f/Screen.width,1f/Screen.height,0,0));
                weather.SetVector("_View",new Vector4(center.x,center.y,Span.x,Span.y));
                weather.SetVector("_Cursor",new Vector4(point.x,point.y,brushRadius,!panel.Contains(mouse) && mode!=2?1:0));
                Graphics.DrawTexture(new Rect(0,0,Screen.width,Screen.height),Texture2D.whiteTexture,weather,2);
            }
            if(!panel.Contains(mouse))
            {
                if(input.type==EventType.ScrollWheel) zoom=Mathf.Clamp(zoom*Mathf.Exp(-input.delta.y*.08f),1,6);
                if(input.type==EventType.MouseDown || input.type==EventType.MouseDrag)
                {
                    if(input.button==2) center += Vector2.Scale(Span,new Vector2(-input.delta.x/Screen.width,input.delta.y/Screen.height));
                    else if(mode==2) {storm=point; stormEnabled=input.button==0;}
                    else {brush=point; Advance(0,input.button==0?1:-1);}
                    input.Use();
                }
            }
            GUILayout.BeginArea(panel,GUI.skin.box);
            mode=GUILayout.Toolbar(mode,modes);
            GUILayout.Label($"风向 {windDegrees:F0}°   ·   0° 东 / 90° 北");
            windDegrees=GUILayout.HorizontalSlider(windDegrees,0,360);
            arrows=GUILayout.Toggle(arrows,"显示风向");
            GUILayout.Label(mode==2?"风暴半径":"笔刷半径");
            if(mode==2) stormRadius=GUILayout.HorizontalSlider(stormRadius,.04f,.35f);
            else brushRadius=GUILayout.HorizontalSlider(brushRadius,.01f,.15f);
            GUILayout.Label(mode==0?"按住左键刷厚云，右键刷晴空":mode==1?"按住左键增厚，右键减薄":"左键放置风暴，右键关闭");
            GUILayout.Label("滚轮缩放   ·   中键拖动平移");
            GUILayout.EndArea();
        }

        void OnDisable()
        {
            Destroy(current); Destroy(next); Destroy(weather);
        }
    }
}
