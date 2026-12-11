using System.Collections.Generic;
using UnityEngine;

[RequireComponent(typeof(NpcActionExecutor))]
public class DebugActionPanel : MonoBehaviour
{
    private const int MaxLines = 7;

    private NpcActionExecutor npc;
    private readonly List<string> lines = new List<string>();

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
    }

    private void OnGUI()
    {
        const float w = 320f;
        GUILayout.BeginArea(new Rect(Screen.width - w - 10f, 10f, w, Screen.height - 20f), GUI.skin.box);

        GUILayout.Label("NPC eylem paneli (test) - eylem: " + npc.Current +
                        " | iyileþtirme bekleme: " + npc.HealCooldownLeft.ToString("0.0") + " sn");

        RoomRow("Git", "go_to");
        RoomRow("Saldýr", "attack_in_room");

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Takip et")) npc.Execute("follow_player", "");
        if (GUILayout.Button("Ýyileþtir")) npc.Execute("heal_player", "");
        if (GUILayout.Button("Yardým et")) npc.Execute("assist_player", "");
        if (GUILayout.Button("Bekle")) npc.Execute("hold", "");
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("Durumu yazdýr (JSON)"))
            Debug.Log("[WORLD STATE]\n" + WorldStateBuilder.ToJson(npc, true));
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        if (GUILayout.Button("YASAK: kill_player")) npc.Execute("kill_player", "");
        if (GUILayout.Button("YASAK: teleport")) npc.Execute("teleport", "right_room");
        GUILayout.EndHorizontal();

        GUILayout.Space(6f);
        GUILayout.Label("Günlük:");
        for (int i = 0; i < lines.Count; i++) GUILayout.Label(lines[i]);

        GUILayout.EndArea();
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