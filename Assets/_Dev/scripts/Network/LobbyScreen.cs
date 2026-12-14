using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;
using TMPro;
using Steamworks;

// Open() вызывается ПОСЛЕ выбора платформы (MainMenu.Launch).
// Что делает Open():
//   1) уже есть приглашение из Steam (PendingLobby)  -> входим в то лобби;
//   2) есть прерванная игра (вылет)                  -> спрашиваем «Вернуться?» (rejoinPanel);
//   3) иначе                                         -> создаём своё лобби.
public class LobbyScreen : MonoBehaviour
{
    [Header("Слоты игроков")]
    [SerializeField] PlayerSlotUI slotA;           // ты
    [SerializeField] PlayerSlotUI slotB;           // партнёр

    [Header("Список друзей")]
    [SerializeField] Transform friendListRoot;
    [SerializeField] FriendRowUI friendRowPrefab;

    [Header("Кнопки")]
    [SerializeField] Button btnReady;
    [SerializeField] Button btnInvite;
    [SerializeField] Button btnStart;
    [SerializeField] Button btnLeave;
    [SerializeField] TMP_Text lblStatus;
    [SerializeField] TMP_Text lblHint;

    [Header("Возврат в прерванную игру (панель с двумя кнопками)")]
    [Tooltip("Если не назначено, возврат произойдёт автоматически, без вопроса")]
    [SerializeField] GameObject rejoinPanel;
    [SerializeField] Button btnRejoinYes;
    [SerializeField] Button btnRejoinNo;

    bool subscribed;
    SteamLobbyService lobby;
    bool myReady;
    bool joiningExisting;   // сейчас пытаемся войти в уже существующее лобби (возврат)
    readonly List<FriendRowUI> friendRows = new();
    public System.Action OnReturnToMenu;

    private void Awake()
    {
        // Не отключаем объект изнутри Awake. Выключи LobbyScreen через Inspector.
        if (!ValidateUI())
        {
            Debug.LogError("[LobbyScreen] Не все UI-поля назначены в Inspector.", this);
            return;
        }

        BindLobby();
    }

    private bool ValidateUI()
    {
        bool ok =
            slotA != null && slotB != null &&
            friendListRoot != null && friendRowPrefab != null &&
            btnReady != null && btnInvite != null && btnStart != null && btnLeave != null &&
            lblStatus != null && lblHint != null;

        if (!ok)
            Debug.LogError(
                "[LobbyScreen] Проверь SlotA, SlotB, FriendListRoot, " +
                "FriendRowPrefab, кнопки и TMP-тексты в Inspector.", this);

        return ok;
    }

    private bool BindLobby()
    {
        if (lobby == null)
            lobby = SteamLobbyService.I;

        if (lobby == null)
        {
            Debug.LogError("[LobbyScreen] SteamLobbyService.I == null. Проверь Bootstrap и порядок инициализации Steam.", this);
            return false;
        }

        if (subscribed)
            return true;

        lobby.OnJoined += OnJoined;
        lobby.OnMembersChanged += Refresh;
        lobby.OnPartnerLeft += OnPartnerLeft;

        btnReady.onClick.AddListener(ToggleReady);
        btnInvite.onClick.AddListener(OnInvitePressed);
        btnStart.onClick.AddListener(OnStartPressed);
        btnLeave.onClick.AddListener(OnLeavePressed);
        if (btnRejoinYes) btnRejoinYes.onClick.AddListener(DoRejoin);
        if (btnRejoinNo) btnRejoinNo.onClick.AddListener(DeclineRejoin);

        subscribed = true;
        return true;
    }

    private void OnDestroy()
    {
        if (lobby != null && subscribed)
        {
            lobby.OnJoined -= OnJoined;
            lobby.OnMembersChanged -= Refresh;
            lobby.OnPartnerLeft -= OnPartnerLeft;

            if (btnReady != null) btnReady.onClick.RemoveListener(ToggleReady);
            if (btnInvite != null) btnInvite.onClick.RemoveListener(OnInvitePressed);
            if (btnStart != null) btnStart.onClick.RemoveListener(OnStartPressed);
            if (btnLeave != null) btnLeave.onClick.RemoveListener(OnLeavePressed);
            if (btnRejoinYes != null) btnRejoinYes.onClick.RemoveListener(DoRejoin);
            if (btnRejoinNo != null) btnRejoinNo.onClick.RemoveListener(DeclineRejoin);
        }
    }

    private void OnInvitePressed()
    {
        if (lobby != null)
            lobby.OpenInviteOverlay();
    }

    // ════════════ Открытие экрана (платформа уже выбрана) ════════════

    public void Open()
    {
        if (!ValidateUI())
            return;

        if (!BindLobby())
        {
            lblStatus.text = "Ошибка: Steam-сервис не готов.";
            return;
        }

        gameObject.SetActive(true);
        lobby.PlatformChosen = true;   // с этого момента приглашения принимаются сразу

        myReady = false;
        joiningExisting = false;
        btnStart.gameObject.SetActive(false);
        if (rejoinPanel) rejoinPanel.SetActive(false);
        SetReady(false);

        if (lobby.InLobby)
        {
            // Уже в лобби: НЕ создаём второе, просто синхронизируем данные (платформа теперь известна)
            OnJoined(true, "");
        }
        else if (lobby.HasPendingJoin)
        {
            lblStatus.text = "Подключаемся к лобби друга...";
            joiningExisting = true;
            lobby.JoinPending();
        }
        else if (lobby.HasRejoinCandidate)
        {
            AskRejoin();
        }
        else
        {
            StartOwnLobby();
        }

        StartCoroutine(LoadFriends());
    }

