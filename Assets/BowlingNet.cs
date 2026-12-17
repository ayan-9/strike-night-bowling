using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Netcode;
using Unity.Netcode.Transports.UTP;
using Unity.Services.Authentication;
using Unity.Services.Core;
using Unity.Services.Relay;
using Unity.Services.Relay.Models;
using UnityEngine;

/// <summary>
/// Online play over the internet: Unity Relay (join codes, no port forwarding) + Netcode for GameObjects
/// custom messages. Turn-based, thrower-authoritative: the player whose turn it is simulates the physics and
/// streams ball/pin snapshots; the host relays everything; every peer applies the same roll results, so the
/// scoreboard stays identical everywhere.
/// </summary>
public class BowlingNet : MonoBehaviour
{
    public enum State { Offline, Busy, Lobby, InGame }
    public const int MaxPlayers = 4;
    const string Channel = "BOWL";
    const string RelayProtocol = "wss";

    enum M : byte { Hello, Lobby, Start, Seats, Aim, Roll, Snap, Fx, Result }

    public State state { get; private set; } = State.Offline;
    public string Status { get; private set; } = "";
    public string JoinCode { get; private set; } = "";
    public bool Online => state == State.Lobby || state == State.InGame;
    public bool IsHost => nm != null && nm.IsServer && Online;
    public ulong LocalId => nm != null ? nm.LocalClientId : 0;

    public readonly List<ulong> lobbyIds = new List<ulong>();
    public readonly List<string> lobbyNames = new List<string>();
    public int LobbyVersion { get; private set; }

    BowlingSandbox game;
    NetworkManager nm;
    UnityTransport utp;
    string myName = "PLAYER";
    bool handlersRegistered;

    public void Init(BowlingSandbox g)
    {
        game = g;
        Application.runInBackground = true;   // keep streaming while the window is unfocused
    }

    // ================================================================== connect

    async Task SignIn()
    {
        if (UnityServices.State != ServicesInitializationState.Initialized)
        {
            // random profile so two copies on one PC get different player ids
            var opts = new InitializationOptions().SetProfile("p" + UnityEngine.Random.Range(0, 1 << 30));
            await UnityServices.InitializeAsync(opts);
        }
        if (!AuthenticationService.Instance.IsSignedIn)
            await AuthenticationService.Instance.SignInAnonymouslyAsync();
    }

    void EnsureNetworkManager()
    {
        if (nm != null) return;
        var go = new GameObject("NetworkManager");
        go.SetActive(false);
        utp = go.AddComponent<UnityTransport>();
        utp.UseWebSockets = true;   // secure WebSockets everywhere so browser (WebGL) and desktop players can share rooms
        nm = go.AddComponent<NetworkManager>();
        nm.NetworkConfig = new NetworkConfig
        {
            NetworkTransport = utp,
            ConnectionApproval = true,
            EnableSceneManagement = false,
        };
        go.SetActive(true);
        nm.ConnectionApprovalCallback = Approve;
        nm.OnClientConnectedCallback += OnConnected;
        nm.OnClientDisconnectCallback += OnDisconnected;
        nm.OnTransportFailure += () => Leave("Connection lost");
    }

    static string CleanName(string n)
    {
        n = string.IsNullOrWhiteSpace(n) ? "PLAYER" : n.Trim().ToUpperInvariant();
        return n.Length > 12 ? n.Substring(0, 12) : n;
    }

    public async void Host(string playerName)
    {
        if (state != State.Offline) return;
        myName = CleanName(playerName);
        state = State.Busy; Status = "Connecting to Unity servers...";
        try
        {
            await SignIn();
            Status = "Creating room...";
            Allocation alloc = await RelayService.Instance.CreateAllocationAsync(MaxPlayers - 1);
            JoinCode = await RelayService.Instance.GetJoinCodeAsync(alloc.AllocationId);
            EnsureNetworkManager();
            utp.SetRelayServerData(alloc.ToRelayServerData(RelayProtocol));
            if (!nm.StartHost()) throw new Exception("Could not start host");
            RegisterHandlers();
            lobbyIds.Clear(); lobbyNames.Clear();
            lobbyIds.Add(NetworkManager.ServerClientId); lobbyNames.Add(myName);
            LobbyVersion++;
            state = State.Lobby; Status = "Share the code with your friends";
        }
        catch (Exception e) { Fail(e); }
    }

