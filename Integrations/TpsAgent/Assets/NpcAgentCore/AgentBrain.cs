using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(NpcActionExecutor))]
[RequireComponent(typeof(OllamaClient))]
public class AgentBrain : MonoBehaviour
{
    [Header("Komutlar")]
    [SerializeField] private int maxQueuedCommands = 3;
    [SerializeField] private int maxCommandLength = 200;

    [Header("Otonom mod")]
    [SerializeField] private bool autonomyEnabled = true;
    [SerializeField] private float minSecondsBetweenTicks = 4f;
    [SerializeField] private float emergencyHpRatio = 0.35f;
    [Tooltip("player_hit tetikleyicisi, son vurulmadan bu kadar saniye sonra bayat sayılır.")]
    [SerializeField] private float staleHitSeconds = 10f;

    [Header("Hedef-temelli otonom mod (v3)")]
    [SerializeField] private bool agenticAutonomy = false;
    [SerializeField] private int memorySize = 4;
    [Tooltip("Aynı mesaj bu süre içinde tekrar gösterilmez.")]
    [SerializeField] private float sayRepeatSeconds = 15f;

    [Header("Çok adımlı komutlar (B)")]
    [SerializeField] private bool multiStepGoals = false;
    [SerializeField] private int maxGoalSteps = 4;
    [SerializeField] private float goalTimeoutSeconds = 90f;

    public event Action<string> Logged;
    public event Action<DecisionRecord> Decided;

    // v3: ajan bir sonraki kendi kontrol zamanın� se�ince (saniye) tetiklenir
    public event Action<float> NextCheckChosen;

    // v3: ajan oyuncuya k�sa bir mesaj s�yleyince tetiklenir (konu�ma balonu için)
    public event Action<string> Said;

    public bool AutonomyEnabled
    {
        get => autonomyEnabled;
        set => autonomyEnabled = value;
    }

    public bool AgenticAutonomy
    {
        get => agenticAutonomy;
        set => agenticAutonomy = value;
    }

    public bool MultiStepGoals
    {
        get => multiStepGoals;
        set => multiStepGoals = value;
    }

    public bool GoalActive => goalActive;
    public string GoalText => goalActive ? goalText : "";
    public int GoalStep => goalStep;
    public int MaxGoalSteps => maxGoalSteps;

    public bool ModelReady { get; private set; }
    public bool Busy => warming || inFlight;

    // Deney d�zene�i: true iken yeni model iste�i ba�lat�lmaz
    public bool Paused { get; set; }

    // Hi� model iste�i/d�ng�s� s�rm�yorsa true
    public bool Idle => !warming && !inFlight && !pumping;

    // Otonom modda ajan�n �a��rabilece�i eylemler (di�erleri reddedilir)
    private static readonly HashSet<string> AutonomousAllowed =
        new HashSet<string> { "heal_player", "assist_player", "follow_player" };

    // multiple_enemies tetikleyicisinin e�i�i (AutonomousMonitor ile ayn� olmal�)
    private const int MultipleEnemiesMin = 2;

    private NpcActionExecutor npc;
    private Health npcHealth;
    private OllamaClient client;
    private readonly Queue<string> commands = new Queue<string>();

    private bool warming;
    private bool inFlight;
    private bool pumping;
    private string pendingTrigger;
    private float nextAllowedTickTime;
    private string currentSource = "none"; // none | player | autonomous

    private string lastSaid = "";
    private float lastSaidTime = -999f;

    // Hedef (Çok adımlı komut) durumu
    private bool goalActive;
    private string goalText = "";
    private int goalStep;                    // ba�lat�lan ad�m sayısı
    private float goalLastProgress;
    private bool goalInFlight;               // hedef ad�m� için model iste�i sürüyor
    private bool goalWaitingForAction;       // hedefin eylemi �al���yor, bitmesi bekleniyor
    private bool goalMoreStepsExpected;      // model "bu eylemden sonra iş var" dedi
    private bool goalStepPending;            // s�radaki ad�m için model �a�r�lmal�
    private NpcAction goalExpectedAction = NpcAction.Idle;
    private string goalLastResult = "";
    private readonly List<string> goalSteps = new List<string>();

