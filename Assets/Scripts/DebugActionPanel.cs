using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(NpcActionExecutor))]
public class DebugActionPanel : MonoBehaviour
{
    private const int MaxLines = 40;

    [Header("Konum (GPU paneli sað üstte olduðu için aþaðýdan baþlar)")]
    [SerializeField] private float panelTop = 205f;
    [SerializeField] private float panelWidth = 320f;
    [SerializeField] private float logPanelHeight = 220f;

    [Header("Elle test (varsayýlan kapalý: kararý model veriyor)")]
    [SerializeField] private bool showManualTestButtons = false;

    private NpcActionExecutor npc;
    private readonly List<string> lines = new List<string>();
    private Vector2 scroll;
    private bool scrollToEnd;

    private void Awake()
    {
        npc = GetComponent<NpcActionExecutor>();
    }

    private void OnEnable()
    {
        npc.Logged += AddLine;
    }

    private void OnDisable()
    {
        if (npc != null) npc.Logged -= AddLine;
    }

    private void AddLine(string line)
    {
        lines.Add(line);
        if (lines.Count > MaxLines) lines.RemoveAt(0);
        scrollToEnd = true;
    }

    private void OnGUI()
    {
        float h = showManualTestButtons ? Screen.height - panelTop - 10f : logPanelHeight;
        GUILayout.BeginArea(new Rect(Screen.width - panelWidth - 10f, panelTop, panelWidth, h), GUI.skin.box);

        GUILayout.Label("NPC eylemi: " + npc.Current +
                        " | iyileþtirme bekleme: " + npc.HealCooldownLeft.ToString("0.0") + " sn");

        if (showManualTestButtons) DrawManualButtons();

        GUILayout.Space(4f);
        GUILayout.Label("Günlük:");

        if (scrollToEnd) scroll.y = 100000f;
        if (Event.current.type == EventType.Layout) scrollToEnd = false;

        scroll = GUILayout.BeginScrollView(scroll, false, false,
            GUIStyle.none, GUI.skin.verticalScrollbar, GUILayout.ExpandHeight(true));
        for (int i = 0; i < lines.Count; i++) GUILayout.Label(lines[i]);
        GUILayout.EndScrollView();

        GUILayout.EndArea();
    }

    private void DrawManualButtons()
    {
        RoomRow("Git", "go_to");
        RoomRow("Saldýr", "attack_in_room");

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Takip et")) npc.Execute("follow_player", "");
        if (GUILayout.Button("Ýyileþtir")) npc.Execute("heal_player", "");
        if (GUILayout.Button("Yardým et")) npc.Execute("assist_player", "");
        if (GUILayout.Button("Bekle")) npc.Execute("hold", "");
        GUILayout.EndHorizontal();

        if (GUILayout.Button("Durumu yazdýr (JSON)"))
            Debug.Log("[WORLD STATE]\n" + WorldStateBuilder.ToJson(npc, true));

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("YASAK: kill_player")) npc.Execute("kill_player", "");
        if (GUILayout.Button("YASAK: teleport")) npc.Execute("teleport", "right_room");
        GUILayout.EndHorizontal();
    }

    private void RoomRow(string title, string action)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(title, GUILayout.Width(50f));
        if (GUILayout.Button("Sol")) npc.Execute(action, "left_room");
        if (GUILayout.Button("Orta")) npc.Execute(action, "center_room");
        if (GUILayout.Button("Sað")) npc.Execute(action, "right_room");
        GUILayout.EndHorizontal();
    }
}