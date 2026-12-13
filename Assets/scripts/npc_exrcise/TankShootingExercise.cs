using UnityEngine;

public class TankShootingExercise : MonoBehaviour
{
    private enum ExerciseState
    {
        Inactive,
        Preparing,
        Running,
        Finished
    }

    [Header("Exercise")]
    [SerializeField] private ExerciseData exerciseData;
    [SerializeField] private TabletController tablet;

    [Tooltip("Страница, отображаемая при досрочном выходе из упражнения")]
    [SerializeField] private GameObject earlyExitPagePrefab;

    [Header("Triggers")]
    [SerializeField] private ExerciseTriggerRelay exerciseTrigger;
    [SerializeField] private ExerciseTriggerRelay startTrigger;

    [Header("NPC")]
    [SerializeField] private SplineTankMovement[] npcTanks;

    [Header("Movement")]
    [SerializeField, Min(0f)] private float sharedStartDelay = 2f;

    [Header("Debug")]
    [SerializeField] private ExerciseState state = ExerciseState.Inactive;
    [SerializeField] private int destroyedCount;
    [SerializeField] private int escapedCount;

    private ExerciseInstance exerciseInstance;

    private void Awake()
    {
        if (exerciseTrigger != null)
            exerciseTrigger.Initialize(this);

        if (startTrigger != null)
            startTrigger.Initialize(this);

        if (npcTanks == null || npcTanks.Length == 0)
            npcTanks = GetComponentsInChildren<SplineTankMovement>(true);

        foreach (SplineTankMovement npc in npcTanks)
        {
            if (npc == null)
                continue;

            npc.OnDestroyed += HandleNPCDestroyed;
            npc.OnEscaped += HandleNPCEscaped;
        }
    }

    // Въезд в общую зону: только показываем описание.
    public void NotifyExerciseZoneEntered()
    {
        if (ExerciseNet.IsClientOnly)
            return;   // онлайн упражнение ведёт хост

        if (state != ExerciseState.Inactive)
            return;

        if (exerciseData == null)
        {
            Debug.LogError(
                "[TankShootingExercise] ExerciseData не назначен.",
                this
            );
            return;
        }

        state = ExerciseState.Preparing;

        destroyedCount = 0;
        escapedCount = 0;
        exerciseInstance = null;

        tablet?.ShowExercise(exerciseData);
        ExerciseNet.ServerPhase(ExercisePhase.Preparing, 0, 0, false);

        Debug.Log(
            "[TankShootingExercise] Показано описание упражнения. " +
            "Ожидание въезда на огневую позицию."
        );
    }

    // Выезд из общей зоны.
    public void NotifyExerciseZoneExited()
    {
        if (ExerciseNet.IsClientOnly)
            return;

        if (state == ExerciseState.Preparing)
        {
            CancelPreparation();
            return;
        }

        if (state == ExerciseState.Running)
        {
            Debug.Log(
                "[TankShootingExercise] Игрок покинул зону во время выполнения."
            );

            FinishExercise(true);
        }
    }

    // Въезд на огневую позицию: фактический запуск.
    public void NotifyStartZoneEntered()
    {
        if (ExerciseNet.IsClientOnly)
            return;

        if (state != ExerciseState.Preparing)
            return;

        if (!HasNPCs())
        {
            Debug.LogError(
                "[TankShootingExercise] Не назначены NPC. " +
                "Невозможно запустить упражнение.",
                this
            );
            return;
        }

        state = ExerciseState.Running;

        exerciseInstance = new ExerciseInstance(exerciseData);

        destroyedCount = 0;
        escapedCount = 0;

        Debug.Log("[TankShootingExercise] Запуск движения NPC.");

        for (int i = 0; i < npcTanks.Length; i++)
        {
            SplineTankMovement npc = npcTanks[i];

            if (npc == null)
                continue;

            npc.StartMoving(sharedStartDelay);
            ExerciseNet.ServerNpcStarted(i, sharedStartDelay + npc.IndividualStartDelay);
        }

        ExerciseNet.ServerPhase(ExercisePhase.Running, 0, 0, false);

        CheckCompletion();
    }

    // Отмена подготовки: упражнение ещё не запускалось.
    private void CancelPreparation()
    {
        if (state != ExerciseState.Preparing)
            return;

        state = ExerciseState.Inactive;
        exerciseInstance = null;

        tablet?.ShowExerciseList();
        ExerciseNet.ServerPhase(ExercisePhase.Inactive, 0, 0, false);

        Debug.Log(
            "[TankShootingExercise] Подготовка отменена. " +
            "Игрок покинул зону до начала упражнения."
        );
    }

    private void HandleNPCDestroyed(SplineTankMovement npc)
    {
        if (state != ExerciseState.Running)
            return;

        destroyedCount++;
        ExerciseNet.ServerNpcDestroyed(System.Array.IndexOf(npcTanks, npc), npc.CurrentDistance);
        ExerciseNet.ServerCounters(destroyedCount, escapedCount);

        Debug.Log(
            $"[TankShootingExercise] NPC уничтожен. " +
            $"Уничтожено: {destroyedCount}, сбежало: {escapedCount}"
        );

        CheckCompletion();
    }

