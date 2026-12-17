using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

/// <summary>
/// Generates the bowler's Animator Controller, its animation clips and the right-arm Avatar Mask
/// into Assets/Resources so BowlingSandbox can load them at runtime. Runs automatically after
/// every script reload if the assets are missing (or via Tools > Bowling > Rebuild Animator Assets).
/// </summary>
[InitializeOnLoad]
public static class BowlingAssetBuilder
{
    const string Dir = "Assets/Resources";
    const string ControllerPath = Dir + "/BowlerAnimator.controller";
    const string MaskPath = Dir + "/BowlerRightArmMask.mask";

    static BowlingAssetBuilder()
    {
        EditorApplication.delayCall += () =>
        {
            var existing = AssetDatabase.LoadAssetAtPath<AnimatorController>(ControllerPath);
            if (existing == null || !HasState(existing, "Impact")) Build();
        };
    }

    static bool HasState(AnimatorController c, string name)
    {
        foreach (var s in c.layers[0].stateMachine.states)
            if (s.state.name == name) return true;
        return false;
    }

    [MenuItem("Tools/Bowling/Rebuild Animator Assets")]
    public static void Build()
    {
        if (!AssetDatabase.IsValidFolder(Dir)) AssetDatabase.CreateFolder("Assets", "Resources");
        AssetDatabase.DeleteAsset(ControllerPath);
        AssetDatabase.DeleteAsset(MaskPath);

        // ---------------- Avatar Mask (generic, transform based): only the right arm chain is active
        var mask = new AvatarMask();
        string[] paths = { "", "Hips", "Hips/ShoulderR", "Hips/ShoulderR/ElbowR", "Hips/ShoulderR/ElbowR/HandR" };
        bool[] active = { false, false, true, true, true };
        mask.transformCount = paths.Length;
        for (int i = 0; i < paths.Length; i++)
        {
            mask.SetTransformPath(i, paths[i]);
            mask.SetTransformActive(i, active[i]);
        }
        AssetDatabase.CreateAsset(mask, MaskPath);

        // ---------------- Controller
        var ctrl = AnimatorController.CreateAnimatorControllerAtPath(ControllerPath);
        var baseSM = ctrl.layers[0].stateMachine;

        AddState(ctrl, baseSM, "Aiming", Clip("Idle", 2f, true,
            Key("Hips", "m_LocalPosition.y", 0f, 0.9f, 1f, 0.92f, 2f, 0.9f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, -10f, 2f, -10f)), true);
        AddState(ctrl, baseSM, "Charging", Clip("Crouch", 0.4f, false,
            Key("Hips", "m_LocalPosition.y", 0f, 0.9f, 0.4f, 0.68f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, -10f, 0.4f, 0f)), false);
        AddState(ctrl, baseSM, "Rolling", Clip("Release", 0.6f, false,
            Key("Hips", "m_LocalPosition.y", 0f, 0.68f, 0.6f, 0.85f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, 45f, 0.25f, -60f, 0.6f, -120f)), false);
        AddState(ctrl, baseSM, "Impact", Clip("Impact", 1f, false,
            Key("Hips", "m_LocalPosition.y", 0f, 0.85f, 1f, 0.88f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, -120f, 1f, -100f)), false);
        AddState(ctrl, baseSM, "Settling", Clip("Watch", 1f, false,
            Key("Hips", "m_LocalPosition.y", 0f, 0.85f, 1f, 0.9f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, -120f, 1f, -20f)), false);
        AddState(ctrl, baseSM, "GameOver", Clip("Cheer", 0.8f, true,
            Key("Hips", "m_LocalPosition.y", 0f, 0.9f, 0.4f, 1.0f, 0.8f, 0.9f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, -150f, 0.4f, -175f, 0.8f, -150f)), false);

        // ---------------- Upper-body override layer filtered by the Avatar Mask.
        // The Backswing clip ALSO animates Hips, but the mask filters that out: only the arm moves.
        var upperSM = new AnimatorStateMachine { name = "RightArm", hideFlags = HideFlags.HideInHierarchy };
        AssetDatabase.AddObjectToAsset(upperSM, ctrl);
        ctrl.AddLayer(new AnimatorControllerLayer
        {
            name = "RightArm",
            avatarMask = mask,
            blendingMode = AnimatorLayerBlendingMode.Override,
            defaultWeight = 0f,
            stateMachine = upperSM
        });
        AddState(ctrl, upperSM, "Backswing", Clip("Backswing", 2.2f, true,
            Key("Hips", "m_LocalPosition.y", 0f, 0.3f, 2.2f, 0.3f),
            Key("Hips/ShoulderR", "localEulerAnglesRaw.x", 0f, 0f, 1.1f, 70f, 2.2f, 0f),
            Key("Hips/ShoulderR/ElbowR", "localEulerAnglesRaw.x", 0f, 0f, 1.1f, 15f, 2.2f, 0f)), true);

        AssetDatabase.SaveAssets();
        Debug.Log("[Bowling] Animator controller + avatar mask generated in " + Dir);
    }

    struct Curve { public string path, prop; public float[] tv; }

    static Curve Key(string path, string prop, params float[] timeValuePairs) =>
        new Curve { path = path, prop = prop, tv = timeValuePairs };

    static AnimationClip Clip(string name, float length, bool loop, params Curve[] curves)
    {
        var clip = new AnimationClip { name = name };
        foreach (var c in curves)
        {
            var ac = new AnimationCurve();
            for (int i = 0; i + 1 < c.tv.Length; i += 2) ac.AddKey(c.tv[i], c.tv[i + 1]);
            AnimationUtility.SetEditorCurve(clip, EditorCurveBinding.FloatCurve(c.path, typeof(Transform), c.prop), ac);
        }
        var s = AnimationUtility.GetAnimationClipSettings(clip);
        s.loopTime = loop;
        s.stopTime = length;
        AnimationUtility.SetAnimationClipSettings(clip, s);
        return clip;
    }

    static void AddState(AnimatorController ctrl, AnimatorStateMachine sm, string name, AnimationClip clip, bool isDefault)
    {
        AssetDatabase.AddObjectToAsset(clip, ctrl);
        var st = sm.AddState(name);
        st.motion = clip;
        if (isDefault) sm.defaultState = st;
    }
}
