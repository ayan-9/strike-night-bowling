using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.UI;

/// <summary>
/// Neon-styled runtime uGUI for the bowling sandbox: title menu with player count (1-4),
/// multi-player scoreboard, power / aim / spin HUD, juicy result popups, turn banners and game-over ranking.
/// </summary>
public class BowlingUI : MonoBehaviour
{
    public static readonly Color Gold = new Color(1f, 0.8f, 0.25f);
    public static readonly Color Cyan = new Color(0.25f, 0.9f, 1f);
    public static readonly Color Pink = new Color(1f, 0.25f, 0.55f);
    static readonly Color PanelCol = new Color(0.05f, 0.04f, 0.11f, 0.86f);
    static readonly Color CellCol = new Color(0.13f, 0.11f, 0.24f, 0.95f);
    static readonly Color CellAlt = new Color(0.18f, 0.15f, 0.31f, 0.95f);
    static readonly Color Ink = new Color(0.05f, 0.03f, 0.1f);

    BowlingSandbox game;
    BowlingAudio sfx;
    Font font;
    Sprite rounded, circle, flat;
    Transform canvasT;

    CanvasGroup menuGroup, hudGroup, overGroup, powerGroup;
    RectTransform titleRT;
    Image startImg;
    readonly Image[] countImgs = new Image[4];
    int selectedPlayers = 1;

    class Row
    {
        public Image glow;
        public readonly Image[] cells = new Image[10];
        public readonly Text[] marks = new Text[10];
        public readonly Text[] totals = new Text[10];
        public Text total;
    }
    RectTransform boardRT;
    readonly List<Row> rows = new List<Row>();
    int builtFor = -1, seenVersion = -1;

    Image powerFill;
    Text powerPct, aimVal, spinVal, camText, turnText;
    RectTransform aimKnob, spinKnob;

    RectTransform bannerRT; Text bannerText; Image bannerStripe; CanvasGroup bannerGroup; float bannerT = 99f;
    RectTransform popupRT; Text popupMain, popupSub; Image popupBurst; CanvasGroup popupGroup; float popupT = 99f; bool popupBig;
    Text overWinner, overList;

    // online
    CanvasGroup lobbyGroup;
    InputField nameField, codeField;
    Text onlineStatus, lobbyTitle, lobbyCode, lobbyList, lobbyStatus;
    GameObject lobbyStartGO, lobbyCopyGO;
    Image lobbyStartImg;
    BowlingNet Net => game.Net;

    // touch / mobile
    CanvasGroup touchGroup, touchAimGroup;
    RectTransform powerRT, camChipRT;
    Vector2 powerPos0, camPos0;
    bool touchMode, layoutTouch;
    Stick stick;
    Hold aimL, aimR, spinL, spinR;
    Image throwRing, throwImg;
    Text menuBtnText;
    float menuArmT = -99f;
    GameObject rotateHint, fullBtn;
    public bool TouchMode => touchMode;
    bool Offline => Net == null || Net.state == BowlingNet.State.Offline;

    // ================================================================== setup

