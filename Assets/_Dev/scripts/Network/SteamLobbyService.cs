using Steamworks;
using System;
using System.Collections.Generic;
using UnityEngine;

public class SteamLobbyService : MonoBehaviour
{
    public static SteamLobbyService I { get; private set; }

    const string KEY_HOST = "mirrorhost";    // SteamID хоста (lobby data)
    const string KEY_INGAME = "ingame";      // "1" = игра уже запущена (lobby data)
    const string KEY_HOSTUP = "hostup";      // member data хоста: сервер поднят
    const string KEY_PLATFORM = "platform";  // "VR" / "PC"
    const string KEY_READY = "ready";        // "1"
    const string KEY_VERSION = "version";    // защита от разных билдов
    const string PREF_LAST_LOBBY = "lastLobbyId";

    // ── Состояние ──
    public CSteamID LobbyId { get; private set; }
    public bool InLobby => LobbyId.IsValid() && LobbyId != CSteamID.Nil;
    public bool IsHost { get; private set; }
    public List<CSteamID> Members { get; } = new();

    public event Action<bool, string> OnJoined;          // joined ok + error
    public event Action OnMembersChanged;
    public event Action<string, string> OnChatMsg;       // (имя, текст)
    public event Action<ulong> OnGameStart;              // hostSteamId
    public event Action OnPartnerLeft;                   // для UI лобби
    public event Action<ulong> OnMemberLeft;             // для SessionService: кто именно вышел

    // ── Колбэки Steam ──
    Callback<LobbyDataUpdate_t> cbDataUpdate;
    Callback<LobbyCreated_t> cbCreated;
    Callback<GameLobbyJoinRequested_t> cbJoinReq;
    Callback<LobbyEnter_t> cbEnter;
    Callback<LobbyChatUpdate_t> cbUpdate;
    Callback<LobbyChatMsg_t> cbChat;
    Callback<LobbyGameCreated_t> cbGameCreated;

    int rejoinTries;

    void Awake()
    {
        if (I && I != this) { Destroy(gameObject); return; }
        I = this;

        if (!SteamManager.Initialized) return;
        cbDataUpdate = Callback<LobbyDataUpdate_t>.Create(OnDataUpdate);
        cbCreated = Callback<LobbyCreated_t>.Create(OnLobbyCreated);
        cbJoinReq = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
        cbEnter = Callback<LobbyEnter_t>.Create(OnLobbyEnter);
        cbUpdate = Callback<LobbyChatUpdate_t>.Create(OnChatUpdate);
        cbChat = Callback<LobbyChatMsg_t>.Create(OnChatMessage);
        cbGameCreated = Callback<LobbyGameCreated_t>.Create(OnGameCreated);
    }

    void Start()
    {
        // Клиент мог вылететь посреди игры: пробуем вернуться в прошлое лобби
        if (I == this && SteamManager.Initialized) TryRejoinLast();
    }

    // ════════════ Реконнект в лобби ════════════

    public void TryRejoinLast(int tries = 5)
    {
        if (InLobby) return;
        if (!ulong.TryParse(PlayerPrefs.GetString(PREF_LAST_LOBBY, ""), out var id) || id == 0) return;
        rejoinTries = tries;
        Debug.Log($"[SteamLobby] Пробуем вернуться в лобби {id}");
        JoinLobby(new CSteamID(id));
    }

    void RetryRejoin()
    {
        if (InLobby || rejoinTries <= 0) return;
        rejoinTries--;
        if (ulong.TryParse(PlayerPrefs.GetString(PREF_LAST_LOBBY, ""), out var id) && id != 0)
            JoinLobby(new CSteamID(id));
    }

    static void ForgetLastLobby()
    {
        PlayerPrefs.DeleteKey(PREF_LAST_LOBBY);
        PlayerPrefs.Save();
    }

    // ════════════ API ════════════

    public void SetHostUp() =>
        SteamMatchmaking.SetLobbyMemberData(LobbyId, KEY_HOSTUP, "1");

    public bool IsHostUp(ulong hostId) =>
        SteamMatchmaking.GetLobbyMemberData(LobbyId, new CSteamID(hostId), KEY_HOSTUP) == "1";

