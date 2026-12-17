using UnityEngine;

/// <summary>
/// All game audio, synthesized at startup (no audio files needed): ball roll rumble, pin clacks,
/// the big pin-crash, gutter thud, release whoosh, charge tone, UI clicks, strike fanfare,
/// crowd cheer / "aww" and a quiet bowling-alley ambience. Sounds pitch down in slow motion.
/// </summary>
public class BowlingAudio : MonoBehaviour
{
    const int SR = 44100;
    const float TAU = Mathf.PI * 2f;
    [Range(0f, 1f)] public float master = 0.9f;

    AudioClip roll, chargeTone, whoosh, crash, thud, fanfare, chime, cheer, aww, click, ambience;
    AudioClip[] clacks;
    AudioSource rollSrc, chargeSrc, uiSrc, ambSrc;
    AudioSource[] pool;
    int poolNext;
    float rollVol;
    readonly System.Random rng = new System.Random(1234);

    float R() => (float)rng.NextDouble() * 2f - 1f;
    float R01() => (float)rng.NextDouble();
    static float[] Buf(float sec) => new float[Mathf.CeilToInt(sec * SR)];
    float SlowPitch => Mathf.Lerp(0.55f, 1f, Mathf.Clamp01(Time.timeScale));

    void Awake()
    {
        roll = BuildRoll();
        clacks = new[] { BuildClack(720f), BuildClack(860f), BuildClack(1010f), BuildClack(1200f), BuildClack(1430f) };
        crash = BuildCrash();
        thud = BuildThud();
        whoosh = BuildWhoosh();
        chargeTone = BuildCharge();
        click = BuildClick();
        chime = BuildChime();
        fanfare = BuildFanfare();
        cheer = BuildCheer();
        aww = BuildAww();
        ambience = BuildAmbience();

        rollSrc = Src(true, roll);
        chargeSrc = Src(true, chargeTone);
        uiSrc = Src(false, null);
        ambSrc = Src(true, ambience);
        ambSrc.volume = 0.16f * master;
        ambSrc.Play();

        pool = new AudioSource[20];
        for (int i = 0; i < pool.Length; i++)
        {
            var g = new GameObject("Sfx" + i);
            g.transform.SetParent(transform, false);
            var s = g.AddComponent<AudioSource>();
            s.playOnAwake = false;
            s.spatialBlend = 0.7f;
            s.rolloffMode = AudioRolloffMode.Linear;
            s.minDistance = 3f;
            s.maxDistance = 40f;
            s.dopplerLevel = 0f;
            pool[i] = s;
        }
    }

    AudioSource Src(bool loop, AudioClip clip)
    {
        var s = gameObject.AddComponent<AudioSource>();
        s.loop = loop; s.clip = clip; s.playOnAwake = false; s.spatialBlend = 0f;
        return s;
    }

    // ================================================================== public API

    public void PinClack(Vector3 p, float strength) =>
        PlayAt(clacks[rng.Next(clacks.Length)], p, 0.25f + 0.75f * strength, 0.9f + R01() * 0.25f);
    public void Crash(Vector3 p, float strength) => PlayAt(crash, p, 0.75f + 0.25f * strength, 0.92f + 0.1f * strength);
    public void Thud(Vector3 p) => PlayAt(thud, p, 0.8f, 1f);
    public void Whoosh() => uiSrc.PlayOneShot(whoosh, 0.5f * master);
    public void Swoosh() => uiSrc.PlayOneShot(whoosh, 0.25f * master);
    public void Click() => uiSrc.PlayOneShot(click, 0.45f * master);
    public void Strike() { uiSrc.PlayOneShot(fanfare, 0.5f * master); uiSrc.PlayOneShot(cheer, 0.75f * master); }
    public void Spare() { uiSrc.PlayOneShot(chime, 0.55f * master); uiSrc.PlayOneShot(cheer, 0.4f * master); }
    public void Aww() => uiSrc.PlayOneShot(aww, 0.5f * master);