    public void Init(BowlingSandbox g, BowlingAudio a)
    {
        game = g; sfx = a;
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        rounded = MakeRounded(64, 20);
        circle = MakeCircle(128);
        flat = MakeRounded(8, 0);

        if (FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem", typeof(EventSystem));
            es.AddComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }

        var cgo = new GameObject("BowlingUI", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = cgo.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 50;
        var sc = cgo.GetComponent<CanvasScaler>();
        sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        sc.referenceResolution = new Vector2(1920, 1080);
        sc.matchWidthOrHeight = 0.5f;
        canvasT = cgo.transform;

        BuildHud();
        BuildGameOver();
        BuildMenu();
        BuildLobby();
        BuildTouch();
    }

    static readonly Vector2 Center = new Vector2(0.5f, 0.5f);

    RectTransform Rect(string n, Transform p, Vector2 anchor, Vector2 pos, Vector2 size, Vector2? pivot = null)
    {
        var go = new GameObject(n, typeof(RectTransform));
        var rt = (RectTransform)go.transform;
        rt.SetParent(p, false);
        rt.anchorMin = rt.anchorMax = anchor;
        rt.pivot = pivot ?? Center;
        rt.anchoredPosition = pos;
        rt.sizeDelta = size;
        return rt;
    }

    RectTransform Stretch(string n, Transform p)
    {
        var rt = Rect(n, p, Center, Vector2.zero, Vector2.zero);
        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one;
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        return rt;
    }

    Image Img(RectTransform rt, Sprite s, Color c)
    {
        var i = rt.gameObject.AddComponent<Image>();
        i.sprite = s; i.color = c;
        if (s == rounded) i.type = Image.Type.Sliced;
        i.raycastTarget = false;
        return i;
    }

    Text Label(Transform p, string s, int size, Color c, Vector2 pos, Vector2 box, TextAnchor align = TextAnchor.MiddleCenter, bool shadow = true)
    {
        var rt = Rect("Text", p, Center, pos, box);
        var t = rt.gameObject.AddComponent<Text>();
        t.font = font; t.text = s; t.fontSize = size; t.color = c; t.alignment = align;
        t.fontStyle = FontStyle.Bold;
        t.horizontalOverflow = HorizontalWrapMode.Overflow;
        t.verticalOverflow = VerticalWrapMode.Overflow;
        t.raycastTarget = false;
        t.supportRichText = true;
        if (shadow)
        {
            var sh = rt.gameObject.AddComponent<Shadow>();
            sh.effectColor = new Color(0f, 0f, 0f, 0.55f);
            sh.effectDistance = new Vector2(2f, -3f);
        }
        return t;
    }

    Image Button(Transform p, string label, Vector2 pos, Vector2 size, Color c, int fontSize, System.Action onClick)
    {
        var rt = Rect("Btn_" + label, p, Center, pos, size);
        var img = Img(rt, rounded, c);
        img.raycastTarget = true;
        var b = rt.gameObject.AddComponent<Button>();
        b.targetGraphic = img;
        var cb = b.colors; cb.pressedColor = new Color(0.8f, 0.8f, 0.8f); cb.highlightedColor = Color.white; b.colors = cb;
        b.onClick.AddListener(() => { sfx.Click(); onClick(); });
        Label(rt, label, fontSize, Color.white, Vector2.zero, size);
        rt.gameObject.AddComponent<Juice>();
        return img;
    }

    // ------------------------------------------------------------------ menu

    void BuildMenu()
    {
        var root = Stretch("Menu", canvasT);
        menuGroup = root.gameObject.AddComponent<CanvasGroup>();
        Img(Stretch("Dim", root), flat, new Color(0.02f, 0.01f, 0.06f, 0.5f));
        Img(Rect("GlowPink", root, Center, new Vector2(-560, 260), new Vector2(1000, 1000)), circle, new Color(Pink.r, Pink.g, Pink.b, 0.22f));
        Img(Rect("GlowCyan", root, Center, new Vector2(600, -220), new Vector2(1100, 1100)), circle, new Color(Cyan.r, Cyan.g, Cyan.b, 0.18f));

        titleRT = Rect("Title", root, Center, new Vector2(0, 280), new Vector2(1400, 200));
        var title = Label(titleRT, "STRIKE NIGHT", 150, Color.white, Vector2.zero, new Vector2(1400, 200));
        var ol = title.gameObject.AddComponent<Outline>();
        ol.effectColor = Pink; ol.effectDistance = new Vector2(5f, -5f);
        Label(root, "NEON BOWLING   ·   1 - 4 PLAYERS   ·   LOCAL OR ONLINE", 34, Cyan, new Vector2(0, 160), new Vector2(1400, 50));

        BuildOnlineCard(root);
        var card = Rect("Card", root, Center, new Vector2(-440, -90), new Vector2(820, 400));
        Img(card, rounded, PanelCol);
        Label(card, "SAME SCREEN  ·  HOW MANY PLAYERS?", 30, Gold, new Vector2(0, 145), new Vector2(700, 40));
        for (int i = 0; i < 4; i++)
        {
            int n = i + 1;
            float x = -240f + i * 160f;
            countImgs[i] = Button(card, n.ToString(), new Vector2(x, 35), new Vector2(130, 130), CellCol, 64, () => Select(n));
            Label(card, n == 1 ? "SOLO" : n + " PLAYERS", 18, new Color(1, 1, 1, 0.7f), new Vector2(x, -45), new Vector2(150, 30));
        }
        startImg = Button(card, "START GAME", new Vector2(0, -130), new Vector2(560, 100), Pink, 44, StartPressed);

        Label(root,
            "<color=#FFC83D>A / D</color> move     <color=#FFC83D>Q / E</color> aim     <color=#FFC83D>Z / X</color> spin     " +
            "<color=#FFC83D>SPACE</color> hold & release     <color=#FFC83D>C</color> camera     <color=#FFC83D>ESC</color> menu",
            26, new Color(1, 1, 1, 0.85f), new Vector2(0, -395), new Vector2(1700, 40));
        Label(root, "press 1-4 to pick players  ·  ENTER to start", 22, new Color(1, 1, 1, 0.5f), new Vector2(0, -440), new Vector2(1200, 30));
        Select(1);
    }

    void BuildOnlineCard(Transform root)
    {
        var card = Rect("OnlineCard", root, Center, new Vector2(440, -90), new Vector2(820, 400));
        Img(card, rounded, PanelCol);
        Label(card, "PLAY ONLINE  ·  ANYWHERE IN THE WORLD", 30, Cyan, new Vector2(0, 145), new Vector2(760, 40));
        Label(card, "YOUR NAME", 20, new Color(1, 1, 1, 0.6f), new Vector2(-250, 85), new Vector2(240, 30));
        nameField = Field(card, "PLAYER", new Vector2(-250, 40), new Vector2(240, 70), 34, 12);
        Button(card, "HOST GAME", new Vector2(160, 40), new Vector2(460, 80), Pink, 38, () => Net.Host(nameField.text));
        Label(card, "JOIN CODE", 20, new Color(1, 1, 1, 0.6f), new Vector2(-250, -30), new Vector2(240, 30));
        codeField = Field(card, "ABC123", new Vector2(-250, -75), new Vector2(240, 70), 34, 8);
        codeField.characterValidation = InputField.CharacterValidation.Alphanumeric;
        Button(card, "JOIN GAME", new Vector2(160, -75), new Vector2(460, 80), new Color(0.15f, 0.6f, 0.8f), 38, () => Net.Join(codeField.text, nameField.text));
        onlineStatus = Label(card, "host shares a code  ·  friends type it and join", 22, new Color(1, 1, 1, 0.6f), new Vector2(0, -158), new Vector2(780, 34));
    }

    InputField Field(Transform p, string placeholder, Vector2 pos, Vector2 size, int fs, int limit)
    {
        var rt = Rect("Field", p, Center, pos, size);
        var img = Img(rt, rounded, new Color(1f, 1f, 1f, 0.1f));
        img.raycastTarget = true;
        var f = rt.gameObject.AddComponent<InputField>();
        var txt = Label(rt, "", fs, Color.white, Vector2.zero, size - new Vector2(24, 0), TextAnchor.MiddleCenter, false);
        txt.supportRichText = false;
        txt.horizontalOverflow = HorizontalWrapMode.Wrap;
        var ph = Label(rt, placeholder, fs, new Color(1f, 1f, 1f, 0.3f), Vector2.zero, size - new Vector2(24, 0), TextAnchor.MiddleCenter, false);
        f.textComponent = txt;
        f.placeholder = ph;
        f.targetGraphic = img;
        f.characterLimit = limit;
        f.caretColor = Gold;
        f.selectionColor = new Color(Pink.r, Pink.g, Pink.b, 0.5f);
        f.onValueChanged.AddListener(v => { string u = v.ToUpperInvariant(); if (u != v) f.text = u; });
        return f;
    }

    void BuildLobby()
    {
        var root = Stretch("Lobby", canvasT);
        lobbyGroup = root.gameObject.AddComponent<CanvasGroup>();
        lobbyGroup.alpha = 0f; lobbyGroup.blocksRaycasts = false; lobbyGroup.interactable = false;
        Img(Stretch("Dim", root), flat, new Color(0.02f, 0.01f, 0.06f, 0.6f));
        Img(Rect("Glow", root, Center, new Vector2(0, 0), new Vector2(1300, 1300)), circle, new Color(Cyan.r, Cyan.g, Cyan.b, 0.15f));
        var card = Rect("Card", root, Center, new Vector2(0, -40), new Vector2(940, 700));
        Img(card, rounded, PanelCol);
        lobbyTitle = Label(card, "ONLINE LOBBY", 64, Gold, new Vector2(0, 285), new Vector2(880, 80));
        var ol = lobbyTitle.gameObject.AddComponent<Outline>(); ol.effectColor = Pink; ol.effectDistance = new Vector2(3f, -3f);
        Label(card, "JOIN CODE", 24, new Color(1, 1, 1, 0.6f), new Vector2(0, 215), new Vector2(600, 30));
        lobbyCode = Label(card, "", 96, Color.white, new Vector2(-60, 145), new Vector2(620, 110));
        lobbyCode.gameObject.AddComponent<Outline>().effectColor = new Color(Cyan.r, Cyan.g, Cyan.b, 0.6f);
        lobbyCopyGO = Button(card, "COPY", new Vector2(300, 145), new Vector2(150, 70), new Color(0.2f, 0.55f, 0.78f), 28,
            () => { GUIUtility.systemCopyBuffer = Net.JoinCode; Popup("COPIED!", Net.JoinCode, Cyan, false); }).gameObject;
        lobbyList = Label(card, "", 40, Color.white, new Vector2(0, -20), new Vector2(760, 220));
        lobbyList.lineSpacing = 1.1f;
        lobbyStatus = Label(card, "", 26, new Color(1, 1, 1, 0.7f), new Vector2(0, -170), new Vector2(880, 40));
        lobbyStartImg = Button(card, "START MATCH", new Vector2(-170, -265), new Vector2(380, 90), Pink, 38, () => Net.HostStart());
        lobbyStartGO = lobbyStartImg.gameObject;
        Button(card, "LEAVE", new Vector2(lobbyStartGO ? 210 : 0, -265), new Vector2(300, 90), new Color(0.35f, 0.3f, 0.45f), 36, () => Net.Leave(""));
    }

    void UpdateLobby(float t)
    {
        var n = Net;
        bool busy = n.state == BowlingNet.State.Busy;
        lobbyTitle.text = busy ? "CONNECTING..." : "ONLINE LOBBY";
        lobbyCode.text = string.IsNullOrEmpty(n.JoinCode) ? "· · ·" : n.JoinCode;
        lobbyCopyGO.SetActive(!string.IsNullOrEmpty(n.JoinCode) && n.IsHost);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < BowlingNet.MaxPlayers; i++)
        {
            if (i < n.lobbyNames.Count)
            {
                string hex = ColorUtility.ToHtmlStringRGB(BowlingSandbox.PlayerColors[i]);
                sb.Append("<color=#").Append(hex).Append(">></color>  ").Append(n.lobbyNames[i]);
                if (i == 0) sb.Append("  <size=24><color=#FFC83D>HOST</color></size>");
                if (n.lobbyIds[i] == n.LocalId) sb.Append("  <size=24><color=#5CE6FF>YOU</color></size>");
            }
            else sb.Append("<color=#FFFFFF40>·  waiting for player...</color>");
            sb.Append('\n');
        }
        lobbyList.text = busy ? "" : sb.ToString().TrimEnd();
        lobbyStatus.text = n.IsHost ? (n.lobbyNames.Count > 1 ? "Everyone's here? Start the match!" : "Send the code to your friends - they press JOIN GAME")
                                    : n.Status;
        lobbyStartGO.SetActive(n.IsHost);
        if (n.IsHost) lobbyStartImg.color = Color.Lerp(Pink, Color.white, 0.12f + 0.12f * Mathf.Sin(t * 4f));
    }

