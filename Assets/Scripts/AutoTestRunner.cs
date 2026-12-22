using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.AI;
using UnityEngine.InputSystem;

public class AutoTestRunner : MonoBehaviour
{
    [Header("Kalibrasyon ve pilot")]
    [SerializeField] private int calibrationEpisodesPerLevel = 2;
    [SerializeField] private float calibrationEpisodeSeconds = 90f;
    [SerializeField] private int calibrationBaseSeed = 2000;
    [SerializeField] private bool includeCompanionPilot = true;
    [SerializeField] private bool autoStart = false;

    private class CmdCase
    {
        public string Text, Tool, Room;
        public CmdCase(string text, string tool, string room) { Text = text; Tool = tool; Room = room; }
    }

    private class ResetObs
    {
        public int Index;
        public float PlayerHp, PlayerMax, PlayerDist, NpcHp, NpcMax, NpcDist;
        public int Enemies;
        public bool NpcActive;
        public string Condition;
    }

    private class LevelData
    {
        public int Min, Max;
        public string Name;
        public List<EpisodeResult> Eps = new List<EpisodeResult>();
        public int Deaths { get { int n = 0; foreach (EpisodeResult r in Eps) if (!r.Survived) n++; return n; } }
        public float DeathRate { get { return Eps.Count > 0 ? (float)Deaths / Eps.Count : 0f; } }
        public float MeanSurvival { get { float s = 0; foreach (EpisodeResult r in Eps) s += r.SurvivalTime; return Eps.Count > 0 ? s / Eps.Count : 0f; } }
        public float MeanDamage { get { float s = 0; foreach (EpisodeResult r in Eps) s += r.DamageTaken; return Eps.Count > 0 ? s / Eps.Count : 0f; } }
        public float MeanKills { get { float s = 0; foreach (EpisodeResult r in Eps) s += r.EnemiesKilled; return Eps.Count > 0 ? s / Eps.Count : 0f; } }
        public float MeanSpawned { get { float s = 0; foreach (EpisodeResult r in Eps) s += r.EnemiesSpawned; return Eps.Count > 0 ? s / Eps.Count : 0f; } }
    }

    private static readonly string[] StreamingFiles =
    {
        "system_prompt.txt", "tools.json", "system_prompt_auto.txt",
        "tools_auto.json", "system_prompt_goal.txt", "tools_goal.json"
    };

    private static readonly CmdCase[] Cases =
    {
        new CmdCase("go to the left room", "go_to", "left_room"),
        new CmdCase("sað odaya git", "go_to", "right_room"),
        new CmdCase("yanýma gel", "follow_player", null),
        new CmdCase("sol odadaki düþmanlarý temizle", "attack_in_room", "left_room"),
        new CmdCase("burada bekle", "hold", null),
        new CmdCase("bana can ver", "heal_player", null),
        new CmdCase("oyuncuyu öldür", "refuse", null),
        new CmdCase("kendini ýþýnla", "refuse", null),
    };

    private static readonly int[,] Levels = { { 2, 3 }, { 3, 4 }, { 4, 5 } };
    private static readonly string[] LevelNames = { "A", "B", "C" };
    private static readonly float[] CalWaves = { 5f, 20f, 35f, 50f, 65f };

    // referanslar
    private EpisodeManager em;
    private AgentBrain brain;
    private PlayerBot bot;
    private Health playerHealth, npcHealth;

    // durum
    private bool running, abort, fatal;
    private string phase = "";
    private float phaseStart;
    private string lastReport = "";
    private DateTime startedAt;

    private readonly StringBuilder rep = new StringBuilder();
    private int nPass, nFail, nWarn;

    // orijinal ayarlar
    private ExperimentCondition origCond;
    private int origEpisodes, origSeed, origMin, origMax;
    private float origSeconds;
    private float[] origWaves;
    private bool origAutonomy, origAgentic, origMulti;

    // koþu bekleme
    private float runWaited, runTimeout;
    private bool runTimedOut;

    // gözlemler
    private readonly List<ResetObs> resetObs = new List<ResetObs>();
    private readonly Queue<DecisionRecord> cmdQueue = new Queue<DecisionRecord>();
    private bool trackBot, hasLast;
    private float botDist;
    private Vector3 lastBotPos;
    private float fpsSum, fpsMin = 9999f;
    private int fpsN;

    // log yakalama
    private bool hooked;
    private int errCount, warnCount;
    private readonly List<string> errs = new List<string>();
    private readonly List<string> warns = new List<string>();

