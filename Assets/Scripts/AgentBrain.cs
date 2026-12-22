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
    [Tooltip("player_hit tetikleyicisi, son vurulmadan bu kadar saniye sonra bayat sayýlýr.")]
    [SerializeField] private float staleHitSeconds = 10f;

    [Header("Hedef-temelli otonom mod (v3)")]
    [SerializeField] private bool agenticAutonomy = false;
    [SerializeField] private int memorySize = 4;
    [Tooltip("Ayný mesaj bu süre içinde tekrar gösterilmez.")]
    [SerializeField] private float sayRepeatSeconds = 15f;

    public event Action<string> Logged;
    public event Action<DecisionRecord> Decided;

    // v3: ajan bir sonraki kendi kontrol zamanýný seçince (saniye) tetiklenir
    public event Action<float> NextCheckChosen;

    // v3: ajan oyuncuya kýsa bir mesaj söyleyince tetiklenir (konuþma balonu için)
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

    public bool ModelReady { get; private set; }
    public bool Busy => warming || inFlight;

    // Otonom modda ajanýn çaðýrabileceði eylemler (diðerleri reddedilir)
    private static readonly HashSet<string> AutonomousAllowed =
        new HashSet<string> { "heal_player", "assist_player", "follow_player" };

    // multiple_enemies tetikleyicisinin eþiði (AutonomousMonitor ile ayný olmalý)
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

    private struct MemoryItem
    {
        public float At;
        public string Text;
    }

    // Model isteði gönderildiði andaki durum (ajanýn gördüðü durum)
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

    private void Start()
    {
        StartCoroutine(Warmup());
    }

    private void Update()
    {
        if (pendingTrigger != null || commands.Count > 0) TryPump();
    }

    // ---------------------------------------------------------------
    // Dýþarýdan çaðrýlanlar
    // ---------------------------------------------------------------
    public void SubmitCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;

        text = text.Trim();
        if (text.Length > maxCommandLength) text = text.Substring(0, maxCommandLength);

        if (commands.Count >= maxQueuedCommands)
        {
            Report("Komut kuyruðu dolu, komut atlandý: " + text);
            return;
        }

        Report("Oyuncu komutu: " + text);
        commands.Enqueue(text);
        TryPump();
    }

    public void RequestTick(string trigger)
    {
        if (!autonomyEnabled || !ModelReady || NpcDead) return;

        if (Priority(trigger) >= Priority(pendingTrigger)) pendingTrigger = trigger;
        TryPump();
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
    // Ýstek sýrasý: tek seferde tek model isteði, komutlar önce
    // ---------------------------------------------------------------
    private void TryPump()
    {
        if (pumping || warming) return;

        bool tickReady = pendingTrigger != null && Time.time >= nextAllowedTickTime;
        if (commands.Count > 0 || tickReady) StartCoroutine(Pump());
    }

    private IEnumerator Pump()
    {
        pumping = true;

        while (true)
        {
            if (NpcDead)
            {
                pendingTrigger = null;
                if (commands.Count == 0) break;

                string ignored = commands.Dequeue();
                Report("NPC öldü, komut yok sayýldý: " + ignored);
                Finish(NewRecord("command", "", ignored, null, TakeSnapshot()), "npc_dead", "NPC öldü");
                continue;
            }

            if (commands.Count > 0)
            {
                yield return RunCommand(commands.Dequeue());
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

    // Modeli GPU'ya önceden yükler
    private IEnumerator Warmup()
    {
        warming = true;
        Report("Model ýsýnýyor (ilk istek 10-30 sn sürebilir)...");

        ChatResult r = null;
        yield return client.Chat("WORLD_STATE: {}\nPLAYER_COMMAND: hold position", res => r = res, true);

        warming = false;
        ModelReady = r != null && r.Ok;

        if (ModelReady) Report("Model hazýr (" + r.Seconds.ToString("0.0") + " sn).");
        else Report("Model HAZIR DEÐÝL: " + (r != null ? r.Error : "bilinmeyen hata"));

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
            string err = r != null ? r.Error : "yanýt yok";
            Report("Model hatasý: " + err);
            Finish(d, ErrorOutcome(r), err);
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        LogThinking(r);

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report("Model araç çaðýrmadý (" + time + "): " + Shorten(r.Content, 120));
            Finish(d, "no_tool", Shorten(r.Content, 120));
            return;
        }

        string why = string.IsNullOrEmpty(r.Reason) ? "" : " · " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        string call = string.IsNullOrEmpty(r.Room) ? r.ToolName + "()" : r.ToolName + "(" + r.Room + ")";

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report("AJAN: " + r.ToolName + why + " · " + time + src);
            Finish(d, r.ToolName, "");
            return;
        }

        Report("AJAN: " + call + why + " · " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, r.Room);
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
    // Otonom karar
    // ---------------------------------------------------------------
    private IEnumerator RunTick(string trigger)
    {
        // Tetikleyici sýraya girdiðinden beri durum deðiþmiþ olabilir: bayatsa model çaðrýlmaz
        string staleWhy;
        if (!TriggerStillValid(trigger, out staleWhy))
        {
            string staleTag = "OTONOM" + (agenticAutonomy ? "-v3" : "") + "[" + trigger + "] ";
            Report(staleTag + "bayat tetikleyici, model çaðrýlmadý: " + staleWhy);

            DecisionRecord ds = NewRecord("tick", trigger, "", null, TakeSnapshot());
            Finish(ds, "skipped_stale", staleWhy);
            yield break;
        }

        Snapshot snap = TakeSnapshot();
        string userContent = "WORLD_STATE: " + BuildStateJson() +
                             "\nAUTONOMOUS_TICK: no player order. Decide if the companion should act now. trigger=" + trigger;

        // v3: son kararlarý da modele göster (önce ekle, sonra logla)
        if (agenticAutonomy)
        {
            userContent += BuildMemoryText();
            Debug.Log("[TICK-INPUT] " + userContent);
        }

        ChatResult r = null;
        inFlight = true;
        yield return client.Chat(userContent, res => r = res, false, agenticAutonomy);
        inFlight = false;

        nextAllowedTickTime = Time.time + minSecondsBetweenTicks;
        ApplyTickResult(r, trigger, snap);
    }

    // Tetikleyici hâlâ anlamlý mý? (durum deðiþmiþse gereksiz model çaðrýsýný önler)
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
                        why = "oyuncu caný eþiðin üstünde (%" + Mathf.RoundToInt(p.Health.Normalized * 100f) + ")";
                        return false;
                    }
                    break;
                }
            case "multiple_enemies":
                {
                    int n = CountEnemiesTargeting(p);
                    if (n < MultipleEnemiesMin)
                    {
                        why = "oyuncuyu hedefleyen düþman sayýsý " + n;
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
            string err = r != null ? r.Error : "yanýt yok";
            Report(tag + "model hatasý: " + err);
            Finish(d, ErrorOutcome(r), err);
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        string why = string.IsNullOrEmpty(r.Reason) ? "" : " · " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        LogThinking(r);

        // v3: ajan bir sonraki kontrol zamanýný kendisi seçtiyse bildir
        if (agenticAutonomy && r.NextCheck > 0)
        {
            why += " · sonraki kontrol: " + r.NextCheck + " sn";
            NextCheckChosen?.Invoke(r.NextCheck);
        }

        // v3: ajanýn oyuncuya söylemek istediði kýsa mesaj (yalnýzca eylem gerçekleþirse gösterilir)
        string say = agenticAutonomy ? CleanSay(r.Message) : "";

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report(tag + "araç çaðýrmadý (" + time + "): " + Shorten(r.Content, 100));
            Finish(d, "no_tool", Shorten(r.Content, 100));
            return;
        }

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report(tag + r.ToolName + why + " · " + time);
            Finish(d, r.ToolName, "");
            return;
        }

        // Katman 1: otonom modda izinli eylem listesi
        if (!AutonomousAllowed.Contains(r.ToolName))
        {
            Report(tag + r.ToolName + " REDDEDÝLDÝ: otonom modda izinli deðil" + why);
            Finish(d, "rejected_autonomy", "otonom modda izinli deðil");
            return;
        }

        // Katman 2: ayný eylem zaten sürüyorsa tekrar baþlatma
        if (npc.Current == MapAction(r.ToolName))
        {
            Report(tag + r.ToolName + " zaten sürüyor, atlandý" + why + " · " + time);
            Finish(d, "skipped_same", "");
            return;
        }

        // Katman 3: oyuncunun komutu önceliklidir (acil iyileþtirme hariç)
        bool emergencyHeal = r.ToolName == "heal_player" && PlayerInEmergency();
        if (IsLockedByPlayerOrder() && !emergencyHeal)
        {
            Report(tag + r.ToolName + " ERTELENDÝ: oyuncu komutu sürüyor (" + npc.Current + ")" + why);
            Finish(d, "deferred", "oyuncu komutu sürüyor: " + npc.Current);
            return;
        }

        Report(tag + r.ToolName + why + " · " + time + src);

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
            case NpcAction.AttackInRoom:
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
    // Ajanýn konuþmasý
    // ---------------------------------------------------------------
    // Modelden gelen mesajý temizler: tek satýr, en çok 80 karakter, zengin metin etiketi yok
    private static string CleanSay(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return "";
        s = s.Replace("<", "").Replace(">", "").Trim();
        return Shorten(s, 80);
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
    // Karar kaydý ve kýsa hafýza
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

        // istek anýndaki durum (ajanýn gördüðü)
        d.PlayerHp = snap.PlayerHp;
        d.EnemiesTargeting = snap.EnemiesTargeting;
        d.NpcActionBefore = snap.NpcAction ?? "";

        // karar uygulandýðý andaki durum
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

        string who = d.Source == "command"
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
    // Yardýmcýlar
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