using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading;
using UnityEngine;
using UnityEngine.InputSystem;
using Debug = UnityEngine.Debug;

public struct GpuSample
{
    public bool Valid;
    public float Total;       // en meþgul GPU motorunun toplam kullanýmý (%)
    public float Unity;       // ayný motorda Unity payý (%)
    public float Model;       // ayný motorda model (Ollama) payý (%)
    public float Other;       // Total - Unity - Model
    public string Engine;     // en meþgul motorun türü (3D, Compute, ...)
    public float UnityVramMb;
    public float ModelVramMb;
    public float UsedVramMb;  // nvidia-smi
    public float TotalVramMb; // nvidia-smi
    public float SmiUtil;     // nvidia-smi GPU % (yalnýzca karþýlaþtýrma)
}

public struct GpuStats
{
    public int Samples;
    public float MeanTotal, MeanUnity, MeanModel;
    public float PeakTotal, PeakUnity, PeakModel;
    public float PeakModelVramMb, PeakUsedVramMb;
}

public class GpuMonitorPanel : MonoBehaviour
{
    public static GpuMonitorPanel Instance { get; private set; }

    [SerializeField] private bool visible = true;
    [SerializeField] private float panelWidth = 330f;
    [SerializeField] private float panelTop = 10f;
    [SerializeField] private int smoothingSamples = 3;

    public GpuSample Latest { get; private set; }

    // ---------------------------------------------------------------
    // PowerShell betiði: Windows GPU sayaçlarýný okur, satýr satýr yazar.
    //  E|pid|luid|phys_eng|tür|kullaným   (motor kullanýmý)
    //  M|pid|luid|byte                    (iþlem baþýna ayrýlmýþ VRAM)
    //  S|util|used|total                  (nvidia-smi)
    //  END                                (bir ölçüm paketinin sonu)
    // ---------------------------------------------------------------
    private const string Script = @"
$ErrorActionPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$rx = [regex]'pid_(\d+)_luid_(\S+?)_(phys_\d+_eng_\d+)_engtype_(.+)$'
$rm = [regex]'pid_(\d+)_luid_(\S+?)_phys_\d+'
while ($true) {
  $sb = New-Object System.Text.StringBuilder
  foreach ($r in (Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine)) {
    if ($r.UtilizationPercentage -le 0) { continue }
    $m = $rx.Match($r.Name)
    if (-not $m.Success) { continue }
    [void]$sb.AppendLine('E|' + $m.Groups[1].Value + '|' + $m.Groups[2].Value + '|' + $m.Groups[3].Value + '|' + $m.Groups[4].Value + '|' + $r.UtilizationPercentage)
  }
  foreach ($r in (Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUProcessMemory)) {
    $m = $rm.Match($r.Name)
    if (-not $m.Success) { continue }
    [void]$sb.AppendLine('M|' + $m.Groups[1].Value + '|' + $m.Groups[2].Value + '|' + $r.DedicatedUsage)
  }
  $s = & nvidia-smi --query-gpu=utilization.gpu,memory.used,memory.total --format=csv,noheader,nounits
  if ($s) {
    $p = ($s | Select-Object -First 1) -split ','
    [void]$sb.AppendLine('S|' + $p[0].Trim() + '|' + $p[1].Trim() + '|' + $p[2].Trim())
  }
  [void]$sb.AppendLine('END')
  [Console]::Out.Write($sb.ToString())
  [Console]::Out.Flush()
  Start-Sleep -Milliseconds 700
}
";

    private class EngRow { public int Pid; public string Luid; public string Inst; public string Type; public float Util; }
    private class MemRow { public int Pid; public string Luid; public double Bytes; }

    private class RawSnap
    {
        public readonly List<EngRow> Engs = new List<EngRow>();
        public readonly List<MemRow> Mems = new List<MemRow>();
        public bool HasSmi;
        public float SmiUtil, SmiUsed, SmiTotal;
    }

    private Process proc;
    private Thread reader;
    private volatile bool stopping;

    private readonly object rawLock = new object();
    private RawSnap latestRaw;
    private int rawVersion;
    private int processedVersion;
    private float lastUpdateRealtime = -999f;

