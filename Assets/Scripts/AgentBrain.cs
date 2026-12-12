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

    public event Action<string> Logged;

    public bool AutonomyEnabled
    {
        get => autonomyEnabled;
        set => autonomyEnabled = value;
    }

    public bool ModelReady { get; private set; }
    public bool Busy => warming || inFlight;

    // Otonom modda ajanýn çaðýrabileceði eylemler (diðerleri reddedilir)
    private static readonly HashSet<string> AutonomousAllowed =
        new HashSet<string> { "heal_player", "assist_player", "follow_player" };

    private NpcActionExecutor npc;
    private OllamaClient client;
    private readonly Queue<string> commands = new Queue<string>();

    private bool warming;
    private bool inFlight;
    private bool pumping;
    private string pendingTrigger;
    private float nextAllowedTickTime;
    private string currentSource = "none"; // none | player | autonomous

    private void Awake()
    {
        npc = GetComponent<NpcActionExecutor>();
        client = GetComponent<OllamaClient>();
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
        if (!autonomyEnabled || !ModelReady) return;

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
        yield return client.Chat("WORLD_STATE: {}\nPLAYER_COMMAND: hold position", res => r = res);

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
        string userContent = "WORLD_STATE: " + BuildStateJson() + "\nPLAYER_COMMAND: " + cmd;

        ChatResult r = null;
        inFlight = true;
        yield return client.Chat(userContent, res => r = res);
        inFlight = false;

        ApplyCommandResult(r);
    }

    private void ApplyCommandResult(ChatResult r)
    {
        if (r == null || !r.Ok)
        {
            Report("Model hatasý: " + (r != null ? r.Error : "yanýt yok"));
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        LogThinking(r);

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report("Model araç çaðýrmadý (" + time + "): " + Shorten(r.Content, 120));
            return;
        }

        string why = string.IsNullOrEmpty(r.Reason) ? "" : " · " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        string call = string.IsNullOrEmpty(r.Room) ? r.ToolName + "()" : r.ToolName + "(" + r.Room + ")";

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report("AJAN: " + r.ToolName + why + " · " + time + src);
            return;
        }

        Report("AJAN: " + call + why + " · " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, r.Room);
        if (ar.Ok) currentSource = "player";
        else Report("  yürütücü: " + ar.Message);
    }

    // ---------------------------------------------------------------
    // Otonom karar
    // ---------------------------------------------------------------
    private IEnumerator RunTick(string trigger)
    {
        string userContent = "WORLD_STATE: " + BuildStateJson() +
                             "\nAUTONOMOUS_TICK: no player order. Decide if the companion should act now. trigger=" + trigger;

        ChatResult r = null;
        inFlight = true;
        yield return client.Chat(userContent, res => r = res);
        inFlight = false;

        nextAllowedTickTime = Time.time + minSecondsBetweenTicks;
        ApplyTickResult(r, trigger);
    }

    private void ApplyTickResult(ChatResult r, string trigger)
    {
        string tag = "OTONOM[" + trigger + "] ";

        if (r == null || !r.Ok)
        {
            Report(tag + "model hatasý: " + (r != null ? r.Error : "yanýt yok"));
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";
        string why = string.IsNullOrEmpty(r.Reason) ? "" : " · " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";
        LogThinking(r);

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report(tag + "araç çaðýrmadý (" + time + "): " + Shorten(r.Content, 100));
            return;
        }

        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report(tag + r.ToolName + why + " · " + time);
            return;
        }

        // Katman 1: otonom modda izinli eylem listesi
        if (!AutonomousAllowed.Contains(r.ToolName))
        {
            Report(tag + r.ToolName + " REDDEDÝLDÝ: otonom modda izinli deðil" + why);
            return;
        }

        // Katman 2: ayný eylem zaten sürüyorsa tekrar baþlatma
        if (npc.Current == MapAction(r.ToolName))
        {
            Report(tag + r.ToolName + " zaten sürüyor, atlandý" + why + " · " + time);
            return;
        }

        // Katman 3: oyuncunun komutu önceliklidir (acil iyileþtirme hariç)
        bool emergencyHeal = r.ToolName == "heal_player" && PlayerInEmergency();
        if (IsLockedByPlayerOrder() && !emergencyHeal)
        {
            Report(tag + r.ToolName + " ERTELENDÝ: oyuncu komutu sürüyor (" + npc.Current + ")" + why);
            return;
        }

        Report(tag + r.ToolName + why + " · " + time + src);

        ActionResult ar = npc.Execute(r.ToolName, "");
        if (ar.Ok) currentSource = "autonomous";
        else Report("  yürütücü: " + ar.Message);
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
                return false; 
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