    void StartOwnLobby()
    {
        joiningExisting = false;
        lblStatus.text = "Создаём лобби...";
        lobby.CreateLobby();
    }

    void AskRejoin()
    {
        if (!rejoinPanel || !btnRejoinYes || !btnRejoinNo)
        {
            Debug.LogWarning("[LobbyScreen] Панель возврата не назначена: возвращаемся автоматически.");
            DoRejoin();
            return;
        }

        lblStatus.text = "Найдена прерванная игра";
        rejoinPanel.SetActive(true);
    }

    void DoRejoin()
    {
        if (rejoinPanel) rejoinPanel.SetActive(false);
        joiningExisting = true;
        lblStatus.text = "Возвращаемся в игру...";
        lobby.RejoinLast();
    }

    void DeclineRejoin()
    {
        if (rejoinPanel) rejoinPanel.SetActive(false);
        lobby.DeclineRejoin();
        StartOwnLobby();
    }

    // ════════════ События лобби ════════════

    private void OnJoined(bool ok, string err)
    {
        Debug.Log($"[LobbyScreen] OnJoined: ok={ok}, error={err}");

        if (lblStatus == null || lblHint == null)
        {
            Debug.LogError("[LobbyScreen] Не назначены LblStatus или LblHint.", this);
            return;
        }

        if (!ok)
        {
            // Не получилось вернуться (лобби закрыто): тихо создаём своё
            if (joiningExisting && !lobby.HasPendingJoin && !lobby.InLobby && string.IsNullOrEmpty(PendingErrorText(err)))
            {
                StartOwnLobby();
                return;
            }

            joiningExisting = false;
            lblStatus.text = $"Ошибка входа: {err}";
            return;
        }

        joiningExisting = false;

        if (lobby == null)
        {
            lblStatus.text = "Ошибка: Steam-сервис недоступен.";
            return;
        }

        lblStatus.text = lobby.IsHost ? "Лобби создано" : "Вы вошли в лобби";

        lobby.SetMyData(GameSettings.Mode.ToString(), false);
        lblHint.text = "Нажмите «Пригласить» или выберите друга из списка.";

        Refresh();
    }

    // Ошибки, которые надо показать игроку (например, занята платформа), а не прятать за новым лобби
    static string PendingErrorText(string err) =>
        !string.IsNullOrEmpty(err) && err.Contains("платформ") ? err : "";

    void Refresh()
    {
        if (lobby == null) return;

        var members = lobby.Members;

        CSteamID idA = members.Count > 0 ? members[0] : CSteamID.Nil;
        CSteamID idB = members.Count > 1 ? members[1] : CSteamID.Nil;

        slotA.SetPlayer(idA, lobby.GetMemberPlatform(idA), lobby.GetMemberReady(idA));
        slotB.SetPlayer(idB, lobby.GetMemberPlatform(idB), lobby.GetMemberReady(idB));

        bool partner = members.Count >= 2;
        btnStart.gameObject.SetActive(lobby.IsHost && lobby.AllReady());
        lblHint.text = partner ? "" : "Ожидаем второго игрока...";
    }

    void ToggleReady()
    {
        myReady = !myReady;
        SetReady(myReady);
        lobby.SetMyData(GameSettings.Mode.ToString(), myReady);
        Refresh();
    }

    void SetReady(bool r)
    {
        btnReady.GetComponentInChildren<TMP_Text>().text = r ? "Не готов" : "Готов";
    }

    void OnStartPressed()
    {
        if (!lobby.AllReady()) return;
        string err = SessionService.I.HostGame();
        if (err != null)
        {
            lblStatus.text = err;   // остаёмся в лобби, а не вылетаем в меню
            return;
        }
        gameObject.SetActive(false);
    }

    void OnLeavePressed()
    {
        if (lobby != null)
        {
            lobby.LeaveLobby();
            lobby.PlatformChosen = false;   // вернулись к выбору платформы
        }

        myReady = false;
        joiningExisting = false;
        if (rejoinPanel) rejoinPanel.SetActive(false);

        gameObject.SetActive(false);
        OnReturnToMenu?.Invoke();
    }

    void OnPartnerLeft()
    {
        lblStatus.text = "Партнёр вышел";
        Refresh();
    }

    // ── Список друзей ──
    IEnumerator LoadFriends()
    {
        foreach (var r in friendRows) if (r) Destroy(r.gameObject);
        friendRows.Clear();

        int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
        for (int i = 0; i < count; i++)
        {
            var id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);

            var row = Instantiate(friendRowPrefab, friendListRoot);
            row.Set(id, () => lobby.InviteFriend(id));
            friendRows.Add(row);
            yield return null;    // не грузим всё за один кадр
        }
    }
}