using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Networking;

public enum PromptKind { Command, Autonomous, Goal }

[Serializable] public class OllamaToolArgs { public string room; public string reason; public string message; }
[Serializable] public class OllamaToolFunction { public string name; public OllamaToolArgs arguments; }
[Serializable] public class OllamaToolCall { public OllamaToolFunction function; }
[Serializable]
public class OllamaMessage
{
    public string role;
    public string content;
    public string thinking;
    public List<OllamaToolCall> tool_calls;
}
[Serializable]
public class OllamaChatResponse
{
    public OllamaMessage message;
    public string done_reason;
}

public class ChatResult
{
    public bool Ok;
    public string Error = "";
    public bool TimedOut;
    public bool Truncated;
    public string ToolName = "";
    public string Room = "";
    public string Reason = "";
    public string Message = "";   // ajanýn oyuncuya söylemek istediði kýsa mesaj (isteðe baðlý)
    public string Content = "";
    public string Thinking = "";
    public bool FromText;
    public float Seconds;
    public int NextCheck;         // ajanýn seçtiði sonraki kontrol süresi (sn), 0 = seçmedi
    public bool MoreSteps;        // hedef modu: bu eylemden sonra hedefin devam etmesi gerekiyor mu
}

public class OllamaClient : MonoBehaviour
{
    [Header("Baðlantý")]
    [SerializeField] private string baseUrl = "http://localhost:11434";
    [SerializeField] private string model = "nemotron-3-nano:4b";
    [SerializeField] private int timeoutSeconds = 25;
    [SerializeField] private int warmupTimeoutSeconds = 120;

    [Header("Model ayarlarý (testte doðrulanan deðerler)")]
    [SerializeField] private bool think = true;
    [SerializeField] private float temperature = 0f;
    [SerializeField] private int numCtx = 8192;
    [SerializeField] private string keepAlive = "30m";

    [Header("Güvenlik sýnýrý")]
    [Tooltip("Modelin üretebileceði toplam token (düþünme dahil). 0 = sýnýrsýz.")]
    [SerializeField] private int numPredict = 1024;

    private string systemPrompt = "";
    private string autoPrompt = "";
    private string goalPrompt = "";
    private string toolsJson = "[]";
    private string autoToolsJson = "";
    private string goalToolsJson = "";

    private void Awake()
    {
        systemPrompt = ReadStreamingFile("system_prompt.txt");
        toolsJson = ReadStreamingFile("tools.json");
        autoPrompt = ReadStreamingFile("system_prompt_auto.txt");
        autoToolsJson = ReadStreamingFile("tools_auto.json");
        goalPrompt = ReadStreamingFile("system_prompt_goal.txt");
        goalToolsJson = ReadStreamingFile("tools_goal.json");

        if (string.IsNullOrWhiteSpace(autoPrompt))
            Debug.LogWarning("[OLLAMA] system_prompt_auto.txt bulunamadý, v3 modu eski istemi kullanýr.");
        if (string.IsNullOrWhiteSpace(autoToolsJson))
            Debug.LogWarning("[OLLAMA] tools_auto.json bulunamadý, v3 modu tools.json kullanýr (next_check_seconds yok).");
        if (string.IsNullOrWhiteSpace(goalPrompt) || string.IsNullOrWhiteSpace(goalToolsJson))
            Debug.LogWarning("[OLLAMA] system_prompt_goal.txt veya tools_goal.json bulunamadý, çok adýmlý mod eski komut istemini kullanýr.");
        if (string.IsNullOrWhiteSpace(systemPrompt) || string.IsNullOrWhiteSpace(toolsJson))
            Debug.LogError("[OLLAMA] StreamingAssets içinde system_prompt.txt veya tools.json bulunamadý/boþ.");
    }

    private static string ReadStreamingFile(string fileName)
    {
        string path = Path.Combine(Application.streamingAssetsPath, fileName);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
    }

    public IEnumerator Chat(string userContent, Action<ChatResult> onDone, bool isWarmup = false, PromptKind kind = PromptKind.Command)
    {
        ChatResult result = new ChatResult();
        float start = Time.realtimeSinceStartup;

        byte[] body = Encoding.UTF8.GetBytes(BuildRequest(userContent, kind));

        using (UnityWebRequest req = new UnityWebRequest(baseUrl.TrimEnd('/') + "/api/chat", "POST"))
        {
            req.uploadHandler = new UploadHandlerRaw(body);
            req.downloadHandler = new DownloadHandlerBuffer();
            req.SetRequestHeader("Content-Type", "application/json");
            req.timeout = isWarmup ? warmupTimeoutSeconds : timeoutSeconds;

            yield return req.SendWebRequest();

            result.Seconds = Time.realtimeSinceStartup - start;

            if (req.result != UnityWebRequest.Result.Success)
            {
                string err = req.error ?? "";
                result.Ok = false;
                result.TimedOut = err.IndexOf("timeout", StringComparison.OrdinalIgnoreCase) >= 0;
                result.Error = err + " | " + req.downloadHandler.text;
            }
            else
            {
                Parse(req.downloadHandler.text, result);
            }
        }

        onDone?.Invoke(result);
    }

