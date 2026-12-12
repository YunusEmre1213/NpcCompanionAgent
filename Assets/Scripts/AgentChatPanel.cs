using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(AgentBrain))]
public class AgentChatPanel : MonoBehaviour
{
    // Yazarken WASD / K / Space oyunu etkilemesin diye diðer scriptler bunu okur
    public static bool IsTyping { get; private set; }

    private const int MaxLines = 8;

    private AgentBrain brain;
    private string input = "";
    private readonly List<string> lines = new List<string>();

    private void Awake()
    {
        brain = GetComponent<AgentBrain>();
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
    }

    private void Send()
    {
        brain.SubmitCommand(input);
        input = "";
    }

    private void OnGUI()
    {
        const float w = 460f;
        const float h = 280f;

        GUILayout.BeginArea(new Rect(10f, Screen.height - h - 10f, w, h), GUI.skin.box);

        GUILayout.Label("NPC'ye komut ver (Enter = gönder, Esc = oyuna dön)" +
                        (brain.Busy ? "  -  düþünüyor..." : ""));

        for (int i = 0; i < lines.Count; i++) GUILayout.Label(lines[i]);

        GUILayout.FlexibleSpace();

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
        input = GUILayout.TextField(input, 200, GUILayout.Width(350f));
        if (GUILayout.Button("Gönder")) Send();
        GUILayout.EndHorizontal();

        GUILayout.EndArea();

        IsTyping = GUI.GetNameOfFocusedControl() == "cmd";
    }
}