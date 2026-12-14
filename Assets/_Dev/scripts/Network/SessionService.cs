using System;
using System.Collections;
using Mirror;
using Steamworks;
using UnityEngine;
using UnityEngine.SceneManagement;

// Порядок: Steam-лобби -> старт -> каждый грузит СВОЮ сцену -> хост (ПК) StartHost -> клиент (VR) StartClient
// -> оба NetPlayer на месте -> хост спавнит TankLink (владелец = VR) -> игра.
//
// РЕКОННЕКТ:
//  * Вылетел/отвалился VR-клиент  -> хост остаётся в игре, показывает «ждём партнёра», а когда клиент
//    вернулся (тот же процесс или перезапуск через лобби), спавнит TankLink заново.
//  * У клиента пропала связь      -> клиент сам пытается переподключиться (clientReconnectGrace).
//  * Вылетел хост                 -> клиент уходит в меню (без хоста сессии нет).
public class SessionService : MonoBehaviour
{
    public static SessionService I { get; private set; }
    public static string MenuMessage;   // можно показать в меню после возврата

    // Текст для HUD: «Партнёр отключился...», «Переподключение...». null/пусто = всё хорошо.
    public static string Status { get; private set; }
    public static event Action<string> OnStatusChanged;

    [Header("Сцены (все в Build Settings)")]
    [SerializeField] string vrScene = "Tank_VR";
    [SerializeField] string pcScene = "Tank_PC";
    [SerializeField] string menuScene = "MainMenu";
    [Tooltip("Общая карта, если вынесена в отдельную сцену. Пусто = карта лежит внутри Tank_VR/Tank_PC.")]
    [SerializeField] string levelScene = "";

    [Header("Сеть")]
    [SerializeField] NetworkManager networkManager;   // перетащи сюда в Inspector на NetworkRoot
    [SerializeField] GameObject linkPrefab;
    [SerializeField] float hostWaitTimeout = 90f;
    [SerializeField] float connectTimeout = 30f;
    [SerializeField] float partnerTimeout = 120f;     // первый вход в игру
    [Tooltip("Хост = ПК, клиент = VR. Выключи для тестов в одиночку.")]
    [SerializeField] bool enforcePlatforms = true;

    [Header("Реконнект")]
    [Tooltip("Сколько хост ждёт вернувшегося партнёра, прежде чем выйти в меню")]
    [SerializeField] float hostWaitForPartnerGrace = 180f;
    [Tooltip("Сколько клиент пытается переподключиться к хосту")]
    [SerializeField] float clientReconnectGrace = 90f;
    [SerializeField] bool showDebugOverlay = true;    // простой IMGUI-текст, пока нет своего HUD

    NetworkManager net;
    Coroutine co;
    bool inGame, waitOk, reconnectOk;
    ulong curHostId;
    GUIStyle overlayStyle;

    public bool InGame => inGame;

    void Awake()
    {
        if (I && I != this) { Destroy(gameObject); return; }
        I = this;
    }

    void Start()
    {
        if (I != this) return;
        var lobby = SteamLobbyService.I;
        if (!lobby) return;
        lobby.OnGameStart += OnGameStart;
        lobby.OnMemberLeft += OnMemberLeft;
    }

    void OnDestroy()
    {
        if (I != this) return;
        var lobby = SteamLobbyService.I;
        if (!lobby) return;
        lobby.OnGameStart -= OnGameStart;
        lobby.OnMemberLeft -= OnMemberLeft;
    }

    // Кнопка «Старт» у владельца лобби
    // null = игра запущена, иначе текст, почему нельзя начать
    public string HostGame() => SteamLobbyService.I.StartGame();

    void OnGameStart(ulong hostSteamId)
    {
        if (inGame) return;   // Steam может прислать событие дважды
        inGame = true;
        curHostId = hostSteamId;
        co = StartCoroutine(Run(hostSteamId));
    }

    // Выход из Steam-лобби. Хост выход клиента игнорирует (ждёт возвращения).
    // Клиент уходит только если из лобби вышел именно ХОСТ.
    void OnMemberLeft(ulong steamId)
    {
        if (!inGame) return;
        if (steamId == curHostId && steamId != SteamUser.GetSteamID().m_SteamID)
            LeaveSession("Хост вышел из игры");
    }

