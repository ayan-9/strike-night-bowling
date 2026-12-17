using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Procedural art for the bowling sandbox: lathe-turned regulation pins, swirled resin balls,
/// maple lane boards and URP materials. Everything is generated at runtime - no imported assets.
/// </summary>
public static class BowlingArt
{
    public const float PinHeight = 0.381f; // 15 in

    // ------------------------------------------------------------------ materials

    static Material baseLit, baseEmissive;
    static Material BaseLit
    {
        get
        {
            if (baseLit == null)
            {
                // URP/Lit template shipped in Resources so builds keep the shader
                baseLit = Resources.Load<Material>("BowlingLit");
                if (baseLit == null)
                {
                    var sh = Shader.Find("Universal Render Pipeline/Lit");
                    if (sh != null) baseLit = new Material(sh);
                    else
                    {
                        var tmp = GameObject.CreatePrimitive(PrimitiveType.Cube);
                        baseLit = tmp.GetComponent<Renderer>().sharedMaterial;
                        Object.DestroyImmediate(tmp);
                    }
                }
            }
            return baseLit;
        }
    }

    static Material BaseEmissive
    {
        get
        {
            if (baseEmissive == null) baseEmissive = Resources.Load<Material>("BowlingLitEmissive") ?? BaseLit;
            return baseEmissive;
        }
    }

    public static Material Lit(Color color, Texture tex = null, float smoothness = 0.5f, float metallic = 0f, Vector2? tiling = null)
        => Make(BaseLit, color, tex, smoothness, metallic, tiling);

