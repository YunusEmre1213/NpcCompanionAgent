using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

public enum ExperimentCondition { NoCompanion, LlmV2Rules, LlmV3Goal }

[Serializable]
public class EpisodeResult
{
    public int Index;
    public int Seed;
    public string Condition;
    public bool Aborted;
    public bool Survived;
    public float StartTime;       // oyun zamaný (Time.time), karar CSV'si ile eþleþtirmek için
    public float EndTime;
    public float SurvivalTime;
    public float PlayerHpEnd;
    public bool NpcDead;
    public float DamageTaken;
    public float HealReceived;
    public int EnemiesSpawned;
    public int EnemiesKilled;
    public int ModelCalls;
    public float MeanLatency;
    public float MaxLatency;
    public int ModelErrors;       // timeout + truncated + error
    public int StaleSkipped;
    public int WrongActions;      // rejected_executor + rejected_autonomy
    public int ActionsExecuted;
    public int HealsDelivered;
    public GpuStats Gpu;
}

public class EpisodeManager : MonoBehaviour
{
    public static EpisodeManager Instance { get; private set; }

    [Header("Düzenek")]
    [SerializeField] private GameObject enemyPrefab;
    [SerializeField] private ExperimentCondition condition = ExperimentCondition.LlmV3Goal;
    [SerializeField] private int episodes = 3;
    [SerializeField] private int baseSeed = 1000;
    [SerializeField] private bool autoStart = false;

    [Header("Bölüm")]
    [SerializeField] private float episodeSeconds = 150f;
    [SerializeField] private float[] waveTimes = { 5f, 35f, 65f, 95f, 125f };
    [SerializeField] private int waveSizeMin = 2;
    [SerializeField] private int waveSizeMax = 3;
    [SerializeField] private float minSpawnDistanceFromPlayer = 4f;
    [SerializeField] private float spawnMargin = 1.5f;
    [SerializeField] private float pauseBetweenEpisodes = 3f;
    [SerializeField] private float idleWaitTimeout = 40f;
    [SerializeField] private float modelWaitTimeout = 180f;

    [Header("Bot rotasý")]
    [SerializeField] private string[] botRoute = { "left_room", "center_room", "right_room", "center_room" };

    public event Action<EpisodeResult> EpisodeFinished;

    public bool Running => running;
    public int EpisodeIndex => episodeIndex;
    public ExperimentCondition Condition { get => condition; set => condition = value; }
    public int Episodes { get => episodes; set => episodes = value; }
    public int BaseSeed { get => baseSeed; set => baseSeed = value; }
    public IReadOnlyList<EpisodeResult> Results => results;

    public event Action<int> EpisodeStarted;
    public float EpisodeSeconds { get => episodeSeconds; set => episodeSeconds = value; }
    public float[] WaveTimes { get => waveTimes; set => waveTimes = value; }
    public int WaveSizeMin { get => waveSizeMin; set => waveSizeMin = value; }
    public int WaveSizeMax { get => waveSizeMax; set => waveSizeMax = value; }
    public Vector3 PlayerStartPos => playerStartPos;
    public Vector3 NpcStartPos => npcStartPos;
    public GameObject EnemyPrefab => enemyPrefab;

    // referanslar (Start'ta otomatik bulunur)
    private AgentBrain brain;
    private NpcActionExecutor npcExec;
    private AutonomousMonitor monitor;
    private Health npcHealth;
    private GameObject npcObject;
    private PlayerBot bot;
    private Health playerHealth;
    private CharacterController playerCc;

    private Vector3 playerStartPos, npcStartPos;
    private Quaternion playerStartRot, npcStartRot;

    // durum
    private bool running;
    private bool abort;
    private bool tallying;
    private int episodeIndex;
    private float startTime;
    private int nextWave;
    private System.Random rng;
    private string[] roomIds;
    private readonly List<GameObject> spawned = new List<GameObject>();
    private readonly List<EpisodeResult> results = new List<EpisodeResult>();
    private EpisodeResult current;

    // sayaçlar
    private float prevHp;
    private float damage, healRecv, latSum, latMax;
    private int calls, errors, stale, wrong, executed, healsDelivered;

    private void Awake()
    {
        Instance = this;
        Application.runInBackground = true;
    }