    private struct MemoryItem
    {
        public float At;
        public string Text;
    }

    // Model iste�i g�nderildi�i andaki durum (ajan�n g�rd��� durum)
    private struct Snapshot
    {
        public float At;
        public float PlayerHp;
        public int EnemiesTargeting;
        public string NpcAction;
    }

    private readonly List<MemoryItem> memory = new List<MemoryItem>();

    private bool NpcDead => npcHealth != null && npcHealth.IsDead;

    private void Awake()
    {
        npc = GetComponent<NpcActionExecutor>();
        client = GetComponent<OllamaClient>();
        npcHealth = GetComponent<Health>();
    }

    private void OnEnable()
    {
        npc.ActionFinished += OnNpcActionFinished;
    }

    private void OnDisable()
    {
        if (npc != null) npc.ActionFinished -= OnNpcActionFinished;
    }

    private void Start()
    {
        StartCoroutine(Warmup());
    }

    private void Update()
    {
        if (pendingTrigger != null || commands.Count > 0 || goalStepPending) TryPump();

        // Hedef �ok uzun s�redir ilerlemiyorsa iptal et
        if (goalActive && !inFlight && !goalInFlight && Time.time - goalLastProgress > goalTimeoutSeconds)
            FinishGoal("goal_aborted", "timeout");
    }

    // ---------------------------------------------------------------
    // D��ar�dan �a�r�lanlar
    // ---------------------------------------------------------------
    public void SubmitCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        if (Paused) return;

        text = text.Trim();
        if (text.Length > maxCommandLength) text = text.Substring(0, maxCommandLength);

        if (commands.Count >= maxQueuedCommands)
        {
            Report("Komut kuyruğu dolu, komut atlandı: " + text);
            return;
        }