    public void InviteFriend(CSteamID friendId)
    {
        if (!InLobby)
        {
            Debug.LogError("[SteamLobby] Нельзя пригласить друга: ты не находишься в лобби.");
            return;
        }

        bool sent = SteamMatchmaking.InviteUserToLobby(LobbyId, friendId);
        Debug.Log($"[SteamLobby] Приглашение: FriendID={friendId.m_SteamID}, LobbyID={LobbyId.m_SteamID}, Sent={sent}");

        if (!sent)
            Debug.LogError("[SteamLobby] Steam не отправил приглашение. Проверь, что друг доступен и лобби действительно существует.");
    }

    public void CreateLobby()
    {
        SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, 2);
    }

    public void JoinLobby(CSteamID id)
    {
        SteamMatchmaking.JoinLobby(id);
    }

    // Осознанный выход: забываем лобби, чтобы не возвращаться в него автоматически
    public void LeaveLobby()
    {
        ForgetLastLobby();
        rejoinTries = 0;
        if (!InLobby) return;
        SteamMatchmaking.LeaveLobby(LobbyId);
        LobbyId = CSteamID.Nil;
        Members.Clear();
        IsHost = false;
    }

    public void SetMyData(string platform, bool ready)
    {
        if (!InLobby) return;
        SteamMatchmaking.SetLobbyMemberData(LobbyId, KEY_PLATFORM, platform);
        SteamMatchmaking.SetLobbyMemberData(LobbyId, KEY_READY, ready ? "1" : "0");
    }

    public void SendChat(string text)
    {
        if (!InLobby) return;
        var bytes = System.Text.Encoding.UTF8.GetBytes(text);
        SteamMatchmaking.SendLobbyChatMsg(LobbyId, bytes, bytes.Length);
    }

    // Запустить игру (только хост)
    public void StartGame()
    {
        if (!IsHost || !InLobby) return;
        var me = SteamUser.GetSteamID();

        // Эти данные нужны вернувшемуся клиенту, чтобы сразу зайти в идущую игру
        SteamMatchmaking.SetLobbyData(LobbyId, KEY_HOST, me.m_SteamID.ToString());
        SteamMatchmaking.SetLobbyData(LobbyId, KEY_INGAME, "1");
        SteamMatchmaking.SetLobbyGameServer(LobbyId, 0, 0, me);
    }

    public void OpenInviteOverlay()
    {
        if (!InLobby) return;
        SteamFriends.ActivateGameOverlayInviteDialog(LobbyId);
    }

    public string GetMemberPlatform(CSteamID id) =>
        SteamMatchmaking.GetLobbyMemberData(LobbyId, id, KEY_PLATFORM);

    public bool GetMemberReady(CSteamID id) =>
        SteamMatchmaking.GetLobbyMemberData(LobbyId, id, KEY_READY) == "1";

    public bool AllReady()
    {
        if (Members.Count < 2) return false;
        foreach (var m in Members)
            if (!GetMemberReady(m)) return false;
        return true;
    }

    // ════════════ Колбэки ════════════

    void OnDataUpdate(LobbyDataUpdate_t p)
    {
        // Срабатывает, когда любой участник меняет SetLobbyMemberData
        if (new CSteamID(p.m_ulSteamIDLobby) != LobbyId) return;
        OnMembersChanged?.Invoke();
    }

    void OnLobbyCreated(LobbyCreated_t p)
    {
        Debug.Log($"[SteamLobby] LobbyCreated: Result={p.m_eResult}, LobbyID={p.m_ulSteamIDLobby}");

        if (p.m_eResult != EResult.k_EResultOK)
        {
            Debug.LogError($"[SteamLobby] Создание лобби завершилось ошибкой: {p.m_eResult}");
            OnJoined?.Invoke(false, $"Steam error: {p.m_eResult}");
            return;
        }

        LobbyId = new CSteamID(p.m_ulSteamIDLobby);
        IsHost = true;
        SteamMatchmaking.SetLobbyData(LobbyId, KEY_VERSION, Application.version);
        RefreshMembers();
        OnJoined?.Invoke(true, "");
    }

    void OnJoinRequested(GameLobbyJoinRequested_t p)
    {
        if (InLobby) LeaveLobby();
        JoinLobby(p.m_steamIDLobby);
    }

    void OnLobbyEnter(LobbyEnter_t p)
    {
        var lobbyId = new CSteamID(p.m_ulSteamIDLobby);
        uint resp = p.m_EChatRoomEnterResponse;
        Debug.Log($"[SteamLobby] OnLobbyEnter: LobbyID={lobbyId.m_SteamID}, Response={resp}");

        if (resp != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
        {
            // Лобби «полное»: Steam ещё не заметил, что вылетевший клиент пропал. Пробуем снова.
            if (resp == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseFull && rejoinTries > 0)
            {
                Invoke(nameof(RetryRejoin), 3f);
                return;
            }

            rejoinTries = 0;
            ForgetLastLobby();
            string error = $"Steam отказал во входе. Response={resp}";
            Debug.LogError("[SteamLobby] " + error);
            OnJoined?.Invoke(false, error);
            return;
        }

        rejoinTries = 0;
        LobbyId = lobbyId;
        IsHost = SteamMatchmaking.GetLobbyOwner(LobbyId) == SteamUser.GetSteamID();
        RefreshMembers();

        // Клиент запоминает лобби: если игра вылетит, при следующем запуске вернёмся сюда
        if (!IsHost)
        {
            PlayerPrefs.SetString(PREF_LAST_LOBBY, LobbyId.m_SteamID.ToString());
            PlayerPrefs.Save();
        }

        OnJoined?.Invoke(true, "");

        // Игра в этом лобби уже идёт: сразу подключаемся (это и есть реконнект после вылета)
        if (!IsHost && SteamMatchmaking.GetLobbyData(LobbyId, KEY_INGAME) == "1"
            && ulong.TryParse(SteamMatchmaking.GetLobbyData(LobbyId, KEY_HOST), out var host) && host != 0)
        {
            Debug.Log($"[SteamLobby] Игра уже идёт, возвращаемся к хосту {host}");
            OnGameStart?.Invoke(host);
        }
    }

    void OnChatUpdate(LobbyChatUpdate_t p)
    {
        RefreshMembers();

        var changed = new CSteamID(p.m_ulSteamIDUserChanged);
        var state = (EChatMemberStateChange)p.m_rgfChatMemberStateChange;

        const EChatMemberStateChange leftMask =
            EChatMemberStateChange.k_EChatMemberStateChangeDisconnected |
            EChatMemberStateChange.k_EChatMemberStateChangeLeft |
            EChatMemberStateChange.k_EChatMemberStateChangeKicked;

        if ((state & leftMask) != 0 && changed != SteamUser.GetSteamID())
        {
            OnMemberLeft?.Invoke(changed.m_SteamID);
            OnPartnerLeft?.Invoke();
        }

        OnMembersChanged?.Invoke();
    }

    void OnChatMessage(LobbyChatMsg_t p)
    {
        var buf = new byte[4096];
        int len = SteamMatchmaking.GetLobbyChatEntry(
            LobbyId, (int)p.m_iChatID, out CSteamID sender, buf, buf.Length, out _);
        string text = System.Text.Encoding.UTF8.GetString(buf, 0, len);
        string name = SteamFriends.GetFriendPersonaName(sender);
        OnChatMsg?.Invoke(name, text);
    }

    void OnGameCreated(LobbyGameCreated_t p)
    {
        string s = SteamMatchmaking.GetLobbyData(LobbyId, KEY_HOST);
        ulong host = ulong.TryParse(s, out var h) ? h : p.m_ulSteamIDGameServer;
        OnGameStart?.Invoke(host);
    }

    void RefreshMembers()
    {
        Members.Clear();
        int n = SteamMatchmaking.GetNumLobbyMembers(LobbyId);
        for (int i = 0; i < n; i++)
            Members.Add(SteamMatchmaking.GetLobbyMemberByIndex(LobbyId, i));
    }
}