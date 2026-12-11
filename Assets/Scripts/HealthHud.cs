using UnityEngine;

[RequireComponent(typeof(Health))]
public class HealthHud : MonoBehaviour
{
    [SerializeField] private string label = "Oyuncu";
    [SerializeField] private Vector2 position = new Vector2(10f, 10f);

    private Health health;

    private void Awake()
    {
        health = GetComponent<Health>();
    }

    private void OnGUI()
    {
        const float w = 220f;
        const float h = 22f;

        GUI.Box(new Rect(position.x, position.y, w, h), GUIContent.none);

        Color old = GUI.color;
        GUI.color = Color.Lerp(Color.red, Color.green, health.Normalized);
        GUI.DrawTexture(
            new Rect(position.x + 2f, position.y + 2f, (w - 4f) * health.Normalized, h - 4f),
            Texture2D.whiteTexture);
        GUI.color = old;

        GUI.Label(
            new Rect(position.x + 6f, position.y + 1f, w, h),
            label + ": " + Mathf.CeilToInt(health.Current) + "/" + Mathf.CeilToInt(health.Max));
    }
}