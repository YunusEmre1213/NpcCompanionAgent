using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.LowLevelPhysics2D.PhysicsQuery;

[RequireComponent(typeof(NpcActionExecutor))]
[RequireComponent(typeof(OllamaClient))]
public class AgentBrain : MonoBehaviour
{
    [SerializeField] private int maxQueuedCommands = 3;
    [SerializeField] private int maxCommandLength = 200;

    public event Action<string> Logged;
    public bool Busy { get; private set; }

    private NpcActionExecutor npc;
    private OllamaClient client;
    private readonly Queue<string> commands = new Queue<string>();
    private bool processing;

    private void Awake()
    {
        npc = GetComponent<NpcActionExecutor>();
        client = GetComponent<OllamaClient>();
    }

    private void Start()
    {
        StartCoroutine(Warmup());
    }

    // Modeli GPU'ya önceden yükler, ilk komut uzun beklemesin
    private IEnumerator Warmup()
    {
        Busy = true;
        Report("Model ýsýnýyor (ilk istek 10-30 sn sürebilir)...");

        ChatResult r = null;
        yield return client.Chat("WORLD_STATE: {}\nPLAYER_COMMAND: hold position", res => r = res);

        Busy = false;
        if (r != null && r.Ok) Report("Model hazýr (" + r.Seconds.ToString("0.0") + " sn).");
        else Report("Model HAZIR DEÐÝL: " + (r != null ? r.Error : "bilinmeyen hata"));

        if (commands.Count > 0 && !processing) StartCoroutine(ProcessQueue());
    }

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

        if (!Busy && !processing) StartCoroutine(ProcessQueue());
    }

    private IEnumerator ProcessQueue()
    {
        processing = true;

        while (commands.Count > 0)
        {
            string cmd = commands.Dequeue();
            Busy = true;

            string state = WorldStateBuilder.ToJson(npc, false);
            string userContent = "WORLD_STATE: " + state + "\nPLAYER_COMMAND: " + cmd;

            ChatResult r = null;
            yield return client.Chat(userContent, res => r = res);

            Busy = false;
            Apply(r);
        }

        processing = false;
    }

    private void Apply(ChatResult r)
    {
        if (r == null || !r.Ok)
        {
            Report("Model hatasý: " + (r != null ? r.Error : "yanýt yok"));
            return;
        }

        string time = r.Seconds.ToString("0.0") + " sn";

        if (!string.IsNullOrEmpty(r.Thinking))
            Debug.Log("[AGENT-THINK] " + Shorten(r.Thinking, 400));

        if (string.IsNullOrEmpty(r.ToolName))
        {
            Report("Model araç çaðýrmadý (" + time + "): " + Shorten(r.Content, 120));
            return;
        }

        string call = string.IsNullOrEmpty(r.Room) ? r.ToolName + "()" : r.ToolName + "(" + r.Room + ")";
        string why = string.IsNullOrEmpty(r.Reason) ? "" : " · " + r.Reason;
        string src = r.FromText ? " [metinden okundu]" : "";

        // Bu ikisi NPC eylemi deðil, sadece ajanýn kararý
        if (r.ToolName == "no_action" || r.ToolName == "refuse")
        {
            Report("AJAN: " + r.ToolName + why + " · " + time + src);
            return;
        }

        Report("AJAN: " + call + why + " · " + time + src);
        npc.Execute(r.ToolName, r.Room); // izin listesi ve kurallar burada zorlanýr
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