    private int unityPid;
    private readonly HashSet<int> modelPids = new HashSet<int>();
    private float nextPidRefresh;

    private readonly Queue<float[]> window = new Queue<float[]>(); // [total, unity, model]

    // bölüm istatistikleri
    private int stSamples;
    private double stSumTotal, stSumUnity, stSumModel;
    private float stPeakTotal, stPeakUnity, stPeakModel, stPeakModelVram, stPeakUsedVram;

    private AgentBrain brain;
    private GUIStyle style;
    private string status = "baþlatýlýyor...";

    // ---------------------------------------------------------------
    private void Awake()
    {
        Instance = this;
        unityPid = Process.GetCurrentProcess().Id;
    }

    private void Start()
    {
        brain = FindFirstObjectByType<AgentBrain>();
        StartPowerShell();
    }

    private void StartPowerShell()
    {
        try
        {
            string enc = Convert.ToBase64String(Encoding.Unicode.GetBytes(Script));
            ProcessStartInfo psi = new ProcessStartInfo("powershell.exe",
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -EncodedCommand " + enc);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            psi.RedirectStandardOutput = true;
            psi.RedirectStandardError = true;
            psi.StandardOutputEncoding = Encoding.UTF8;

            proc = new Process();
            proc.StartInfo = psi;
            proc.ErrorDataReceived += (s, e) => { };
            proc.Start();
            proc.BeginErrorReadLine();

            reader = new Thread(ReadLoop);
            reader.IsBackground = true;
            reader.Start();
            status = "ölçüm bekleniyor...";
        }
        catch (Exception e)
        {
            status = "PowerShell baþlatýlamadý";
            Debug.LogWarning("[GPU] PowerShell baþlatýlamadý: " + e.Message);
        }
    }

    // Arka plan iþ parçacýðý: yalnýzca satýrlarý okur ve bir paket tamamlanýnca saklar.
    private void ReadLoop()
    {
        RawSnap cur = new RawSnap();
        try
        {
            string line;
            while (!stopping && (line = proc.StandardOutput.ReadLine()) != null)
            {
                if (line == "END")
                {
                    lock (rawLock)
                    {
                        latestRaw = cur;
                        rawVersion++;
                    }
                    cur = new RawSnap();
                    continue;
                }

                string[] p = line.Split('|');
                if (p.Length == 0) continue;

                if (p[0] == "E" && p.Length >= 6)
                {
                    int pid; float u;
                    if (int.TryParse(p[1], out pid) && TryFloat(p[5], out u))
                        cur.Engs.Add(new EngRow { Pid = pid, Luid = p[2], Inst = p[3], Type = p[4], Util = u });
                }
                else if (p[0] == "M" && p.Length >= 4)
                {
                    int pid; double b;
                    if (int.TryParse(p[1], out pid) && double.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out b))
                        cur.Mems.Add(new MemRow { Pid = pid, Luid = p[2], Bytes = b });
                }
                else if (p[0] == "S" && p.Length >= 4)
                {
                    float a, b, c;
                    if (TryFloat(p[1], out a) && TryFloat(p[2], out b) && TryFloat(p[3], out c))
                    {
                        cur.HasSmi = true;
                        cur.SmiUtil = a;
                        cur.SmiUsed = b;
                        cur.SmiTotal = c;
                    }
                }
            }
        }
        catch (Exception) { }
    }

    private static bool TryFloat(string s, out float v)
    {
        return float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
    }

    // ---------------------------------------------------------------
    private void Update()
    {
        if (Keyboard.current != null && Keyboard.current.f2Key.wasPressedThisFrame) visible = !visible;

        if (Time.unscaledTime >= nextPidRefresh)
        {
            nextPidRefresh = Time.unscaledTime + 3f;
            RefreshModelPids();
        }

        RawSnap raw = null;
        lock (rawLock)
        {
            if (rawVersion != processedVersion)
            {
                raw = latestRaw;
                processedVersion = rawVersion;
            }
        }

        if (raw != null) Compute(raw);
    }