        Report("Oyuncu komutu: " + text);
        commands.Enqueue(text);
        TryPump();
    }

    public void RequestTick(string trigger)
    {
        if (!autonomyEnabled || !ModelReady || NpcDead || Paused || !isActiveAndEnabled) return;

        if (Priority(trigger) >= Priority(pendingTrigger)) pendingTrigger = trigger;
        TryPump();
    }

    // Deney d�zene�i: yeni b�l�m için ajan durumunu s�f�rlar.
    // �nce Paused = true yap�lmal� ve Idle true olana kadar beklenmelidir.
    public void ResetForEpisode()
    {
        commands.Clear();
        pendingTrigger = null;
        memory.Clear();
        currentSource = "none";
        lastSaid = "";
        lastSaidTime = -999f;
        nextAllowedTickTime = 0f;

        goalActive = false;
        goalText = "";
        goalStep = 0;
        goalSteps.Clear();
        goalLastResult = "";
        goalInFlight = false;
        goalWaitingForAction = false;
        goalStepPending = false;
        goalMoreStepsExpected = false;
        goalExpectedAction = NpcAction.Idle;
    }

    private static int Priority(string trigger)
    {
        switch (trigger)
        {
            case null: return 0;
            case "heartbeat": return 1;
            case "multiple_enemies": return 2;
            case "player_hit": return 2;
            case "player_low_hp": return 3;
            default: return 1;
        }
    }

    // ---------------------------------------------------------------
    // �stek s�ras�: tek seferde tek model iste�i.
    // �ncelik: oyuncu komutu > hedef ad�m� > otonom tick
    // ---------------------------------------------------------------
    private void TryPump()
    {
        if (pumping || warming || Paused || !isActiveAndEnabled) return;

        bool tickReady = pendingTrigger != null && Time.time >= nextAllowedTickTime;
        bool goalReady = goalActive && goalStepPending;
        if (commands.Count > 0 || goalReady || tickReady) StartCoroutine(Pump());
    }

    private IEnumerator Pump()
    {
        pumping = true;

        while (true)
        {
            if (Paused) break;

            if (NpcDead)
            {
                pendingTrigger = null;
                if (goalActive) FinishGoal("goal_aborted", "npc_dead");
                if (commands.Count == 0) break;

                string ignored = commands.Dequeue();
                Report("NPC öldü, komut yok sayıldı: " + ignored);
                Finish(NewRecord("command", "", ignored, null, TakeSnapshot()), "npc_dead", "NPC öldü");
                continue;
            }

            if (commands.Count > 0)
            {
                yield return RunCommand(commands.Dequeue());
            }
            else if (goalActive && goalStepPending)
            {
                if (goalStep >= maxGoalSteps)
                {
                    FinishGoal("goal_aborted", "max_steps");
                    continue;
                }
                yield return RunGoalStep();
            }
            else if (pendingTrigger != null && Time.time >= nextAllowedTickTime)
            {
                string trigger = pendingTrigger;
                pendingTrigger = null;
                if (!autonomyEnabled) continue;
                yield return RunTick(trigger);
            }
            else
            {
                break;
            }
        }

        pumping = false;
    }

    // Modeli GPU'ya �nceden y�kler
    private IEnumerator Warmup()
    {
        warming = true;
        Report("Model ısınıyor (ilk istek 10-30 sn sürebilir)...");

        ChatResult r = null;
        yield return client.Chat("WORLD_STATE: {}\nPLAYER_COMMAND: hold position", res => r = res, true);

        warming = false;
        ModelReady = r != null && r.Ok;

        if (ModelReady) Report("Model hazır (" + r.Seconds.ToString("0.0") + " sn).");
        else Report("Model HAZIR DEĞİL: " + (r != null ? r.Error : "bilinmeyen hata"));

        TryPump();
    }

    private string BuildStateJson()
    {
        WorldState s = WorldStateBuilder.Build(npc);
        s.npc.action_source = npc.Current == NpcAction.Idle ? "none" : currentSource;
        return JsonUtility.ToJson(s, false);
    }

    // ---------------------------------------------------------------
    // Oyuncu komutu
    // ---------------------------------------------------------------
    private IEnumerator RunCommand(string cmd)
    {
        // Çok adımlı mod: komut bir hedef olur, eski hedef iptal edilir
        if (multiStepGoals)
        {
            if (goalActive) FinishGoal("goal_aborted", "replaced by new command");
            StartGoal(cmd);
            yield return RunGoalStep();
            yield break;
        }

        Snapshot snap = TakeSnapshot();
        string userContent = "WORLD_STATE: " + BuildStateJson() + "\nPLAYER_COMMAND: " + cmd;

        ChatResult r = null;
        inFlight = true;
        yield return client.Chat(userContent, res => r = res);
        inFlight = false;

        ApplyCommandResult(r, cmd, snap);
    }

    private void ApplyCommandResult(ChatResult r, string cmd, Snapshot snap)
    {
        DecisionRecord d = NewRecord("command", "", cmd, r, snap);

        if (r == null || !r.Ok)
        {
            string err = r != null ? r.Error : "yanıt yok";
            Report("Model hatası: " + err);
            Finish(d, ErrorOutcome(r), err);
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        LogThinking(r);

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report("Model araç çağırmadı (" + time + "): " + Shorten(r.Content, 120));
            Finish(d, "no_tool", Shorten(r.Content, 120));
            return;
        }

        string why = string.IsNullOrEmpty(r.Reason) ? "" : " | " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        string call = string.IsNullOrEmpty(r.Room) ? r.ToolName + "()" : r.ToolName + "(" + r.Room + ")";

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report("AJAN: " + r.ToolName + why + " | " + time + src);
            Finish(d, r.ToolName, "");
            return;
        }

        Report("AJAN: " + call + why + " | " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, r.Room);
        SayFromResult(ar);
        if (ar.Ok)
        {
            currentSource = "player";
            Finish(d, "executed", ar.Message);
        }
        else
        {
            Report("  yürütücü: " + ar.Message);
            Finish(d, "rejected_executor", ar.Message);
        }
    }

    // ---------------------------------------------------------------
    // Hedef (Çok adımlı komut) d�ng�s�
    // ---------------------------------------------------------------
    private void StartGoal(string text)
    {
        goalActive = true;
        goalText = text;
        goalStep = 0;
        goalSteps.Clear();
        goalLastResult = "";
        goalWaitingForAction = false;
        goalStepPending = false;
        goalMoreStepsExpected = false;
        goalInFlight = false;
        goalExpectedAction = NpcAction.Idle;
        goalLastProgress = Time.time;
    }

    private IEnumerator RunGoalStep()
    {
        goalStepPending = false;
        goalStep++;
        goalLastProgress = Time.time;

        Snapshot snap = TakeSnapshot();
        string userContent = "WORLD_STATE: " + BuildStateJson() +
                             "\nPLAYER_GOAL: " + goalText +
                             "\nGOAL_STEP: " + goalStep + " of " + maxGoalSteps +
                             BuildGoalHistoryText();
        if (goalStep > 1 && !string.IsNullOrEmpty(goalLastResult))
            userContent += "\nLAST_ACTION_RESULT: " + goalLastResult;

        Debug.Log("[GOAL-INPUT] " + userContent);

        ChatResult r = null;
        inFlight = true;
        goalInFlight = true;
        yield return client.Chat(userContent, res => r = res, false, PromptKind.Goal);
        goalInFlight = false;
        inFlight = false;

        ApplyGoalResult(r, snap);
    }

    private string BuildGoalHistoryText()
    {
        if (goalSteps.Count == 0) return "\nSTEPS_SO_FAR: (none)";

        string s = "\nSTEPS_SO_FAR:";
        for (int i = 0; i < goalSteps.Count; i++) s += "\n- " + goalSteps[i];
        return s;
    }

    private void ApplyGoalResult(ChatResult r, Snapshot snap)
    {
        if (!goalActive) return; // hedef bu arada bitti (örneğin NPC öldü)

        string trig = "step " + goalStep + "/" + maxGoalSteps;
        if (goalStep > 1 && !string.IsNullOrEmpty(goalLastResult)) trig += " after: " + Shorten(goalLastResult, 80);

        DecisionRecord d = NewRecord("goal_step", trig, goalText, r, snap);
        d.PromptMode = "goal";
        string tag = "HEDEF[" + goalStep + "/" + maxGoalSteps + "] ";

        if (r == null || !r.Ok)
        {
            string err = r != null ? r.Error : "yanıt yok";
            Report(tag + "model hatası: " + err);
            Finish(d, ErrorOutcome(r), err);
            FinishGoal("goal_failed", err);
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        string why = string.IsNullOrEmpty(r.Reason) ? "" : " | " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        LogThinking(r);

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report(tag + "araç çağırmadı (" + time + "): " + Shorten(r.Content, 100));
            Finish(d, "no_tool", Shorten(r.Content, 100));
            FinishGoal("goal_failed", "no tool");
            return;
        }

        if (r.ToolName == "goal_complete")
        {
            Report(tag + "goal_complete" + why + " | " + time);
            Finish(d, "goal_complete", "");
            FinishGoal("goal_done", "model: goal_complete");
            return;
        }

        if (r.ToolName == "refuse" || r.ToolName == "no_action")
        {
            Report(tag + r.ToolName + why + " | " + time);
            Finish(d, r.ToolName, "");
            FinishGoal("goal_refused", r.Reason ?? "");
            return;
        }

        string call = string.IsNullOrEmpty(r.Room) ? r.ToolName + "()" : r.ToolName + "(" + r.Room + ")";
        string more = IsFiniteGoalTool(r.ToolName) ? " | devam: " + (r.MoreSteps ? "evet" : "hayır") : "";
        Report(tag + call + why + more + " | " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, r.Room);
        SayFromResult(ar);
        if (ar.Ok)
        {
            currentSource = "player";
            Finish(d, "executed", ar.Message);
            goalSteps.Add("step " + goalStep + ": " + call);

            if (!IsFiniteGoalTool(r.ToolName))
            {
                // follow / hold / assist s�regelen durumlard�r: hedef burada biter
                FinishGoal("goal_done", "terminal action " + r.ToolName);
            }
            else
            {
                goalWaitingForAction = true;
                goalMoreStepsExpected = r.MoreSteps;
                goalExpectedAction = MapGoalAction(r.ToolName);
                goalLastProgress = Time.time;
            }
        }
        else
        {
            // Y�r�t�c� reddetti: ajan sonucu g�r�p yeniden planlas�n (ad�m s�n�r� korur)
            Report("  yürütücü: " + ar.Message);
            Finish(d, "rejected_executor", ar.Message);
            goalSteps.Add("step " + goalStep + ": " + call + " -> REJECTED: " + ar.Message);
            goalLastResult = call + " rejected: " + ar.Message;
            goalWaitingForAction = false;
            goalStepPending = true;
        }
    }

    // Y�r�t�c� bir eylemi bitirince �a�r�l�r
    private void OnNpcActionFinished(NpcAction ended, string room, string message)
    {
        if (!goalActive) return;

        string what = ended + (string.IsNullOrEmpty(room) ? "" : "(" + room + ")");
        goalLastResult = what + " finished: " + message;
        goalLastProgress = Time.time;

        bool ownAction = goalWaitingForAction && ended == goalExpectedAction;

        if (ownAction && goalSteps.Count > 0)
            goalSteps[goalSteps.Count - 1] += " => " + message;
        else
            goalSteps.Add("(interrupt) " + what + " finished: " + message);

        // Model iste�i s�rerken gelen olay yalnızca kaydedilir (�ift ad�m olmas�n)
        if (goalInFlight) return;

        goalWaitingForAction = false;

        if (ownAction && !goalMoreStepsExpected)
        {
            FinishGoal("goal_done", goalLastResult);
            return;
        }

        goalStepPending = true;
    }

    private void FinishGoal(string outcome, string detail)
    {
        if (!goalActive) return;

        DecisionRecord e = NewRecord("goal_end", "steps=" + goalStep, goalText, null, TakeSnapshot());
        e.PromptMode = "goal";

        goalActive = false;
        goalWaitingForAction = false;
        goalStepPending = false;
        goalInFlight = false;

        Report("HEDEF bitti: " + outcome + (string.IsNullOrEmpty(detail) ? "" : " (" + Shorten(detail, 80) + ")"));
        Finish(e, outcome, detail);
        goalSteps.Clear();
    }

    // S�resi biten (biti�i olan) hedef ara�lar�: eylem bitince sonu� gelir.
    private static bool IsFiniteGoalTool(string tool)
    {
        return tool == "go_to" || tool == "attack_enemy" || tool == "heal_player";
    }

    private static NpcAction MapGoalAction(string tool)
    {
        switch (tool)
        {
            case "go_to": return NpcAction.GoTo;
            case "attack_enemy": return NpcAction.AttackEnemy;
            case "heal_player": return NpcAction.HealPlayer;
            default: return NpcAction.Idle;
        }
    }

    // ---------------------------------------------------------------
    // Otonom karar
    // ---------------------------------------------------------------
    private IEnumerator RunTick(string trigger)
    {
        // Tetikleyici s�raya girdiçinden beri durum de�i�mi� olabilir: bayatsa model �a�r�lmaz
        string staleWhy;
        if (!TriggerStillValid(trigger, out staleWhy))
        {
            string staleTag = "OTONOM" + (agenticAutonomy ? "-v3" : "") + "[" + trigger + "] ";
            Report(staleTag + "bayat tetikleyici, model çağrılmadı: " + staleWhy);

            DecisionRecord ds = NewRecord("tick", trigger, "", null, TakeSnapshot());
            Finish(ds, "skipped_stale", staleWhy);
            yield break;
        }

        Snapshot snap = TakeSnapshot();
        string userContent = "WORLD_STATE: " + BuildStateJson() +
                             "\nAUTONOMOUS_TICK: no player order. Decide if the companion should act now. trigger=" + trigger;

        // v3: son kararlar� da modele göster (�nce ekle, sonra logla)
        if (agenticAutonomy)
        {
            userContent += BuildMemoryText();
            Debug.Log("[TICK-INPUT] " + userContent);
        }

        ChatResult r = null;
        inFlight = true;
        yield return client.Chat(userContent, res => r = res, false,
            agenticAutonomy ? PromptKind.Autonomous : PromptKind.Command);
        inFlight = false;

        nextAllowedTickTime = Time.time + minSecondsBetweenTicks;
        ApplyTickResult(r, trigger, snap);
    }

    // Tetikleyici h�l� anlaml� m�? (durum de�i�mi�se gereksiz model �a�r�s�n� �nler)
    private bool TriggerStillValid(string trigger, out string why)
    {
        why = "";
        Unit p = Unit.FindNearest(transform.position, FactionType.Player, 9999f);
        if (p == null)
        {
            why = "oyuncu yok";
            return false;
        }

        switch (trigger)
        {
            case "player_low_hp":
                {
                    if (p.Health.Normalized > emergencyHpRatio)
                    {
                        why = "oyuncu canı eşiğin üstünde (%" + Mathf.RoundToInt(p.Health.Normalized * 100f) + ")";
                        return false;
                    }
                    break;
                }
            case "multiple_enemies":
                {
                    int n = CountEnemiesTargeting(p);
                    if (n < MultipleEnemiesMin)
                    {
                        why = "oyuncuyu hedefleyen düşman sayısı " + n;
                        return false;
                    }
                    break;
                }
            case "player_hit":
                {
                    float since = Time.time - p.Health.LastDamagedTime;
                    if (since > staleHitSeconds)
                    {
                        why = "son vurulmadan " + since.ToString("0.0") + " sn geçti";
                        return false;
                    }
                    break;
                }
        }

        return true;
    }

    private void ApplyTickResult(ChatResult r, string trigger, Snapshot snap)
    {
        string tag = "OTONOM" + (agenticAutonomy ? "-v3" : "") + "[" + trigger + "] ";
        DecisionRecord d = NewRecord("tick", trigger, "", r, snap);

        if (r == null || !r.Ok)
        {
            string err = r != null ? r.Error : "yanıt yok";
            Report(tag + "model hatası: " + err);
            Finish(d, ErrorOutcome(r), err);
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        string why = string.IsNullOrEmpty(r.Reason) ? "" : " | " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        LogThinking(r);

        // v3: ajan bir sonraki kontrol zamanın� kendisi se�tiyse bildir
        if (agenticAutonomy && r.NextCheck > 0)
        {
            why += " | sonraki kontrol: " + r.NextCheck + " sn";
            NextCheckChosen?.Invoke(r.NextCheck);
        }

        // v3: ajan�n oyuncuya s�ylemek istedi�i k�sa mesaj (yalnızca eylem ger�ekle�irse gösterilir)
        string say = agenticAutonomy ? CleanSay(r.Message) : "";

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report(tag + "araç çağırmadı (" + time + "): " + Shorten(r.Content, 100));
            Finish(d, "no_tool", Shorten(r.Content, 100));
            return;
        }

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report(tag + r.ToolName + why + " | " + time);
            Finish(d, r.ToolName, "");
            return;
        }

        // Katman 1: otonom modda izinli eylem listesi
        if (!AutonomousAllowed.Contains(r.ToolName))
        {
            Report(tag + r.ToolName + " REDDEDİLDİ: otonom modda izinli değil" + why);
            Finish(d, "rejected_autonomy", "otonom modda izinli değil");
            return;
        }

        // Katman 2: ayn� eylem zaten sürüyorsa tekrar ba�latma
        if (npc.Current == MapAction(r.ToolName))
        {
            Report(tag + r.ToolName + " zaten sürüyor, atlandı" + why + " | " + time);
            Finish(d, "skipped_same", "");
            return;
        }

        // Katman 3: oyuncunun komutu �nceliklidir (acil iyile�tirme hari�)
        bool emergencyHeal = r.ToolName == "heal_player" && PlayerInEmergency();
        if (IsLockedByPlayerOrder() && !emergencyHeal)
        {
            Report(tag + r.ToolName + " ERTELENDİ: oyuncu komutu sürüyor (" + npc.Current + ")" + why);
            Finish(d, "deferred", "oyuncu komutu sürüyor: " + npc.Current);
            return;
        }

        Report(tag + r.ToolName + why + " | " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, "");
        if (ar.Ok)
        {
            currentSource = "autonomous";
            Say(say);
            Finish(d, "executed", ar.Message);
        }
        else
        {
            Report("  yürütücü: " + ar.Message);
            Finish(d, "rejected_executor", ar.Message);
        }
    }

    private bool IsLockedByPlayerOrder()
    {
        if (currentSource != "player") return false;

        switch (npc.Current)
        {
            case NpcAction.GoTo:
            case NpcAction.AttackEnemy:
            case NpcAction.HealPlayer:
            case NpcAction.AssistPlayer:
            case NpcAction.Hold:
                return true;
            default:
                return false; // Idle ve Follow kilitlemez
        }
    }

    private bool PlayerInEmergency()
    {
        Unit p = Unit.FindNearest(transform.position, FactionType.Player, 9999f);
        return p != null && p.Health.Normalized <= emergencyHpRatio;
    }

    private static NpcAction MapAction(string tool)
    {
        switch (tool)
        {
            case "heal_player": return NpcAction.HealPlayer;
            case "assist_player": return NpcAction.AssistPlayer;
            case "follow_player": return NpcAction.FollowPlayer;
            default: return NpcAction.Idle;
        }
    }

    // ---------------------------------------------------------------
    // Ajanın konu�mas�
    // ---------------------------------------------------------------
    // Modelden gelen mesaj� temizler: tek sat�r, en �ok 80 karakter, zengin metin etiketi yok
    private static string CleanSay(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Replace("<", "").Replace(">", "").Trim();
        return Shorten(s, 80);
    }

    private void SayFromResult(ActionResult ar)
    {
        if (ar != null && !string.IsNullOrEmpty(ar.Say)) Say(ar.Say);
    }

    private void Say(string message)
    {
        if (string.IsNullOrEmpty(message)) return;
        if (message == lastSaid && Time.time - lastSaidTime < sayRepeatSeconds) return;

        lastSaid = message;
        lastSaidTime = Time.time;

        Debug.Log("[NPC-SAY] " + message);
        Logged?.Invoke("[" + Time.time.ToString("0.0") + "s] <color=#7CE0FF>NPC: " + message + "</color>");
        Said?.Invoke(message);
    }

    // ---------------------------------------------------------------
    // Karar kayd� ve k�sa haf�za
    // ---------------------------------------------------------------
    private Snapshot TakeSnapshot()
    {
        Unit p = Unit.FindNearest(transform.position, FactionType.Player, 9999f);

        Snapshot s = new Snapshot();
        s.At = Time.time;
        s.PlayerHp = p != null ? p.Health.Current : -1f;
        s.EnemiesTargeting = CountEnemiesTargeting(p);
        s.NpcAction = npc.Current.ToString();
        return s;
    }

    private DecisionRecord NewRecord(string source, string trigger, string input, ChatResult r, Snapshot snap)
    {
        Unit p = Unit.FindNearest(transform.position, FactionType.Player, 9999f);

        DecisionRecord d = new DecisionRecord();
        d.GameTime = Time.time;
        d.RequestTime = snap.At;
        d.Source = source;
        d.Trigger = trigger ?? "";
        d.Input = input ?? "";

        // istek anındaki durum (ajan�n g�rd���)
        d.PlayerHp = snap.PlayerHp;
        d.EnemiesTargeting = snap.EnemiesTargeting;
        d.NpcActionBefore = snap.NpcAction ?? "";

        // karar uyguland��� andaki durum
        d.PlayerHpAtApply = p != null ? p.Health.Current : -1f;
        d.EnemiesTargetingAtApply = CountEnemiesTargeting(p);
        d.HpDrift = (d.PlayerHpAtApply >= 0f && d.PlayerHp >= 0f) ? d.PlayerHpAtApply - d.PlayerHp : 0f;

        d.PromptMode = (source == "tick" && agenticAutonomy) ? "v3_goal" : "v2_rules";

        if (r != null)
        {
            d.Tool = r.ToolName ?? "";
            d.Room = r.Room ?? "";
            d.Reason = (r.Reason ?? "") + (r.NextCheck > 0 ? " [next_check=" + r.NextCheck + "s]" : "");

            string sayText = CleanSay(r.Message);
            if (sayText.Length > 0) d.Reason += " [say=\"" + sayText + "\"]";

            d.Latency = r.Seconds;
            d.FromText = r.FromText;
        }

        return d;
    }

    private void Finish(DecisionRecord d, string outcome, string detail)
    {
        d.Outcome = outcome;
        d.Detail = detail ?? "";
        RememberDecision(d);
        Decided?.Invoke(d);
    }

    private void RememberDecision(DecisionRecord d)
    {
        if (d.Outcome == "error" || d.Outcome == "timeout" || d.Outcome == "truncated"
            || d.Outcome == "npc_dead" || d.Outcome == "skipped_stale") return;
        if (d.Source == "goal_end") return;

        string who = (d.Source == "command" || d.Source == "goal_step")
            ? "player order \"" + Shorten(d.Input, 40) + "\""
            : "autonomous (" + d.Trigger + ")";

        string tool = string.IsNullOrEmpty(d.Tool) ? "no tool" : d.Tool;

        bool plain = d.Outcome == "executed" || d.Outcome == "no_action" || d.Outcome == "refuse"
                     || string.IsNullOrEmpty(d.Detail);
        string note = plain ? "" : " (" + Shorten(d.Detail, 60) + ")";

        MemoryItem m = new MemoryItem();
        m.At = Time.time;
        m.Text = who + " -> " + tool + " -> " + d.Outcome + note;

        memory.Add(m);
        while (memory.Count > memorySize) memory.RemoveAt(0);
    }

    private string BuildMemoryText()
    {
        if (memory.Count == 0) return "\nRECENT_DECISIONS: (none yet)";

        string s = "\nRECENT_DECISIONS (oldest first):";
        for (int i = 0; i < memory.Count; i++)
        {
            int ago = Mathf.RoundToInt(Time.time - memory[i].At);
            s += "\n- " + ago + "s ago: " + memory[i].Text;
        }
        return s;
    }

    private static string ErrorOutcome(ChatResult r)
    {
        if (r == null) return "error";
        if (r.TimedOut) return "timeout";
        if (r.Truncated) return "truncated";
        return "error";
    }

    private static int CountEnemiesTargeting(Unit player)
    {
        if (player == null) return 0;

        int n = 0;
        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u.Faction != FactionType.Enemy || u.Health.IsDead) continue;

            EnemyAI ai = u.GetComponent<EnemyAI>();
            if (ai != null && ai.CurrentTarget == player) n++;
        }
        return n;
    }

    // ---------------------------------------------------------------
    // Yard�mc�lar
    // ---------------------------------------------------------------
    private static void LogThinking(ChatResult r)
    {
        if (!string.IsNullOrEmpty(r.Thinking))
            Debug.Log("[AGENT-THINK] " + Shorten(r.Thinking, 400));
    }

    private static string Shorten(string s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = s.Replace("\n", " ").Replace("\r", " ");
        return s.Length <= max ? s : s.Substring(0, max) + "...";
    }

    private void Report(string message)
    {
        string line = "[" + Time.time.ToString("0.0") + "s] " + message;
        Debug.Log("[AGENT] " + line);
        Logged?.Invoke(line);
    }
}