    private string BuildRequest(string userContent, PromptKind kind)
    {
        string prompt = systemPrompt;
        string tools = toolsJson;

        switch (kind)
        {
            case PromptKind.Autonomous:
                if (!string.IsNullOrWhiteSpace(autoPrompt)) prompt = autoPrompt;
                if (!string.IsNullOrWhiteSpace(autoToolsJson)) tools = autoToolsJson;
                break;
            case PromptKind.Goal:
                if (!string.IsNullOrWhiteSpace(goalPrompt)) prompt = goalPrompt;
                if (!string.IsNullOrWhiteSpace(goalToolsJson)) tools = goalToolsJson;
                break;
        }

        StringBuilder sb = new StringBuilder(4096);
        sb.Append("{\"model\":\"").Append(JsonEscape(model)).Append("\"");
        sb.Append(",\"stream\":false");
        sb.Append(",\"think\":").Append(think ? "true" : "false");
        sb.Append(",\"keep_alive\":\"").Append(JsonEscape(keepAlive)).Append("\"");
        sb.Append(",\"options\":{\"temperature\":")
          .Append(temperature.ToString("0.##", CultureInfo.InvariantCulture))
          .Append(",\"num_ctx\":").Append(numCtx);
        if (numPredict > 0) sb.Append(",\"num_predict\":").Append(numPredict);
        sb.Append("}");
        sb.Append(",\"messages\":[");
        sb.Append("{\"role\":\"system\",\"content\":\"").Append(JsonEscape(prompt)).Append("\"},");
        sb.Append("{\"role\":\"user\",\"content\":\"").Append(JsonEscape(userContent)).Append("\"}");
        sb.Append("]");
        sb.Append(",\"tools\":").Append(tools);
        sb.Append("}");
        return sb.ToString();
    }

    private static void Parse(string text, ChatResult result)
    {
        OllamaChatResponse resp;
        try
        {
            resp = JsonUtility.FromJson<OllamaChatResponse>(text);
        }
        catch (Exception e)
        {
            result.Ok = false;
            result.Error = "JSON okunamadý: " + e.Message;
            return;
        }

        if (resp == null || resp.message == null)
        {
            result.Ok = false;
            result.Error = "Boþ yanýt: " + text;
            return;
        }

        result.Ok = true;
        result.Content = resp.message.content ?? "";
        result.Thinking = resp.message.thinking ?? "";
        result.NextCheck = ExtractNextCheck(text, result.Content);
        result.MoreSteps = ExtractMoreSteps(text, result.Content);

        // Normal yol: Ollama araç çaðrýsýný ayrýþtýrdý
        if (resp.message.tool_calls != null && resp.message.tool_calls.Count > 0)
        {
            OllamaToolCall last = resp.message.tool_calls[resp.message.tool_calls.Count - 1];
            if (last != null && last.function != null)
            {
                result.ToolName = last.function.name ?? "";
                if (last.function.arguments != null)
                {
                    result.Room = last.function.arguments.room ?? "";
                    result.Reason = last.function.arguments.reason ?? "";
                    result.Message = last.function.arguments.message ?? "";
                }
                return;
            }
        }

        // Yedek yol: model araç çaðrýsýný düz metin olarak yazdýysa
        Match m = Regex.Match(result.Content, @"<function=([A-Za-z_]+)>");
        if (m.Success)
        {
            result.ToolName = m.Groups[1].Value;
            result.FromText = true;

            Match room = Regex.Match(result.Content, @"<parameter=room>\s*([A-Za-z_]+)\s*</parameter>");
            if (room.Success) result.Room = room.Groups[1].Value;

            Match reason = Regex.Match(result.Content, @"<parameter=reason>\s*(.*?)\s*</parameter>", RegexOptions.Singleline);
            if (reason.Success) result.Reason = reason.Groups[1].Value;

            Match say = Regex.Match(result.Content, @"<parameter=message>\s*(.*?)\s*</parameter>", RegexOptions.Singleline);
            if (say.Success) result.Message = say.Groups[1].Value;
        }

        // Model token sýnýrýna çarptý ve araç seçemeden kesildi (uzun düþünme)
        if (string.IsNullOrEmpty(result.ToolName) && resp.done_reason == "length")
        {
            result.Ok = false;
            result.Truncated = true;
            result.Error = "token sýnýrýna ulaþýldý (num_predict), model araç seçmeden kesildi";
        }
    }

    // next_check_seconds deðerini ham yanýttan okur (sayý da, metin de olabilir).
    // Düþünme metnindeki alýntýlar JSON içinde kaçýþlý (\") olduðu için eþleþmez.
    private static int ExtractNextCheck(string rawJson, string content)
    {
        Match m = Regex.Match(content ?? "", @"<parameter=next_check_seconds>\s*(\d+)");
        if (!m.Success)
        {
            MatchCollection all = Regex.Matches(rawJson ?? "", "\"next_check_seconds\"\\s*:\\s*\"?(\\d+)");
            if (all.Count > 0) m = all[all.Count - 1];
        }

        int n;
        return (m.Success && int.TryParse(m.Groups[1].Value, out n)) ? n : 0;
    }

    // more_steps_needed deðerini ham yanýttan okur (boolean ya da "true"/"false" metni olabilir).
    private static bool ExtractMoreSteps(string rawJson, string content)
    {
        Match m = Regex.Match(content ?? "", @"<parameter=more_steps_needed>\s*(true|false)", RegexOptions.IgnoreCase);
        if (!m.Success)
        {
            MatchCollection all = Regex.Matches(rawJson ?? "", "\"more_steps_needed\"\\s*:\\s*\"?(true|false)", RegexOptions.IgnoreCase);
            if (all.Count > 0) m = all[all.Count - 1];
        }

        return m.Success && m.Groups[1].Value.ToLowerInvariant() == "true";
    }

    private static string JsonEscape(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";

        StringBuilder sb = new StringBuilder(s.Length + 16);
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        return sb.ToString();
    }
}