    private void Start()
    {
        brain = FindFirstObjectByType<AgentBrain>(FindObjectsInactive.Include);
        bot = FindFirstObjectByType<PlayerBot>(FindObjectsInactive.Include);

        if (brain == null || bot == null)
        {
            Debug.LogError("[EXP] AgentBrain veya PlayerBot bulunamadý.");
            enabled = false;
            return;
        }

        npcObject = brain.gameObject;
        npcExec = brain.GetComponent<NpcActionExecutor>();
        npcHealth = brain.GetComponent<Health>();
        monitor = brain.GetComponent<AutonomousMonitor>();

        playerHealth = bot.GetComponent<Health>();
        playerCc = bot.GetComponent<CharacterController>();

        playerStartPos = bot.transform.position;
        playerStartRot = bot.transform.rotation;
        npcStartPos = npcObject.transform.position;
        npcStartRot = npcObject.transform.rotation;

        brain.Decided += OnDecided;
        npcExec.ActionFinished += OnNpcActionFinished;
        playerHealth.Changed += OnPlayerHpChanged;

        if (enemyPrefab == null)
            Debug.LogError("[EXP] Enemy Prefab atanmamýþ (EpisodeManager Inspector).");

        if (autoStart) StartRun();
    }

    private void OnDestroy()
    {
        if (brain != null) brain.Decided -= OnDecided;
        if (npcExec != null) npcExec.ActionFinished -= OnNpcActionFinished;
        if (playerHealth != null) playerHealth.Changed -= OnPlayerHpChanged;
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb == null || AgentChatPanel.IsTyping) return;