    private void RefreshModelPids()
    {
        try
        {
            modelPids.Clear();
            Process[] all = Process.GetProcesses();
            for (int i = 0; i < all.Length; i++)
            {
                string n = all[i].ProcessName.ToLowerInvariant();
                if (n.StartsWith("ollama") || n.Contains("llama-server") || n.Contains("llama_server"))
                    modelPids.Add(all[i].Id);
                all[i].Dispose();
            }
        }
        catch (Exception) { }
    }

    private void Compute(RawSnap raw)
    {
        // 1) Ayrýk GPU'yu seç: en çok ayrýlmýþ VRAM'e sahip adaptör
        Dictionary<string, double> memByLuid = new Dictionary<string, double>();
        for (int i = 0; i < raw.Mems.Count; i++)
        {
            double cur;
            memByLuid.TryGetValue(raw.Mems[i].Luid, out cur);
            memByLuid[raw.Mems[i].Luid] = cur + raw.Mems[i].Bytes;
        }

        string luid = null;
        double best = -1;
        foreach (KeyValuePair<string, double> kv in memByLuid)
            if (kv.Value > best) { best = kv.Value; luid = kv.Key; }

        // 2) Motor bazýnda topla: [toplam, unity, model] ve tür etiketi
        Dictionary<string, float[]> inst = new Dictionary<string, float[]>();
        Dictionary<string, string> instType = new Dictionary<string, string>();
        for (int i = 0; i < raw.Engs.Count; i++)
        {
            EngRow e = raw.Engs[i];
            if (luid != null && e.Luid != luid) continue;

            string key = e.Luid + "|" + e.Inst;
            float[] a;
            if (!inst.TryGetValue(key, out a))
            {
                a = new float[3];
                inst[key] = a;
                instType[key] = e.Type;
            }

            a[0] += e.Util;
            if (e.Pid == unityPid) a[1] += e.Util;
            else if (modelPids.Contains(e.Pid)) a[2] += e.Util;
        }

        // 3) En meþgul motor = GPU toplamý
        float total = 0f, uni = 0f, mod = 0f;
        string engine = "-";
        foreach (KeyValuePair<string, float[]> kv in inst)
        {
            if (kv.Value[0] > total)
            {
                total = kv.Value[0];
                uni = kv.Value[1];
                mod = kv.Value[2];
                engine = instType[kv.Key];
            }
        }

        total = Mathf.Min(100f, total);
        uni = Mathf.Min(uni, total);
        mod = Mathf.Min(mod, total - uni);
        float other = Mathf.Max(0f, total - uni - mod);

        // 4) VRAM (iþlem bazýnda, ayný adaptör)
        double unityBytes = 0, modelBytes = 0;
        for (int i = 0; i < raw.Mems.Count; i++)
        {
            MemRow m = raw.Mems[i];
            if (luid != null && m.Luid != luid) continue;
            if (m.Pid == unityPid) unityBytes += m.Bytes;
            else if (modelPids.Contains(m.Pid)) modelBytes += m.Bytes;
        }

        float unityMb = (float)(unityBytes / 1048576.0);
        float modelMb = (float)(modelBytes / 1048576.0);

        // 5) Bölüm istatistikleri (ham, yumuþatýlmamýþ)
        stSamples++;
        stSumTotal += total;
        stSumUnity += uni;
        stSumModel += mod;
        stPeakTotal = Mathf.Max(stPeakTotal, total);
        stPeakUnity = Mathf.Max(stPeakUnity, uni);
        stPeakModel = Mathf.Max(stPeakModel, mod);
        stPeakModelVram = Mathf.Max(stPeakModelVram, modelMb);
        if (raw.HasSmi) stPeakUsedVram = Mathf.Max(stPeakUsedVram, raw.SmiUsed);

        // 6) Görüntü için kýsa pencere ortalamasý (üçü ayný örneklerden)
        window.Enqueue(new[] { total, uni, mod });
        while (window.Count > Mathf.Max(1, smoothingSamples)) window.Dequeue();

        float sT = 0f, sU = 0f, sM = 0f;
        foreach (float[] w in window) { sT += w[0]; sU += w[1]; sM += w[2]; }
        int n = window.Count;
        sT /= n; sU /= n; sM /= n;

        GpuSample s = new GpuSample();
        s.Valid = true;
        s.Total = sT;
        s.Unity = sU;
        s.Model = sM;
        s.Other = Mathf.Max(0f, sT - sU - sM);
        s.Engine = engine;
        s.UnityVramMb = unityMb;
        s.ModelVramMb = modelMb;
        s.UsedVramMb = raw.HasSmi ? raw.SmiUsed : 0f;
        s.TotalVramMb = raw.HasSmi ? raw.SmiTotal : 0f;
        s.SmiUtil = raw.HasSmi ? raw.SmiUtil : 0f;
        Latest = s;

        lastUpdateRealtime = Time.unscaledTime;
        status = "ok";
    }

