using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

/// <summary>
/// Ekranýn sað üstünde Unity ve model (Ollama) için GPU kullanýmýný gösteren küçük panel.
/// Veri: Windows GPU sayaçlarý (WMI) + nvidia-smi. Okuma ayrý bir iþ parçacýðýnda yapýlýr.
/// F2 ile gizle/göster.
/// </summary>
public class GpuMonitorPanel : MonoBehaviour
{
    [Header("Panel")]
    public bool visible = true;
    public Vector2 margin = new Vector2(10f, 10f);
    public float width = 310f;

    // PowerShell betiði: yalnýzca ASCII, çift týrnak yok.
    // Çýktý satýrlarý: S|util,usedMB,totalMB   E|isim|yüzde   M|isim|bayt   END
    const string PsScript = @"
$ErrorActionPreference = 'SilentlyContinue'
while ($true) {
  $line = & nvidia-smi --query-gpu=utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits 2>$null
  if ($line) { Write-Output ('S|' + ($line -replace '\s','')) }
  Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine | ForEach-Object { Write-Output ('E|' + $_.Name + '|' + $_.UtilizationPercentage) }
  Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory | ForEach-Object { Write-Output ('M|' + $_.Name + '|' + $_.DedicatedUsage) }
  Write-Output 'END'
  Start-Sleep -Milliseconds 500
}
";

    class Sample
    {
        public float totalUtil = -1f;
        public float memUsedMb = -1f;
        public float memTotalMb = -1f;
        public float unityUtil, ollamaUtil;
        public float unityMemMb, ollamaMemMb;
        public bool hasProcessData;
        public bool ollamaFound;
        public string status = "baþlatýlýyor...";
    }

    readonly object gate = new object();
    Sample latest = new Sample();

    Process proc;
    Thread thread;
    volatile bool stop;
    int unityPid;
    readonly HashSet<int> ollamaPids = new HashSet<int>();
    AgentBrain brain;

    static readonly Regex PidRx = new Regex(@"pid_(\d+)_", RegexOptions.Compiled);
    static readonly Regex EngRx = new Regex(@"engtype_(.+)$", RegexOptions.Compiled);

    void OnEnable()
    {
        stop = false;
        if (Application.platform != RuntimePlatform.WindowsEditor &&
            Application.platform != RuntimePlatform.WindowsPlayer)
        {
            lock (gate) { latest.status = "Yalnýzca Windows"; }
            return;
        }

        try
        {
            unityPid = Process.GetCurrentProcess().Id;
            string path = Path.Combine(Application.temporaryCachePath, "gpu_monitor.ps1");
            File.WriteAllText(path, PsScript, Encoding.ASCII);

            var psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -File \"" + path + "\"")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            };
            proc = Process.Start(psi);