    public async void Join(string code, string playerName)
    {
        if (state != State.Offline) return;
        code = (code ?? "").Trim().ToUpperInvariant();
        if (code.Length < 4) { Status = "Enter the join code first"; return; }
        myName = CleanName(playerName);
        state = State.Busy; Status = "Connecting to Unity servers...";
        try
        {
            await SignIn();
            Status = "Joining room " + code + "...";
            JoinAllocation ja = await RelayService.Instance.JoinAllocationAsync(code);
            JoinCode = code;
            EnsureNetworkManager();
            utp.SetRelayServerData(ja.ToRelayServerData(RelayProtocol));
            if (!nm.StartClient()) throw new Exception("Could not start client");
            RegisterHandlers();
        }
        catch (Exception e) { Fail(e); }
    }

    void Fail(Exception e)
    {
        Debug.LogWarning("[BowlingNet] " + e);
        string msg = e.Message;
        if (msg.Contains("project") || msg.Contains("Project") || msg.Contains("cloud"))
            msg = "Link the project to Unity Cloud first (Edit > Project Settings > Services)";
        else if (e is RelayServiceException) msg = "Room not found - check the code";
        Leave(msg);
    }

    public void Leave(string reason = "")
    {
        if (nm != null && nm.IsListening) nm.Shutdown();
        handlersRegistered = false;
        bool wasOnline = state != State.Offline;
        state = State.Offline;
        Status = reason;
        JoinCode = "";
        lobbyIds.Clear(); lobbyNames.Clear();
        LobbyVersion++;
        if (wasOnline && game != null) game.OnLeftOnline();
    }

    void OnDestroy() { if (nm != null && nm.IsListening) nm.Shutdown(); }

    void Approve(NetworkManager.ConnectionApprovalRequest req, NetworkManager.ConnectionApprovalResponse res)
    {
        bool self = req.ClientNetworkId == NetworkManager.ServerClientId;
        bool ok = self || (state == State.Lobby && nm.ConnectedClientsIds.Count < MaxPlayers);
        res.Approved = ok;
        res.CreatePlayerObject = false;
        if (!ok) res.Reason = state == State.InGame ? "That game already started" : "That room is full";
    }

    void OnConnected(ulong id)
    {
        if (!nm.IsServer && id == nm.LocalClientId)
        {
            state = State.Lobby; Status = "Waiting for the host to start...";
            using var w = Begin(M.Hello);
            w.WriteValueSafe(myName);
            Send(w, true);
        }
    }

    void OnDisconnected(ulong id)
    {
        if (nm == null) return;
        if (!nm.IsServer)
        {
            if (state == State.Offline) return;
            string r = nm.DisconnectReason;
            Leave(string.IsNullOrEmpty(r) ? (state == State.Busy ? "Could not connect" : "The host left the game") : r);
            return;
        }
        int i = lobbyIds.IndexOf(id);
        if (i < 0) return;
        string who = lobbyNames[i];
        lobbyIds.RemoveAt(i); lobbyNames.RemoveAt(i);
        LobbyVersion++;
        if (state == State.Lobby) BroadcastLobby();
        else if (state == State.InGame)
        {
            var owners = game.ReassignSeats(id, NetworkManager.ServerClientId, who);
            using var w = Begin(M.Seats);
            WriteIds(w, owners);
            Send(w, true);
        }
    }

    // ================================================================== lobby / start

