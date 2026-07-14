using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Lightweight telemetry DB (JSONL rows) under session folder. Export-compatible with SQLite tools.
/// Full Mono.Data.Sqlite can replace this when a package is added.
/// </summary>
public sealed class TelemetryDatabase : IDisposable
{
    private readonly string _dbPath;
    private readonly StreamWriter _writer;
    private readonly CultureInfo _ci = CultureInfo.InvariantCulture;
    private long _rowId;

    public string DbPath => _dbPath;

    public TelemetryDatabase(string sessionDir)
    {
        Directory.CreateDirectory(sessionDir);
        _dbPath = Path.Combine(sessionDir, "telemetry.db.jsonl");
        _writer = new StreamWriter(_dbPath, false, Encoding.UTF8) { AutoFlush = true };
        WriteSchemaHeader();
    }

    public void InsertFrame(
        float t, float fps, float detMs, float depthMs, float motionMs,
        RiskLevel risk, float riskScore, float ttc, float uncertainty,
        int obstacles, int tracked, NavigationDecision localDecision,
        string navMessage, float routeDeviation, float remainingDist, string voiceCommand)
    {
        _rowId++;
        var sb = new StringBuilder(512);
        sb.Append("{\"id\":").Append(_rowId.ToString(_ci));
        sb.Append(",\"t\":").Append(t.ToString("0.000", _ci));
        sb.Append(",\"fps\":").Append(fps.ToString("0.0", _ci));
        sb.Append(",\"det_ms\":").Append(detMs.ToString("0.0", _ci));
        sb.Append(",\"depth_ms\":").Append(depthMs.ToString("0.0", _ci));
        sb.Append(",\"motion_ms\":").Append(motionMs.ToString("0.0", _ci));
        sb.Append(",\"risk\":\"").Append(Escape(risk.ToString())).Append('"');
        sb.Append(",\"risk_score\":").Append(riskScore.ToString("0.000", _ci));
        sb.Append(",\"ttc_s\":").Append(ttc.ToString("0.000", _ci));
        sb.Append(",\"uncertainty\":").Append(uncertainty.ToString("0.000", _ci));
        sb.Append(",\"obstacles\":").Append(obstacles.ToString(_ci));
        sb.Append(",\"tracked_count\":").Append(tracked.ToString(_ci));

        if (localDecision != null)
        {
            sb.Append(",\"nav_action\":\"").Append(Escape(localDecision.ActionLabel)).Append('"');
            sb.Append(",\"safe_corridor\":\"").Append(Escape(localDecision.safeCorridor.ToString())).Append('"');
            sb.Append(",\"left_score\":").Append(localDecision.leftScore01.ToString("0.000", _ci));
            sb.Append(",\"center_score\":").Append(localDecision.centerScore01.ToString("0.000", _ci));
            sb.Append(",\"right_score\":").Append(localDecision.rightScore01.ToString("0.000", _ci));
            sb.Append(",\"nearest_m\":").Append(localDecision.nearestDistanceMeters.ToString("0.000", _ci));
            sb.Append(",\"decision_reason\":\"").Append(Escape(localDecision.reason)).Append('"');
        }

        sb.Append(",\"nav_message\":\"").Append(Escape(navMessage ?? string.Empty)).Append('"');
        sb.Append(",\"route_deviation_m\":").Append(routeDeviation.ToString("0.000", _ci));
        sb.Append(",\"remaining_dist_m\":").Append(remainingDist.ToString("0.000", _ci));
        sb.Append(",\"voice_command\":\"").Append(Escape(voiceCommand ?? string.Empty)).Append('"');
        sb.Append('}');

        _writer.WriteLine(sb.ToString());
    }

    public void InsertEvent(string eventType, string payload, float v1 = 0f, float v2 = 0f)
    {
        _rowId++;
        _writer.WriteLine($"{{\"id\":{_rowId},\"event\":\"{Escape(eventType)}\",\"payload\":\"{Escape(payload)}\",\"v1\":{v1.ToString("0.000", _ci)},\"v2\":{v2.ToString("0.000", _ci)}}}");
    }

    public List<string> QueryRecent(int maxRows = 50)
    {
        var lines = new List<string>(maxRows);
        if (!File.Exists(_dbPath))
            return lines;

        try
        {
            var all = File.ReadAllLines(_dbPath);
            int start = Mathf.Max(0, all.Length - maxRows);
            for (int i = start; i < all.Length; i++)
            {
                if (!all[i].StartsWith("{\"schema\"", StringComparison.Ordinal))
                    lines.Add(all[i]);
            }
        }
        catch { }

        return lines;
    }

    public void Dispose()
    {
        try { _writer?.Dispose(); } catch { }
    }

    private void WriteSchemaHeader()
    {
        _writer.WriteLine("{\"schema\":\"smartguide_telemetry_v1\",\"fields\":[\"fps\",\"det_ms\",\"tracking\",\"risk\",\"ttc\",\"corridor\",\"nav_decision\",\"route_deviation\",\"voice_command\"]}");
    }

    private static string Escape(string s) =>
        string.IsNullOrEmpty(s) ? string.Empty : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