    public void SetRoll(bool on, float speed, bool gutter)
    {
        float target = on ? Mathf.Clamp01(speed / 12f) * 0.85f : 0f;
        rollVol = Mathf.MoveTowards(rollVol, target, Time.unscaledDeltaTime * 3f);
        rollSrc.volume = rollVol * master;
        rollSrc.pitch = ((gutter ? 0.62f : 0.82f) + speed * 0.02f) * SlowPitch;
        if (rollVol > 0.001f) { if (!rollSrc.isPlaying) rollSrc.Play(); }
        else if (rollSrc.isPlaying) rollSrc.Stop();
    }

    public void SetCharge(bool on, float power01)
    {
        if (on)
        {
            if (!chargeSrc.isPlaying) chargeSrc.Play();
            chargeSrc.volume = 0.1f * master;
            chargeSrc.pitch = 0.6f + power01 * 1.2f;
        }
        else if (chargeSrc.isPlaying) chargeSrc.Stop();
    }

    void PlayAt(AudioClip c, Vector3 p, float vol, float pitch)
    {
        var s = pool[poolNext];
        poolNext = (poolNext + 1) % pool.Length;
        s.transform.position = p;
        s.clip = c;
        s.volume = Mathf.Clamp01(vol) * master;
        s.pitch = pitch * SlowPitch;
        s.Play();
    }

    // ================================================================== synthesis

    static AudioClip Clip(string name, float[] d, float peak = 0.9f)
    {
        float m = 1e-6f;
        foreach (var v in d) m = Mathf.Max(m, Mathf.Abs(v));
        float k = peak / m;
        for (int i = 0; i < d.Length; i++) d[i] *= k;
        var c = AudioClip.Create(name, d.Length, 1, SR, false);
        c.SetData(d, 0);
        return c;
    }

    static float[] MakeLoop(float[] d, float fadeSec)
    {
        int f = (int)(fadeSec * SR), n = d.Length - f;
        var o = new float[n];
        for (int i = 0; i < n; i++) o[i] = d[i];
        for (int i = 0; i < f; i++) { float a = (float)i / f; o[i] = d[i] * a + d[n + i] * (1f - a); }
        return o;
    }

