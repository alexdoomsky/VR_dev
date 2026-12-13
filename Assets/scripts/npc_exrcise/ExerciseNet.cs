using System;
using Mirror;
using UnityEngine;

public enum ExercisePhase { Inactive, Preparing, Running, Finished }

// Состояние одного NPC для сети. Меняется только по событиям, не каждый кадр.
[Serializable]
public struct NpcNetState
{
    public bool started;
    public double startTime;      // серверное время (NetworkTime), когда NPC начинает ехать
    public bool destroyed;
    public bool escaped;
    public float frozenDistance;  // где стоял танк в момент уничтожения
}

// Сетевая часть упражнения. Вешается на префаб TankLink (рядом с NetworkIdentity), отдельный префаб не нужен.
// Хост (ПК) = источник истины: он ведёт упражнение, считает попадания, двигает NPC.
// VR-клиент получает события и повторяет их (NPC-«зеркала» + планшет).
//
// Приёмы Mirror здесь:
//   SyncVar + hook   : счётчики destroyedCount / escapedCount
//   SyncList<T>      : состояние каждого NPC (структура NpcNetState)
//   ClientRpc        : смена фазы упражнения -> планшет у клиента
//   Command          : VR-игрок просит прервать упражнение
//   TargetRpc        : сервер отвечает именно запросившему, если отказал
public class ExerciseNet : NetworkBehaviour
{
    public static ExerciseNet Instance { get; private set; }
    public static bool IsServerOnline => Instance != null && Instance.isServer;
    public static bool IsClientOnly => Instance != null && !Instance.isServer;

    // ---------- SyncVar + hook ----------
    [SyncVar(hook = nameof(OnDestroyedChanged))] int destroyedCount;
    [SyncVar(hook = nameof(OnEscapedChanged))] int escapedCount;

    public int DestroyedCount => destroyedCount;
    public int EscapedCount => escapedCount;

    // UI может подписаться (у клиента вызывается по хуку)
    public event Action<int, int> CountersChanged;
    public event Action<string> AbortRejected;

    void OnDestroyedChanged(int oldValue, int newValue) { CountersChanged?.Invoke(newValue, escapedCount); }
    void OnEscapedChanged(int oldValue, int newValue) { CountersChanged?.Invoke(destroyedCount, newValue); }

    // ---------- SyncList ----------
    readonly SyncList<NpcNetState> npcs = new SyncList<NpcNetState>();

    void Awake() { Instance = this; }
    public override void OnStartClient() { Instance = this; }
    public override void OnStopClient() { if (Instance == this) Instance = null; }

    // ---------- Чтение (клиент) ----------
    public bool TryGetNpc(int index, out NpcNetState state)
    {
        if (index < 0 || index >= npcs.Count) { state = default; return false; }
        state = npcs[index];
        return true;
    }

    // Где NPC должен быть сейчас. Серверное время одинаково у обоих (NetworkTime.time).
    public float NpcDistance(NpcNetState s, float speed)
    {
        return Mathf.Max(0f, (float)(NetworkTime.time - s.startTime)) * speed;
    }

    // ---------- Запись (только сервер). Статические помощники безопасны офлайн: ничего не делают ----------
    void EnsureCount(int count)
    {
        while (npcs.Count < count) npcs.Add(new NpcNetState());
    }

    public static void ServerNpcStarted(int index, float delay)
    {
        if (!IsServerOnline || index < 0) return;
        var net = Instance;
        net.EnsureCount(index + 1);
        var s = new NpcNetState { started = true, startTime = NetworkTime.time + delay };
        net.npcs[index] = s;
    }

    public static void ServerNpcDestroyed(int index, float distance)
    {
        if (!IsServerOnline || index < 0) return;
        var net = Instance;
        net.EnsureCount(index + 1);
        var s = net.npcs[index];
        s.destroyed = true;
        s.frozenDistance = distance;
        net.npcs[index] = s;
    }

    public static void ServerNpcEscaped(int index)
    {
        if (!IsServerOnline || index < 0) return;
        var net = Instance;
        net.EnsureCount(index + 1);
        var s = net.npcs[index];
        s.escaped = true;
        net.npcs[index] = s;
    }

    public static void ServerCounters(int destroyed, int escaped)
    {
        if (!IsServerOnline) return;
        Instance.destroyedCount = destroyed;
        Instance.escapedCount = escaped;
    }

    public static void ServerPhase(ExercisePhase phase, int destroyed, int escaped, bool early)
    {
        if (!IsServerOnline) return;
        var net = Instance;
        net.destroyedCount = destroyed;
        net.escapedCount = escaped;
        net.RpcPhase(phase, destroyed, escaped, early);
    }

    // ---------- ClientRpc: фаза упражнения -> планшет у клиента ----------
    [ClientRpc]
    void RpcPhase(ExercisePhase phase, int destroyed, int escaped, bool early)
    {
        if (isServer) return;   // у хоста планшет уже обновлён его собственной логикой
        var exercise = FindObjectOfType<TankShootingExercise>();
        if (exercise != null) exercise.ClientApplyPhase(phase, destroyed, escaped, early);
    }

    // ---------- Command + TargetRpc: «Прервать» с планшета VR-игрока ----------
    // Кнопка планшета вызывает ExerciseNet.Instance.RequestAbort()
    public void RequestAbort()
    {
        if (isServer)
        {
            var exercise = FindObjectOfType<TankShootingExercise>();
            if (exercise != null) exercise.TryAbort();
        }
        else if (isOwned)
        {
            CmdAbort();
        }
    }

    [Command]
    void CmdAbort()
    {
        var exercise = FindObjectOfType<TankShootingExercise>();
        if (exercise != null && exercise.TryAbort()) return;
        TargetAbortRejected(connectionToClient, "Упражнение сейчас не выполняется");
    }

    [TargetRpc]
    void TargetAbortRejected(NetworkConnectionToClient target, string reason)
    {
        Debug.Log("[ExerciseNet] Отказ: " + reason);
        AbortRejected?.Invoke(reason);
    }
}
