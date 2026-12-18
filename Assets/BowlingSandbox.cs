using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Unity.Cinemachine;

/// <summary>
/// STRIKE NIGHT - a self-building neon bowling game (Unity 6 / URP / Cinemachine 3.x).
/// Drop this one component on an empty GameObject: lane, pins, ball, lights, post-processing,
/// cameras, synthesized audio (BowlingAudio) and the UI (BowlingUI) are all built in Awake.
///
/// Features: local multiplayer (1-4 players, turn based), regulation lathe-turned pins,
/// state-driven Cinemachine cameras (orbital follow + hard look at), slow-motion impact cam,
/// IK + avatar-mask rig (hidden bowler, toggle Show Bowler), modulo-driven cycles.
///
/// Controls:  A/D move ball | Q/E aim | Z/X spin (hook) | hold SPACE to charge, release to roll
///            C cycle camera | R restart | ESC menu
/// </summary>
public class BowlingSandbox : MonoBehaviour
{
    [Header("Lane")]
    public float laneLength = 18f;
    public float laneWidth = 1.06f;

    [Header("Ball")]
    public float minPower = 7f;
    public float maxPower = 17f;
    public float chargeCycleSeconds = 1.1f;
    public float maxAimAngle = 6f;
    public float aimSpeed = 6f;
    public float moveSpeed = 0.8f;
    public float hookForce = 2.2f;

    [Header("Pins")]
    public float pinSpacing = 0.305f;
    public float fallenTiltAngle = 30f;

    [Header("Flow")]
    public float maxRollSeconds = 7f;
    public float settleSeconds = 2.2f;

    [Header("Player")]
    [Tooltip("Show the bowler character. Off = ball only (the hidden rig still drives the state-driven camera).")]
    public bool showBowler = false;

    [Header("Camera")]
    [Tooltip("Aim and charge from the player's own eyes (first person). Only used when the bowler is shown.")]
    public bool playerViewByDefault = false;
    public Vector3 playerEyeOffset = new Vector3(0f, 0.04f, 0.14f);
    public float playerViewFov = 62f;
    [Tooltip("How far ahead of the ball the chase camera looks (keeps the pins in frame).")]
    public float chaseLookAhead = 2.5f;
    [Tooltip("Slow-motion time scale when the ball reaches the pins.")]
    [Range(0.05f, 1f)] public float impactSlowMo = 0.3f;
    [Tooltip("Real-time seconds the cinematic impact camera holds before the pin orbit takes over.")]
    public float impactCamSeconds = 2.4f;

    [Header("Look & Feel")]
    public bool postProcessing = true;
    public bool realtimeReflections = true;

    public static string BowlingSceneName = "BowlingSandbox";

    // ------------------------------------------------------------------ runtime state
    enum Phase { Menu, Aiming, Charging, Rolling, Settling, GameOver }
    Phase phase = Phase.Menu;

    static bool KeyHeld(Key k)     { var kb = Keyboard.current; return kb != null && kb[k].isPressed; }
    static bool KeyPressed(Key k)  { var kb = Keyboard.current; return kb != null && kb[k].wasPressedThisFrame; }
    static bool KeyReleased(Key k) { var kb = Keyboard.current; return kb != null && kb[k].wasReleasedThisFrame; }

    class Pin
    {
        public GameObject go;
        public Rigidbody rb;
        public Vector3 startPos;
        public bool removed;
    }

    class Player
    {
        public string name;
        public Color color;
        public Material ballMat;
        public readonly List<int> rolls = new List<int>();
        public int streak;
    }

    public static readonly Color[] PlayerColors =
    {
        new Color(1f, 0.24f, 0.5f), new Color(0.18f, 0.89f, 0.92f), new Color(1f, 0.78f, 0.24f), new Color(0.55f, 1f, 0.35f)
    };
    static readonly Color[][] BallColors =
    {
        new[] { new Color(0.9f, 0.05f, 0.12f), new Color(0.1f, 0.55f, 0.98f) },  // red / blue
        new[] { new Color(0.05f, 0.7f, 0.35f), new Color(0.98f, 0.85f, 0.1f) },  // green / yellow
        new[] { new Color(0.45f, 0.1f, 0.85f), new Color(1f, 0.35f, 0.75f) },    // purple / pink
        new[] { new Color(1f, 0.45f, 0.05f), new Color(0.05f, 0.75f, 0.75f) }    // orange / teal
    };

    readonly List<Pin> pins = new List<Pin>();
    readonly List<Player> players = new List<Player>();
    Material[] ballMats;
    int current;

    Rigidbody ball;
    Renderer ballRenderer;
    TrailRenderer ballTrail;
    LineRenderer aimLine;
    Transform pinCenter, aimTarget;
    ParticleSystem confetti, sparks;
    BowlingAudio sfx;
    BowlingUI ui;
    CinemachineImpulseSource impulse;
    ReflectionProbe probe;
    ChromaticAberration chroma;

    int frame;              // 0..9 (shared by all players)
    int rollInFrame;        // 0, 1 (2 in the 10th frame)
    int standingBeforeRoll;
    float ballX, aimAngle, spin, power01, chargeStart, rollStart, inputBlockUntil;
    bool ballHitPins, ballInGutter, ballInPit;

    public int ScoreVersion { get; private set; }

    // online play (see BowlingNet): seatOwner[i] = network client that controls player i; null = local game
    BowlingNet net;
    ulong[] seatOwner;
    float netSendTimer, lastSnapTime, netBallSpeed;
    Vector3[] snapPos, capPos;
    Quaternion[] snapRot, capRot;
    bool haveSnap;
    public BowlingNet Net => net;
    public bool IsOnline => seatOwner != null && net != null && net.Online;
    bool IsLocalTurn => !IsOnline || current >= seatOwner.Length || seatOwner[current] == net.LocalId;
    public bool IsMyTurn => IsLocalTurn;

    CinemachineCamera camPlayer, camBowler, camBall, camImpact, camPinOrbit, camOverhead;
    CinemachineOrbitalFollow pinOrbitComponent, impactOrbit;
    Transform chaseLook;
    bool impacted;
    float impactRealTime;
    bool CinematicActive => impacted && Time.realtimeSinceStartup - impactRealTime < impactCamSeconds;
    CinemachineCamera[] cameras;
    CinemachineStateDrivenCamera stateCam;   // driven by the bowler's Animator states
    int cameraMode;          // 0 = auto, 1..n = forced camera
    int appliedCameraMode = -1;

    // Bowler (generic rig built from primitives, animated by BowlerAnimator.controller)
    Animator bowlerAnim;
    Transform bowlerRoot, hips, shoulderR, elbowR, handR, headT;
    string animState = "";
    float ikWeight = 1f;
    static readonly string[] animStates = { "Aiming", "Charging", "Rolling", "Impact", "Settling", "GameOver" };
    readonly List<string> cameraNames = new List<string> { "AUTO" };

    float BallRadius => 0.108f;
    float HeadPinZ => laneLength - 1.6f;
    float DeckStartZ => HeadPinZ - 0.5f;

    // ================================================================== API used by BowlingUI

    public int PlayerCount => players.Count;
    public int CurrentPlayer => current;
    public int CurrentFrame => Mathf.Min(frame, 9);
    public int RollInFrame => rollInFrame;
    public float Power01 => power01;
    public float AimAngle => aimAngle;
    public float MaxAim => maxAimAngle;
    public float Spin => spin;
    public bool InMenu => phase == Phase.Menu;
    public bool IsGameOver => phase == Phase.GameOver;
    public bool ShowAimHud => phase == Phase.Aiming || phase == Phase.Charging;
    public string CameraName => cameraNames[cameraMode];
    public string PlayerName(int i) => players[i].name;
    public Color PlayerColor(int i) => players[i].color;
    public string[] Marks(int i) => FrameMarks(players[i].rolls);
    public int[] Scores(int i) => FrameScores(players[i].rolls);
    public int Total(int i) => TotalScore(players[i].rolls);

    public List<int> Ranking()
    {
        var r = new List<int>();
        for (int i = 0; i < players.Count; i++) r.Add(i);
        r.Sort((a, b) => Total(b).CompareTo(Total(a)));
        return r;
    }

    public void StartGame(int count)
    {
        seatOwner = null;
        StartGameCore(count);
        AnnounceTurn();
    }

