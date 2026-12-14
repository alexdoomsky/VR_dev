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

    [Tooltip("Не пускать в лобби игрока с той же платформой (ПК+ПК, VR+VR)")]
    [SerializeField] bool enforceDifferentPlatforms = true;

    [Tooltip("Хостом сессии всегда становится игрок на ПК, независимо от того, кто создал лобби")]
    [SerializeField] bool hostMustBePc = true;

    // ── Состояние ──
    public CSteamID LobbyId { get; private set; }
    public bool InLobby => LobbyId.IsValid() && LobbyId != CSteamID.Nil;
    public bool IsHost { get; private set; }
    public List<CSteamID> Members { get; } = new();

    // Игрок выбрал платформу (LobbyScreen.Open ставит true, выход в меню сбрасывает).
    // Пока false, приглашения из Steam НЕ принимаются сразу, а ждут в PendingLobby.
    public bool PlatformChosen { get; set; }

    // Лобби, куда позвали (приглашение / запуск из Steam), но платформа ещё не выбрана
    public CSteamID PendingLobby { get; private set; }
    public bool HasPendingJoin => PendingLobby.IsValid() && PendingLobby != CSteamID.Nil;

    // Есть сохранённое лобби с прерванной игрой (вылет клиента)
    public bool HasRejoinCandidate => TryGetSavedLobby(out _);

    public event Action<bool, string> OnJoined;          // joined ok + error
    public event Action OnMembersChanged;
    public event Action<string, string> OnChatMsg;       // (имя, текст)
    public event Action<ulong> OnGameStart;              // hostSteamId
    public event Action OnPartnerLeft;                   // для UI лобби
    public event Action<ulong> OnMemberLeft;             // для SessionService: кто именно вышел
    public event Action OnPendingJoin;                   // меню может показать «выберите платформу, чтобы войти»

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
        if (I != this) return;

        // Игру запустили из Steam по приглашению: Steam передаёт "+connect_lobby <id>".
        // Входим не сразу, а после выбора платформы.
        var args = Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
        {
            if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out var id) && id != 0)
            {
                PendingLobby = new CSteamID(id);
                OnPendingJoin?.Invoke();
                break;
            }
        }
    }

    // ════════════ Вход в лобби / возврат ════════════

    // Войти в лобби, куда звали (вызывается, когда платформа уже выбрана)
    public void JoinPending()
    {
        if (!HasPendingJoin) return;
        var id = PendingLobby;
        PendingLobby = CSteamID.Nil;
        SwitchTo(id);
    }

    // Вернуться в сохранённое лобби (после вылета). Вызывать только по решению игрока.
    public void RejoinLast(int tries = 5)
    {
        if (InLobby || !TryGetSavedLobby(out var id)) return;
        rejoinTries = tries;
        Debug.Log($"[SteamLobby] Возвращаемся в лобби {id.m_SteamID}");
        JoinLobby(id);
    }

    // Игрок отказался возвращаться
    public void DeclineRejoin() => ForgetLastLobby();

    void RetryRejoin()
    {
        if (InLobby || rejoinTries <= 0) return;
        rejoinTries--;
        if (TryGetSavedLobby(out var id)) JoinLobby(id);
    }

    static bool TryGetSavedLobby(out CSteamID id)
    {
        id = CSteamID.Nil;
        if (!ulong.TryParse(PlayerPrefs.GetString(PREF_LAST_LOBBY, ""), out var v) || v == 0) return false;
        id = new CSteamID(v);
        return true;
    }

    static void ForgetLastLobby()
    {
        PlayerPrefs.DeleteKey(PREF_LAST_LOBBY);
        PlayerPrefs.Save();
    }

    void SwitchTo(CSteamID id)
    {
        if (InLobby) LeaveCurrent();
        JoinLobby(id);
    }

    void LeaveCurrent()
    {
        SteamMatchmaking.LeaveLobby(LobbyId);
        LobbyId = CSteamID.Nil;
        Members.Clear();
        IsHost = false;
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

    // Осознанный выход: забываем лобби и отложенные приглашения
    public void LeaveLobby()
    {
        ForgetLastLobby();
        rejoinTries = 0;
        PendingLobby = CSteamID.Nil;
        if (!InLobby) return;
        LeaveCurrent();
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

    // Запустить игру (только владелец лобби). Возвращает null при успехе, иначе текст ошибки.
    // Хостом сессии (Mirror) становится игрок на ПК, даже если лобби создал VR-игрок.
    public string StartGame()
    {
        if (!IsHost || !InLobby) return "Запускать игру может только владелец лобби.";

        CSteamID sessionHost = SteamUser.GetSteamID();

        if (hostMustBePc)
        {
            bool found = false;
            foreach (var m in Members)
            {
                if (string.Equals(GetMemberPlatform(m), "PC", StringComparison.OrdinalIgnoreCase))
                {
                    sessionHost = m;
                    found = true;
                    break;
                }
            }
            if (!found) return "В лобби нет игрока на ПК: хостом игры должен быть ПК.";
        }

        // Эти данные нужны и клиенту, и вернувшемуся после вылета игроку
        SteamMatchmaking.SetLobbyData(LobbyId, KEY_HOST, sessionHost.m_SteamID.ToString());
        SteamMatchmaking.SetLobbyData(LobbyId, KEY_INGAME, "1");
        SteamMatchmaking.SetLobbyGameServer(LobbyId, 0, 0, sessionHost);
        return null;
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
        // Идёт игра: приглашения не трогаем
        if (SessionService.I && SessionService.I.InGame)
        {
            Debug.Log("[SteamLobby] Приглашение проигнорировано: идёт игра");
            return;
        }

        // Платформа ещё не выбрана: запоминаем и ждём выбора
        if (!PlatformChosen)
        {
            PendingLobby = p.m_steamIDLobby;
            Debug.Log("[SteamLobby] Приглашение отложено до выбора платформы");
            OnPendingJoin?.Invoke();
            return;
        }

        PendingLobby = CSteamID.Nil;
        SwitchTo(p.m_steamIDLobby);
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
            string error = resp == (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseDoesntExist
                ? "Лобби больше не существует."
                : $"Steam отказал во входе. Response={resp}";
            Debug.LogWarning("[SteamLobby] " + error);
            OnJoined?.Invoke(false, error);
            return;
        }

        rejoinTries = 0;
        LobbyId = lobbyId;
        var owner = SteamMatchmaking.GetLobbyOwner(LobbyId);
        IsHost = owner == SteamUser.GetSteamID();
        RefreshMembers();

        // Запрет входа с одинаковой платформой (ПК+ПК, VR+VR)
        if (!IsHost && enforceDifferentPlatforms)
        {
            string theirs = SteamMatchmaking.GetLobbyMemberData(LobbyId, owner, KEY_PLATFORM);
            string mine = GameSettings.Mode.ToString();
            if (!string.IsNullOrEmpty(theirs) && string.Equals(theirs, mine, StringComparison.OrdinalIgnoreCase))
            {
                LeaveCurrent();
                ForgetLastLobby();
                OnJoined?.Invoke(false, $"В этом лобби уже есть игрок на {theirs}. Выберите другую платформу.");
                return;
            }
        }

        // VR-игрок (он же клиент сессии) запоминает лобби, даже если сам его создал:
        // если игра вылетит, при следующем запуске предложим вернуться
        if (GameSettings.IsVR)
        {
            PlayerPrefs.SetString(PREF_LAST_LOBBY, LobbyId.m_SteamID.ToString());
            PlayerPrefs.Save();
        }

        OnJoined?.Invoke(true, "");

        // Игра в этом лобби уже идёт: сразу подключаемся (реконнект после вылета)
        if (SteamMatchmaking.GetLobbyData(LobbyId, KEY_INGAME) == "1"
            && ulong.TryParse(SteamMatchmaking.GetLobbyData(LobbyId, KEY_HOST), out var host)
            && host != 0 && host != SteamUser.GetSteamID().m_SteamID)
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