    IEnumerator Run(ulong hostId)
    {
        ulong me = SteamUser.GetSteamID().m_SteamID;
        bool isHost = hostId == me;
        Debug.Log($"[Session] Run: hostId={hostId}, я={me}, isHost={isHost}, mode={GameSettings.Mode}");

        net = networkManager;
        if (!net) net = GetComponent<NetworkManager>();
        if (!net) net = FindFirstObjectByType<NetworkManager>();
        if (!net) { LeaveSession("NetworkManager не найден: проверь префаб NetworkRoot"); yield break; }
        if (isHost && !linkPrefab) { LeaveSession("В SessionService не назначен префаб TankLink"); yield break; }

        if (enforcePlatforms)
        {
            if (isHost && GameSettings.IsVR) { LeaveSession("Хостом должен быть игрок на ПК"); yield break; }
            if (!isHost && !GameSettings.IsVR) { LeaveSession("Клиентом должен быть VR-игрок"); yield break; }
        }

        // 1. Своя сцена
        yield return SceneManager.LoadSceneAsync(GameSettings.IsVR ? vrScene : pcScene);
        if (!string.IsNullOrEmpty(levelScene))
        {
            yield return SceneManager.LoadSceneAsync(levelScene, LoadSceneMode.Additive);
            SceneManager.SetActiveScene(SceneManager.GetSceneByName(levelScene));
        }

        // 2. Подключение
        if (isHost)
        {
            net.StartHost();
            SteamLobbyService.I.SetHostUp();

            yield return Wait(() => NetPlayer.All.Count >= 2, partnerTimeout);
            if (!waitOk) { LeaveSession("Второй игрок не подключился"); yield break; }

            SpawnLink();
            yield return HostLoop();
        }
        else
        {
            yield return Wait(() => SteamLobbyService.I.IsHostUp(hostId) || HostGone(hostId), hostWaitTimeout);
            if (HostGone(hostId)) { LeaveSession("Хост вышел из игры"); yield break; }
            if (!waitOk) { LeaveSession("Хост не запустил игру"); yield break; }

            if (!ConnectOnce(hostId)) { LeaveSession(ClientFailText(hostId, "Не удалось подключиться к хосту")); yield break; }
            yield return Wait(() => NetworkClient.isConnected || HostGone(hostId), connectTimeout);
            if (!waitOk || !NetworkClient.isConnected) { LeaveSession(ClientFailText(hostId, "Не удалось подключиться к хосту")); yield break; }

            // Если связь оборвалась уже здесь, дальше её подхватит ClientLoop (переподключение)
            yield return Wait(() => TankLink.Instance != null || !NetworkClient.isConnected || HostGone(hostId), connectTimeout);
            if (HostGone(hostId)) { LeaveSession("Хост вышел из игры"); yield break; }
            if (!waitOk) { LeaveSession("Связь с танком не установлена"); yield break; }

            yield return ClientLoop(hostId);
        }
    }

    // ───────────── ХОСТ: игра идёт, партнёр может отваливаться и возвращаться ─────────────
    IEnumerator HostLoop()
    {
        float awaySince = -1f;

        while (true)
        {
            if (!NetworkServer.active)
            {
                LeaveSession("Сервер остановлен");
                yield break;
            }

            if (NetPlayer.All.Count >= 2)
            {
                if (awaySince >= 0f) { awaySince = -1f; SetStatus(null); }

                // TankLink умирает вместе с соединением клиента, при возврате спавним новый
                if (!TankLink.Instance) SpawnLink();
            }
            else
            {
                if (awaySince < 0f) awaySince = Time.unscaledTime;
                float left = hostWaitForPartnerGrace - (Time.unscaledTime - awaySince);
                if (left <= 0f)
                {
                    LeaveSession("Партнёр не вернулся");
                    yield break;
                }
                SetStatus($"Партнёр отключился. Ждём возвращения... {Mathf.CeilToInt(left)} с");
            }
            yield return null;
        }
    }

    // ───────────── КЛИЕНТ: при разрыве пытаемся переподключиться ─────────────
    IEnumerator ClientLoop(ulong hostId)
    {
        while (true)
        {
            if (!NetworkClient.isConnected)
            {
                if (HostGone(hostId)) { LeaveSession("Хост вышел из игры"); yield break; }

                yield return ClientReconnect(hostId);
                if (!reconnectOk)
                {
                    LeaveSession(ClientFailText(hostId, "Не удалось переподключиться к хосту"));
                    yield break;
                }
            }
            yield return null;
        }
    }

