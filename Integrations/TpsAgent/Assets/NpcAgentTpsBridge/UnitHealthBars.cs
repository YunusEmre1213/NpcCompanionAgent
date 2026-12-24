using System.Collections.Generic;
using UnityEngine;

// TPS oyunu köprüsü: oyuncunun ve yoldaşın canını kafalarının üstünde gösterir
// (oyundaki düşmanların can çubuğu gibi). Yoldaş nesnesine TpsAgentBootstrap tarafından otomatik eklenir.
public class UnitHealthBars : MonoBehaviour
{
    [SerializeField] private bool showPlayer = true;
    [SerializeField] private bool showCompanion = true;
    [SerializeField] private float barWidth = 120f;
    [SerializeField] private float barHeight = 13f;
    [SerializeField] private float heightMargin = 0.35f;

    private readonly Dictionary<Unit, float> topOffsets = new Dictionary<Unit, float>();
    private GUIStyle labelStyle;

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;

        Camera cam = Camera.main;
        if (cam == null) return;

        if (labelStyle == null)
        {
            labelStyle = new GUIStyle(GUI.skin.label);
            labelStyle.alignment = TextAnchor.MiddleCenter;
            labelStyle.fontStyle = FontStyle.Bold;
        }

        float s = Mathf.Max(1f, Screen.height / 1080f);
        labelStyle.fontSize = Mathf.RoundToInt(13f * s);

        Color oldColor = GUI.color;

        for (int i = 0; i < Unit.All.Count; i++)
        {
            Unit u = Unit.All[i];
            if (u == null || u.Health == null || u.Health.IsDead) continue;

            string title;
            if (u.Faction == FactionType.Player && showPlayer) title = "Oyuncu";
            else if (u.Faction == FactionType.Companion && showCompanion) title = "NPC";
            else continue;

            Vector3 world = u.transform.position + Vector3.up * (TopOffset(u) + heightMargin);
            Vector3 sp = cam.WorldToScreenPoint(world);
            if (sp.z <= 0f) continue;

            float w = barWidth * s;
            float h = barHeight * s;
            float x = sp.x - w * 0.5f;
            float y = Screen.height - sp.y - h;
            float ratio = Mathf.Clamp01(u.Health.Normalized);

            GUI.color = new Color(0f, 0f, 0f, 0.75f);
            GUI.DrawTexture(new Rect(x - 2f, y - 2f, w + 4f, h + 4f), Texture2D.whiteTexture);

            GUI.color = Color.Lerp(new Color(0.85f, 0.15f, 0.1f), new Color(0.2f, 0.85f, 0.25f), ratio);
            GUI.DrawTexture(new Rect(x, y, w * ratio, h), Texture2D.whiteTexture);

            string text = title + "  " + Mathf.CeilToInt(u.Health.Current) + "/" + Mathf.CeilToInt(u.Health.Max);
            Rect lr = new Rect(x - 40f * s, y - h - 4f * s, w + 80f * s, h + 2f * s);

            GUI.color = Color.black;
            GUI.Label(new Rect(lr.x + 1f, lr.y + 1f, lr.width, lr.height), text, labelStyle);
            GUI.color = Color.white;
            GUI.Label(lr, text, labelStyle);
        }

        GUI.color = oldColor;
    }

    // Karakterin görsel yüksekliği (ayaktan kafanın tepesine), bir kez hesaplanıp saklanır
    private float TopOffset(Unit u)
    {
        float h;
        if (topOffsets.TryGetValue(u, out h)) return h;

        h = 2.2f;
        Renderer[] rs = u.GetComponentsInChildren<Renderer>();
        if (rs.Length > 0)
        {
            Bounds b = rs[0].bounds;
            for (int i = 1; i < rs.Length; i++) b.Encapsulate(rs[i].bounds);
            h = b.max.y - u.transform.position.y;
        }

        h = Mathf.Clamp(h, 1.2f, 4f);
        topOffsets[u] = h;
        return h;
    }
}