        if (kb.f4Key.wasPressedThisFrame) StartRun();
        if (kb.f5Key.wasPressedThisFrame) Abort();
    }

    public void StartRun()
    {
        if (running || enemyPrefab == null) return;
        results.Clear();
        StartCoroutine(RunAll());
    }

    public void Abort()
    {
        if (running) abort = true;
    }

    // ---------------------------------------------------------------
    // Ana döngü
    // ---------------------------------------------------------------
    private IEnumerator RunAll()
    {
        running = true;
        abort = false;
        Time.timeScale = 1f;

        roomIds = RoomZone.AllIds();
        Array.Sort(roomIds, StringComparer.Ordinal);

        // yoldaþ etkin olmalý ki model ýsýnabilsin
        npcObject.SetActive(true);

        float waited = 0f;
        while (!brain.ModelReady && waited < modelWaitTimeout)
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }

        if (!brain.ModelReady)
        {
            Debug.LogError("[EXP] Model hazýr olmadý, koþu iptal.");
            running = false;
            yield break;
        }

        Debug.Log("[EXP] Koþu baþladý: " + condition + ", " + episodes + " bölüm, baseSeed=" + baseSeed);

        for (int i = 0; i < episodes && !abort; i++)
        {
            episodeIndex = i;
            yield return PrepareEpisode(i);
            yield return PlayEpisode();
            yield return FinishEpisode();
        }

        // oyunu tekrar oynanabilir býrak
        bot.Active = false;
        brain.Paused = false;
        npcObject.SetActive(true);
        ClearEnemies();

        Debug.Log("[EXP] Koþu bitti" + (abort ? " (iptal)" : "") + ". Bölüm sayýsý: " + results.Count);
        running = false;
    }

    private IEnumerator PrepareEpisode(int index)
    {
        tallying = false;
        bot.Active = false;
        brain.Paused = true;

        if (!npcObject.activeSelf) npcObject.SetActive(true);
        yield return WaitIdle();

        ClearEnemies();
        yield return null;

        // canlar ve konumlar
        playerHealth.ResetToFull();
        TeleportPlayer();
        npcHealth.ResetToFull();
        npcExec.ResetForEpisode(npcStartPos, npcStartRot);
        if (monitor != null) monitor.ResetForEpisode();
        brain.ResetForEpisode();

        // koþul
        brain.MultiStepGoals = false;
        brain.AutonomyEnabled = true;
        switch (condition)
        {
            case ExperimentCondition.NoCompanion:
                break;
            case ExperimentCondition.LlmV2Rules:
                brain.AgenticAutonomy = false;
                break;
            case ExperimentCondition.LlmV3Goal:
                brain.AgenticAutonomy = true;
                break;
        }

        if (condition == ExperimentCondition.NoCompanion) npcObject.SetActive(false);

        if (GpuMonitorPanel.Instance != null) GpuMonitorPanel.Instance.ResetStats();

        // sayaçlar
        damage = healRecv = latSum = latMax = 0f;
        calls = errors = stale = wrong = executed = healsDelivered = 0;
        prevHp = playerHealth.Current;

        // dalgalar
        int seed = baseSeed + index;
        rng = new System.Random(seed);
        nextWave = 0;
        spawned.Clear();

        current = new EpisodeResult();
        current.Index = index;
        current.Seed = seed;
        current.Condition = condition.ToString();

        yield return null;

        brain.Paused = false;
        bot.SetRoute(botRoute, true);
        bot.Active = true;

        startTime = Time.time;
        current.StartTime = startTime;
        tallying = true;
        EpisodeStarted?.Invoke(index);

        Debug.Log("[EXP] Bölüm " + (index + 1) + "/" + episodes + " baþladý (" + condition + ", seed " + seed + ")");
    }

    private IEnumerator PlayEpisode()
    {
        while (true)
        {
            float t = Time.time - startTime;

            while (nextWave < waveTimes.Length && t >= waveTimes[nextWave])
            {
                SpawnWave();
                nextWave++;
            }

            if (playerHealth.IsDead) { current.Survived = false; break; }
            if (t >= episodeSeconds) { current.Survived = true; break; }
            if (abort) { current.Aborted = true; current.Survived = !playerHealth.IsDead; break; }

            yield return null;
        }
    }

    private IEnumerator FinishEpisode()
    {
        tallying = false;
        bot.Active = false;
        brain.Paused = true;

        float end = Time.time;
        current.EndTime = end;
        current.SurvivalTime = end - startTime;
        current.PlayerHpEnd = playerHealth.Current;
        current.NpcDead = npcHealth.IsDead && condition != ExperimentCondition.NoCompanion;
        current.DamageTaken = damage;
        current.HealReceived = healRecv;

        int killed = 0;
        for (int i = 0; i < spawned.Count; i++)
            if (spawned[i] == null) killed++;
        current.EnemiesSpawned = spawned.Count;
        current.EnemiesKilled = killed;

        current.ModelCalls = calls;
        current.MeanLatency = calls > 0 ? latSum / calls : 0f;
        current.MaxLatency = latMax;
        current.ModelErrors = errors;
        current.StaleSkipped = stale;
        current.WrongActions = wrong;
        current.ActionsExecuted = executed;
        current.HealsDelivered = healsDelivered;

        if (GpuMonitorPanel.Instance != null) current.Gpu = GpuMonitorPanel.Instance.GetStats();

        results.Add(current);
        Debug.Log(Summarize(current));
        EpisodeFinished?.Invoke(current);

        yield return WaitIdle();
        ClearEnemies();

        float t = 0f;
        while (t < pauseBetweenEpisodes)
        {
            t += Time.unscaledDeltaTime;
            yield return null;
        }
    }

    private static string Summarize(EpisodeResult r)
    {
        StringBuilder sb = new StringBuilder(256);
        sb.Append("[EXP] Bölüm ").Append(r.Index + 1).Append(" bitti: ").Append(r.Condition);
        sb.Append(" seed=").Append(r.Seed);
        sb.Append(r.Aborted ? " ÝPTAL" : (r.Survived ? " HAYATTA" : " ÖLDÜ"));
        sb.Append(" süre=").Append(r.SurvivalTime.ToString("0.0")).Append("s");
        sb.Append(" canSon=").Append(r.PlayerHpEnd.ToString("0"));
        sb.Append(" hasar=").Append(r.DamageTaken.ToString("0"));
        sb.Append(" iyileþme=").Append(r.HealReceived.ToString("0"));
        sb.Append(" düþman=").Append(r.EnemiesKilled).Append("/").Append(r.EnemiesSpawned);
        sb.Append(" çaðrý=").Append(r.ModelCalls);
        sb.Append(" ortGecikme=").Append(r.MeanLatency.ToString("0.0")).Append("s");
        sb.Append(" hata=").Append(r.ModelErrors);
        sb.Append(" bayat=").Append(r.StaleSkipped);
        sb.Append(" yanlýþ=").Append(r.WrongActions);
        sb.Append(" iyileþtirme=").Append(r.HealsDelivered);
        return sb.ToString();
    }

    // ---------------------------------------------------------------
    // Sýfýrlama ve dalgalar
    // ---------------------------------------------------------------
    private IEnumerator WaitIdle()
    {
        if (npcObject == null || !npcObject.activeInHierarchy) yield break;

        float t = 0f;
        while (!brain.Idle && t < idleWaitTimeout)
        {
            t += Time.unscaledDeltaTime;
            yield return null;
        }

        if (!brain.Idle) Debug.LogWarning("[EXP] Ajan zaman aþýmýna kadar boþa çýkmadý, devam ediliyor.");
    }

    private void TeleportPlayer()
    {
        playerCc.enabled = false;
        bot.transform.SetPositionAndRotation(playerStartPos, playerStartRot);
        playerCc.enabled = true;
    }

    private void ClearEnemies()
    {
        List<GameObject> kill = new List<GameObject>();
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u != null && u.Faction == FactionType.Enemy) kill.Add(u.gameObject);
        }

        for (int i = 0; i < kill.Count; i++) Destroy(kill[i]);
        spawned.Clear();
    }

    private void SpawnWave()
    {
        int n = rng.Next(waveSizeMin, waveSizeMax + 1);
        for (int k = 0; k < n; k++)
        {
            string room = roomIds[rng.Next(roomIds.Length)];
            Vector3 pos;
            if (!TryPickSpawn(room, out pos))
            {
                Debug.LogWarning("[EXP] Doðma noktasý bulunamadý: " + room);
                continue;
            }

            GameObject go = Instantiate(enemyPrefab, pos, Quaternion.identity);
            go.name = "Enemy_ep" + (episodeIndex + 1) + "_w" + (nextWave + 1) + "_" + k;
            spawned.Add(go);
        }
    }

    private bool TryPickSpawn(string roomId, out Vector3 pos)
    {
        pos = Vector3.zero;
        RoomZone zone = RoomZone.Find(roomId);
        if (zone == null) return false;

        Bounds b = zone.WorldBounds;
        float minX = b.min.x + spawnMargin, maxX = b.max.x - spawnMargin;
        float minZ = b.min.z + spawnMargin, maxZ = b.max.z - spawnMargin;
        if (maxX <= minX || maxZ <= minZ) return false;

        for (int attempt = 0; attempt < 25; attempt++)
        {
            float x = Mathf.Lerp(minX, maxX, (float)rng.NextDouble());
            float z = Mathf.Lerp(minZ, maxZ, (float)rng.NextDouble());
            Vector3 probe = new Vector3(x, playerStartPos.y, z);

            NavMeshHit hit;
            if (!NavMesh.SamplePosition(probe, out hit, 3f, NavMesh.AllAreas)) continue;
            if (Unit.FlatDistance(hit.position, bot.transform.position) < minSpawnDistanceFromPlayer) continue;

            pos = hit.position;
            return true;
        }
        return false;
    }

    // ---------------------------------------------------------------
    // Sayaçlar
    // ---------------------------------------------------------------
    private void OnDecided(DecisionRecord d)
    {
        if (!tallying) return;

        if (d.Latency > 0f)
        {
            calls++;
            latSum += d.Latency;
            if (d.Latency > latMax) latMax = d.Latency;
        }

        switch (d.Outcome)
        {
            case "error":
            case "timeout":
            case "truncated":
                errors++;
                break;
            case "skipped_stale":
                stale++;
                break;
            case "rejected_executor":
            case "rejected_autonomy":
                wrong++;
                break;
            case "executed":
                executed++;
                break;
        }
    }

    private void OnNpcActionFinished(NpcAction ended, string room, string message)
    {
        if (!tallying) return;
        if (ended == NpcAction.HealPlayer && message != null && message.StartsWith("healed"))
            healsDelivered++;
    }

    private void OnPlayerHpChanged(float cur, float max)
    {
        if (!tallying)
        {
            prevHp = cur;
            return;
        }

        float delta = cur - prevHp;
        if (delta < 0f) damage -= delta;
        else healRecv += delta;
        prevHp = cur;
    }

    // ---------------------------------------------------------------
    private void OnGUI()
    {
        // sol üstteki can çubuklarýnýn altýna yerleþir
        const float top = 60f;

        if (!running)
        {
            GUI.Box(new Rect(10f, top, 300f, 64f), GUIContent.none);
            GUI.Label(new Rect(16f, top + 2f, 290f, 22f),
                "DENEY hazýr: " + condition + ", " + episodes + " bölüm");
            if (GUI.Button(new Rect(16f, top + 28f, 288f, 28f), "Koþuyu baþlat (F4)"))
                StartRun();
            return;
        }

        float t = Mathf.Max(0f, Time.time - startTime);
        int alive = 0;
        for (int i = 0; i < spawned.Count; i++) if (spawned[i] != null) alive++;

        GUI.Box(new Rect(10f, top, 300f, 80f), GUIContent.none);
        GUI.Label(new Rect(16f, top + 2f, 290f, 76f),
            "DENEY (F5 iptal)\n" +
            "Koþul: " + condition + "\n" +
            "Bölüm " + (episodeIndex + 1) + "/" + episodes + "   süre " + t.ToString("0") + "/" + episodeSeconds.ToString("0") + " sn\n" +
            "Canlý düþman: " + alive + "   Oyuncu can: " + playerHealth.Current.ToString("0"));
    }
}