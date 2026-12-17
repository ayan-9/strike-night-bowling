using UnityEditor;
using UnityEngine;

/// <summary>
/// Keeps two URP/Lit template materials in Assets/Resources so builds include the shader
/// (plain + _EMISSION variant). BowlingArt clones them at runtime.
/// </summary>
[InitializeOnLoad]
static class BowlingMaterialAssets
{
    static BowlingMaterialAssets() { EditorApplication.delayCall += Ensure; }

    [MenuItem("Tools/Bowling/Rebuild Material Templates")]
    static void Ensure()
    {
        var shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null) return;
        if (!AssetDatabase.IsValidFolder("Assets/Resources")) AssetDatabase.CreateFolder("Assets", "Resources");
        Make("Assets/Resources/BowlingLit.mat", shader, false);
        Make("Assets/Resources/BowlingLitEmissive.mat", shader, true);
    }

    static void Make(string path, Shader shader, bool emissive)
    {
        if (AssetDatabase.LoadAssetAtPath<Material>(path) != null) return;
        var m = new Material(shader);
        if (emissive)
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", Color.white);
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        }
        AssetDatabase.CreateAsset(m, path);
        AssetDatabase.SaveAssets();
        Debug.Log("[Bowling] created " + path);
    }
}