    void BroadcastLobby()
    {
        using var w = Begin(M.Lobby);
        w.WriteValueSafe(lobbyIds.Count);
        for (int i = 0; i < lobbyIds.Count; i++) { w.WriteValueSafe(lobbyIds[i]); w.WriteValueSafe(lobbyNames[i]); }
        Send(w, true);
    }

    /// <summary>Host only: start (or restart) the match with everyone in the lobby.</summary>
    public void HostStart()
    {
        if (!IsHost) return;
        var names = lobbyNames.ToArray();
        var ids = lobbyIds.ToArray();
        using (var w = Begin(M.Start))
        {
            w.WriteValueSafe(names.Length);
            for (int i = 0; i < names.Length; i++) { w.WriteValueSafe(names[i]); w.WriteValueSafe(ids[i]); }
            Send(w, true);
        }
        state = State.InGame;
        game.StartOnline(names, ids);
    }

    // ================================================================== gameplay messages (sent by the thrower)

    public void SendAim(float x, float aim, float spin, float power, bool charging)
    {
        using var w = Begin(M.Aim);
        w.WriteValueSafe(x); w.WriteValueSafe(aim); w.WriteValueSafe(spin); w.WriteValueSafe(power); w.WriteValueSafe(charging);
        Send(w, false);
    }

    public void SendRoll(float x, float aim, float spin, float power)
    {
        using var w = Begin(M.Roll);
        w.WriteValueSafe(x); w.WriteValueSafe(aim); w.WriteValueSafe(spin); w.WriteValueSafe(power);
        Send(w, true);
    }

    public void SendSnapshot(Vector3[] pos, Quaternion[] rot, float timeScale)
    {
        using var w = Begin(M.Snap);
        w.WriteValueSafe(timeScale);
        w.WriteValueSafe((byte)pos.Length);
        for (int i = 0; i < pos.Length; i++) { w.WriteValueSafe(pos[i]); w.WriteValueSafe(rot[i]); }
        Send(w, false);
    }

    public void SendFx(byte kind, Vector3 point, float strength)
    {
        using var w = Begin(M.Fx);
        w.WriteValueSafe(kind); w.WriteValueSafe(point); w.WriteValueSafe(strength);
        Send(w, kind == 0);
    }

    public void SendResult(int knocked, int standing, int standingBefore, bool gutter, int standingMask, Vector3[] pos, Quaternion[] rot)
    {
        using var w = Begin(M.Result);
        w.WriteValueSafe(knocked); w.WriteValueSafe(standing); w.WriteValueSafe(standingBefore);
        w.WriteValueSafe(gutter); w.WriteValueSafe(standingMask);
        w.WriteValueSafe((byte)pos.Length);
        for (int i = 0; i < pos.Length; i++) { w.WriteValueSafe(pos[i]); w.WriteValueSafe(rot[i]); }
        Send(w, true);
    }

    // ================================================================== transport helpers

    static FastBufferWriter Begin(M type)
    {
        var w = new FastBufferWriter(64, Allocator.Temp, 1200);
        w.WriteValueSafe((byte)type);
        return w;
    }

    static void WriteIds(FastBufferWriter w, ulong[] ids)
    {
        w.WriteValueSafe(ids.Length);
        foreach (var id in ids) w.WriteValueSafe(id);
    }

    void Send(FastBufferWriter w, bool reliable, ulong except = ulong.MaxValue)
    {
        if (nm == null || !nm.IsListening) return;
        var d = reliable ? NetworkDelivery.ReliableSequenced : NetworkDelivery.UnreliableSequenced;
        var cmm = nm.CustomMessagingManager;
        if (nm.IsServer)
        {
            foreach (var id in nm.ConnectedClientsIds)
                if (id != NetworkManager.ServerClientId && id != except)
                    cmm.SendNamedMessage(Channel, id, w, d);
        }
        else cmm.SendNamedMessage(Channel, NetworkManager.ServerClientId, w, d);
    }