    AudioClip BuildRoll()
    {
        var d = Buf(2.3f);
        float brown = 0, lp = 0, lp2 = 0, ph = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR;
            brown = (brown + 0.02f * R()) / 1.02f;
            lp += (brown - lp) * 0.08f;
            lp2 += (lp - lp2) * 0.08f;
            ph += TAU * 52f / SR;
            float mod = 0.75f + 0.25f * Mathf.Sin(TAU * 2.5f * t);
            d[i] = lp2 * 6f * mod + 0.15f * Mathf.Sin(ph) + 0.02f * R();
        }
        return Clip("Roll", MakeLoop(d, 0.3f), 0.8f);
    }

    float ClackSample(float t, float f0, float noise) =>
        Mathf.Sin(TAU * f0 * t) * Mathf.Exp(-t * 30f)
        + 0.55f * Mathf.Sin(TAU * f0 * 2.32f * t + 1f) * Mathf.Exp(-t * 45f)
        + 0.3f * Mathf.Sin(TAU * f0 * 4.05f * t) * Mathf.Exp(-t * 70f)
        + 1.2f * noise * Mathf.Exp(-t * 160f);

    AudioClip BuildClack(float f0)
    {
        var d = Buf(0.4f);
        float lp = 0;
        for (int i = 0; i < d.Length; i++)
        {
            lp += (R() - lp) * 0.5f;
            d[i] = ClackSample(i / (float)SR, f0, lp);
        }
        return Clip("Clack" + (int)f0, d);
    }

    AudioClip BuildCrash()
    {
        var d = Buf(1.5f);
        float ph = 0, lp = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR;
            float f = 42f + 75f * Mathf.Exp(-t * 9f);
            ph += TAU * f / SR;
            lp += (R() - lp) * 0.06f;
            d[i] = Mathf.Sin(ph) * Mathf.Exp(-t * 5f) * 1.1f + lp * 3f * Mathf.Exp(-t * 10f);
        }
        for (int k = 0; k < 20; k++)
        {
            int start = (int)(Mathf.Pow(R01(), 1.8f) * 0.6f * SR);
            float f0 = 650f + R01() * 900f, amp = 0.25f + R01() * 0.6f, nlp = 0;
            int len = (int)(0.35f * SR);
            for (int i = 0; i < len && start + i < d.Length; i++)
            {
                nlp += (R() - nlp) * 0.5f;
                d[start + i] += amp * ClackSample(i / (float)SR, f0, nlp);
            }
        }
        return Clip("Crash", d);
    }

    AudioClip BuildThud()
    {
        var d = Buf(0.7f);
        float ph = 0, lp = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR;
            ph += TAU * (38f + 50f * Mathf.Exp(-t * 12f)) / SR;
            lp += (R() - lp) * 0.05f;
            d[i] = Mathf.Sin(ph) * Mathf.Exp(-t * 7f) + lp * 2f * Mathf.Exp(-t * 18f);
        }
        return Clip("Thud", d);
    }

    AudioClip BuildWhoosh()
    {
        float T = 0.55f;
        var d = Buf(T);
        float a = 0, b = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, c = 0.03f + 0.25f * (t / T);
            a += (R() - a) * c;
            b += (a - b) * c;
            float env = Mathf.Sin(Mathf.PI * t / T);
            d[i] = (a - b) * env * env;
        }
        return Clip("Whoosh", d, 0.7f);
    }

    AudioClip BuildCharge()
    {
        var d = Buf(1f);
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR;
            d[i] = Mathf.Sin(TAU * 220f * t) + 0.35f * Mathf.Sin(TAU * 440f * t) + 0.15f * Mathf.Sin(TAU * 660f * t);
        }
        return Clip("Charge", d, 0.6f);
    }

    AudioClip BuildClick()
    {
        var d = Buf(0.07f);
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR;
            d[i] = Mathf.Sin(TAU * 1500f * t) * Mathf.Exp(-t * 70f) + 0.4f * Mathf.Sin(TAU * 3000f * t) * Mathf.Exp(-t * 90f);
        }
        return Clip("Click", d, 0.7f);
    }

    static float Bell(float tt, float f) =>
        (Mathf.Sin(TAU * f * tt) + 0.4f * Mathf.Sin(TAU * f * 2.76f * tt) + 0.2f * Mathf.Sin(TAU * f * 5.4f * tt))
        * Mathf.Exp(-tt * 3.2f) * Mathf.Min(1f, tt / 0.004f);

    AudioClip BuildChime()
    {
        float[,] notes = { { 0f, 1046.5f }, { 0.11f, 1318.5f }, { 0.22f, 1568f } };
        var d = Buf(1.6f);
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, s = 0;
            for (int n = 0; n < notes.GetLength(0); n++)
                if (t >= notes[n, 0]) s += Bell(t - notes[n, 0], notes[n, 1]);
            d[i] = s;
        }
        return Clip("Chime", d, 0.7f);
    }

    AudioClip BuildFanfare()
    {
        float[,] notes = { { 0f, 523.25f }, { 0.1f, 659.25f }, { 0.2f, 783.99f }, { 0.3f, 1046.5f }, { 0.45f, 1318.5f } };
        var d = Buf(2.2f);
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, s = 0;
            for (int n = 0; n < notes.GetLength(0); n++)
            {
                if (t < notes[n, 0]) continue;
                float tt = t - notes[n, 0], f = notes[n, 1];
                float decay = n == notes.GetLength(0) - 1 ? 1.4f : 6f;
                float sq = Mathf.Sin(TAU * f * tt) + Mathf.Sin(TAU * 3f * f * tt) / 3f + Mathf.Sin(TAU * 5f * f * tt) / 5f;
                s += sq * Mathf.Exp(-tt * decay) * Mathf.Min(1f, tt / 0.01f) * 0.6f + Bell(tt, f * 2f) * 0.2f;
            }
            if (t > 0.45f) // warm C-major pad under the last note
            {
                float tt = t - 0.45f, env = Mathf.Min(1f, tt / 0.2f) * Mathf.Exp(-tt * 1.2f);
                s += env * 0.35f * (Mathf.Sin(TAU * 261.6f * tt) + Mathf.Sin(TAU * 329.6f * tt) + Mathf.Sin(TAU * 392f * tt));
            }
            d[i] = s;
        }
        return Clip("Fanfare", d, 0.75f);
    }

    AudioClip BuildCheer()
    {
        float T = 3.2f;
        var d = Buf(T);
        float a1 = 0, a2 = 0, b1 = 0, b2 = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, n = R();
            a1 += (n - a1) * 0.12f; a2 += (a1 - a2) * 0.12f;   // ~ voice band
            b1 += (n - b1) * 0.35f; b2 += (b1 - b2) * 0.35f;   // brighter
            float env = Mathf.Min(1f, t / 0.35f) * (t < 1.3f ? 1f : Mathf.Exp(-(t - 1.3f) * 1.3f));
            float mod = 1f + 0.3f * Mathf.Sin(TAU * 6.5f * t + Mathf.Sin(TAU * 1.3f * t) * 2f);
            d[i] = ((a1 - a2) * 2.5f + (b1 - b2) * 0.8f) * env * mod;
        }
        for (int k = 0; k < 150; k++) // claps
        {
            int start = (int)(Mathf.Pow(R01(), 1.5f) * 2.6f * SR);
            float amp = 0.3f + R01() * 0.5f, lp = 0;
            int len = (int)(0.03f * SR);
            for (int i = 0; i < len && start + i < d.Length; i++)
            {
                float nn = R(); lp += (nn - lp) * 0.3f;
                d[start + i] += (nn - lp) * amp * Mathf.Exp(-i / (float)SR * 220f);
            }
        }
        for (int w = 0; w < 2; w++) // whistles
        {
            int start = (int)((0.25f + w * 0.7f) * SR);
            float ph = 0;
            for (int i = 0; i < (int)(0.5f * SR) && start + i < d.Length; i++)
            {
                float tt = i / (float)SR;
                ph += TAU * (1800f + 900f * tt / 0.5f + 40f * Mathf.Sin(TAU * 7f * tt)) / SR;
                d[start + i] += 0.12f * Mathf.Sin(ph) * Mathf.Sin(Mathf.PI * tt / 0.5f);
            }
        }
        return Clip("Cheer", d, 0.8f);
    }

    AudioClip BuildAww()
    {
        float T = 1.8f;
        var d = Buf(T);
        float[] detune = { 1f, 1.03f, 0.97f, 1.06f, 0.94f };
        float[] ph = new float[detune.Length];
        float lp = 0;
        float[] harm = { 1f, 0.8f, 0.5f, 0.4f, 0.2f, 0.1f };
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, f = 260f - 90f * t / T, s = 0;
            for (int v = 0; v < detune.Length; v++)
            {
                ph[v] += TAU * f * detune[v] / SR;
                for (int h = 0; h < harm.Length; h++) s += harm[h] * Mathf.Sin(ph[v] * (h + 1));
            }
            lp += (R() - lp) * 0.1f;
            float env = Mathf.Min(1f, t / 0.2f) * Mathf.Exp(-t * 1.3f);
            d[i] = (s * 0.15f + lp * 1.5f) * env;
        }
        return Clip("Aww", d, 0.6f);
    }

    AudioClip BuildAmbience()
    {
        var d = Buf(6.4f);
        float brown = 0, lp = 0, a1 = 0, a2 = 0;
        for (int i = 0; i < d.Length; i++)
        {
            float t = i / (float)SR, n = R();
            brown = (brown + 0.02f * n) / 1.02f;
            lp += (brown - lp) * 0.02f;
            a1 += (n - a1) * 0.08f; a2 += (a1 - a2) * 0.08f;
            float murmur = (a1 - a2) * (0.6f + 0.4f * Mathf.Sin(TAU * 0.4f * t) * Mathf.Sin(TAU * 0.13f * t));
            d[i] = lp * 8f + murmur * 0.5f;
        }
        return Clip("Ambience", MakeLoop(d, 0.4f), 0.5f);
    }
}
