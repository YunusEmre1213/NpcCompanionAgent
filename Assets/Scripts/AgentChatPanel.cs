using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(AgentBrain))]
public class AgentChatPanel : MonoBehaviour
{
    public static bool IsTyping { get; private set; }

    private const int MaxLines = 60;

    private AgentBrain brain;
    private AutonomousMonitor monitor;
    private string input = "";
    private readonly List<string> lines = new List<string>();
    private GUIStyle richLabel;

    private Vector2 scroll;
    private bool autoScroll = true;
    private bool scrollToEnd;

    private void Awake()
    {
        brain = GetComponent<AgentBrain>();
        monitor = GetComponent<AutonomousMonitor>();
    }

    private void OnEnable()
    {
        brain.Logged += AddLine;
    }

    private void OnDisable()
    {
        if (brain != null) brain.Logged -= AddLine;
        IsTyping = false;
    }

    private void AddLine(string line)
    {
        lines.Add(line);
        if (lines.Count > MaxLines) lines.RemoveAt(0);
        scrollToEnd = true;
    }

    private void Send()
    {
        brain.SubmitCommand(input);
        input = "";
    }

    private void OnGUI()
    {
        if (richLabel == null)
        {
            richLabel = new GUIStyle(GUI.skin.label);
            richLabel.richText = true;
            richLabel.wordWrap = true;
        }

        const float w = 560f;
        const float h = 420f;

        GUILayout.BeginArea(new Rect(10f, Screen.height - h - 10f, w, h), GUI.skin.box);

        GUILayout.Label("Ajan paneli (Enter = komut gönder, Esc = oyuna dön)" +
                        (brain.Busy ? "  -  düþünüyor..." : ""));

        GUILayout.BeginHorizontal();
        brain.AutonomyEnabled = GUILayout.Toggle(brain.AutonomyEnabled, "Otonom mod", GUILayout.Width(100f));
        if (monitor != null)
        {
            GUILayout.Label("Nabýz: " + monitor.HeartbeatSeconds.ToString("0") + " sn", GUILayout.Width(90f));
            monitor.HeartbeatSeconds = GUILayout.HorizontalSlider(monitor.HeartbeatSeconds, 5f, 60f, GUILayout.Width(150f));
            GUILayout.Label("  sonraki: " + monitor.NextHeartbeatIn.ToString("0") + " sn");
        }
        GUILayout.EndHorizontal();

        brain.AgenticAutonomy = GUILayout.Toggle(brain.AgenticAutonomy,
             brain.AgenticAutonomy ? "Hedef-temelli otonom (v3): AÇIK" : "Hedef-temelli otonom (v3): kapalý (kural tabanlý istem)");

        brain.MultiStepGoals = GUILayout.Toggle(brain.MultiStepGoals,
             brain.MultiStepGoals ? "Çok adýmlý komutlar (B): AÇIK" : "Çok adýmlý komutlar (B): kapalý (tek adýmlý komut)");

        // Satýr her zaman çizilir (IMGUI kontrol sayýsý sabit kalsýn)
        GUILayout.Label(brain.GoalActive
            ? "Hedef: \"" + brain.GoalText + "\" (adým " + brain.GoalStep + "/" + brain.MaxGoalSteps + ")"
            : " ");

        GUILayout.BeginHorizontal();
        autoScroll = GUILayout.Toggle(autoScroll, "Otomatik kaydýr", GUILayout.Width(130f));
        if (GUILayout.Button("Temizle", GUILayout.Width(80f))) lines.Clear();
        GUILayout.EndHorizontal();

        // Günlük: kaydýrýlabilir alan (kalan boþluðu doldurur, komut kutusu altta sabit kalýr)
        if (autoScroll && scrollToEnd) scroll.y = 100000f;
        if (Event.current.type == EventType.Layout) scrollToEnd = false;

        scroll = GUILayout.BeginScrollView(scroll, false, false,
            GUIStyle.none, GUI.skin.verticalScrollbar, GUILayout.ExpandHeight(true));
        for (int i = 0; i < lines.Count; i++) GUILayout.Label(lines[i], richLabel);
        GUILayout.EndScrollView();

        Event e = Event.current;
        bool focused = GUI.GetNameOfFocusedControl() == "cmd";
        if (e.type == EventType.KeyDown && focused)
        {
            if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            {
                Send();
                e.Use();
            }
            else if (e.keyCode == KeyCode.Escape)
            {
                GUI.FocusControl(null);
                e.Use();
            }
        }

        GUILayout.BeginHorizontal();
        GUI.SetNextControlName("cmd");
        input = GUILayout.TextField(input, 200, GUILayout.Width(450f));
        if (GUILayout.Button("Gönder")) Send();
        GUILayout.EndHorizontal();

        GUILayout.EndArea();

        IsTyping = GUI.GetNameOfFocusedControl() == "cmd";
    }
}