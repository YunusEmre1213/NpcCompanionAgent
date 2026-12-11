using UnityEngine;

[RequireComponent(typeof(Health))]
public class WorldHealthBar : MonoBehaviour
{
    [SerializeField] private Vector3 worldOffset = new Vector3(0f, 0f, 1.3f);
    [SerializeField] private Vector2 size = new Vector2(48f, 6f);

    private Health health;

    private void Awake()
    {
        health = GetComponent<Health>();
    }

    private void OnGUI()
    {
        if (Event.current.type != EventType.Repaint) return;

        Camera cam = Camera.main;
        if (cam == null || health == null) return;

        Vector3 sp = cam.WorldToScreenPoint(transform.position + worldOffset);
        if (sp.z <= 0f) return;

        float x = sp.x - size.x * 0.5f;
        float y = Screen.height - sp.y;

        Color old = GUI.color;
        GUI.color = Color.black;
        GUI.DrawTexture(new Rect(x - 1f, y - 1f, size.x + 2f, size.y + 2f), Texture2D.whiteTexture);
        GUI.color = Color.Lerp(Color.red, Color.green, health.Normalized);
        GUI.DrawTexture(new Rect(x, y, size.x * health.Normalized, size.y), Texture2D.whiteTexture);
        GUI.color = old;
    }
}