            thread = new Thread(ReadLoop) { IsBackground = true, Name = "GpuMonitorReader" };
            thread.Start();
        }
        catch (Exception e)
        {
            lock (gate) { latest.status = "Baþlatýlamadý: " + e.Message; }
            Debug.LogWarning("[GPU] Panel baþlatýlamadý: " + e.Message);
        }
    }

    void Start()
    {
        brain = FindFirstObjectByType<AgentBrain>();
    }

    void OnDisable()
    {
        stop = true;
        try { if (proc != null && !proc.HasExited) proc.Kill(); } catch { }
        proc = null;
        thread = null;
    }

    void Update()
    {
        var kb = Keyboard.current;
        if (kb != null && kb.f2Key.wasPressedThisFrame) visible = !visible;
    }

    // ---- Arka plan iþ parçacýðý: PowerShell çýktýsýný okur ----
    void ReadLoop()
    {
        var engSum = new Dictionary<string, float>(); // "pid|engtype" -> toplam yüzde
        var memByPid = new Dictionary<int, float>();   // pid -> MB
        float total = -1f, used = -1f, tot = -1f;
        int cycle = 0;

        try
        {
            string line;
            while (!stop && proc != null && (line = proc.StandardOutput.ReadLine()) != null)
            {
                if (line.StartsWith("S|"))
                {
                    string[] p = line.Substring(2).Split(',');
                    if (p.Length >= 3)
                    {
                        float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out total);
                        float.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out used);
                        float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out tot);
                    }
                }
                else if (line.StartsWith("E|"))
                {
                    string[] p = line.Split('|');
                    if (p.Length < 3) continue;
                    Match mp = PidRx.Match(p[1]);
                    Match me = EngRx.Match(p[1]);
                    if (!mp.Success || !me.Success) continue;
                    float v;
                    if (!float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out v)) continue;
                    string key = mp.Groups[1].Value + "|" + me.Groups[1].Value;
                    float cur;
                    engSum.TryGetValue(key, out cur);
                    engSum[key] = cur + v;
                }
                else if (line.StartsWith("M|"))
                {
                    string[] p = line.Split('|');
                    if (p.Length < 3) continue;
                    Match mp = PidRx.Match(p[1]);
                    if (!mp.Success) continue;
                    float bytes;
                    if (!float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out bytes)) continue;
                    int pid = int.Parse(mp.Groups[1].Value);
                    float cur;
                    memByPid.TryGetValue(pid, out cur);
                    memByPid[pid] = cur + bytes / 1048576f;
                }
                else if (line == "END")
                {
                    if (cycle++ % 3 == 0) RefreshOllamaPids();
                    Publish(engSum, memByPid, total, used, tot);
                    engSum.Clear();
                    memByPid.Clear();
                }
            }
        }
        catch (Exception e)
        {
            if (!stop) lock (gate) { latest.status = "Okuma hatasý: " + e.Message; }
        }
    }

    void RefreshOllamaPids()
    {
        var set = new HashSet<int>();
        try
        {
            foreach (var p in Process.GetProcesses())
            {
                try
                {
                    string n = p.ProcessName.ToLowerInvariant();
                    if (n.StartsWith("ollama") || n.Contains("llama-server") || n.Contains("llama_server"))
                        set.Add(p.Id);
                }
                catch { }
                finally { p.Dispose(); }
            }
        }
        catch { }
        lock (gate)
        {
            ollamaPids.Clear();
            foreach (int id in set) ollamaPids.Add(id);
        }
    }

    void Publish(Dictionary<string, float> engSum, Dictionary<int, float> memByPid,
                 float total, float used, float tot)
    {
        // Süreç baþýna GPU yüzdesi: motor türleri (3D, Compute, Copy...) arasýndaki en yükseði al
        var pidUtil = new Dictionary<int, float>();
        foreach (var kv in engSum)
        {
            int pid = int.Parse(kv.Key.Substring(0, kv.Key.IndexOf('|')));
            float cur;
            pidUtil.TryGetValue(pid, out cur);
            if (kv.Value > cur) pidUtil[pid] = kv.Value;
        }

        var s = new Sample();
        s.totalUtil = total;
        s.memUsedMb = used;
        s.memTotalMb = tot;
        s.hasProcessData = engSum.Count > 0 || memByPid.Count > 0;

        float v;
        if (pidUtil.TryGetValue(unityPid, out v)) s.unityUtil = v;
        if (memByPid.TryGetValue(unityPid, out v)) s.unityMemMb = v;

        lock (gate)
        {
            foreach (int id in ollamaPids)
            {
                if (pidUtil.TryGetValue(id, out v)) s.ollamaUtil += v;
                if (memByPid.TryGetValue(id, out v)) s.ollamaMemMb += v;
            }
            s.ollamaFound = ollamaPids.Count > 0;
            s.status = s.hasProcessData ? "" : "Süreç bazlý veri yok";
            latest = s;
        }
    }

    // ---- Çizim ----
    void OnGUI()
    {
        if (!visible) return;
        Sample s;
        lock (gate) { s = latest; }

        float h = 188f;
        Rect box = new Rect(Screen.width - width - margin.x, margin.y, width, h);
        GUI.Box(box, "GPU kullanýmý (F2: gizle)");
        float x = box.x + 10f, w = box.width - 20f, y = box.y + 26f;

        string t1 = s.totalUtil < 0f
            ? "GPU toplam: veri yok"
            : string.Format("GPU toplam: %{0:0}   VRAM {1:0.0}/{2:0.0} GB",
                s.totalUtil, s.memUsedMb / 1024f, s.memTotalMb / 1024f);
        Row(x, ref y, w, t1, s.totalUtil / 100f, new Color(0.75f, 0.75f, 0.75f));

        string t2 = s.hasProcessData
            ? string.Format("Unity: GPU %{0:0}   VRAM {1:0} MB", s.unityUtil, s.unityMemMb)
            : "Unity: veri yok";
        Row(x, ref y, w, t2, s.unityUtil / 100f, new Color(0.35f, 0.75f, 1f));

        string t3;
        if (!s.hasProcessData) t3 = "Model (Ollama): veri yok";
        else if (!s.ollamaFound) t3 = "Model (Ollama): süreç yok";
        else t3 = string.Format("Model (Ollama): GPU %{0:0}   VRAM {1:0} MB", s.ollamaUtil, s.ollamaMemMb);
        Row(x, ref y, w, t3, s.ollamaUtil / 100f, new Color(1f, 0.6f, 0.25f));

        if (brain == null) brain = FindFirstObjectByType<AgentBrain>();
        string b = brain == null ? "" : (brain.Busy ? "Ajan: modele soruyor (düþünüyor)" : "Ajan: boþta");
        GUI.Label(new Rect(x, y, w, 20f), b);
        y += 20f;
        if (!string.IsNullOrEmpty(s.status))
            GUI.Label(new Rect(x, y, w, 20f), s.status);
    }

    void Row(float x, ref float y, float w, string text, float v01, Color c)
    {
        v01 = Mathf.Clamp01(v01);
        GUI.Label(new Rect(x, y, w, 20f), text);
        Rect bar = new Rect(x, y + 20f, w, 6f);
        GUI.color = new Color(0f, 0f, 0f, 0.5f);
        GUI.DrawTexture(bar, Texture2D.whiteTexture);
        GUI.color = c;
        GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * v01, bar.height), Texture2D.whiteTexture);
        GUI.color = Color.white;
        y += 34f;
    }
}