    void StartGameCore(int count)
    {
        StopAllCoroutines();
        RestoreTime();
        impacted = false;
        CreatePlayers(Mathf.Clamp(count, 1, 4));
        current = 0; frame = 0; rollInFrame = 0;
        Rerack();
        ResetBall();
        phase = Phase.Aiming;
        inputBlockUntil = Time.unscaledTime + 0.4f;
        ScoreVersion++;
        haveSnap = false;
    }

    void AnnounceTurn()
    {
        var np = players[current];
        string who = IsOnline ? (IsLocalTurn ? "YOUR TURN" : np.name) : (players.Count > 1 ? np.name : "");
        ui.Banner((who.Length > 0 ? who + "  ·  " : "") + "FRAME " + (frame + 1), np.color);
        sfx.Swoosh();
    }

    public void Restart()
    {
        if (IsOnline)
        {
            if (net.IsHost) net.HostStart();
            else ui.Popup("REMATCH?", "waiting for the host", BowlingUI.Cyan, false);
            return;
        }
        StartGame(players.Count);
    }

    public void BackToMenu()
    {
        if (net != null && net.Online) { net.Leave(""); return; }   // -> OnLeftOnline
        BackToMenuCore();
    }

    void BackToMenuCore()
    {
        seatOwner = null;
        StopAllCoroutines();
        RestoreTime();
        impacted = false;
        Rerack();
        ResetBall();
        phase = Phase.Menu;
        ScoreVersion++;
    }

    /// <summary>Called by a Main Menu button, if the project has one.</summary>
    public static void Launch()
    {
        Time.timeScale = 1f;
        if (Application.CanStreamedLevelBeLoaded(BowlingSceneName)) { SceneManager.LoadScene(BowlingSceneName); return; }
        new GameObject("BowlingSandbox").AddComponent<BowlingSandbox>();
    }

    // ================================================================== build

    void Awake()
    {
        RestoreTime();
        if (Application.isMobilePlatform) Application.targetFrameRate = 60;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;

        sfx = gameObject.AddComponent<BowlingAudio>();
        BuildEnvironment();
        BuildPins();
        BuildBall();
        BuildBowler();
        BuildCameras();
        BuildEffects();

        net = gameObject.AddComponent<BowlingNet>();
        net.Init(this);

        ui = gameObject.AddComponent<BowlingUI>();
        ui.Init(this, sfx);

        CreatePlayers(1);
        Rerack();
        ResetBall();
        phase = Phase.Menu;
    }

    void CreatePlayers(int count)
    {
        if (ballMats == null)
        {
            ballMats = new Material[BallColors.Length];
            for (int i = 0; i < ballMats.Length; i++)
                ballMats[i] = BowlingArt.Lit(Color.white, BowlingArt.BallTexture(BallColors[i][0], BallColors[i][1], i), 0.94f, 0.05f);
        }
        players.Clear();
        for (int i = 0; i < count; i++)
            players.Add(new Player
            {
                name = "PLAYER " + (i + 1),
                color = PlayerColors[i % PlayerColors.Length],
                ballMat = ballMats[i % ballMats.Length]      // MODULO: palette wraps
            });
        ApplyBallSkin();
    }