    // ---------------------------------------------------------------
    // Deney düzeneði için bölüm istatistikleri
    // ---------------------------------------------------------------
    public void ResetStats()
    {
        stSamples = 0;
        stSumTotal = stSumUnity = stSumModel = 0;
        stPeakTotal = stPeakUnity = stPeakModel = 0f;
        stPeakModelVram = stPeakUsedVram = 0f;
    }

    public GpuStats GetStats()
    {
        GpuStats g = new GpuStats();
        g.Samples = stSamples;
        if (stSamples > 0)
        {
            g.MeanTotal = (float)(stSumTotal / stSamples);
            g.MeanUnity = (float)(stSumUnity / stSamples);
            g.MeanModel = (float)(stSumModel / stSamples);
        }
        g.PeakTotal = stPeakTotal;
        g.PeakUnity = stPeakUnity;
        g.PeakModel = stPeakModel;
        g.PeakModelVramMb = stPeakModelVram;
        g.PeakUsedVramMb = stPeakUsedVram;
        return g;
    }

    // ---------------------------------------------------------------
    private void OnGUI()
    {
        if (!visible) return;

        if (style == null)
        {
            style = new GUIStyle(GUI.skin.label);
            style.richText = true;
            style.wordWrap = false;
        }

        GpuSample s = Latest;
        float age = Time.unscaledTime - lastUpdateRealtime;

        StringBuilder sb = new StringBuilder(512);
        sb.AppendLine("<b>GPU (F2 gizle/göster)</b>");

        if (!s.Valid)
        {
            sb.AppendLine("Veri yok: " + status);
        }
        else
        {
            sb.AppendLine("Toplam (" + s.Engine + " motoru): <b>%" + s.Total.ToString("0") + "</b>");
            sb.AppendLine("  Unity: <b>%" + s.Unity.ToString("0") + "</b>   Model: <b>%" + s.Model.ToString("0")
                          + "</b>   Diðer: %" + s.Other.ToString("0"));
            sb.AppendLine("VRAM: " + (s.UsedVramMb / 1024f).ToString("0.0") + " / "
                          + (s.TotalVramMb / 1024f).ToString("0.0") + " GB");
            sb.AppendLine("  Unity: " + s.UnityVramMb.ToString("0") + " MB   Model: " + s.ModelVramMb.ToString("0") + " MB");
            sb.AppendLine("<color=#9aa0a6>nvidia-smi GPU: %" + s.SmiUtil.ToString("0") + " (yalnýzca karþýlaþtýrma)</color>");
            if (age > 3f) sb.AppendLine("<color=#ffb347>Veri " + age.ToString("0") + " sn eski</color>");
        }

        if (brain != null)
            sb.Append("Ajan: " + (brain.Busy ? "<color=#ff8c8c>modele soruyor</color>" : "<color=#8cff9b>boþta</color>"));

        float h = s.Valid ? 150f : 70f;
        GUI.Box(new Rect(Screen.width - panelWidth - 10f, panelTop, panelWidth, h), GUIContent.none);
        GUI.Label(new Rect(Screen.width - panelWidth - 2f, panelTop + 4f, panelWidth - 10f, h - 8f), sb.ToString(), style);
    }

    // ---------------------------------------------------------------
    private void StopPowerShell()
    {
        stopping = true;
        try
        {
            if (proc != null && !proc.HasExited) proc.Kill();
        }
        catch (Exception) { }
        proc = null;
    }

    private void OnDestroy() { StopPowerShell(); }
    private void OnApplicationQuit() { StopPowerShell(); }
}