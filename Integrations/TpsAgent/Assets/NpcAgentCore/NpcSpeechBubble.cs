using UnityEngine;

/// <summary>
/// Ajan oyuncuya bir �ey s�ylediçinde NPC'nin kafas�n�n �st�nde k�sa s�re konu�ma balonu gösterir.
/// </summary>
[RequireComponent(typeof(AgentBrain))]
public class NpcSpeechBubble : MonoBehaviour
{
    [SerializeField] private float showSeconds = 4f;
    [SerializeField] private float heightOffset = 2.4f;
    [SerializeField] private float width = 220f;
    [SerializeField] private float height = 40f;

    private AgentBrain brain;
    private string text = "";
    private float hideAt;
    private GUIStyle style;

    private void Awake()
    {
        brain = GetComponent<AgentBrain>();
    }

    private void OnEnable()
    {
        brain.Said += OnSaid;
    }

    private void OnDisable()
    {
        if (brain != null) brain.Said -= OnSaid;
    }

    private void OnSaid(string message)
    {
        text = message;
        hideAt = Time.time + showSeconds;
    }

    private void OnGUI()
    {
        if (string.IsNullOrEmpty(text) || Time.time > hideAt) return;

        Camera cam = Camera.main;
        if (cam == null) return;

        Vector3 sp = cam.WorldToScreenPoint(transform.position + Vector3.up * heightOffset);
        if (sp.z <= 0f) return;

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.box);
            style.wordWrap = true;
            style.alignment = TextAnchor.MiddleCenter;
            style.fontSize = 13;
        }

        Rect r = new Rect(sp.x - width * 0.5f, Screen.height - sp.y - height, width, height);
        GUI.Box(r, text, style);
    }
}