    void Select(int n)
    {
        selectedPlayers = n;
        for (int i = 0; i < 4; i++)
            countImgs[i].color = i < n ? BowlingSandbox.PlayerColors[i] : CellCol;
    }

    void StartPressed() => game.StartGame(selectedPlayers);

    // ------------------------------------------------------------------ HUD

    void BuildHud()
    {
        var root = Stretch("HUD", canvasT);
        hudGroup = root.gameObject.AddComponent<CanvasGroup>();
        hudGroup.alpha = 0f; hudGroup.blocksRaycasts = false; hudGroup.interactable = false;

        boardRT = Rect("Scoreboard", root, new Vector2(0.5f, 1f), new Vector2(0, -14), new Vector2(1560, 100), new Vector2(0.5f, 1f));

        // power / aim / spin panel
        var pp = Rect("PowerPanel", root, Vector2.zero, new Vector2(30, 30), new Vector2(480, 170), Vector2.zero);
        powerRT = pp;
        Img(pp, rounded, PanelCol);
        powerGroup = pp.gameObject.AddComponent<CanvasGroup>();
        Label(pp, "POWER", 24, Gold, new Vector2(-170, 55), new Vector2(120, 30), TextAnchor.MiddleLeft);
        powerPct = Label(pp, "0%", 26, Color.white, new Vector2(175, 55), new Vector2(100, 30), TextAnchor.MiddleRight);
        var bar = Rect("Bar", pp, Center, new Vector2(0, 18), new Vector2(440, 30));
        Img(bar, rounded, new Color(0f, 0f, 0f, 0.55f));
        var fillRT = Stretch("Fill", bar); fillRT.offsetMin = new Vector2(5, 5); fillRT.offsetMax = new Vector2(-5, -5);
        powerFill = Img(fillRT, flat, Color.green);
        powerFill.type = Image.Type.Filled;
        powerFill.fillMethod = Image.FillMethod.Horizontal;
        powerFill.fillAmount = 0f;
        aimKnob = Slider(pp, "AIM", -28, Cyan, out aimVal);
        spinKnob = Slider(pp, "SPIN", -62, Pink, out spinVal);

        // camera / turn chip
        var cc = Rect("CamChip", root, new Vector2(1f, 0f), new Vector2(-30, 30), new Vector2(460, 110), new Vector2(1f, 0f));
        camChipRT = cc;
        Img(cc, rounded, PanelCol);
        camText = Label(cc, "", 24, Cyan, new Vector2(0, 22), new Vector2(440, 30));
        turnText = Label(cc, "", 22, new Color(1, 1, 1, 0.85f), new Vector2(0, -20), new Vector2(440, 30));

        // turn banner
        bannerRT = Rect("Banner", root, Center, new Vector2(-2000, -230), new Vector2(980, 110));
        Img(bannerRT, rounded, PanelCol);
        bannerGroup = bannerRT.gameObject.AddComponent<CanvasGroup>();
        bannerGroup.alpha = 0f;
        bannerStripe = Img(Rect("Stripe", bannerRT, Center, new Vector2(-470, 0), new Vector2(18, 86)), rounded, Pink);
        bannerText = Label(bannerRT, "", 46, Color.white, new Vector2(10, 0), new Vector2(900, 90));

        // result popup
        popupRT = Rect("Popup", root, Center, new Vector2(0, 90), new Vector2(1200, 300));
        popupGroup = popupRT.gameObject.AddComponent<CanvasGroup>();
        popupGroup.alpha = 0f;
        popupBurst = Img(Rect("Burst", popupRT, Center, Vector2.zero, new Vector2(760, 760)), circle, Color.clear);
        popupMain = Label(popupRT, "", 150, Color.white, new Vector2(0, 20), new Vector2(1600, 200));
        var po = popupMain.gameObject.AddComponent<Outline>();
        po.effectColor = new Color(0.05f, 0.02f, 0.1f, 0.9f); po.effectDistance = new Vector2(5f, -5f);
        popupSub = Label(popupRT, "", 38, Color.white, new Vector2(0, -95), new Vector2(1000, 50));
    }

