using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public class CsvLog
{
    public string FilePath { get; private set; }

    public CsvLog(string prefix, string[] header)
    {
        // Application.dataPath = .../NpcCompanionAgent/Assets  ->  üst klasör = proje kökü
        string root = Directory.GetParent(Application.dataPath).FullName;
        string dir = Path.Combine(root, "ExperimentLogs");
        Directory.CreateDirectory(dir);

        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        FilePath = Path.Combine(dir, prefix + "_" + stamp + ".csv");

        Write((object[])header);
        Debug.Log("[CSV] " + FilePath);
    }

    public void Write(params object[] cells)
    {
        StringBuilder sb = new StringBuilder();
        for (int i = 0; i < cells.Length; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(Escape(cells[i]));
        }
        sb.Append('\n');

        try
        {
            File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(true));
        }
        catch (Exception e)
        {
            Debug.LogWarning("[CSV] yazýlamadý: " + e.Message);
        }
    }

    private static string Escape(object cell)
    {
        string s;
        if (cell == null) s = "";
        else if (cell is float f) s = f.ToString("0.###", CultureInfo.InvariantCulture);
        else if (cell is double d) s = d.ToString("0.###", CultureInfo.InvariantCulture);
        else if (cell is bool b) s = b ? "true" : "false";
        else s = Convert.ToString(cell, CultureInfo.InvariantCulture);

        if (s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0)
            s = "\"" + s.Replace("\"", "\"\"") + "\"";

        return s;
    }
}