    void ApplyBallSkin()
    {
        if (players.Count == 0 || ballRenderer == null) return;
        var p = players[current];
        ballRenderer.sharedMaterial = p.ballMat;
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(p.color, 0f), new GradientColorKey(Color.white, 1f) },
                  new[] { new GradientAlphaKey(0.7f, 0f), new GradientAlphaKey(0f, 1f) });
        ballTrail.colorGradient = g;
    }

    GameObject Block(string name, PrimitiveType type, Vector3 pos, Vector3 scale, Material mat, bool keepCollider = true)
    {
        var go = GameObject.CreatePrimitive(type);
        go.name = name;
        go.transform.SetParent(transform, false);
        go.transform.localPosition = pos;
        go.transform.localScale = scale;
        go.GetComponent<Renderer>().sharedMaterial = mat;
        if (!keepCollider) DestroyImmediate(go.GetComponent<Collider>());
        return go;
    }

    GameObject Block(string name, PrimitiveType type, Vector3 pos, Vector3 scale, Color color, bool keepCollider = true) =>
        Block(name, type, pos, scale, BowlingArt.Lit(color, null, 0.4f), keepCollider);

    Light Spot(string name, Vector3 pos, Vector3 lookAt, float angle, float intensity, float range, Color c, bool shadows)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localPosition = pos;
        go.transform.LookAt(transform.TransformPoint(lookAt));
        var l = go.AddComponent<Light>();
        l.type = LightType.Spot;
        l.spotAngle = angle;
        l.innerSpotAngle = angle * 0.5f;
        l.intensity = intensity;
        l.range = range;
        l.color = c;
        l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
        return l;
    }

    void BuildEnvironment()
    {
        float L = laneLength, W = laneWidth;
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.17f, 0.15f, 0.22f);
        RenderSettings.fog = false;

        var lightGo = new GameObject("Sun");
        lightGo.transform.SetParent(transform, false);
        lightGo.transform.rotation = Quaternion.Euler(62f, -20f, 0f);
        var sun = lightGo.AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = 0.45f;
        sun.color = new Color(1f, 0.92f, 0.82f);
        sun.shadows = LightShadows.Soft;

        Spot("PinLight", new Vector3(0f, 2.6f, HeadPinZ - 0.9f), new Vector3(0f, 0f, HeadPinZ + 0.4f), 62f, 9f, 7f, new Color(1f, 0.97f, 0.9f), true);
        Spot("LaneLight", new Vector3(0f, 3.2f, L * 0.45f), new Vector3(0f, 0f, L * 0.5f), 95f, 4f, 7f, new Color(0.9f, 0.85f, 1f), false);
        Spot("ApproachLight", new Vector3(0f, 2.8f, -0.4f), new Vector3(0f, 0f, 1.2f), 90f, 4f, 6f, new Color(1f, 0.9f, 0.85f), false);

        var slick = new PhysicsMaterial("LaneOil")
        {
            dynamicFriction = 0.04f, staticFriction = 0.04f, frictionCombine = PhysicsMaterialCombine.Minimum
        };

        // floor
        Block("Floor", PrimitiveType.Cube, new Vector3(0f, -0.35f, L * 0.5f), new Vector3(12f, 0.1f, L + 10f), new Color(0.04f, 0.035f, 0.05f));

        // maple lane (oiled part) + pin deck (dry, normal friction so pins don't skate)
        var wood = BowlingArt.WoodTexture(3, Color.white);
        float boardsTiling = 39f / 8f;
        var lane = Block("Lane", PrimitiveType.Cube, new Vector3(0f, -0.05f, DeckStartZ * 0.5f), new Vector3(W, 0.1f, DeckStartZ),
            BowlingArt.Lit(Color.white, wood, 0.86f, 0f, new Vector2(boardsTiling, DeckStartZ / 3f)));
        lane.GetComponent<Collider>().material = slick;
        float deckLen = L - DeckStartZ;
        Block("PinDeck", PrimitiveType.Cube, new Vector3(0f, -0.05f, DeckStartZ + deckLen * 0.5f), new Vector3(W, 0.1f, deckLen),
            BowlingArt.Lit(new Color(0.95f, 0.92f, 0.88f), wood, 0.7f, 0f, new Vector2(boardsTiling, deckLen / 3f)));
        Block("Approach", PrimitiveType.Cube, new Vector3(0f, -0.05f, -1.4f), new Vector3(W + 0.6f, 0.1f, 2.8f),
            BowlingArt.Lit(new Color(0.65f, 0.55f, 0.5f), wood, 0.6f, 0f, new Vector2(6f, 1f)));

        // gutters, capping walls, kickbacks
        var gutterMat = BowlingArt.Lit(new Color(0.12f, 0.12f, 0.14f), null, 0.75f, 0.8f);
        float gx = W * 0.5f + 0.12f;
        Block("Gutter_L", PrimitiveType.Cube, new Vector3(-gx, -0.15f, L * 0.5f), new Vector3(0.24f, 0.1f, L), gutterMat);
        Block("Gutter_R", PrimitiveType.Cube, new Vector3(gx, -0.15f, L * 0.5f), new Vector3(0.24f, 0.1f, L), gutterMat);
        var wallMat = BowlingArt.Lit(new Color(0.07f, 0.06f, 0.1f), null, 0.8f);
        float wx = W * 0.5f + 0.3f;
        Block("Wall_L", PrimitiveType.Cube, new Vector3(-wx, 0.15f, L * 0.5f), new Vector3(0.1f, 0.7f, L), wallMat);
        Block("Wall_R", PrimitiveType.Cube, new Vector3(wx, 0.15f, L * 0.5f), new Vector3(0.1f, 0.7f, L), wallMat);
        Block("BackWall", PrimitiveType.Cube, new Vector3(0f, 0.5f, L + 0.9f), new Vector3(wx * 2f + 0.1f, 1.4f, 0.2f), new Color(0.01f, 0.01f, 0.015f));
        Block("Pit", PrimitiveType.Cube, new Vector3(0f, -0.3f, L + 0.4f), new Vector3(wx * 2f, 0.1f, 1f), new Color(0.02f, 0.02f, 0.02f));

        // neon trims + masking unit above the pins
        Block("Neon_L", PrimitiveType.Cube, new Vector3(-wx, 0.51f, L * 0.5f), new Vector3(0.035f, 0.02f, L), BowlingArt.Emissive(BowlingUI.Pink, 5f), false);
        Block("Neon_R", PrimitiveType.Cube, new Vector3(wx, 0.51f, L * 0.5f), new Vector3(0.035f, 0.02f, L), BowlingArt.Emissive(BowlingUI.Cyan, 5f), false);
        Block("Masking", PrimitiveType.Cube, new Vector3(0f, 1.25f, L + 0.55f), new Vector3(wx * 2f + 0.1f, 0.7f, 0.08f), new Color(0.03f, 0.02f, 0.05f), false);
        Block("MaskingNeon", PrimitiveType.Cube, new Vector3(0f, 0.9f, L + 0.5f), new Vector3(wx * 2f, 0.03f, 0.02f), BowlingArt.Emissive(BowlingUI.Gold, 5f), false);
        Block("MaskingNeon2", PrimitiveType.Cube, new Vector3(0f, 1.6f, L + 0.5f), new Vector3(wx * 2f, 0.03f, 0.02f), BowlingArt.Emissive(BowlingUI.Pink, 5f), false);

        // foul line, target arrows (MODULO: alternate neon colours) and approach dots
        Block("FoulLine", PrimitiveType.Cube, new Vector3(0f, 0.001f, 1.2f), new Vector3(W, 0.004f, 0.02f), BowlingArt.Emissive(new Color(1f, 0.15f, 0.2f), 2f), false);
        var arrowMat = BowlingArt.Lit(new Color(0.22f, 0.07f, 0.04f), null, 0.85f);
        for (int i = 0; i < 7; i++)
        {
            float x = (i - 3) * (W / 8f);
            var a = Block("Arrow_" + i, PrimitiveType.Cube, new Vector3(x, 0.001f, 4.5f + Mathf.Abs(i - 3) * 0.3f), new Vector3(0.03f, 0.003f, 0.22f), arrowMat, false);
            a.transform.localRotation = Quaternion.Euler(0f, 45f, 0f);
            a.transform.localScale = new Vector3(0.05f, 0.003f, 0.05f);
        }
        for (int i = 0; i < 5; i++)
            Block("Dot_" + i, PrimitiveType.Cylinder, new Vector3((i - 2) * 0.2f, 0.001f, 2.4f), new Vector3(0.025f, 0.001f, 0.025f), arrowMat, false);

        pinCenter = new GameObject("PinDeckCenter").transform;
        pinCenter.SetParent(transform, false);
        pinCenter.localPosition = new Vector3(0f, 0.2f, HeadPinZ + pinSpacing * 1.3f);

        aimTarget = new GameObject("AimTarget").transform;
        aimTarget.SetParent(transform, false);

        if (realtimeReflections)
        {
            var pg = new GameObject("LaneReflections");
            pg.transform.SetParent(transform, false);
            pg.transform.localPosition = new Vector3(0f, 0.5f, L * 0.75f);
            probe = pg.AddComponent<ReflectionProbe>();
            probe.mode = ReflectionProbeMode.Realtime;
            probe.refreshMode = ReflectionProbeRefreshMode.ViaScripting;
            probe.timeSlicingMode = ReflectionProbeTimeSlicingMode.IndividualFaces;
            probe.resolution = 128;
            probe.boxProjection = true;
            probe.size = new Vector3(3f, 3f, L * 0.6f);
            probe.clearFlags = ReflectionProbeClearFlags.SolidColor;
            probe.backgroundColor = Color.black;
            probe.nearClipPlane = 0.05f;
            probe.RenderProbe();
        }
    }

    void BuildPins()
    {
        var pinMesh = BowlingArt.PinMesh();
        var colMesh = BowlingArt.PinColliderMesh();
        var pinMat = BowlingArt.Lit(Color.white, BowlingArt.PinTexture(), 0.9f);
        var phys = new PhysicsMaterial("Pin")
        {
            dynamicFriction = 0.3f, staticFriction = 0.4f, bounciness = 0.35f, bounceCombine = PhysicsMaterialCombine.Average
        };

        // 4 rows: 1, 2, 3, 4 pins (triangle). Row r has r+1 pins.
        int index = 0;
        for (int row = 0; row < 4; row++)
            for (int col = 0; col <= row; col++)
            {
                float x = (col - row * 0.5f) * pinSpacing;
                float z = HeadPinZ + row * pinSpacing * 0.866f;
                var pos = new Vector3(x, 0.001f, z);

                var go = new GameObject("Pin_" + (index + 1));
                go.transform.SetParent(transform, false);
                go.transform.localPosition = pos;
                go.AddComponent<MeshFilter>().sharedMesh = pinMesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = pinMat;
                var mc = go.AddComponent<MeshCollider>();
                mc.sharedMesh = colMesh;
                mc.convex = true;
                mc.sharedMaterial = phys;

                var rb = go.AddComponent<Rigidbody>();
                rb.mass = 1.55f;
                rb.centerOfMass = new Vector3(0f, 0.13f, 0f);
                rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
                rb.interpolation = RigidbodyInterpolation.Interpolate;

                go.AddComponent<BowlingCollisionRelay>().game = this;
                pins.Add(new Pin { go = go, rb = rb, startPos = pos });
                index++;
            }
    }

    void BuildBall()
    {
        var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        go.name = "Ball";
        go.transform.SetParent(transform, false);
        go.transform.localScale = Vector3.one * (BallRadius * 2f);
        ballRenderer = go.GetComponent<Renderer>();
        go.GetComponent<Collider>().sharedMaterial = new PhysicsMaterial("Ball")
        {
            dynamicFriction = 0.06f, staticFriction = 0.06f, bounciness = 0.02f, frictionCombine = PhysicsMaterialCombine.Minimum
        };

        ball = go.AddComponent<Rigidbody>();
        ball.mass = 6.5f;
        ball.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        ball.interpolation = RigidbodyInterpolation.Interpolate;
        ball.angularDamping = 0.2f;
        ball.maxAngularVelocity = 200f;

        // finger holes - they also make the spin readable
        var holeMat = BowlingArt.Lit(new Color(0.02f, 0.02f, 0.02f), null, 0.5f);
        Vector3[] holes = { new Vector3(0f, 0.93f, 0.36f), new Vector3(-0.17f, 0.97f, 0.12f), new Vector3(0.17f, 0.97f, 0.12f) };
        foreach (var h in holes)
        {
            Vector3 d = h.normalized;
            var hole = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            hole.name = "FingerHole";
            DestroyImmediate(hole.GetComponent<Collider>());
            hole.transform.SetParent(go.transform, false);
            hole.transform.localPosition = d * 0.47f;
            hole.transform.localRotation = Quaternion.FromToRotation(Vector3.up, d);
            hole.transform.localScale = new Vector3(0.12f, 0.05f, 0.12f);
            hole.GetComponent<Renderer>().sharedMaterial = holeMat;
        }

        ballTrail = go.AddComponent<TrailRenderer>();
        ballTrail.time = 0.3f;
        ballTrail.minVertexDistance = 0.05f;
        ballTrail.widthCurve = new AnimationCurve(new Keyframe(0f, 0.2f), new Keyframe(1f, 0f));
        ballTrail.material = BowlingArt.Sprite();
        ballTrail.shadowCastingMode = ShadowCastingMode.Off;
        ballTrail.emitting = false;

        var lg = new GameObject("AimGuide");
        lg.transform.SetParent(transform, false);
        aimLine = lg.AddComponent<LineRenderer>();
        aimLine.positionCount = 40;
        aimLine.useWorldSpace = true;
        aimLine.widthMultiplier = 0.03f;
        aimLine.material = BowlingArt.Sprite();
        aimLine.shadowCastingMode = ShadowCastingMode.Off;
        aimLine.numCapVertices = 4;
    }

    void BuildEffects()
    {
        confetti = MakeParticles("Confetti", 0.025f, 0.05f, 1.5f, 2.6f, 2.5f, 5.5f, 0.55f, 35f);
        confetti.transform.localPosition = new Vector3(0f, 0.3f, HeadPinZ + 0.4f);
        var cm = confetti.main;
        var g = new Gradient();
        g.SetKeys(new[]
        {
            new GradientColorKey(BowlingUI.Pink, 0f), new GradientColorKey(BowlingUI.Cyan, 0.33f),
            new GradientColorKey(BowlingUI.Gold, 0.66f), new GradientColorKey(Color.white, 1f)
        }, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
        cm.startColor = new ParticleSystem.MinMaxGradient(g) { mode = ParticleSystemGradientMode.RandomColor };
        var rot = confetti.rotationOverLifetime;
        rot.enabled = true;
        rot.z = new ParticleSystem.MinMaxCurve(-8f, 8f);

        sparks = MakeParticles("Sparks", 0.01f, 0.025f, 0.2f, 0.45f, 1f, 3.5f, 0.3f, 80f);
        var sm = sparks.main;
        sm.startColor = new ParticleSystem.MinMaxGradient(Color.white, new Color(1f, 0.85f, 0.5f));

        impulse = gameObject.AddComponent<CinemachineImpulseSource>();
    }

    ParticleSystem MakeParticles(string name, float sizeMin, float sizeMax, float lifeMin, float lifeMax,
                                 float speedMin, float speedMax, float gravity, float coneAngle)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.localRotation = Quaternion.Euler(-90f, 0f, 0f);
        var ps = go.AddComponent<ParticleSystem>();
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        var main = ps.main;
        main.loop = false;
        main.playOnAwake = false;
        main.startLifetime = new ParticleSystem.MinMaxCurve(lifeMin, lifeMax);
        main.startSpeed = new ParticleSystem.MinMaxCurve(speedMin, speedMax);
        main.startSize = new ParticleSystem.MinMaxCurve(sizeMin, sizeMax);
        main.gravityModifier = gravity;
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 600;
        var em = ps.emission; em.enabled = false;
        var shape = ps.shape; shape.shapeType = ParticleSystemShapeType.Cone; shape.angle = coneAngle; shape.radius = 0.2f;
        var r = go.GetComponent<ParticleSystemRenderer>();
        r.material = BowlingArt.Sprite();
        r.shadowCastingMode = ShadowCastingMode.Off;
        return ps;
    }

    // ================================================================== bowler (Animator + Avatar Mask + IK)

    Transform Part(string name, Transform parent, Vector3 localPos)
    {
        var t = new GameObject(name).transform;
        t.SetParent(parent, false);
        t.localPosition = localPos;
        return t;
    }

    void Visual(Transform parent, PrimitiveType type, Vector3 pos, Vector3 scale, Color c)
    {
        var v = Block(parent.name + "_Mesh", type, Vector3.zero, scale, c, false);
        v.transform.SetParent(parent, false);
        v.transform.localPosition = pos;
    }

    void BuildBowler()
    {
        Color shirt = new Color(0.8f, 0.35f, 0.1f), skin = new Color(0.95f, 0.78f, 0.62f), pants = new Color(0.15f, 0.15f, 0.25f);

        bowlerRoot = Part("Bowler", transform, Vector3.zero);
        Visual(Part("LegL", bowlerRoot, new Vector3(-0.1f, 0.45f, 0f)), PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.12f, 0.45f, 0.12f), pants);
        Visual(Part("LegR", bowlerRoot, new Vector3(0.1f, 0.45f, 0f)), PrimitiveType.Cylinder, Vector3.zero, new Vector3(0.12f, 0.45f, 0.12f), pants);

        hips = Part("Hips", bowlerRoot, new Vector3(0f, 0.9f, 0f));
        Visual(hips, PrimitiveType.Cube, new Vector3(0f, 0.28f, 0f), new Vector3(0.38f, 0.55f, 0.22f), shirt);
        headT = Part("Head", hips, new Vector3(0f, 0.7f, 0f));
        Visual(headT, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.22f, skin);
        Visual(headT, PrimitiveType.Cube, new Vector3(0f, 0.02f, 0.1f), new Vector3(0.14f, 0.04f, 0.04f), Color.black);

        var shoulderL = Part("ShoulderL", hips, new Vector3(-0.24f, 0.5f, 0f));
        Visual(shoulderL, PrimitiveType.Cylinder, new Vector3(0f, -0.35f, 0f), new Vector3(0.09f, 0.35f, 0.09f), shirt);

        shoulderR = Part("ShoulderR", hips, new Vector3(0.24f, 0.5f, 0f));
        Visual(shoulderR, PrimitiveType.Cylinder, new Vector3(0f, -0.19f, 0f), new Vector3(0.09f, 0.19f, 0.09f), shirt);
        elbowR = Part("ElbowR", shoulderR, new Vector3(0f, -0.38f, 0f));
        Visual(elbowR, PrimitiveType.Cylinder, new Vector3(0f, -0.18f, 0f), new Vector3(0.08f, 0.18f, 0.08f), skin);
        handR = Part("HandR", elbowR, new Vector3(0f, -0.36f, 0f));
        Visual(handR, PrimitiveType.Sphere, Vector3.zero, Vector3.one * 0.08f, skin);

        var controller = Resources.Load<RuntimeAnimatorController>("BowlerAnimator");
        bowlerAnim = bowlerRoot.gameObject.AddComponent<Animator>();
        bowlerAnim.runtimeAnimatorController = controller;
        // must keep evaluating even when the bowler is hidden - its states drive the state-driven camera
        bowlerAnim.cullingMode = AnimatorCullingMode.AlwaysAnimate;
        if (controller == null)
            Debug.LogWarning("[Bowling] Resources/BowlerAnimator.controller not found - use Tools > Bowling > Rebuild Animator Assets.");

        if (!showBowler)
            foreach (var r in bowlerRoot.GetComponentsInChildren<Renderer>()) r.enabled = false;
    }

    string CurrentAnimState()
    {
        if (CinematicActive && (phase == Phase.Rolling || phase == Phase.Settling)) return "Impact";
        switch (phase)
        {
            case Phase.Aiming: return "Aiming";
            case Phase.Charging: return "Charging";
            case Phase.Rolling: return "Rolling";
            case Phase.Menu:
            case Phase.Settling: return "Settling";   // menu shows the slow pin orbit
            default: return "GameOver";
        }
    }

    void UpdateBowler()
    {
        if (phase == Phase.Aiming || phase == Phase.Charging)
            bowlerRoot.localPosition = new Vector3(ballX - 0.3f, 0f, 0.15f);
        bowlerRoot.localRotation = Quaternion.Euler(0f, aimAngle, 0f);

        string wanted = CurrentAnimState();
        if (bowlerAnim.runtimeAnimatorController != null && animState != wanted)
        {
            animState = wanted;
            bowlerAnim.CrossFadeInFixedTime(wanted, 0.15f, 0);
            // Avatar-masked right-arm layer: backswing only while charging
            bowlerAnim.SetLayerWeight(1, phase == Phase.Charging ? 1f : 0f);
        }

        float targetW = phase == Phase.Aiming ? 1f : 0f;
        ikWeight = Mathf.MoveTowards(ikWeight, targetW, Time.deltaTime * 4f);
    }

    void LateUpdate()
    {
        if (chaseLook != null && ball != null)
        {
            Vector3 v = ball.linearVelocity; v.y = 0f;
            Vector3 fwd = (!ball.isKinematic && v.sqrMagnitude > 0.5f) ? v.normalized : transform.forward;
            chaseLook.position = ball.position + fwd * chaseLookAhead + Vector3.up * 0.05f;
        }

        if (bowlerRoot == null || !showBowler) return;

        // INVERSE KINEMATICS (analytic two-bone): right arm reaches for the ball, after the Animator pose
        if (phase == Phase.Charging)
            ball.transform.position = handR.position + Vector3.down * BallRadius;

        if (ikWeight > 0.001f)
        {
            Vector3 target = ball.transform.position + Vector3.up * BallRadius * 0.6f;
            Vector3 pole = shoulderR.position + bowlerRoot.forward * -0.5f + bowlerRoot.right * 0.4f;
            SolveTwoBoneIK(shoulderR, elbowR, handR, target, pole, ikWeight);
        }

        Vector3 look = ball.transform.position - headT.position;
        if (look.sqrMagnitude > 0.0001f)
            headT.rotation = Quaternion.Slerp(headT.parent.rotation, Quaternion.LookRotation(look, Vector3.up), 0.8f);
    }

    static void SolveTwoBoneIK(Transform a, Transform b, Transform c, Vector3 target, Vector3 pole, float weight)
    {
        float lenAB = Vector3.Distance(a.position, b.position);
        float lenBC = Vector3.Distance(b.position, c.position);
        Vector3 toT = target - a.position;
        float d = Mathf.Clamp(toT.magnitude, 0.01f, lenAB + lenBC - 0.001f);
        Vector3 dir = toT.normalized;

        float cosA = Mathf.Clamp((lenAB * lenAB + d * d - lenBC * lenBC) / (2f * lenAB * d), -1f, 1f);
        float angA = Mathf.Acos(cosA) * Mathf.Rad2Deg;
        Vector3 axis = Vector3.Cross(dir, pole - a.position);
        if (axis.sqrMagnitude < 1e-6f) axis = Vector3.Cross(dir, Vector3.up);
        Vector3 elbowPos = a.position + Quaternion.AngleAxis(angA, axis.normalized) * dir * lenAB;

        Quaternion aRot = Quaternion.FromToRotation(b.position - a.position, elbowPos - a.position) * a.rotation;
        a.rotation = Quaternion.Slerp(a.rotation, aRot, weight);
        Quaternion bRot = Quaternion.FromToRotation(c.position - b.position, a.position + dir * d - b.position) * b.rotation;
        b.rotation = Quaternion.Slerp(b.rotation, bRot, weight);
    }

    // ================================================================== Cinemachine 3.x

    CinemachineCamera CreateFollowCam(string camName, Transform follow, Transform lookAt, Vector3 offset, float damping, float fov)
    {
        var go = new GameObject(camName);
        go.transform.SetParent(transform, false);
        var cm = go.AddComponent<CinemachineCamera>();
        cm.Target.TrackingTarget = follow;
        cm.Target.LookAtTarget = lookAt;
        cm.Target.CustomLookAtTarget = (lookAt != null);
        cm.Lens.FieldOfView = fov;

        var body = go.AddComponent<CinemachineFollow>();
        body.FollowOffset = offset;
        body.TrackerSettings.BindingMode = Unity.Cinemachine.TargetTracking.BindingMode.WorldSpace;
        body.TrackerSettings.PositionDamping = Vector3.one * damping;

        go.AddComponent<CinemachineHardLookAt>();
        go.AddComponent<CinemachineImpulseListener>();
        return cm;
    }

    CinemachineCamera CreateOrbitalCam(string camName, Transform follow, Transform lookAt, Vector3 offset, float fov, out CinemachineOrbitalFollow orbital)
    {
        var go = new GameObject(camName);
        go.transform.SetParent(transform, false);
        var cm = go.AddComponent<CinemachineCamera>();
        cm.Target.TrackingTarget = follow;
        cm.Target.LookAtTarget = lookAt;
        cm.Target.CustomLookAtTarget = (lookAt != null);
        cm.Lens.FieldOfView = fov;

        orbital = go.AddComponent<CinemachineOrbitalFollow>();
        orbital.TargetOffset = Vector3.zero;
        orbital.Radius = Mathf.Abs(offset.z);
        orbital.VerticalAxis.Value = 25f;
        orbital.HorizontalAxis.Wrap = true;

        go.AddComponent<CinemachineHardLookAt>();
        go.AddComponent<CinemachineImpulseListener>();
        return cm;
    }

    void BuildCameras()
    {
        Camera cam = Camera.main;
        GameObject camGo;
        if (cam != null) camGo = cam.gameObject;
        else
        {
            camGo = new GameObject("SandboxCamera");
            camGo.tag = "MainCamera";
            camGo.transform.SetParent(transform, false);
            cam = camGo.AddComponent<Camera>();
            camGo.AddComponent<AudioListener>();
        }
        cam.clearFlags = CameraClearFlags.SolidColor;
        cam.backgroundColor = new Color(0.01f, 0.008f, 0.02f);
        cam.nearClipPlane = 0.05f;
        cam.allowHDR = true;

        var camData = cam.GetUniversalAdditionalCameraData();
        camData.renderPostProcessing = postProcessing;
        camData.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        if (postProcessing) BuildPostFX();

        var brain = camGo.GetComponent<CinemachineBrain>();
        if (brain == null) brain = camGo.AddComponent<CinemachineBrain>();
        brain.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, 0.9f);

        chaseLook = new GameObject("ChaseLook").transform;
        chaseLook.SetParent(transform, false);

        if (showBowler)
            camPlayer = CreateFollowCam("CM_PlayerView", headT, aimTarget, playerEyeOffset, 0.05f, playerViewFov);
        Vector3 aimOffset = showBowler ? new Vector3(0.6f, 1.0f, -2.4f) : new Vector3(0f, 0.45f, -1.3f);
        camBowler = CreateFollowCam("CM_BehindBall", ball.transform, aimTarget, aimOffset, 0.1f, 55f);
        camBall = CreateFollowCam("CM_BallChase", ball.transform, chaseLook, new Vector3(0f, 0.28f, -0.9f), 0.04f, 60f);
        camImpact = CreateOrbitalCam("CM_ImpactCinematic", pinCenter, pinCenter, new Vector3(0f, 0f, -1.2f), 50f, out impactOrbit);
        impactOrbit.VerticalAxis.Value = 6f;
        camPinOrbit = CreateOrbitalCam("CM_PinOrbit", pinCenter, pinCenter, new Vector3(0f, 1.1f, -2.4f), 50f, out pinOrbitComponent);

        var overheadAnchor = new GameObject("OverheadAnchor").transform;
        overheadAnchor.SetParent(transform, false);
        overheadAnchor.localPosition = new Vector3(0f, 0f, laneLength * 0.5f);
        camOverhead = CreateFollowCam("CM_Overhead", overheadAnchor, ball.transform, new Vector3(0f, 7.5f, -6f), 1f, 55f);

        var camList = new List<CinemachineCamera>();
        if (camPlayer != null) { camList.Add(camPlayer); cameraNames.Add("PLAYER VIEW"); }
        camList.Add(camBowler);   cameraNames.Add("BEHIND BALL");
        camList.Add(camBall);     cameraNames.Add("BALL CHASE");
        camList.Add(camImpact);   cameraNames.Add("IMPACT");
        camList.Add(camPinOrbit); cameraNames.Add("PIN ORBIT");
        camList.Add(camOverhead); cameraNames.Add("OVERHEAD");
        cameras = camList.ToArray();

        // STATE-DRIVEN CAMERA: the bowler's Animator state picks the live child camera
        if (bowlerAnim.runtimeAnimatorController != null)
        {
            var sdcGo = new GameObject("CM_StateDriven");
            sdcGo.transform.SetParent(transform, false);
            sdcGo.SetActive(false);
            stateCam = sdcGo.AddComponent<CinemachineStateDrivenCamera>();
            stateCam.AnimatedTarget = bowlerAnim;
            stateCam.LayerIndex = 0;
            stateCam.DefaultBlend = new CinemachineBlendDefinition(CinemachineBlendDefinition.Styles.EaseInOut, 0.6f);
            foreach (var c in cameras) c.transform.SetParent(sdcGo.transform, false);
            sdcGo.SetActive(true);
        }
    }

    void BuildPostFX()
    {
        var vgo = new GameObject("PostFX");
        vgo.transform.SetParent(transform, false);
        var vol = vgo.AddComponent<Volume>();
        vol.isGlobal = true;
        vol.priority = 10f;
        var prof = ScriptableObject.CreateInstance<VolumeProfile>();

        var bloom = prof.Add<Bloom>(true);
        bloom.intensity.Override(1.1f);
        bloom.threshold.Override(0.9f);
        bloom.scatter.Override(0.7f);
        var tone = prof.Add<Tonemapping>(true);
        tone.mode.Override(TonemappingMode.ACES);
        var ca = prof.Add<ColorAdjustments>(true);
        ca.postExposure.Override(0.35f);
        ca.contrast.Override(14f);
        ca.saturation.Override(14f);
        var vig = prof.Add<Vignette>(true);
        vig.intensity.Override(0.33f);
        vig.smoothness.Override(0.45f);
        var mb = prof.Add<MotionBlur>(true);
        mb.active = !Application.isMobilePlatform;   // save GPU on phones
        mb.intensity.Override(0.2f);
        mb.quality.Override(MotionBlurQuality.Low);
        chroma = prof.Add<ChromaticAberration>(true);
        chroma.intensity.Override(0f);

        vol.sharedProfile = prof;
    }

    void ApplyStateCamInstructions()
    {
        var aimCam = (camPlayer != null && playerViewByDefault) ? camPlayer : camBowler;
        // Aiming, Charging, Rolling, Impact, Settling, GameOver
        CinemachineCamera[] perState = { aimCam, aimCam, camBall, camImpact, camPinOrbit, camOverhead };
        var list = new CinemachineStateDrivenCamera.Instruction[animStates.Length];
        for (int i = 0; i < animStates.Length; i++)
            list[i] = new CinemachineStateDrivenCamera.Instruction
            {
                FullHash = Animator.StringToHash("Base Layer." + animStates[i]),
                Camera = cameraMode > 0 ? cameras[cameraMode - 1] : perState[i],
                ActivateAfter = 0f,
                MinDuration = 0f
            };
        stateCam.Instructions = list;
        stateCam.PreviousStateIsValid = false;   // forces Cinemachine to rebuild its state->camera lookup
    }

    // ================================================================== game flow

    void Rerack()
    {
        foreach (var p in pins)
        {
            p.removed = false;
            p.go.SetActive(true);
            p.rb.isKinematic = true;
            p.go.transform.SetLocalPositionAndRotation(p.startPos, Quaternion.identity);
            p.rb.isKinematic = false;
            p.rb.linearVelocity = Vector3.zero;
            p.rb.angularVelocity = Vector3.zero;
            p.rb.Sleep();
        }
    }

    void ResetBall()
    {
        ballX = 0f; aimAngle = 0f; spin = 0f; power01 = 0f;
        RestoreTime();
        ball.isKinematic = true;
        if (ballTrail != null) { ballTrail.emitting = false; ballTrail.Clear(); }
        PlaceBall();
    }

    void PlaceBall()
    {
        Vector3 lanePos = new Vector3(ballX, BallRadius, 0.6f);
        ball.transform.localPosition = showBowler ? new Vector3(ballX, 0.8f, 0.45f) : lanePos;
        ball.transform.localRotation = Quaternion.identity;
        Vector3 dir = Quaternion.Euler(0f, aimAngle, 0f) * Vector3.forward;
        aimTarget.localPosition = lanePos + dir * (HeadPinZ - 0.6f) + Vector3.up * 0.2f;
    }

    void Update()
    {
        if (phase != Phase.Menu)
        {
            if (KeyPressed(Key.Escape)) { BackToMenu(); return; }
            if (KeyPressed(Key.R) && !IsOnline) { Restart(); return; }
            // MODULO camera cycle: AUTO -> ... -> OVERHEAD -> AUTO
            if (KeyPressed(Key.C) || TouchInput.ConsumeCam()) { cameraMode = (cameraMode + 1) % (cameras.Length + 1); sfx.Click(); }
        }

        // pin orbit spins forever (slower behind the menu) - MODULO keeps the angle in 0..360
        if (pinOrbitComponent != null)
            pinOrbitComponent.HorizontalAxis.Value = (pinOrbitComponent.HorizontalAxis.Value + (phase == Phase.Menu ? 10f : 30f) * Time.deltaTime) % 360f;

        // cinematic impact sweep (real time, unaffected by slow-mo) + chromatic punch
        float impactK = impacted ? Mathf.Clamp01((Time.realtimeSinceStartup - impactRealTime) / impactCamSeconds) : 1f;
        if (impacted && impactOrbit != null)
        {
            float e = impactK * impactK * (3f - 2f * impactK);
            impactOrbit.HorizontalAxis.Value = Mathf.Lerp(-40f, 12f, e);
            impactOrbit.VerticalAxis.Value = Mathf.Lerp(6f, 18f, e);
            camImpact.Lens.FieldOfView = Mathf.Lerp(52f, 38f, e);
        }
        if (chroma != null) chroma.intensity.value = CinematicActive ? Mathf.Lerp(0.8f, 0f, impactK) : 0f;

        switch (phase)
        {
            case Phase.Aiming: if (IsLocalTurn) UpdateAiming(); break;
            case Phase.Charging: if (IsLocalTurn) UpdateCharging(); break;
            case Phase.Rolling: UpdateRolling(); break;
        }

        UpdateNetwork();
        UpdateAimGuide();
        UpdateAudio();
        UpdateBowler();
        UpdateCameraPriorities();
        if (probe != null && Time.frameCount % (Application.isMobilePlatform ? 30 : Application.platform == RuntimePlatform.WebGLPlayer ? 10 : 2) == 0) probe.RenderProbe();
    }

    void UpdateAiming()
    {
        if (Time.unscaledTime < inputBlockUntil) return;
        float half = laneWidth * 0.5f - BallRadius - 0.02f;
        float h = Mathf.Clamp((KeyHeld(Key.D) || KeyHeld(Key.RightArrow) ? 1f : 0f)
                - (KeyHeld(Key.A) || KeyHeld(Key.LeftArrow) ? 1f : 0f) + TouchInput.Move, -1f, 1f);
        ballX = Mathf.Clamp(ballX + h * moveSpeed * Time.deltaTime, -half, half);

        float a = Mathf.Clamp((KeyHeld(Key.E) ? 1f : 0f) - (KeyHeld(Key.Q) ? 1f : 0f) + TouchInput.Aim, -1f, 1f);
        aimAngle = Mathf.Clamp(aimAngle + a * aimSpeed * Time.deltaTime, -maxAimAngle, maxAimAngle);

        float s = Mathf.Clamp((KeyHeld(Key.X) ? 1f : 0f) - (KeyHeld(Key.Z) ? 1f : 0f) + TouchInput.Spin, -1f, 1f);
        spin = Mathf.Clamp(spin + s * Time.deltaTime, -1f, 1f);

        PlaceBall();

        if (KeyPressed(Key.Space) || TouchInput.ConsumeThrowDown())
        {
            chargeStart = Time.time;
            phase = Phase.Charging;
        }
        else TouchInput.ConsumeThrowUp();   // drop a stale release
    }

    void UpdateCharging()
    {
        // MODULO ping-pong: t runs 0 -> 2 and wraps; 0..1 = rising, 1..2 = falling
        float t = ((Time.time - chargeStart) / chargeCycleSeconds) % 2f;
        power01 = t <= 1f ? t : 2f - t;

        if (KeyReleased(Key.Space) || TouchInput.ConsumeThrowUp())
            Roll();
    }

    void Roll()
    {
        standingBeforeRoll = CountStanding();
        float speed = Mathf.Lerp(minPower, maxPower, power01);
        Vector3 dir = transform.TransformDirection(Quaternion.Euler(0f, aimAngle, 0f) * Vector3.forward);

        ball.transform.localPosition = new Vector3(ballX, BallRadius, 0.6f);
        ball.isKinematic = false;
        ball.linearVelocity = dir * speed;
        ball.angularVelocity = transform.right * (speed / BallRadius) + Vector3.up * spin * 10f;
        rollStart = Time.time;
        impacted = false;
        ballHitPins = ballInGutter = ballInPit = false;
        ballTrail.Clear();
        ballTrail.emitting = true;
        sfx.Whoosh();
        phase = Phase.Rolling;
        if (IsOnline) net.SendRoll(ballX, aimAngle, spin, power01);
    }

    IEnumerator ImpactSlowMo()
    {
        impacted = true;
        impactRealTime = Time.realtimeSinceStartup;
        impactOrbit.HorizontalAxis.Value = -40f;
        Time.timeScale = impactSlowMo;
        Time.fixedDeltaTime = 0.02f * impactSlowMo;
        yield return new WaitForSecondsRealtime(impactCamSeconds * 0.75f);
        while (Time.timeScale < 1f)
        {
            Time.timeScale = Mathf.MoveTowards(Time.timeScale, 1f, Time.unscaledDeltaTime * 1.5f);
            Time.fixedDeltaTime = 0.02f * Time.timeScale;
            yield return null;
        }
        RestoreTime();
    }

    void RestoreTime()
    {
        Time.timeScale = 1f;
        Time.fixedDeltaTime = 0.02f;
    }

    void FixedUpdate()
    {
        // Hook: spin bends the ball sideways in the back half of the lane
        if (phase == Phase.Rolling && !ball.isKinematic)
        {
            float z = ball.transform.localPosition.z;
            if (z > laneLength * 0.45f && z < HeadPinZ)
                ball.AddForce(transform.right * spin * hookForce, ForceMode.Acceleration);
        }
    }

    void UpdateRolling()
    {
        Vector3 p = ball.transform.localPosition;
        bool past = p.z > laneLength + 0.2f;
        bool fell = p.y < -0.6f;
        bool still = Time.time - rollStart > 1f && ball.linearVelocity.sqrMagnitude < 0.01f;
        bool slow = Time.time - rollStart > maxRollSeconds;

        if (Mathf.Abs(p.x) > laneWidth * 0.5f && p.z < HeadPinZ) ballInGutter = true;
        if (!ballInPit && p.z > laneLength) { ballInPit = true; sfx.Thud(ball.position); }

        // ball is about to reach the head pin -> slow motion + cinematic camera
        if (!impacted && p.z > HeadPinZ - 0.9f)
            StartCoroutine(ImpactSlowMo());

        if ((past || fell || still || slow) && IsLocalTurn)
            StartCoroutine(SettleAndScore());
    }

    IEnumerator SettleAndScore()
    {
        phase = Phase.Settling;
        yield return new WaitForSeconds(settleSeconds);
        ballTrail.emitting = false;
        int standing = CountStanding();
        int knocked = Mathf.Clamp(standingBeforeRoll - standing, 0, 10);
        if (IsOnline)
        {
            int mask = 0;
            for (int i = 0; i < pins.Count; i++)
                if (!pins[i].removed && IsStanding(pins[i])) mask |= 1 << i;
            CapturePoses();
            net.SendResult(knocked, standing, standingBeforeRoll, ballInGutter, mask, capPos, capRot);
        }
        RegisterRoll(knocked, standing);
    }

    void UpdateAimGuide()
    {
        bool show = phase == Phase.Aiming || phase == Phase.Charging;
        aimLine.enabled = show;
        if (!show) return;

        Color pc = players[current].color;
        float pulse = 0.6f + 0.3f * Mathf.Sin(Time.unscaledTime * 6f);
        var g = new Gradient();
        g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(pc, 0.5f) },
                  new[] { new GradientAlphaKey(pulse, 0f), new GradientAlphaKey(0f, 1f) });
        aimLine.colorGradient = g;

        Vector3 lanePos = new Vector3(ballX, 0.012f, 0.6f);
        Vector3 dir = Quaternion.Euler(0f, aimAngle, 0f) * Vector3.forward;
        float speed = Mathf.Lerp(minPower, maxPower, phase == Phase.Charging ? power01 : 0.5f);
        float length = HeadPinZ - 0.9f;
        int n = aimLine.positionCount;
        for (int i = 0; i < n; i++)
        {
            float dist = 0.25f + i * (length / (n - 1));
            Vector3 lp = lanePos + dir * dist;
            float hookStart = laneLength * 0.45f;
            if (lp.z > hookStart)
            {
                float tz = (lp.z - hookStart) / speed;
                lp.x += 0.5f * spin * hookForce * tz * tz;
            }
            aimLine.SetPosition(i, transform.TransformPoint(lp));
        }
    }

    void UpdateAudio()
    {
        float spd = !IsLocalTurn && phase == Phase.Rolling ? netBallSpeed : ball.isKinematic ? 0f : ball.linearVelocity.magnitude;
        Vector3 lp = ball.transform.localPosition;
        bool grounded = (!ball.isKinematic || (!IsLocalTurn && phase == Phase.Rolling)) && lp.y < BallRadius + 0.03f && lp.y > -0.3f && lp.z < laneLength;
        sfx.SetRoll(grounded, spd, Mathf.Abs(lp.x) > laneWidth * 0.5f);
        sfx.SetCharge(phase == Phase.Charging, power01);
    }

    /// <summary>Called by BowlingCollisionRelay on every pin collision.</summary>
    public void OnRelayCollision(BowlingCollisionRelay r, Collision c)
    {
        if (c.contactCount == 0) return;
        Vector3 point = c.GetContact(0).point;
        if (c.rigidbody == ball)
        {
            if (!ballHitPins && phase == Phase.Rolling)
            {
                ballHitPins = true;
                float s = Mathf.Clamp01(ball.linearVelocity.magnitude / maxPower);
                sfx.Crash(point, s);
                sparks.transform.position = point;
                sparks.Emit(30);
                impulse.GenerateImpulseWithForce(0.2f + 0.4f * s);
                if (IsOnline) net.SendFx(0, point, s);
            }
            return;
        }
        float imp = c.impulse.magnitude;
        if (imp > 0.2f && Time.time - r.lastSoundTime > 0.06f)
        {
            r.lastSoundTime = Time.time;
            sfx.PinClack(point, Mathf.Clamp01(imp / 4f));
            if (IsOnline) net.SendFx(1, point, Mathf.Clamp01(imp / 4f));
        }
    }

    int CountStanding()
    {
        int n = 0;
        foreach (var p in pins)
            if (!p.removed && IsStanding(p)) n++;
        return n;
    }

    bool IsStanding(Pin p)
    {
        if (!p.go.activeSelf) return false;
        float tilt = Vector3.Angle(p.go.transform.up, transform.up);
        Vector3 lp = p.go.transform.localPosition;
        return tilt < fallenTiltAngle && lp.y > -0.03f && lp.z < laneLength + 0.05f && Mathf.Abs(lp.x) < laneWidth * 0.5f + 0.02f;
    }

    void SweepFallen()
    {
        foreach (var p in pins)
        {
            if (p.removed) continue;
            if (!IsStanding(p)) { p.removed = true; p.go.SetActive(false); }
        }
    }

    // ================================================================== rules (10-pin, multiplayer)

    void RegisterRoll(int knocked, int standing)
    {
        var p = players[current];
        var rolls = p.rolls;
        rolls.Add(knocked);
        ScoreVersion++;
        bool tenth = frame == 9;
        bool firstRoll = rollInFrame == 0;
        bool strike = knocked == 10 && standingBeforeRoll == 10;
        bool spare = !strike && standing == 0;
        Celebrate(p, strike, spare, knocked);

        if (!tenth)
        {
            if (standing == 0 || !firstRoll) { EndTurn(); return; }
            rollInFrame++;
            SweepFallen();
        }
        else
        {
            rollInFrame++;
            int a = rolls[rolls.Count - rollInFrame];
            bool bonus = rollInFrame == 2 && (a == 10 || a + knocked == 10);
            if (rollInFrame == 3 || (rollInFrame == 2 && !bonus)) { EndTurn(); return; }
            if (standing == 0) Rerack(); else SweepFallen();
        }

        ResetBall();
        phase = Phase.Aiming;
    }

    void Celebrate(Player p, bool strike, bool spare, int knocked)
    {
        string sub = players.Count > 1 ? p.name : "";
        if (strike)
        {
            p.streak++;
            string t = p.streak >= 3 ? "TURKEY!" : p.streak == 2 ? "DOUBLE!" : "STRIKE!";
            ui.Popup(t, sub, BowlingUI.Gold, true);
            sfx.Strike();
            confetti.Emit(160);
            impulse.GenerateImpulseWithForce(0.35f);
            return;
        }
        p.streak = 0;
        if (spare) { ui.Popup("SPARE!", sub, BowlingUI.Cyan, true); sfx.Spare(); confetti.Emit(70); }
        else if (knocked == 0) { ui.Popup(ballInGutter ? "GUTTER BALL" : "MISS", sub, new Color(0.7f, 0.7f, 0.75f), false); sfx.Aww(); }
        else ui.Popup(knocked + (knocked == 1 ? " PIN" : " PINS"), sub, Color.white, false);
    }

    void EndTurn()
    {
        current++;
        if (current >= players.Count) { current = 0; frame++; }
        if (frame >= 10) { EndGame(); return; }

        rollInFrame = 0;
        Rerack();
        ResetBall();
        ApplyBallSkin();
        phase = Phase.Aiming;
        ScoreVersion++;
        AnnounceTurn();
    }

    void EndGame()
    {
        current = 0;
        phase = Phase.GameOver;
        ResetBall();
        ApplyBallSkin();
        ScoreVersion++;
        ui.ShowGameOver();
        sfx.Strike();
        confetti.Emit(200);
    }

    static int[] FrameScores(List<int> rolls)
    {
        var res = new int[10];
        for (int f = 0; f < 10; f++) res[f] = -1;
        int i = 0, total = 0;
        for (int f = 0; f < 10 && i < rolls.Count; f++)
        {
            if (rolls[i] == 10)
            {
                if (i + 2 >= rolls.Count) break;
                total += 10 + rolls[i + 1] + rolls[i + 2];
                i += 1;
            }
            else
            {
                if (i + 1 >= rolls.Count) break;
                int pair = rolls[i] + rolls[i + 1];
                if (pair == 10)
                {
                    if (i + 2 >= rolls.Count) break;
                    total += 10 + rolls[i + 2];
                }
                else total += pair;
                i += 2;
            }
            res[f] = total;
        }
        return res;
    }

    static int TotalScore(List<int> rolls)
    {
        int best = 0;
        foreach (int s in FrameScores(rolls)) if (s >= 0) best = s;
        return best;
    }

    static string[] FrameMarks(List<int> rolls)
    {
        var marks = new string[10];
        int i = 0;
        for (int f = 0; f < 10; f++)
        {
            marks[f] = "";
            if (i >= rolls.Count) continue;
            if (f < 9)
            {
                if (rolls[i] == 10) { marks[f] = "X"; i++; continue; }
                marks[f] = Mark(rolls[i]);
                if (i + 1 < rolls.Count) marks[f] += "  " + (rolls[i] + rolls[i + 1] == 10 ? "/" : Mark(rolls[i + 1]));
                i += 2;
            }
            else
            {
                for (int k = 0; i + k < rolls.Count && k < 3; k++)
                {
                    int r = rolls[i + k];
                    bool spare = k > 0 && rolls[i + k - 1] != 10 && rolls[i + k - 1] + r == 10 && (k == 1 || rolls[i] == 10);
                    marks[f] += (k > 0 ? " " : "") + (r == 10 ? "X" : spare ? "/" : Mark(r));
                }
            }
        }
        return marks;
    }

    static string Mark(int pinsDown) => pinsDown == 0 ? "-" : pinsDown.ToString();

    // ================================================================== cameras

    void UpdateCameraPriorities()
    {
        if (stateCam != null)
        {
            if (appliedCameraMode != cameraMode) { appliedCameraMode = cameraMode; ApplyStateCamInstructions(); }
            return;
        }

        CinemachineCamera live;
        if (cameraMode > 0)
            live = cameras[cameraMode - 1];
        else
            live = CinematicActive ? camImpact
                 : phase == Phase.Rolling ? camBall
                 : phase == Phase.Settling || phase == Phase.Menu ? camPinOrbit
                 : phase == Phase.GameOver ? camOverhead
                 : camBowler;

        foreach (var c in cameras)
            c.Priority = c == live ? 20 : 10;
    }

    // ================================================================== online (driven by BowlingNet)

    public void StartOnline(string[] names, ulong[] owners)
    {
        StartGameCore(names.Length);
        seatOwner = (ulong[])owners.Clone();
        for (int i = 0; i < players.Count && i < names.Length; i++) players[i].name = names[i];
        ScoreVersion++;
        AnnounceTurn();
    }

    public void OnLeftOnline() => BackToMenuCore();

    public void SetSeatOwners(ulong[] ids)
    {
        if (seatOwner != null && ids.Length == seatOwner.Length) seatOwner = ids;
    }

    /// <summary>Host: a player dropped - the host takes over their seat (and finishes their roll if needed).</summary>
    public ulong[] ReassignSeats(ulong from, ulong to, string who)
    {
        if (seatOwner == null) return new ulong[0];
        bool wasCurrent = current < seatOwner.Length && seatOwner[current] == from;
        for (int i = 0; i < seatOwner.Length; i++) if (seatOwner[i] == from) seatOwner[i] = to;
        ui.Popup(who + " LEFT", "the host bowls for them", BowlingUI.Pink, false);
        if (wasCurrent && phase == Phase.Settling) StartCoroutine(SettleAndScore());
        return seatOwner;
    }

    void CapturePoses()
    {
        int n = pins.Count + 1;
        if (capPos == null || capPos.Length != n) { capPos = new Vector3[n]; capRot = new Quaternion[n]; }
        capPos[0] = ball.transform.localPosition; capRot[0] = ball.transform.localRotation;
        for (int i = 0; i < pins.Count; i++)
        {
            capPos[i + 1] = pins[i].go.transform.localPosition;
            capRot[i + 1] = pins[i].go.transform.localRotation;
        }
    }

    void UpdateNetwork()
    {
        if (!IsOnline || phase == Phase.Menu) return;
        bool local = IsLocalTurn;

        // only the thrower simulates physics; everyone else plays back snapshots
        if (pins.Count > 0 && pins[0].rb.isKinematic == local)
            foreach (var p in pins) p.rb.isKinematic = !local;

        if (local)
        {
            netSendTimer -= Time.unscaledDeltaTime;
            if (netSendTimer > 0f) return;
            if (phase == Phase.Aiming || phase == Phase.Charging)
            {
                net.SendAim(ballX, aimAngle, spin, power01, phase == Phase.Charging);
                netSendTimer = 0.05f;
            }
            else if (phase == Phase.Rolling || phase == Phase.Settling)
            {
                CapturePoses();
                net.SendSnapshot(capPos, capRot, Time.timeScale);
                netSendTimer = 1f / 30f;
            }
        }
        else if (haveSnap && (phase == Phase.Rolling || phase == Phase.Settling))
        {
            float k = 1f - Mathf.Exp(-Time.unscaledDeltaTime * 18f);
            for (int i = 0; i < snapPos.Length && i <= pins.Count; i++)
            {
                Transform t = i == 0 ? ball.transform : pins[i - 1].go.transform;
                t.localPosition = Vector3.Lerp(t.localPosition, snapPos[i], k);
                t.localRotation = Quaternion.Slerp(t.localRotation, snapRot[i], k);
            }
        }
    }

    public void NetAim(float x, float aim, float s, float p, bool charging)
    {
        if (!IsOnline || IsLocalTurn || (phase != Phase.Aiming && phase != Phase.Charging)) return;
        ballX = x; aimAngle = aim; spin = s; power01 = p;
        PlaceBall();
        phase = charging ? Phase.Charging : Phase.Aiming;
    }

    public void NetRoll(float x, float aim, float s, float p)
    {
        if (!IsOnline || IsLocalTurn) return;
        ballX = x; aimAngle = aim; spin = s; power01 = p;
        standingBeforeRoll = CountStanding();
        ball.isKinematic = true;
        ball.transform.localPosition = new Vector3(ballX, BallRadius, 0.6f);
        rollStart = Time.time;
        impacted = false;
        ballHitPins = ballInGutter = ballInPit = false;
        haveSnap = false;
        netBallSpeed = Mathf.Lerp(minPower, maxPower, p);
        ballTrail.Clear();
        ballTrail.emitting = true;
        sfx.Whoosh();
        phase = Phase.Rolling;
    }

    public void NetSnapshot(Vector3[] pos, Quaternion[] rot, float timeScale)
    {
        if (!IsOnline || IsLocalTurn || (phase != Phase.Rolling && phase != Phase.Settling) || pos.Length == 0) return;
        float now = Time.unscaledTime;
        if (haveSnap && now > lastSnapTime) netBallSpeed = (pos[0] - snapPos[0]).magnitude / (now - lastSnapTime) / Mathf.Max(0.05f, timeScale);
        lastSnapTime = now;
        snapPos = pos; snapRot = rot; haveSnap = true;
    }

    public void NetFx(byte kind, Vector3 point, float strength)
    {
        if (!IsOnline || IsLocalTurn) return;
        if (kind == 0)
        {
            ballHitPins = true;
            sfx.Crash(point, strength);
            sparks.transform.position = point;
            sparks.Emit(30);
            impulse.GenerateImpulseWithForce(0.2f + 0.4f * strength);
        }
        else sfx.PinClack(point, strength);
    }

    public void NetResult(int knocked, int standing, int standingBefore, bool gutter, int mask, Vector3[] pos, Quaternion[] rot)
    {
        if (!IsOnline || IsLocalTurn) return;
        for (int i = 0; i < pos.Length && i <= pins.Count; i++)
        {
            Transform t = i == 0 ? ball.transform : pins[i - 1].go.transform;
            t.SetLocalPositionAndRotation(pos[i], rot[i]);
        }
        for (int i = 0; i < pins.Count; i++)
            if ((mask & (1 << i)) == 0 && !pins[i].removed) { pins[i].removed = true; pins[i].go.SetActive(false); }
        standingBeforeRoll = standingBefore;
        ballInGutter = gutter;
        ballTrail.emitting = false;
        haveSnap = false;
        RegisterRoll(knocked, standing);
    }
}
