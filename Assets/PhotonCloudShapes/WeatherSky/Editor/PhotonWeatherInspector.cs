using UnityEditor;
using UnityEngine;

public sealed class PhotonWeatherInspector : ShaderGUI
{
    public enum Weather { Clear, Cloudy, Overcast, Rain, Thunder, Snow }
    static readonly string[] Labels = { "晴天", "多云", "阴天", "雨层云", "雷暴云", "雪天层云" };

    public override void OnGUI(MaterialEditor editor, MaterialProperty[] properties)
    {
        EditorGUILayout.LabelField("天气预设", EditorStyles.boldLabel);
        EditorGUILayout.HelpBox("选择天气后可继续微调。关闭 Animate Weather，拖动 Preview Time 可以定格云层的位置。", MessageType.None);
        int choice = GUILayout.SelectionGrid(-1, Labels, 3);
        if (choice >= 0)
        {
            Undo.RecordObjects(editor.targets, "Change cloud weather");
            foreach (Material material in editor.targets)
            {
                Apply(material, (Weather)choice);
                EditorUtility.SetDirty(material);
            }
            editor.PropertiesChanged();
            SceneView.RepaintAll();
        }
        base.OnGUI(editor,properties);
    }

    public static void Apply(Material m, Weather weather)
    {
        // The presets share world coordinates, sampling quality and preview time.
        var p = weather switch
        {
            Weather.Clear    => (0.46f,0.02f,900,450, 1.35f,0.75f,0.033f,0f,0f,4),
            Weather.Cloudy   => (0.75f,0.16f,720,900, 1.6f,0.68f,0.032f,0.03f,0.02f,12),
            Weather.Overcast => (0.95f,0.86f,540,680, 2.1f,0.55f,0.036f,0.33f,0.20f,18),
            Weather.Rain     => (0.99f,0.85f,320,1050,2.6f,0.64f,0.046f,0.68f,0.29f,28),
            Weather.Thunder  => (1f,0.38f,200,2400,  3.6f,0.86f,0.065f,1f,0.32f,56),
            _                => (0.94f,0.95f,420,640, 2.1f,0.42f,0.030f,0.27f,0.26f,9)
        };
        var (cover,stratus,altitude,depth,scale,detail,extinction,storm,deck,wind) = p;
        m.SetFloat("_Coverage",cover);
        m.SetFloat("_Stratus",stratus);
        m.SetFloat("_Base",altitude);
        m.SetFloat("_Depth",depth);
        m.SetFloat("_Scale",scale);
        m.SetFloat("_Detail",detail);
        m.SetFloat("_Extinction",extinction);
        m.SetFloat("_Storm",storm);
        m.SetFloat("_Deck",deck);
        m.SetFloat("_Wind",wind);
    }
}