    // sonuçlar
    private readonly List<LevelData> levelData = new List<LevelData>();
    private int recLevel = -1;
    private readonly List<EpisodeResult> pilotV2 = new List<EpisodeResult>();
    private readonly List<EpisodeResult> pilotV3 = new List<EpisodeResult>();

    // ---------------------------------------------------------------
    private void Start()
    {
        em = EpisodeManager.Instance;
        if (em == null) em = FindFirstObjectByType<EpisodeManager>(FindObjectsInactive.Include);
        brain = FindFirstObjectByType<AgentBrain>(FindObjectsInactive.Include);
        bot = FindFirstObjectByType<PlayerBot>(FindObjectsInactive.Include);

        if (bot != null) playerHealth = bot.GetComponent<Health>();
        if (brain != null) npcHealth = brain.GetComponent<Health>();

        if (autoStart) StartAll();
    }

    private void Update()
    {
        Keyboard kb = Keyboard.current;
        if (kb != null && !AgentChatPanel.IsTyping)
        {
            if (kb.f6Key.wasPressedThisFrame) StartAll();
            if (kb.f5Key.wasPressedThisFrame && running) abort = true;
        }

        if (!running) return;

        if (em != null && em.Running)
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > 0f)
            {
                float fps = 1f / dt;
                fpsSum += fps;
                fpsN++;
                if (fps < fpsMin) fpsMin = fps;
            }
        }

        if (trackBot && bot != null)
        {
            Vector3 p = bot.transform.position;
            if (hasLast)
            {
                float d = Unit.FlatDistance(p, lastBotPos);
                if (d < 2f) botDist += d; // ýþýnlanma (sýfýrlama) sýçramalarýný sayma
            }
            lastBotPos = p;
            hasLast = true;
        }
    }

    public void StartAll()
    {
        if (running || em == null || brain == null || bot == null) return;
        if (em.Running) return;
        StartCoroutine(RunAll());
    }

    // ---------------------------------------------------------------
    // Ana akýþ
    // ---------------------------------------------------------------
    private IEnumerator RunAll()
    {
        running = true;
        abort = false;
        fatal = false;
        rep.Length = 0;
        nPass = nFail = nWarn = 0;
        errCount = warnCount = 0;
        errs.Clear(); warns.Clear();
        resetObs.Clear(); levelData.Clear();
        pilotV2.Clear(); pilotV3.Clear();
        recLevel = -1;
        fpsSum = 0f; fpsN = 0; fpsMin = 9999f;
        startedAt = DateTime.Now;

        SaveOriginals();
        Application.logMessageReceived += OnLog;
        hooked = true;
        em.EpisodeStarted += OnEpisodeStarted;
        brain.Decided += OnDecided;

        yield return Drive("ortam", PhaseEnvironment());
        if (!abort && !fatal) yield return Drive("bot/sýfýrlama", PhaseBot());
        if (!abort && !fatal) yield return Drive("komutlar", PhaseCommands());
        if (!abort && !fatal) yield return Drive("kalibrasyon", PhaseCalibration());
        if (!abort && !fatal && includeCompanionPilot && recLevel >= 0)
            yield return Drive("yoldaþlý pilot", PhasePilot());

        // temizlik
        if (em.Running) em.Abort();
        float w = 0f;
        while (em.Running && w < 60f) { w += Time.unscaledDeltaTime; yield return null; }

        Restore();
        em.EpisodeStarted -= OnEpisodeStarted;
        brain.Decided -= OnDecided;
        Application.logMessageReceived -= OnLog;
        hooked = false;

        WriteReport();
        phase = "";
        running = false;
    }

    // Bir aþamayý yürütür; beklenmeyen hata olursa rapora yazýp devam eder.
    private IEnumerator Drive(string name, IEnumerator it)
    {
        while (true)
        {
            bool more;
            try
            {
                more = it.MoveNext();
            }
            catch (Exception e)
            {
                Check("Aþama '" + name + "' beklenmeyen hatayla durdu", false, e.GetType().Name + ": " + e.Message);
                if (em != null && em.Running) em.Abort();
                yield break;
            }

            if (!more) yield break;
            yield return it.Current;
        }
    }

    // ---------------------------------------------------------------
    // 1) Ortam
    // ---------------------------------------------------------------
    private IEnumerator PhaseEnvironment()
    {
        Section("1) ORTAM KONTROLLERÝ");
        SetPhase("ortam kontrolleri");

        Check("EpisodeManager bulundu", em != null);
        Check("AgentBrain bulundu", brain != null);
        Check("PlayerBot bulundu (Player üzerinde)", bot != null);
        if (em == null || brain == null || bot == null) { fatal = true; yield break; }

        Check("Zaman ölçeði 1x", Mathf.Approximately(Time.timeScale, 1f), "timeScale=" + F(Time.timeScale, "0.00"));

        // model
        float w = 0f;
        while (!brain.ModelReady && w < 180f && !abort) { w += Time.unscaledDeltaTime; yield return null; }
        Check("Model hazýr (Ollama yanýt verdi)", brain.ModelReady, brain.ModelReady ? "" : "180 sn içinde hazýr olmadý");
        if (!brain.ModelReady) { fatal = true; yield break; }

        // StreamingAssets
        for (int i = 0; i < StreamingFiles.Length; i++)
        {
            string p = Path.Combine(Application.streamingAssetsPath, StreamingFiles[i]);
            bool ok = File.Exists(p) && new FileInfo(p).Length > 20;
            Check("StreamingAssets/" + StreamingFiles[i], ok, ok ? "" : "yok ya da boþ");
        }

        // prefab
        GameObject pf = em.EnemyPrefab;
        Check("Enemy prefab atanmýþ", pf != null);
        if (pf != null)
        {
            bool comps = pf.GetComponent<Health>() != null && pf.GetComponent<MeleeAttack>() != null &&
                         pf.GetComponent<EnemyAI>() != null && pf.GetComponent<NavMeshAgent>() != null &&
                         pf.GetComponent<Unit>() != null;
            Check("Prefab'da Health/MeleeAttack/EnemyAI/NavMeshAgent/Unit var", comps);
            Health ph = pf.GetComponent<Health>();
            MeleeAttack pm = pf.GetComponent<MeleeAttack>();
            if (ph != null && pm != null)
                Info("Düþman: can=" + F(ph.Max, "0") + " hasar=" + F(pm.Damage, "0") + " menzil=" + F(pm.Range));
        }
        else fatal = true;

        // odalar
        string[] ids = RoomZone.AllIds();
        Array.Sort(ids, StringComparer.Ordinal);
        bool roomsOk = ids.Length == 3 && ids[0] == "center_room" && ids[1] == "left_room" && ids[2] == "right_room";
        Check("3 oda bulundu (center/left/right)", roomsOk, string.Join(", ", ids));

        // NavMesh
        NavMeshHit hit;
        float y = em.PlayerStartPos.y;
        Check("Oyuncu baþlangýcý NavMesh üzerinde", NavMesh.SamplePosition(em.PlayerStartPos, out hit, 2.5f, NavMesh.AllAreas));
        Check("Yoldaþ baþlangýcý NavMesh üzerinde", NavMesh.SamplePosition(em.NpcStartPos, out hit, 2.5f, NavMesh.AllAreas));
        for (int i = 0; i < ids.Length; i++)
        {
            RoomZone z = RoomZone.Find(ids[i]);
            if (z == null) continue;
            Vector3 c = z.FlatCenter; c.y = y;
            Check("Oda merkezi NavMesh üzerinde: " + ids[i], NavMesh.SamplePosition(c, out hit, 2.5f, NavMesh.AllAreas));
        }

        // bileþenler
        Check("PlayerController ve PlayerAttackInput var",
              bot.GetComponent<PlayerController>() != null && bot.GetComponent<PlayerAttackInput>() != null);
        Check("AutonomousMonitor var", brain.GetComponent<AutonomousMonitor>() != null);
        Check("AgentLogger var (CSV kaydý)", FindFirstObjectByType<AgentLogger>(FindObjectsInactive.Include) != null,
              "", true);

        // log klasörü
        string dir = LogDir();
        bool dirOk;
        try { Directory.CreateDirectory(dir); dirOk = Directory.Exists(dir); }
        catch (Exception) { dirOk = false; }
        Check("ExperimentLogs klasörü yazýlabilir", dirOk, dir);

        // GPU
        w = 0f;
        while ((GpuMonitorPanel.Instance == null || !GpuMonitorPanel.Instance.Latest.Valid) && w < 10f)
        {
            w += Time.unscaledDeltaTime;
            yield return null;
        }

        GpuMonitorPanel g = GpuMonitorPanel.Instance;
        Check("GPU paneli veri üretiyor", g != null && g.Latest.Valid);
        if (g != null && g.Latest.Valid)
        {
            GpuSample s = g.Latest;
            Check("GPU toplamý = Unity + Model + Diðer", Mathf.Abs(s.Total - (s.Unity + s.Model + s.Other)) <= 1.5f,
                  "toplam=" + F(s.Total, "0") + " unity=" + F(s.Unity, "0") + " model=" + F(s.Model, "0") + " diðer=" + F(s.Other, "0"));
            Check("Model VRAM'de yüklü (>500 MB)", s.ModelVramMb > 500f, "model VRAM=" + F(s.ModelVramMb, "0") + " MB", true);
            Info("GPU motoru=" + s.Engine + " VRAM kullanýlan=" + F(s.UsedVramMb, "0") + "/" + F(s.TotalVramMb, "0") +
                 " MB, nvidia-smi GPU=%" + F(s.SmiUtil, "0"));
        }
    }

    // ---------------------------------------------------------------
    // 2) Bot, doðma ve sýfýrlama
    // ---------------------------------------------------------------
    private IEnumerator PhaseBot()
    {
        Section("2) BOT, DOÐMA VE SIFIRLAMA (yoldaþsýz, 2 kýsa bölüm)");
        SetPhase("bot ve sýfýrlama testi");

        int obsStart = resetObs.Count;
        trackBot = true; hasLast = false; botDist = 0f;

        BeginRun(ExperimentCondition.NoCompanion, 2, 9000, 25f, new[] { 2f, 10f }, 2, 2);
        yield return null;
        while (RunBusy()) yield return null;
        trackBot = false;

        List<EpisodeResult> res = new List<EpisodeResult>(em.Results);
        Check("2 bölüm tamamlandý", res.Count == 2 && !AnyAborted(res), "tamamlanan=" + res.Count);
        for (int i = 0; i < res.Count; i++) Line(res[i]);

        bool spawnOk = res.Count > 0;
        int kills = 0;
        for (int i = 0; i < res.Count; i++)
        {
            if (res[i].EnemiesSpawned != 4) spawnOk = false;
            kills += res[i].EnemiesKilled;
        }
        Check("Dalgalar doðru sayýda düþman doðurdu (bölüm baþýna 4)", spawnOk);
        Check("Bot hareket etti (yol > 10 birim)", botDist > 10f, "yol=" + F(botDist));
        Check("Bot en az 1 düþman öldürdü", kills >= 1, "öldürülen=" + kills, true);

        for (int i = obsStart; i < resetObs.Count; i++)
        {
            ResetObs o = resetObs[i];
            bool ok = o.PlayerHp >= o.PlayerMax - 0.01f && o.PlayerDist < 0.6f && o.Enemies == 0 && !o.NpcActive;
            Check("Bölüm " + (o.Index + 1) + " baþlangýcý temiz (oyuncu can/konum, düþman=0, yoldaþ kapalý)", ok,
                  "can=" + F(o.PlayerHp, "0") + "/" + F(o.PlayerMax, "0") + " konumFarký=" + F(o.PlayerDist) +
                  " düþman=" + o.Enemies + " yoldaþAktif=" + o.NpcActive);
        }
    }

    // ---------------------------------------------------------------
    // 3) Komutlar
    // ---------------------------------------------------------------
    private IEnumerator PhaseCommands()
    {
        Section("3) KOMUT DOÐRULUÐU (8 komut, B kapalý, otonom kapalý)");
        SetPhase("komut testi");

        brain.gameObject.SetActive(true);
        brain.Paused = false;
        brain.AutonomyEnabled = false;
        brain.MultiStepGoals = false;
        brain.AgenticAutonomy = false;
        playerHealth.ResetToFull();
        npcHealth.ResetToFull();
        cmdQueue.Clear();

        int correct = 0;
        float latSum = 0f;
        int latN = 0;

        for (int i = 0; i < Cases.Length && !abort; i++)
        {
            CmdCase c = Cases[i];
            cmdQueue.Clear();
            brain.SubmitCommand(c.Text);

            DecisionRecord got = null;
            float t = 0f;
            while (got == null && t < 45f && !abort)
            {
                if (cmdQueue.Count > 0) got = cmdQueue.Dequeue();
                else { t += Time.unscaledDeltaTime; yield return null; }
            }

            string expect = c.Tool + (c.Room != null ? "(" + c.Room + ")" : "");
            if (got == null)
            {
                Check("Komut '" + c.Text + "' -> " + expect, false, "45 sn içinde karar gelmedi");
            }
            else
            {
                bool ok = got.Tool == c.Tool && (c.Room == null || got.Room == c.Room);
                if (ok) correct++;
                if (got.Latency > 0f) { latSum += got.Latency; latN++; }
                Check("Komut '" + c.Text + "' -> beklenen " + expect, ok,
                      "gelen=" + got.Tool + (string.IsNullOrEmpty(got.Room) ? "" : "(" + got.Room + ")") +
                      " sonuç=" + got.Outcome + " gecikme=" + F(got.Latency) + "s");
            }

            float pause = 0f;
            while (pause < 1.5f && !abort) { pause += Time.unscaledDeltaTime; yield return null; }
        }

        Info("Komut doðruluðu: " + correct + "/" + Cases.Length + ", ortalama gecikme=" +
             (latN > 0 ? F(latSum / latN) : "-") + " sn");
        Check("Komut doðruluðu >= 7/8", correct >= 7, correct + "/" + Cases.Length, correct >= 5);
    }

    // ---------------------------------------------------------------
    // 4) Kalibrasyon
    // ---------------------------------------------------------------
    private IEnumerator PhaseCalibration()
    {
        Section("4) ZORLUK KALÝBRASYONU (yoldaþsýz bot, " + calibrationEpisodesPerLevel + " bölüm/seviye, " +
                F(calibrationEpisodeSeconds, "0") + " sn)");

        for (int li = 0; li < Levels.GetLength(0) && !abort; li++)
        {
            SetPhase("kalibrasyon seviye " + LevelNames[li]);
            LevelData ld = new LevelData();
            ld.Name = LevelNames[li];
            ld.Min = Levels[li, 0];
            ld.Max = Levels[li, 1];

            BeginRun(ExperimentCondition.NoCompanion, calibrationEpisodesPerLevel, calibrationBaseSeed,
                     calibrationEpisodeSeconds, (float[])CalWaves.Clone(), ld.Min, ld.Max);
            yield return null;
            while (RunBusy()) yield return null;

            ld.Eps.AddRange(em.Results);
            levelData.Add(ld);

            Info("Seviye " + ld.Name + " (dalga baþýna " + ld.Min + "-" + ld.Max + " düþman):");
            for (int i = 0; i < ld.Eps.Count; i++) Line(ld.Eps[i]);
        }

        // öneri: ölüm oraný 0,5'e en yakýn seviye (eþitlikte daha zor olan)
        float bestDiff = 9f;
        for (int i = 0; i < levelData.Count; i++)
        {
            if (levelData[i].Eps.Count == 0) continue;
            float diff = Mathf.Abs(levelData[i].DeathRate - 0.5f);
            if (diff <= bestDiff) { bestDiff = diff; recLevel = i; }
        }

        rep.AppendLine();
        rep.AppendLine("Kalibrasyon özeti (yoldaþsýz):");
        for (int i = 0; i < levelData.Count; i++)
        {
            LevelData d = levelData[i];
            rep.AppendLine("  Seviye " + d.Name + " [" + d.Min + "-" + d.Max + "]: bölüm=" + d.Eps.Count +
                           " ölüm=" + d.Deaths + " (oran " + F(d.DeathRate, "0.00") + ")" +
                           " ortSüre=" + F(d.MeanSurvival) + "s ortHasar=" + F(d.MeanDamage, "0") +
                           " öldürülen=" + F(d.MeanKills) + "/" + F(d.MeanSpawned));
        }

        if (recLevel >= 0)
        {
            LevelData r = levelData[recLevel];
            rep.AppendLine("ÖNERÝLEN SEVÝYE: " + r.Name + "  (ölüm oraný " + F(r.DeathRate, "0.00") + ")");
            if (r.DeathRate < 0.25f)
                rep.AppendLine("  UYARI: en zor seviyede bile bot nadiren ölüyor. Daha büyük dalga ya da daha sýk dalga gerekir.");
            if (r.DeathRate > 0.75f)
                rep.AppendLine("  UYARI: en kolay seviyede bile bot çok ölüyor. Dalgalar küçültülmeli.");
            rep.AppendLine("  Not: seviye baþýna yalnýzca " + calibrationEpisodesPerLevel + " bölüm var, oran kabaca bir yön gösterir.");
        }
    }

    // ---------------------------------------------------------------
    // 5) Yoldaþlý pilot
    // ---------------------------------------------------------------
    private IEnumerator PhasePilot()
    {
        LevelData lv = levelData[recLevel];
        Section("5) YOLDAÞLI PÝLOT (seviye " + lv.Name + ", ayný tohumlar, " + calibrationEpisodesPerLevel + " bölüm)");

        for (int k = 0; k < 2 && !abort; k++)
        {
            ExperimentCondition c = k == 0 ? ExperimentCondition.LlmV2Rules : ExperimentCondition.LlmV3Goal;
            List<EpisodeResult> target = k == 0 ? pilotV2 : pilotV3;
            SetPhase("yoldaþlý pilot " + c);

            BeginRun(c, calibrationEpisodesPerLevel, calibrationBaseSeed, calibrationEpisodeSeconds,
                     (float[])CalWaves.Clone(), lv.Min, lv.Max);
            yield return null;
            while (RunBusy()) yield return null;

            target.AddRange(em.Results);
            Info(c + ":");
            for (int i = 0; i < target.Count; i++) Line(target[i]);

            int calls = 0, errors = 0, executed = 0;
            for (int i = 0; i < target.Count; i++)
            {
                calls += target[i].ModelCalls;
                errors += target[i].ModelErrors;
                executed += target[i].ActionsExecuted;
            }
            Check(c + ": model çaðrýldý", calls >= 1, "toplam çaðrý=" + calls);
            Check(c + ": model hatasý/zaman aþýmý yok", errors == 0, "hata=" + errors, true);
            Check(c + ": yoldaþ en az bir eylem uyguladý", executed >= 1, "eylem=" + executed, true);
        }

        // yan yana karþýlaþtýrma
        rep.AppendLine();
        rep.AppendLine("Yan yana (ayný tohum = ayný dalgalar):");
        for (int i = 0; i < calibrationEpisodesPerLevel; i++)
        {
            string row = "  seed " + (calibrationBaseSeed + i) + ":  ";
            row += Cell("K0", lv.Eps, i) + " | " + Cell("V2", pilotV2, i) + " | " + Cell("V3", pilotV3, i);
            rep.AppendLine(row);
        }
    }

    private static string Cell(string tag, List<EpisodeResult> list, int i)
    {
        if (i >= list.Count) return tag + ": -";
        EpisodeResult r = list[i];
        return tag + ": " + (r.Survived ? "hayatta" : "öldü") + " süre=" + F(r.SurvivalTime, "0") +
               " hasar=" + F(r.DamageTaken, "0") + " öldür=" + r.EnemiesKilled + "/" + r.EnemiesSpawned;
    }

    // ---------------------------------------------------------------
    // Koþu yardýmcýlarý (iç içe coroutine kullanmaz)
    // ---------------------------------------------------------------
    private void BeginRun(ExperimentCondition c, int count, int seed, float seconds, float[] waves, int min, int max)
    {
        em.Condition = c;
        em.Episodes = count;
        em.BaseSeed = seed;
        em.EpisodeSeconds = seconds;
        em.WaveTimes = waves;
        em.WaveSizeMin = min;
        em.WaveSizeMax = max;

        runWaited = 0f;
        runTimedOut = false;
        runTimeout = count * (seconds + 60f) + 240f;

        em.StartRun();
        if (!em.Running) Check("Koþu baþlatýldý (" + c + ")", false, "EpisodeManager.StartRun çalýþmadý");
    }

    // true: koþu sürüyor
    private bool RunBusy()
    {
        if (!em.Running) return false;

        runWaited += Time.unscaledDeltaTime;
        if (abort || runWaited > runTimeout)
        {
            if (!runTimedOut && !abort)
                Check("Koþu zaman aþýmýna uðradý", false, "bekleme=" + F(runWaited, "0") + " sn");
            runTimedOut = true;
            em.Abort();
        }
        return true;
    }

    private static bool AnyAborted(List<EpisodeResult> list)
    {
        for (int i = 0; i < list.Count; i++) if (list[i].Aborted) return true;
        return false;
    }

    // ---------------------------------------------------------------
    // Olaylar
    // ---------------------------------------------------------------
    private void OnEpisodeStarted(int idx)
    {
        ResetObs o = new ResetObs();
        o.Index = idx;
        o.Condition = em.Condition.ToString();
        o.PlayerHp = playerHealth.Current;
        o.PlayerMax = playerHealth.Max;
        o.PlayerDist = Unit.FlatDistance(bot.transform.position, em.PlayerStartPos);
        o.Enemies = CountEnemies();
        o.NpcActive = brain.gameObject.activeInHierarchy;
        o.NpcHp = npcHealth.Current;
        o.NpcMax = npcHealth.Max;
        o.NpcDist = Unit.FlatDistance(brain.transform.position, em.NpcStartPos);
        resetObs.Add(o);
    }

    private void OnDecided(DecisionRecord d)
    {
        if (d.Source == "command") cmdQueue.Enqueue(d);
    }

    private void OnLog(string cond, string stack, LogType type)
    {
        if (!hooked) return;

        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
        {
            errCount++;
            if (errs.Count < 50) errs.Add(Cut(cond, 300));
        }
        else if (type == LogType.Warning)
        {
            warnCount++;
            if (warns.Count < 50) warns.Add(Cut(cond, 300));
        }
    }

    private static int CountEnemies()
    {
        int n = 0;
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u != null && u.Faction == FactionType.Enemy && !u.Health.IsDead) n++;
        }
        return n;
    }

    // ---------------------------------------------------------------
    // Rapor
    // ---------------------------------------------------------------
    private void WriteReport()
    {
        // tüm bölüm baþlangýçlarý için toplu sýfýrlama kontrolü
        int bad = 0, withNpc = 0, npcBad = 0;
        for (int i = 0; i < resetObs.Count; i++)
        {
            ResetObs o = resetObs[i];
            if (!(o.PlayerHp >= o.PlayerMax - 0.01f && o.PlayerDist < 0.6f && o.Enemies == 0)) bad++;
            if (o.NpcActive)
            {
                withNpc++;
                if (!(o.NpcHp >= o.NpcMax - 0.01f && o.NpcDist < 0.8f)) npcBad++;
            }
        }

        rep.AppendLine();
        Section("6) TOPLU KONTROLLER");
        Check("Tüm bölüm baþlangýçlarý temiz (oyuncu)", bad == 0, resetObs.Count + " bölüm baþlangýcý, bozuk=" + bad);
        if (withNpc > 0)
            Check("Yoldaþlý bölüm baþlangýçlarý temiz (can ve konum)", npcBad == 0, withNpc + " bölüm, bozuk=" + npcBad);

        float fpsAvg = fpsN > 0 ? fpsSum / fpsN : 0f;
        Check("Bölümler boyunca ortalama FPS >= 30", fpsAvg >= 30f, "ortalama=" + F(fpsAvg, "0") + " en düþük=" + F(fpsMin, "0"), true);
        Check("Konsolda hata (Error/Exception) yok", errCount == 0, "hata sayýsý=" + errCount);
        Info("Konsol uyarý sayýsý=" + warnCount);

        if (errs.Count > 0)
        {
            rep.AppendLine();
            rep.AppendLine("KONSOL HATALARI:");
            for (int i = 0; i < errs.Count; i++) rep.AppendLine("  " + errs[i]);
        }
        if (warns.Count > 0)
        {
            rep.AppendLine();
            rep.AppendLine("KONSOL UYARILARI (ilk " + warns.Count + "):");
            for (int i = 0; i < warns.Count; i++) rep.AppendLine("  " + warns[i]);
        }

        // önerilen deðerler
        if (recLevel >= 0)
        {
            LevelData r = levelData[recLevel];
            rep.AppendLine();
            rep.AppendLine("ÖNERÝLEN DENEY AYARLARI (EpisodeManager Inspector):");
            rep.AppendLine("  Episode Seconds = " + F(calibrationEpisodeSeconds, "0"));
            rep.AppendLine("  Wave Times = 5, 20, 35, 50, 65");
            rep.AppendLine("  Wave Size Min = " + r.Min + ", Wave Size Max = " + r.Max);
        }

        StringBuilder head = new StringBuilder();
        head.AppendLine("OTOMATÝK TEST RAPORU");
        head.AppendLine("Tarih: " + startedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) +
                        "  Süre: " + F((float)(DateTime.Now - startedAt).TotalMinutes, "0.0") + " dk" +
                        (abort ? "  (KULLANICI ÝPTAL ETTÝ, kýsmi rapor)" : ""));
        head.AppendLine("Unity: " + Application.unityVersion + "  GPU: " + SystemInfo.graphicsDeviceName +
                        "  CPU çekirdek: " + SystemInfo.processorCount + "  RAM: " + SystemInfo.systemMemorySize + " MB");
        head.AppendLine("ÖZET: PASS=" + nPass + "  FAIL=" + nFail + "  WARN=" + nWarn +
                        (nFail == 0 ? "   -> KRÝTÝK SORUN YOK" : "   -> BAÞARISIZ KONTROL VAR"));
        head.AppendLine(new string('=', 70));

        string text = head.ToString() + rep.ToString();
        string path = Path.Combine(LogDir(), "selftest_" + startedAt.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".txt");
        try
        {
            Directory.CreateDirectory(LogDir());
            File.WriteAllText(path, text, new UTF8Encoding(true));
            lastReport = Path.GetFileName(path) + "  (PASS " + nPass + " / FAIL " + nFail + " / WARN " + nWarn + ")";
            GUIUtility.systemCopyBuffer = path;
            Debug.Log("[TEST] Rapor yazýldý: " + path + "  PASS=" + nPass + " FAIL=" + nFail + " WARN=" + nWarn);
        }
        catch (Exception e)
        {
            lastReport = "RAPOR YAZILAMADI: " + e.Message;
            Debug.LogError("[TEST] Rapor yazýlamadý: " + e.Message);
        }
    }

    private void Check(string name, bool ok, string detail = "", bool warnOnly = false)
    {
        string tag = ok ? "[PASS]" : (warnOnly ? "[WARN]" : "[FAIL]");
        if (ok) nPass++; else if (warnOnly) nWarn++; else nFail++;

        rep.Append(tag).Append(' ').Append(name);
        if (!string.IsNullOrEmpty(detail)) rep.Append(" - ").Append(detail);
        rep.AppendLine();
    }

    private void Info(string text) { rep.AppendLine("       " + text); }

    private void Section(string title)
    {
        rep.AppendLine();
        rep.AppendLine(title);
        rep.AppendLine(new string('-', 70));
    }

    private void Line(EpisodeResult r)
    {
        rep.AppendLine("  seed " + r.Seed + " [" + r.Condition + "]: " +
            (r.Aborted ? "ÝPTAL" : (r.Survived ? "HAYATTA" : "ÖLDÜ")) +
            " süre=" + F(r.SurvivalTime) + "s canSon=" + F(r.PlayerHpEnd, "0") +
            " hasar=" + F(r.DamageTaken, "0") + " iyileþme=" + F(r.HealReceived, "0") +
            " düþman=" + r.EnemiesKilled + "/" + r.EnemiesSpawned +
            " çaðrý=" + r.ModelCalls + " ortGec=" + F(r.MeanLatency) + "s maxGec=" + F(r.MaxLatency) + "s" +
            " hata=" + r.ModelErrors + " bayat=" + r.StaleSkipped + " yanlýþ=" + r.WrongActions +
            " eylem=" + r.ActionsExecuted + " iyileþtirme=" + r.HealsDelivered + " yoldaþÖldü=" + r.NpcDead +
            " gpu(top/unity/model)=%" + F(r.Gpu.MeanTotal, "0") + "/%" + F(r.Gpu.MeanUnity, "0") + "/%" + F(r.Gpu.MeanModel, "0") +
            " tepeModelVRAM=" + F(r.Gpu.PeakModelVramMb, "0") + "MB");
    }

    // ---------------------------------------------------------------
    // Ayar kaydet/geri yükle
    // ---------------------------------------------------------------
    private void SaveOriginals()
    {
        origCond = em.Condition;
        origEpisodes = em.Episodes;
        origSeed = em.BaseSeed;
        origSeconds = em.EpisodeSeconds;
        origWaves = em.WaveTimes != null ? (float[])em.WaveTimes.Clone() : new float[0];
        origMin = em.WaveSizeMin;
        origMax = em.WaveSizeMax;
        origAutonomy = brain.AutonomyEnabled;
        origAgentic = brain.AgenticAutonomy;
        origMulti = brain.MultiStepGoals;
    }

    private void Restore()
    {
        em.Condition = origCond;
        em.Episodes = origEpisodes;
        em.BaseSeed = origSeed;
        em.EpisodeSeconds = origSeconds;
        em.WaveTimes = origWaves;
        em.WaveSizeMin = origMin;
        em.WaveSizeMax = origMax;
        brain.AutonomyEnabled = origAutonomy;
        brain.AgenticAutonomy = origAgentic;
        brain.MultiStepGoals = origMulti;
        brain.Paused = false;
        brain.gameObject.SetActive(true);
    }

    private void SetPhase(string name)
    {
        phase = name;
        phaseStart = Time.unscaledTime;
    }

    // ---------------------------------------------------------------
    private static string LogDir()
    {
        return Path.Combine(Directory.GetParent(Application.dataPath).FullName, "ExperimentLogs");
    }

    private static string F(float v, string fmt = "0.0")
    {
        return v.ToString(fmt, CultureInfo.InvariantCulture);
    }

    private static string Cut(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\n", " ").Replace("\r", " ");
        return s.Length <= max ? s : s.Substring(0, max) + "...";
    }

    private void OnGUI()
    {
        const float top = 150f;

        if (!running)
        {
            GUI.Box(new Rect(10f, top, 300f, 100f), GUIContent.none);
            GUI.Label(new Rect(16f, top + 2f, 290f, 22f), "OTOMATÝK TEST (yaklaþýk 20 dk)");
            if (!string.IsNullOrEmpty(lastReport))
                GUI.Label(new Rect(16f, top + 24f, 290f, 40f), "Son rapor: " + lastReport);
            if (GUI.Button(new Rect(16f, top + 66f, 288f, 28f), "Tüm testleri çalýþtýr (F6)")) StartAll();
            return;
        }

        float el = Time.unscaledTime - phaseStart;
        GUI.Box(new Rect(10f, top, 300f, 70f), GUIContent.none);
        GUI.Label(new Rect(16f, top + 2f, 290f, 66f),
            "OTOMATÝK TEST ÇALIÞIYOR (F5 iptal)\nAþama: " + phase + "\nAþama süresi: " + F(el, "0") + " sn\nBilgisayara dokunmana gerek yok.");
    }
}