    static Material Make(Material template, Color color, Texture tex, float smoothness, float metallic, Vector2? tiling)
    {
        var m = new Material(template) { color = color };
        if (tex != null)
        {
            m.mainTexture = tex;
            if (tiling.HasValue) m.mainTextureScale = tiling.Value;
        }
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smoothness);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smoothness);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        return m;
    }

    public static Material Emissive(Color color, float intensity)
    {
        var m = Make(BaseEmissive, color * 0.3f, null, 0.6f, 0f, null);
        m.EnableKeyword("_EMISSION");
        m.SetColor("_EmissionColor", color * intensity);
        m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.RealtimeEmissive;
        return m;
    }

    /// <summary>Unlit, alpha-blended, vertex-coloured - for trails, lines and particles.</summary>
    public static Material Sprite() => new Material(Shader.Find("Sprites/Default"));

    // ------------------------------------------------------------------ pin mesh (lathe)

    // (radius, height) in metres - regulation pin silhouette
    static readonly Vector2[] PinProfile =
    {
        new Vector2(0.0260f, 0.000f), new Vector2(0.0330f, 0.008f), new Vector2(0.0420f, 0.030f),
        new Vector2(0.0520f, 0.060f), new Vector2(0.0590f, 0.090f), new Vector2(0.0605f, 0.115f),
        new Vector2(0.0595f, 0.140f), new Vector2(0.0550f, 0.165f), new Vector2(0.0480f, 0.190f),
        new Vector2(0.0390f, 0.215f), new Vector2(0.0300f, 0.240f), new Vector2(0.0250f, 0.260f),
        new Vector2(0.0230f, 0.275f), new Vector2(0.0240f, 0.290f), new Vector2(0.0275f, 0.310f),
        new Vector2(0.0305f, 0.330f), new Vector2(0.0310f, 0.345f), new Vector2(0.0290f, 0.360f),
        new Vector2(0.0230f, 0.371f), new Vector2(0.0140f, 0.378f), new Vector2(0.0000f, 0.381f)
    };

    static readonly Vector2[] PinColliderProfile =
    {
        new Vector2(0.026f, 0.000f), new Vector2(0.055f, 0.060f), new Vector2(0.0605f, 0.115f),
        new Vector2(0.046f, 0.200f), new Vector2(0.024f, 0.270f), new Vector2(0.031f, 0.340f),
        new Vector2(0.012f, 0.379f)
    };

    public static Mesh PinMesh() => Lathe("Pin", PinProfile, 36, true);
    public static Mesh PinColliderMesh() => Lathe("PinCollider", PinColliderProfile, 10, false);

    static Mesh Lathe(string name, Vector2[] profile, int seg, bool capBottom)
    {
        var verts = new List<Vector3>();
        var normals = new List<Vector3>();
        var uvs = new List<Vector2>();
        var tris = new List<int>();
        int rings = profile.Length;

        for (int i = 0; i < rings; i++)
        {
            Vector2 d = profile[Mathf.Min(i + 1, rings - 1)] - profile[Mathf.Max(i - 1, 0)];
            Vector2 n2 = new Vector2(d.y, -d.x).normalized; // (radial, vertical)
            for (int j = 0; j <= seg; j++)
            {
                float a = j / (float)seg * Mathf.PI * 2f;
                float c = Mathf.Cos(a), s = Mathf.Sin(a);
                verts.Add(new Vector3(profile[i].x * c, profile[i].y, profile[i].x * s));
                normals.Add(new Vector3(n2.x * c, n2.y, n2.x * s).normalized);
                uvs.Add(new Vector2(j / (float)seg, profile[i].y / PinHeight));
            }
        }
        for (int i = 0; i < rings - 1; i++)
            for (int j = 0; j < seg; j++)
            {
                int a = i * (seg + 1) + j, b = a + seg + 1;
                tris.Add(a); tris.Add(b); tris.Add(a + 1);
                tris.Add(a + 1); tris.Add(b); tris.Add(b + 1);
            }

        if (capBottom)
        {
            int center = verts.Count;
            verts.Add(Vector3.zero); normals.Add(Vector3.down); uvs.Add(new Vector2(0.5f, 0f));
            for (int j = 0; j <= seg; j++)
            {
                float a = j / (float)seg * Mathf.PI * 2f;
                verts.Add(new Vector3(profile[0].x * Mathf.Cos(a), 0f, profile[0].x * Mathf.Sin(a)));
                normals.Add(Vector3.down); uvs.Add(new Vector2(j / (float)seg, 0f));
            }
            for (int j = 0; j < seg; j++) { tris.Add(center); tris.Add(center + 1 + j); tris.Add(center + 2 + j); }
        }

        var mesh = new Mesh { name = name };
        mesh.SetVertices(verts);
        mesh.SetNormals(normals);
        mesh.SetUVs(0, uvs);
        mesh.SetTriangles(tris, 0);
        mesh.RecalculateBounds();
        mesh.RecalculateTangents();
        return mesh;
    }

    // ------------------------------------------------------------------ textures

    /// <summary>Pin decal: ivory body with the two classic red neck stripes.</summary>
    public static Texture2D PinTexture()
    {
        const int h = 512;
        var tex = new Texture2D(4, h, TextureFormat.RGBA32, true) { name = "PinTex", wrapMode = TextureWrapMode.Clamp };
        var px = new Color[4 * h];
        Color body = new Color(0.97f, 0.96f, 0.93f), red = new Color(0.86f, 0.04f, 0.06f);
        for (int y = 0; y < h; y++)
        {
            float m = y / (float)(h - 1) * PinHeight;
            bool stripe = (m > 0.236f && m < 0.249f) || (m > 0.258f && m < 0.271f);
            Color c = stripe ? red : body;
            if (m < 0.004f) c *= 0.85f; // scuffed base
            for (int x = 0; x < 4; x++) px[y * 4 + x] = c;
        }
        tex.SetPixels(px);
        tex.Apply(true);
        return tex;
    }

    /// <summary>Marbled reactive-resin swirl, seamless around the sphere.</summary>
    public static Texture2D BallTexture(Color a, Color b, int seed)
    {
        const int w = 512, h = 256;
        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "BallTex", wrapMode = TextureWrapMode.Repeat };
        var px = new Color[w * h];
        float off = 10f + seed * 7.31f;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float u = x / (float)w, v = y / (float)h;
                float n = Swirl(u + off, v, off) * (1f - u) + Swirl(u - 1f + off, v, off) * u; // seamless in u
                float t = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.40f, 0.60f, n));
                Color c = Color.Lerp(a, b, t);
                float vein = Mathf.Abs(n - 0.5f);
                if (vein < 0.018f) c = Color.Lerp(c, Color.white, (0.018f - vein) / 0.018f * 0.55f);
                px[y * w + x] = c;
            }
        tex.SetPixels(px);
        tex.Apply(true);
        tex.anisoLevel = 4;
        return tex;
    }

    static float Swirl(float u, float v, float off)
    {
        float wx = Mathf.PerlinNoise(u * 3f, v * 3f + off) * 2.6f;
        float wy = Mathf.PerlinNoise(u * 3f + 5.2f, v * 3f + 1.3f + off) * 2.6f;
        return Mathf.PerlinNoise(u * 4f + wx, v * 4f + wy);
    }

    /// <summary>Glossy maple lane boards: 8 boards per tile, grain along the lane, seams and butt joints.</summary>
    public static Texture2D WoodTexture(int seed, Color tint)
    {
        const int w = 256, h = 1024, boards = 8, bw = w / boards;
        var rnd = new System.Random(seed);
        var tone = new float[boards];
        var joint = new int[boards];
        for (int b = 0; b < boards; b++) { tone[b] = 0.86f + (float)rnd.NextDouble() * 0.26f; joint[b] = rnd.Next(h); }

        var tex = new Texture2D(w, h, TextureFormat.RGBA32, true) { name = "WoodTex", wrapMode = TextureWrapMode.Repeat };
        var px = new Color[w * h];
        Color light = new Color(0.95f, 0.72f, 0.43f), dark = new Color(0.74f, 0.48f, 0.24f);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int b = x / bw, lx = x - b * bw;
                float streak = Mathf.PerlinNoise(x * 0.06f + b * 3.1f, y * 0.004f + seed);
                float grain = Mathf.PerlinNoise(x * 0.4f + b * 17.3f, y * 0.01f + b * 5.1f);
                Color c = Color.Lerp(dark, light, streak) * tone[b];
                float rings = Mathf.Abs(Mathf.Sin((x * 0.8f + grain * 7f + b * 2f) * 1.2f));
                if (rings < 0.18f) c *= 0.9f;
                if (lx == 0) c *= 0.55f;                         // seam between boards
                if (Mathf.Abs(y - joint[b]) < 1) c *= 0.65f;     // butt joint
                c *= tint;
                c.a = 1f;
                px[y * w + x] = c;
            }
        tex.SetPixels(px);
        tex.Apply(true);
        tex.anisoLevel = 8;
        tex.filterMode = FilterMode.Trilinear;
        return tex;
    }
}