    RectTransform Slider(RectTransform parent, string label, float y, Color knobColor, out Text value)
    {
        Label(parent, label, 20, new Color(1, 1, 1, 0.8f), new Vector2(-170, y), new Vector2(120, 26), TextAnchor.MiddleLeft);
        var track = Rect(label + "Track", parent, Center, new Vector2(10, y), new Vector2(240, 8));
        Img(track, rounded, new Color(1, 1, 1, 0.22f));
        Img(Rect("Mid", track, Center, Vector2.zero, new Vector2(3, 18)), flat, new Color(1, 1, 1, 0.4f));
        var knob = Rect("Knob", track, Center, Vector2.zero, new Vector2(24, 24));
        Img(knob, circle, knobColor);
        value = Label(parent, "0", 20, Color.white, new Vector2(185, y), new Vector2(90, 26), TextAnchor.MiddleRight);
        return knob;
    }

    void BuildRows()
    {
        builtFor = game.PlayerCount;
        for (int i = boardRT.childCount - 1; i >= 0; i--) Destroy(boardRT.GetChild(i).gameObject);
        rows.Clear();

        const float W = 1560f, rowH = 60f, gap = 8f, headerH = 30f, nameW = 210f, cellW = 96f, tenthW = 124f, totalW = 140f, sp = 6f;
        int n = builtFor;
        boardRT.sizeDelta = new Vector2(W, headerH + n * (rowH + gap));
        float x0 = -W * 0.5f;

        // column x centres
        var cx = new float[10];
        float cursor = x0 + nameW + 10f;
        for (int f = 0; f < 10; f++)
        {
            float w = f == 9 ? tenthW : cellW;
            cx[f] = cursor + w * 0.5f;
            cursor += w + sp;
        }
        float totalX = W * 0.5f - totalW * 0.5f;

        var top = new Vector2(0.5f, 1f);
        var header = Rect("Header", boardRT, top, new Vector2(0, -headerH * 0.5f), new Vector2(W, headerH));
        for (int f = 0; f < 10; f++) Label(header, (f + 1).ToString(), 20, new Color(Gold.r, Gold.g, Gold.b, 0.85f), new Vector2(cx[f], 0), new Vector2(80, 26));
        Label(header, "TOTAL", 20, new Color(Gold.r, Gold.g, Gold.b, 0.85f), new Vector2(totalX, 0), new Vector2(140, 26));

        for (int i = 0; i < n; i++)
        {
            float y = -headerH - i * (rowH + gap) - rowH * 0.5f;
            var row = new Row();
            Color pc = game.PlayerColor(i);
            row.glow = Img(Rect("Glow" + i, boardRT, top, new Vector2(0, y), new Vector2(W + 18, rowH + 14)), rounded, Color.clear);
            var rt = Rect("Row" + i, boardRT, top, new Vector2(0, y), new Vector2(W, rowH));
            Img(rt, rounded, PanelCol);

            var chip = Rect("Name", rt, Center, new Vector2(x0 + nameW * 0.5f + 6f, 0), new Vector2(nameW - 12f, 48));
            Img(chip, rounded, pc);
            Label(chip, game.PlayerName(i), 24, Ink, Vector2.zero, new Vector2(nameW, 40), TextAnchor.MiddleCenter, false);

            for (int f = 0; f < 10; f++)
            {
                float w = f == 9 ? tenthW : cellW;
                var cell = Rect("F" + f, rt, Center, new Vector2(cx[f], 0), new Vector2(w, 50));
                row.cells[f] = Img(cell, rounded, f % 2 == 0 ? CellCol : CellAlt); // MODULO: alternating cell shade
                row.marks[f] = Label(cell, "", 20, Color.white, new Vector2(0, 11), new Vector2(w, 24), TextAnchor.MiddleCenter, false);
                row.totals[f] = Label(cell, "", 23, new Color(1f, 0.92f, 0.7f), new Vector2(0, -12), new Vector2(w, 26), TextAnchor.MiddleCenter, false);
            }
            var tot = Rect("Total", rt, Center, new Vector2(totalX, 0), new Vector2(totalW - 8f, 48));
            Img(tot, rounded, pc);
            row.total = Label(tot, "0", 34, Ink, Vector2.zero, new Vector2(totalW, 44), TextAnchor.MiddleCenter, false);
            rows.Add(row);
        }
        seenVersion = -1;
    }