    private void HandleNPCEscaped(SplineTankMovement npc)
    {
        if (state != ExerciseState.Running)
            return;

        escapedCount++;
        ExerciseNet.ServerNpcEscaped(System.Array.IndexOf(npcTanks, npc));
        ExerciseNet.ServerCounters(destroyedCount, escapedCount);

        Debug.Log(
            $"[TankShootingExercise] NPC сбежал. " +
            $"Уничтожено: {destroyedCount}, сбежало: {escapedCount}"
        );

        CheckCompletion();
    }

    private void CheckCompletion()
    {
        if (state != ExerciseState.Running)
            return;

        if (!HasNPCs())
            return;

        foreach (SplineTankMovement npc in npcTanks)
        {
            if (npc == null)
                continue;

            if (!npc.IsDestroyed && !npc.IsEscaped)
                return;
        }

        // Все NPC уничтожены или сбежали.
        FinishExercise(false);
    }

    private void FinishExercise(bool earlyExit)
    {
        if (state != ExerciseState.Running)
            return;

        // Сначала меняем состояние, чтобы события OnEscaped
        // не запустили повторную проверку завершения.
        state = ExerciseState.Finished;

        // Все оставшиеся живые NPC считаются сбежавшими.
        for (int i = 0; i < npcTanks.Length; i++)
        {
            SplineTankMovement npc = npcTanks[i];

            if (npc == null)
                continue;

            if (!npc.IsDestroyed && !npc.IsEscaped)
            {
                npc.MarkEscaped();
                escapedCount++;
                ExerciseNet.ServerNpcEscaped(i);
            }
        }

        if (exerciseInstance != null)
        {
            exerciseInstance.Finish(destroyedCount);

            if (earlyExit && earlyExitPagePrefab != null)
            {
                tablet?.ShowPage(earlyExitPagePrefab);
            }
            else
            {
                if (earlyExit)
                {
                    Debug.LogWarning(
                        "[TankShootingExercise] Не назначен Early Exit Page Prefab. " +
                        "Показываем стандартный результат.",
                        this
                    );
                }

                tablet?.ShowExerciseResult(exerciseInstance);
            }
        }

        ExerciseNet.ServerPhase(ExercisePhase.Finished, destroyedCount, escapedCount, earlyExit);

        Debug.Log(
            $"[TankShootingExercise] Упражнение завершено. " +
            $"Досрочно: {earlyExit}, " +
            $"уничтожено: {destroyedCount}, " +
            $"сбежало: {escapedCount}"
        );
    }

    // ======== Сеть ========

    private bool clientViewReady;

    // Вызывается кнопкой «Прервать» (через ExerciseNet) на хосте.
    public bool TryAbort()
    {
        if (state != ExerciseState.Running)
            return false;

        FinishExercise(true);
        return true;
    }

    // VR-клиент: повторяем фазы на своём планшете теми же вызовами, что и хост.
    public void ClientApplyPhase(ExercisePhase phase, int destroyed, int escaped, bool early)
    {
        switch (phase)
        {
            case ExercisePhase.Preparing:
                exerciseInstance = null;
                tablet?.ShowExercise(exerciseData);
                break;

            case ExercisePhase.Inactive:
                tablet?.ShowExerciseList();
                break;

            case ExercisePhase.Finished:
                exerciseInstance = new ExerciseInstance(exerciseData);
                exerciseInstance.Finish(destroyed);

                if (early && earlyExitPagePrefab != null)
                    tablet?.ShowPage(earlyExitPagePrefab);
                else
                    tablet?.ShowExerciseResult(exerciseInstance);
                break;
        }
    }

    // VR-клиент: NPC становятся «зеркалами» и едут по формуле от серверного времени.
    private void Update()
    {
        ExerciseNet net = ExerciseNet.Instance;

        if (net == null || net.isServer)
            return;   // офлайн или хост: работает обычная логика

        if (!clientViewReady)
        {
            foreach (SplineTankMovement npc in npcTanks)
            {
                if (npc != null)
                    npc.SetPuppet(true);
            }

            clientViewReady = true;
        }

        for (int i = 0; i < npcTanks.Length; i++)
        {
            SplineTankMovement npc = npcTanks[i];

            if (npc == null || !net.TryGetNpc(i, out NpcNetState s))
                continue;

            if (s.destroyed)
                npc.PuppetApplyDestroyed(s.frozenDistance);
            else if (s.escaped)
                npc.PuppetApplyEscaped();
            else if (s.started)
                npc.PuppetSetDistance(net.NpcDistance(s, npc.Speed));
        }
    }

    private bool HasNPCs()
    {
        if (npcTanks == null || npcTanks.Length == 0)
            return false;

        foreach (SplineTankMovement npc in npcTanks)
        {
            if (npc != null)
                return true;
        }

        return false;
    }

    private void OnDestroy()
    {
        if (npcTanks == null)
            return;

        foreach (SplineTankMovement npc in npcTanks)
        {
            if (npc == null)
                continue;

            npc.OnDestroyed -= HandleNPCDestroyed;
            npc.OnEscaped -= HandleNPCEscaped;
        }
    }

    private void OnValidate()
    {
        sharedStartDelay = Mathf.Max(0f, sharedStartDelay);
    }
}