    IEnumerator ClientReconnect(ulong hostId)
    {
        reconnectOk = false;
        float deadline = Time.unscaledTime + clientReconnectGrace;
        int attempt = 0;

        while (Time.unscaledTime < deadline)
        {
            if (HostGone(hostId)) break;   // хоста в лобби нет: смысла повторять нет
            attempt++;
            SetStatus($"Связь потеряна. Переподключение (попытка {attempt})...");

            if (NetworkClient.active) net.StopClient();
            NetPlayer.All.Clear();
            yield return new WaitForSecondsRealtime(1f);

            if (!ConnectOnce(hostId)) continue;

            // ждём и соединения, и появления нового TankLink
            yield return Wait(() => NetworkClient.isConnected && TankLink.Instance != null, connectTimeout);
            if (waitOk)
            {
                reconnectOk = true;
                SetStatus(null);
                yield break;
            }
        }
        SetStatus(null);
    }

    bool ConnectOnce(ulong hostId)
    {
        net.networkAddress = hostId.ToString();   // FizzySteamworks: адрес = SteamID хоста
        net.StartClient();
        return NetworkClient.active;
    }

    void SpawnLink()
    {
        var vr = NetPlayer.All.Find(p => !p.isLocalPlayer);   // владелец = VR-игрок (клиент)
        if (vr == null || vr.connectionToClient == null) return;

        // Появляемся там, где стоит ПК-танк, чтобы он не «прыгнул» до первого пакета от VR
        var follower = FindFirstObjectByType<HullFollower>();
        Vector3 pos = follower ? follower.transform.position : Vector3.zero;
        Quaternion rot = follower ? follower.transform.rotation : Quaternion.identity;

        var link = Instantiate(linkPrefab, pos, rot);
        NetworkServer.Spawn(link, vr.connectionToClient);
        Debug.Log("[Session] TankLink заспавнен");
    }

    // Хост уже не в Steam-лобби (вышел или вылетел). Если мы сами не в лобби, считаем, что не знаем.
    static bool HostGone(ulong hostId)
    {
        var l = SteamLobbyService.I;
        if (!l || !l.InLobby) return false;
        return !l.Members.Contains(new CSteamID(hostId));
    }

    // Если хост ушёл, говорим об этом прямо, а не «не удалось подключиться»
    static string ClientFailText(ulong hostId, string fallback) =>
        HostGone(hostId) ? "Хост вышел из игры" : fallback;

    IEnumerator Wait(Func<bool> condition, float timeout)
    {
        waitOk = false;
        for (float t = 0f; t < timeout; t += Time.unscaledDeltaTime)
        {
            if (condition()) { waitOk = true; yield break; }
            yield return null;
        }
    }

    static void SetStatus(string s)
    {
        if (Status == s) return;
        Status = s;
        OnStatusChanged?.Invoke(s);
    }

    public void LeaveSession(string message = null)
    {
        if (co != null) { StopCoroutine(co); co = null; }
        inGame = false;
        curHostId = 0;
        SetStatus(null);

        // Сначала выходим из лобби: партнёр узнаёт об уходе хоста вместе с разрывом связи
        if (SteamLobbyService.I)
        {
            SteamLobbyService.I.LeaveLobby();
            SteamLobbyService.I.PlatformChosen = false;   // в меню платформу выбирают заново
        }

        var nm = NetworkManager.singleton;
        if (nm)
        {
            if (NetworkServer.active && NetworkClient.active) nm.StopHost();
            else if (NetworkClient.active) nm.StopClient();
            else if (NetworkServer.active) nm.StopServer();
        }
        NetPlayer.All.Clear();

        MenuMessage = message;
        SceneManager.LoadScene(menuScene);
    }

    // Временный оверлей (на ПК виден сразу; для VR подпишись на OnStatusChanged в своём HUD)
    void OnGUI()
    {
        if (!showDebugOverlay || string.IsNullOrEmpty(Status)) return;
        if (overlayStyle == null)
        {
            overlayStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.MiddleCenter,
                fontSize = 24,
                fontStyle = FontStyle.Bold
            };
            overlayStyle.normal.textColor = Color.yellow;
        }
        GUI.Label(new Rect(0, 30, Screen.width, 50), Status, overlayStyle);
    }
}