    void RefreshBoard()
    {
        for (int i = 0; i < rows.Count && i < game.PlayerCount; i++)
        {
            string[] marks = game.Marks(i);
            int[] scores = game.Scores(i);
            for (int f = 0; f < 10; f++)
            {
                rows[i].marks[f].text = marks[f];
                rows[i].totals[f].text = scores[f] >= 0 ? scores[f].ToString() : "";
            }
            rows[i].total.text = game.Total(i).ToString();
        }
    }

    // ------------------------------------------------------------------ game over

    void BuildGameOver()
    {
        var root = Stretch("GameOver", canvasT);
        overGroup = root.gameObject.AddComponent<CanvasGroup>();
        overGroup.alpha = 0f; overGroup.blocksRaycasts = false; overGroup.interactable = false;
        Img(Stretch("Dim", root), flat, new Color(0f, 0f, 0f, 0.45f));
        var card = Rect("Card", root, Center, new Vector2(0, -170), new Vector2(860, 560));
        Img(card, rounded, PanelCol);
        var t = Label(card, "GAME OVER", 84, Gold, new Vector2(0, 200), new Vector2(800, 100));
        var ol = t.gameObject.AddComponent<Outline>(); ol.effectColor = Pink; ol.effectDistance = new Vector2(4f, -4f);
        overWinner = Label(card, "", 44, Color.white, new Vector2(0, 115), new Vector2(800, 60));
        overList = Label(card, "", 36, Color.white, new Vector2(0, -5), new Vector2(760, 200));
        overList.lineSpacing = 1.15f;
        Button(card, "PLAY AGAIN", new Vector2(-170, -200), new Vector2(300, 84), Pink, 34, () => game.Restart());
        Button(card, "MENU", new Vector2(170, -200), new Vector2(300, 84), new Color(0.2f, 0.55f, 0.78f), 34, () => game.BackToMenu());
    }