    void RegisterHandlers()
    {
        if (handlersRegistered) return;
        nm.CustomMessagingManager.RegisterNamedMessageHandler(Channel, OnMessage);
        handlersRegistered = true;
    }

    void OnMessage(ulong sender, FastBufferReader r)
    {
        byte[] raw = r.ToArray();
        r.ReadValueSafe(out byte tb);
        var type = (M)tb;

        // host relays gameplay traffic from one client to all the others
        if (nm.IsServer && sender != NetworkManager.ServerClientId && type >= M.Aim)
        {
            using var fw = new FastBufferWriter(raw.Length, Allocator.Temp);
            fw.WriteBytesSafe(raw);
            bool reliable = type == M.Roll || type == M.Result || (type == M.Fx && raw.Length > 1 && raw[1] == 0);
            Send(fw, reliable, sender);
        }

        switch (type)
        {
            case M.Hello:
                if (!nm.IsServer) break;
                r.ReadValueSafe(out string n);
                if (!lobbyIds.Contains(sender)) { lobbyIds.Add(sender); lobbyNames.Add(CleanName(n)); LobbyVersion++; }
                BroadcastLobby();
                break;

            case M.Lobby:
            {
                r.ReadValueSafe(out int c);
                lobbyIds.Clear(); lobbyNames.Clear();
                for (int i = 0; i < c; i++) { r.ReadValueSafe(out ulong id); r.ReadValueSafe(out string nn); lobbyIds.Add(id); lobbyNames.Add(nn); }
                LobbyVersion++;
                break;
            }

            case M.Start:
            {
                r.ReadValueSafe(out int c);
                var names = new string[c]; var ids = new ulong[c];
                for (int i = 0; i < c; i++) { r.ReadValueSafe(out names[i]); r.ReadValueSafe(out ids[i]); }
                state = State.InGame;
                game.StartOnline(names, ids);
                break;
            }

            case M.Seats:
            {
                r.ReadValueSafe(out int c);
                var ids = new ulong[c];
                for (int i = 0; i < c; i++) r.ReadValueSafe(out ids[i]);
                game.SetSeatOwners(ids);
                break;
            }

            case M.Aim:
            {
                r.ReadValueSafe(out float x); r.ReadValueSafe(out float a); r.ReadValueSafe(out float s);
                r.ReadValueSafe(out float p); r.ReadValueSafe(out bool ch);
                game.NetAim(x, a, s, p, ch);
                break;
            }

            case M.Roll:
            {
                r.ReadValueSafe(out float x); r.ReadValueSafe(out float a); r.ReadValueSafe(out float s); r.ReadValueSafe(out float p);
                game.NetRoll(x, a, s, p);
                break;
            }

            case M.Snap:
            {
                r.ReadValueSafe(out float ts);
                ReadPoses(r, out var pos, out var rot);
                game.NetSnapshot(pos, rot, ts);
                break;
            }

            case M.Fx:
            {
                r.ReadValueSafe(out byte k); r.ReadValueSafe(out Vector3 pt); r.ReadValueSafe(out float st);
                game.NetFx(k, pt, st);
                break;
            }

            case M.Result:
            {
                r.ReadValueSafe(out int kn); r.ReadValueSafe(out int sd); r.ReadValueSafe(out int sb);
                r.ReadValueSafe(out bool gt); r.ReadValueSafe(out int mask);
                ReadPoses(r, out var pos, out var rot);
                game.NetResult(kn, sd, sb, gt, mask, pos, rot);
                break;
            }
        }
    }

    static void ReadPoses(FastBufferReader r, out Vector3[] pos, out Quaternion[] rot)
    {
        r.ReadValueSafe(out byte n);
        pos = new Vector3[n]; rot = new Quaternion[n];
        for (int i = 0; i < n; i++) { r.ReadValueSafe(out pos[i]); r.ReadValueSafe(out rot[i]); }
    }
}