    public void ShowGameOver()
    {
        var rank = game.Ranking();
        if (rank.Count == 1)
        {
            int s = game.Total(0);
            overWinner.text = s >= 200 ? "LEGENDARY!" : s >= 150 ? "GREAT GAME!" : s >= 100 ? "NICE ROLLING!" : "FINAL SCORE";
            overList.text = "<size=110><color=#FFC83D>" + s + "</color></size>";
            return;
        }
        string[] place = { "1ST", "2ND", "3RD", "4TH" };
        int best = game.Total(rank[0]);
        bool tie = game.Total(rank[1]) == best;
        overWinner.text = tie ? "IT'S A TIE!" :
            "<color=#" + ColorUtility.ToHtmlStringRGB(game.PlayerColor(rank[0])) + ">" + game.PlayerName(rank[0]) + "</color> WINS!";
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < rank.Count; i++)
        {
            int p = rank[i];
            sb.Append("<color=#FFC83D>").Append(place[i]).Append("</color>     <color=#")
              .Append(ColorUtility.ToHtmlStringRGB(game.PlayerColor(p))).Append(">").Append(game.PlayerName(p))
              .Append("</color>     ").Append(game.Total(p)).Append('\n');
        }
        overList.text = sb.ToString().TrimEnd();
    }

    // ------------------------------------------------------------------ popups

    public void Popup(string main, string sub, Color c, bool big)
    {
        popupMain.text = main;
        popupMain.color = c;
        popupMain.fontSize = big ? 150 : 96;
        popupSub.text = sub;
        popupBurst.color = new Color(c.r, c.g, c.b, big ? 0.5f : 0f);
        popupBig = big;
        popupT = 0f;
    }

    public void Banner(string text, Color c)
    {
        bannerText.text = text;
        bannerStripe.color = c;
        bannerT = 0f;
    }

    // ================================================================== per frame

    void Update()
    {
        if (game == null) return;
        float dt = Time.unscaledDeltaTime, t = Time.unscaledTime;

        Fade(menuGroup, game.InMenu && Offline, dt, true);
        Fade(lobbyGroup, game.InMenu && !Offline, dt, true);
        if (game.InMenu && !Offline) UpdateLobby(t);
        if (Offline && onlineStatus != null)
            onlineStatus.text = string.IsNullOrEmpty(Net?.Status) ? "host shares a code  ·  friends type it and join" : "<color=#FF6680>" + Net.Status + "</color>";
        Fade(hudGroup, !game.InMenu, dt, false);
        Fade(overGroup, game.IsGameOver, dt, true);

        bool typing = (nameField != null && nameField.isFocused) || (codeField != null && codeField.isFocused);
        if (game.InMenu && Offline && !typing)
        {
            titleRT.localScale = Vector3.one * (1f + 0.025f * Mathf.Sin(t * 2.4f));
            startImg.color = Color.Lerp(Pink, Color.white, 0.12f + 0.12f * Mathf.Sin(t * 4f));
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.digit1Key.wasPressedThisFrame) { Select(1); sfx.Click(); }
                if (kb.digit2Key.wasPressedThisFrame) { Select(2); sfx.Click(); }
                if (kb.digit3Key.wasPressedThisFrame) { Select(3); sfx.Click(); }
                if (kb.digit4Key.wasPressedThisFrame) { Select(4); sfx.Click(); }
                if (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame) { sfx.Click(); StartPressed(); }
            }
        }

        if (game.PlayerCount != builtFor) BuildRows();
        if (game.ScoreVersion != seenVersion) { seenVersion = game.ScoreVersion; RefreshBoard(); }

        // highlight current player row + current frame cell
        float pulse = 0.5f + 0.5f * Mathf.Sin(t * 5f);
        bool live = !game.InMenu && !game.IsGameOver;
        for (int i = 0; i < rows.Count; i++)
        {
            Color pc = game.PlayerColor(i);
            bool cur = live && i == game.CurrentPlayer;
            rows[i].glow.color = cur ? new Color(pc.r, pc.g, pc.b, 0.25f + 0.3f * pulse) : Color.clear;
            for (int f = 0; f < 10; f++)
            {
                Color b = f % 2 == 0 ? CellCol : CellAlt;
                rows[i].cells[f].color = cur && f == game.CurrentFrame ? Color.Lerp(b, pc, 0.35f + 0.3f * pulse) : b;
            }
        }

        // power / aim / spin
        Fade(powerGroup, game.ShowAimHud, dt, false);
        float p = game.Power01;
        powerFill.fillAmount = Mathf.Lerp(powerFill.fillAmount, p, 1f - Mathf.Exp(-dt * 25f));
        powerFill.color = p < 0.5f ? Color.Lerp(new Color(0.3f, 1f, 0.45f), Gold, p * 2f) : Color.Lerp(Gold, new Color(1f, 0.2f, 0.25f), (p - 0.5f) * 2f);
        powerPct.text = Mathf.RoundToInt(p * 100f) + "%";
        aimKnob.anchoredPosition = new Vector2(game.AimAngle / Mathf.Max(0.01f, game.MaxAim) * 120f, 0f);
        aimVal.text = game.AimAngle.ToString("+0.0;-0.0;0.0") + "°";
        spinKnob.anchoredPosition = new Vector2(game.Spin * 120f, 0f);
        spinVal.text = (game.Spin * 100f).ToString("+0;-0;0") + "%";
        camText.text = "CAMERA  ·  " + game.CameraName + (game.IsOnline ? "   ·   <color=#5CE6FF>ONLINE " + Net.JoinCode + "</color>" : "");
        turnText.text = game.InMenu ? "" :
            game.PlayerName(game.CurrentPlayer) + "   ·   FRAME " + (game.CurrentFrame + 1) + "   ·   BALL " + (game.RollInFrame + 1)
            + (game.IsOnline && !game.IsGameOver ? (game.IsMyTurn ? "   ·   <color=#FFC83D>YOUR TURN</color>" : "   ·   watching") : "");

        UpdateTouch(dt, t);
        AnimatePopup(dt);
        AnimateBanner(dt);
    }

    // ================================================================== touch controls (phones / tablets)

    void BuildTouch()
    {
        powerPos0 = powerRT.anchoredPosition;
        camPos0 = camChipRT.anchoredPosition;

        var root = Stretch("Touch", canvasT);
        touchGroup = root.gameObject.AddComponent<CanvasGroup>();
        touchGroup.alpha = 0f; touchGroup.blocksRaycasts = false; touchGroup.interactable = false;

        var aimRoot = Stretch("AimControls", root);
        touchAimGroup = aimRoot.gameObject.AddComponent<CanvasGroup>();
        var BL = Vector2.zero; var BR = new Vector2(1f, 0f);

        // joystick: drag left / right to move the ball
        var baseRT = Rect("Joystick", aimRoot, BL, new Vector2(230, 250), new Vector2(330, 330));
        var bimg = Img(baseRT, circle, new Color(1f, 1f, 1f, 0.16f));
        bimg.raycastTarget = true;
        Img(Rect("Rim", baseRT, Center, Vector2.zero, new Vector2(344, 344)), circle, new Color(Cyan.r, Cyan.g, Cyan.b, 0.12f));
        Label(baseRT, "<", 80, new Color(1, 1, 1, 0.45f), new Vector2(-118, 8), new Vector2(60, 110)).supportRichText = false;
        Label(baseRT, ">", 80, new Color(1, 1, 1, 0.45f), new Vector2(118, 8), new Vector2(60, 110)).supportRichText = false;
        Label(baseRT, "MOVE", 24, new Color(1, 1, 1, 0.75f), new Vector2(0, -195), new Vector2(200, 34));
        var knob = Rect("Knob", baseRT, Center, Vector2.zero, new Vector2(140, 140));
        Img(knob, circle, new Color(Cyan.r, Cyan.g, Cyan.b, 0.95f));
        stick = baseRT.gameObject.AddComponent<Stick>();
        stick.knob = knob; stick.radius = 115f;

        // big hold-to-throw button with a power ring
        var th = Rect("Throw", aimRoot, BR, new Vector2(-230, 250), new Vector2(300, 300));
        throwImg = Img(th, circle, Pink);
        throwImg.raycastTarget = true;
        throwRing = Img(Rect("Ring", th, Center, Vector2.zero, new Vector2(330, 330)), circle, Gold);
        throwRing.type = Image.Type.Filled;
        throwRing.fillMethod = Image.FillMethod.Radial360;
        throwRing.fillOrigin = (int)Image.Origin360.Top;
        throwRing.fillAmount = 0f;
        throwRing.transform.SetAsFirstSibling();
        Label(th, "HOLD", 40, Color.white, new Vector2(0, 22), new Vector2(260, 50));
        Label(th, "TO THROW", 26, new Color(1, 1, 1, 0.85f), new Vector2(0, -22), new Vector2(260, 40));
        var hold = th.gameObject.AddComponent<Hold>();
        hold.onDown = () => { TouchInput.PressThrow(); };
        hold.onUp = TouchInput.ReleaseThrow;
        th.gameObject.AddComponent<Juice>();

        aimL = HoldButton(aimRoot, "<  AIM", BR, new Vector2(-345, 510), Cyan);
        aimR = HoldButton(aimRoot, "AIM  >", BR, new Vector2(-115, 510), Cyan);
        spinL = HoldButton(aimRoot, "<  SPIN", BR, new Vector2(-345, 620), Pink);
        spinR = HoldButton(aimRoot, "SPIN  >", BR, new Vector2(-115, 620), Pink);

        // camera + menu (top corners)
        var cam = Button(root, "CAM", Vector2.zero, new Vector2(150, 84), new Color(0.2f, 0.55f, 0.78f), 30, TouchInput.PressCam);
        Anchor(cam.rectTransform, new Vector2(1f, 1f), new Vector2(-105, -70));
        var menu = Button(root, "MENU", Vector2.zero, new Vector2(170, 84), new Color(0.35f, 0.3f, 0.45f), 28, MenuTapped);
        Anchor(menu.rectTransform, new Vector2(0f, 1f), new Vector2(115, -70));
        menuBtnText = menu.GetComponentInChildren<Text>();

        // menu-screen fullscreen button + portrait hint
        var fs = Button(menuGroup.transform, "FULLSCREEN", Vector2.zero, new Vector2(280, 80), new Color(0.2f, 0.55f, 0.78f), 28,
            () => Screen.fullScreen = !Screen.fullScreen);
        Anchor(fs.rectTransform, new Vector2(1f, 1f), new Vector2(-170, -65));
        fullBtn = fs.gameObject;
        fullBtn.SetActive(false);

        var hint = Rect("RotateHint", canvasT, new Vector2(0.5f, 0f), new Vector2(0, 40), new Vector2(1100, 90), new Vector2(0.5f, 0f));
        Img(hint, rounded, new Color(0.05f, 0.04f, 0.11f, 0.92f));
        Label(hint, "Turn your phone sideways for the best view", 34, Color.white, Vector2.zero, new Vector2(1060, 80));
        rotateHint = hint.gameObject;
        rotateHint.SetActive(false);
    }

    static void Anchor(RectTransform rt, Vector2 anchor, Vector2 pos)
    {
        rt.anchorMin = rt.anchorMax = anchor;
        rt.anchoredPosition = pos;
    }

    Hold HoldButton(Transform p, string label, Vector2 anchor, Vector2 pos, Color accent)
    {
        var rt = Rect("Hold_" + label, p, anchor, pos, new Vector2(210, 92));
        var img = Img(rt, rounded, new Color(accent.r * 0.45f, accent.g * 0.45f, accent.b * 0.45f, 0.85f));
        img.raycastTarget = true;
        Label(rt, label, 30, Color.white, Vector2.zero, new Vector2(200, 80)).supportRichText = false;
        rt.gameObject.AddComponent<Juice>();
        var h = rt.gameObject.AddComponent<Hold>();
        h.image = img; h.idle = img.color; h.active = accent;
        return h;
    }

    void MenuTapped()
    {
        if (Time.unscaledTime - menuArmT < 2.5f) { menuArmT = -99f; game.BackToMenu(); return; }
        menuArmT = Time.unscaledTime;
    }

    void ApplyLayout()
    {
        layoutTouch = touchMode;
        if (touchMode)
        {
            // power panel + turn chip move to the bottom centre, between the thumbs
            SetAnchor(powerRT, new Vector2(0.5f, 0f), new Vector2(0, 24));
            SetAnchor(camChipRT, new Vector2(0.5f, 0f), new Vector2(0, 206));
        }
        else
        {
            powerRT.anchorMin = powerRT.anchorMax = powerRT.pivot = Vector2.zero; powerRT.anchoredPosition = powerPos0;
            camChipRT.anchorMin = camChipRT.anchorMax = camChipRT.pivot = new Vector2(1f, 0f); camChipRT.anchoredPosition = camPos0;
        }
    }

    static void SetAnchor(RectTransform rt, Vector2 a, Vector2 pos)
    {
        rt.anchorMin = rt.anchorMax = rt.pivot = a;
        rt.anchoredPosition = pos;
    }

    void UpdateTouch(float dt, float t)
    {
        if (!touchMode)
        {
            var ts = Touchscreen.current;
            if (Application.isMobilePlatform || (ts != null && ts.primaryTouch.press.isPressed)) touchMode = true;
        }
        if (touchMode != layoutTouch) ApplyLayout();
        fullBtn.SetActive(touchMode);
        rotateHint.SetActive(touchMode && Screen.height > Screen.width);

        bool inGame = !game.InMenu && !game.IsGameOver;
        Fade(touchGroup, touchMode && inGame, dt, true);
        bool canAim = touchMode && inGame && game.ShowAimHud && game.IsMyTurn;
        touchAimGroup.alpha = Mathf.MoveTowards(touchAimGroup.alpha, canAim ? 1f : 0.18f, dt * 5f);
        touchAimGroup.interactable = touchAimGroup.blocksRaycasts = canAim;

        TouchInput.Move = canAim ? stick.value.x : 0f;
        TouchInput.Aim = canAim ? (aimR.held ? 1f : 0f) - (aimL.held ? 1f : 0f) : 0f;
        TouchInput.Spin = canAim ? (spinR.held ? 1f : 0f) - (spinL.held ? 1f : 0f) : 0f;

        throwRing.fillAmount = Mathf.Lerp(throwRing.fillAmount, canAim ? game.Power01 : 0f, 1f - Mathf.Exp(-dt * 25f));
        throwImg.color = Color.Lerp(Pink, Color.white, canAim ? 0.08f + 0.08f * Mathf.Sin(t * 5f) : 0f);

        bool armed = Time.unscaledTime - menuArmT < 2.5f;
        menuBtnText.text = armed ? "SURE?" : "MENU";
    }

    /// <summary>Virtual joystick: drag inside the base; value is -1..1 on each axis.</summary>
    public class Stick : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
    {
        public RectTransform knob;
        public float radius = 110f;
        public Vector2 value;

        public void OnPointerDown(PointerEventData e) => OnDrag(e);
        public void OnDrag(PointerEventData e)
        {
            RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)transform, e.position, e.pressEventCamera, out var lp);
            lp = Vector2.ClampMagnitude(lp, radius);
            knob.anchoredPosition = lp;
            value = lp / radius;
            if (Mathf.Abs(value.x) < 0.12f) value.x = 0f;   // dead zone
        }
        public void OnPointerUp(PointerEventData e) { value = Vector2.zero; knob.anchoredPosition = Vector2.zero; }
        void OnDisable() { value = Vector2.zero; if (knob) knob.anchoredPosition = Vector2.zero; }
    }

    /// <summary>Press-and-hold button (multi-touch friendly).</summary>
    public class Hold : MonoBehaviour, IPointerDownHandler, IPointerUpHandler
    {
        public bool held;
        public System.Action onDown, onUp;
        public Image image;
        public Color idle, active;
        public void OnPointerDown(PointerEventData e) { held = true; onDown?.Invoke(); if (image) image.color = active; }
        public void OnPointerUp(PointerEventData e) { held = false; onUp?.Invoke(); if (image) image.color = idle; }
        void OnDisable() { if (held) onUp?.Invoke(); held = false; if (image) image.color = idle; }
    }

    static void Fade(CanvasGroup g, bool on, float dt, bool interactive)
    {
        g.alpha = Mathf.MoveTowards(g.alpha, on ? 1f : 0f, dt * 4f);
        if (interactive) { g.interactable = on; g.blocksRaycasts = on; }
    }

    static float EaseOutBack(float x)
    {
        const float c1 = 1.70158f, c3 = c1 + 1f;
        return 1f + c3 * Mathf.Pow(x - 1f, 3f) + c1 * Mathf.Pow(x - 1f, 2f);
    }

    void AnimatePopup(float dt)
    {
        float inT = 0.35f, hold = popupBig ? 1.5f : 0.9f, outT = 0.4f;
        if (popupT > inT + hold + outT) { popupGroup.alpha = 0f; return; }
        popupT += dt;
        float s, a, rise = 0f;
        if (popupT < inT) { float k = popupT / inT; s = EaseOutBack(k) * (popupBig ? 1f : 0.85f); a = k; }
        else if (popupT < inT + hold) { s = (popupBig ? 1f : 0.85f) * (1f + 0.03f * Mathf.Sin(popupT * 10f)); a = 1f; }
        else { float k = (popupT - inT - hold) / outT; s = 1f + 0.2f * k; a = 1f - k; rise = k * 60f; }
        popupRT.localScale = Vector3.one * s;
        popupRT.anchoredPosition = new Vector2(0f, 90f + rise);
        popupGroup.alpha = a;
        if (popupBig)
        {
            float bk = Mathf.Clamp01(popupT / 0.9f);
            popupBurst.rectTransform.localScale = Vector3.one * (0.3f + bk * 1.4f);
            var c = popupBurst.color; c.a = (1f - bk) * 0.55f; popupBurst.color = c;
        }
    }

    void AnimateBanner(float dt)
    {
        if (bannerT > 2.1f) { bannerGroup.alpha = 0f; return; }
        bannerT += dt;
        float x;
        if (bannerT < 0.4f) x = Mathf.LerpUnclamped(-1500f, 0f, EaseOutBack(bannerT / 0.4f));
        else if (bannerT < 1.7f) x = 0f;
        else { float k = (bannerT - 1.7f) / 0.4f; x = Mathf.Lerp(0f, 1500f, k * k); }
        bannerRT.anchoredPosition = new Vector2(x, -230f);
        bannerGroup.alpha = bannerT < 1.7f ? 1f : 1f - (bannerT - 1.7f) / 0.4f;
    }

    // ================================================================== sprites

    static Sprite MakeRounded(int size, int radius)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color[size * size];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float a = 1f;
                if (radius > 0)
                {
                    float cx = Mathf.Clamp(x + 0.5f, radius, size - radius), cy = Mathf.Clamp(y + 0.5f, radius, size - radius);
                    float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(cx, cy));
                    a = Mathf.Clamp01(radius - d + 0.5f);
                }
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        tex.SetPixels(px); tex.Apply();
        return UnityEngine.Sprite.Create(tex, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f), 100f, 0,
            SpriteMeshType.FullRect, new Vector4(radius, radius, radius, radius));
    }

    static Sprite MakeCircle(int size)
    {
        var tex = new Texture2D(size, size, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp };
        var px = new Color[size * size];
        float r = size * 0.5f;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(r, r)) / r;
                float a = d >= 1f ? 0f : Mathf.Clamp01((1f - d) * 3f) * Mathf.Lerp(1f, 0.35f, d);
                px[y * size + x] = new Color(1f, 1f, 1f, a);
            }
        tex.SetPixels(px); tex.Apply();
        return UnityEngine.Sprite.Create(tex, new UnityEngine.Rect(0, 0, size, size), new Vector2(0.5f, 0.5f));
    }

    /// <summary>Springy hover / press scale for buttons.</summary>
    public class Juice : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerDownHandler, IPointerUpHandler
    {
        float target = 1f;
        void Update()
        {
            float s = Mathf.Lerp(transform.localScale.x, target, 1f - Mathf.Exp(-Time.unscaledDeltaTime * 18f));
            transform.localScale = Vector3.one * s;
        }
        public void OnPointerEnter(PointerEventData e) => target = 1.07f;
        public void OnPointerExit(PointerEventData e) => target = 1f;
        public void OnPointerDown(PointerEventData e) => target = 0.93f;
        public void OnPointerUp(PointerEventData e) => target = 1.07f;
    }
}

/// <summary>On-screen touch controls feed the game through this (alongside the keyboard).</summary>
public static class TouchInput
{
    public static float Move, Aim, Spin;
    static bool down, up, cam;
    public static void PressThrow() => down = true;
    public static void ReleaseThrow() => up = true;
    public static void PressCam() => cam = true;
    public static bool ConsumeThrowDown() { bool d = down; down = false; return d; }
    public static bool ConsumeThrowUp() { bool u = up; up = false; return u; }
    public static bool ConsumeCam() { bool c = cam; cam = false; return c; }
}
