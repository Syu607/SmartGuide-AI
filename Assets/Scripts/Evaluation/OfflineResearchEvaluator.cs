using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Offline research evaluator — computes paper metrics ONLY when ground truth is available.
/// Not shown as live runtime metrics.
/// </summary>
public sealed class OfflineResearchEvaluator : MonoBehaviour
{
    [Serializable]
    public sealed class OfflineReport
    {
        public string sessionId;
        public string analyzedUtc;
        public bool hasGroundTruth;
        public string note;
        public float precision;
        public float recall;
        public float f1;
        public float map50;
        public float mota;
        public float motp;
        public float rmseMeters;
        public float maeMeters;
        public float navSuccessRate;
        public int framesAnalyzed;
        public int detectionsMatched;
        public string sourceDirectory;
    }

    public OfflineReport LastReport { get; private set; }

    public OfflineReport RunOfflineAnalysis(string sessionDirectory)
    {
        var report = new OfflineReport
        {
            sessionId = Path.GetFileName(sessionDirectory ?? string.Empty),
            analyzedUtc = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture),
            sourceDirectory = sessionDirectory ?? string.Empty,
            note = "No ground truth found — only descriptive telemetry stats exported."
        };

        if (string.IsNullOrEmpty(sessionDirectory) || !Directory.Exists(sessionDirectory))
        {
            report.note = "Session directory not found.";
            LastReport = report;
            return report;
        }

        string gtPath = Path.Combine(sessionDirectory, "ground_truth.json");
        string telemetryPath = Path.Combine(sessionDirectory, "telemetry.csv");
        report.hasGroundTruth = File.Exists(gtPath);

        if (report.hasGroundTruth)
        {
            try
            {
                string gtJson = File.ReadAllText(gtPath, Encoding.UTF8);
                GroundTruthBundle gt = JsonUtility.FromJson<GroundTruthBundle>(gtJson);
                ComputeWithGroundTruth(report, gt, telemetryPath);
            }
            catch (Exception ex)
            {
                report.note = "Ground truth parse failed: " + ex.Message;
            }
        }
        else
        {
            ComputeTelemetryOnly(report, telemetryPath);
        }

        string outJson = Path.Combine(sessionDirectory, "offline_research_report.json");
        File.WriteAllText(outJson, JsonUtility.ToJson(report, true), Encoding.UTF8);

        string outMd = Path.Combine(sessionDirectory, "offline_research_report.md");
        File.WriteAllText(outMd, BuildMarkdown(report), Encoding.UTF8);

        LastReport = report;
        return report;
    }

    public OfflineReport RunOnLatestSession()
    {
        string root = Path.Combine(Application.persistentDataPath, "UA_AR_NAV");
        if (!Directory.Exists(root))
            return RunOfflineAnalysis(null);

        string[] dirs = Directory.GetDirectories(root);
        if (dirs.Length == 0)
            return RunOfflineAnalysis(null);

        Array.Sort(dirs, StringComparer.Ordinal);
        return RunOfflineAnalysis(dirs[dirs.Length - 1]);
    }

    private static void ComputeWithGroundTruth(OfflineReport report, GroundTruthBundle gt, string telemetryPath)
    {
        int tp = gt.truePositives;
        int fp = gt.falsePositives;
        int fn = gt.falseNegatives;
        report.detectionsMatched = tp;
        report.framesAnalyzed = gt.framesLabeled;

        report.precision = tp + fp > 0 ? tp / (float)(tp + fp) : 0f;
        report.recall = tp + fn > 0 ? tp / (float)(tp + fn) : 0f;
        report.f1 = report.precision + report.recall > 0.0001f
            ? 2f * report.precision * report.recall / (report.precision + report.recall)
            : 0f;
        report.map50 = gt.map50;
        report.mota = gt.mota;
        report.motp = gt.motp;
        report.rmseMeters = gt.distanceRmseMeters;
        report.maeMeters = gt.distanceMaeMeters;
        report.navSuccessRate = gt.navigationSuccess ? 1f : 0f;
        report.note = "Computed from ground_truth.json — suitable for paper experiments.";
    }

    private static void ComputeTelemetryOnly(OfflineReport report, string telemetryPath)
    {
        if (!File.Exists(telemetryPath))
            return;

        int lines = 0;
        float riskSum = 0f;
        float ttcSum = 0f;
        int ttcCount = 0;

        foreach (string line in File.ReadLines(telemetryPath))
        {
            if (lines == 0) { lines++; continue; }
            if (string.IsNullOrWhiteSpace(line))
                continue;

            string[] cols = line.Split(',');
            if (cols.Length < 8)
                continue;

            lines++;
            if (float.TryParse(cols[6], NumberStyles.Float, CultureInfo.InvariantCulture, out float risk))
                riskSum += risk;
            if (float.TryParse(cols[7], NumberStyles.Float, CultureInfo.InvariantCulture, out float ttc) && ttc < 9000f)
            {
                ttcSum += ttc;
                ttcCount++;
            }
        }

        report.framesAnalyzed = Mathf.Max(0, lines - 1);
        report.note = $"Telemetry-only summary ({report.framesAnalyzed} frames). " +
                      $"Avg risk={(report.framesAnalyzed > 0 ? riskSum / report.framesAnalyzed : 0f):0.00}, " +
                      $"Avg TTC={(ttcCount > 0 ? ttcSum / ttcCount : 0f):0.00}s. " +
                      "Add ground_truth.json for precision/recall/F1/mAP/MOTA.";
    }

    private static string BuildMarkdown(OfflineReport r)
    {
        var sb = new StringBuilder(1024);
        sb.AppendLine("# SmartGuide AI — Offline Research Report");
        sb.AppendLine();
        sb.AppendLine($"- Session: `{r.sessionId}`");
        sb.AppendLine($"- UTC: {r.analyzedUtc}");
        sb.AppendLine($"- Ground truth: {(r.hasGroundTruth ? "yes" : "no")}");
        sb.AppendLine($"- Frames analyzed: {r.framesAnalyzed}");
        sb.AppendLine();
        if (r.hasGroundTruth)
        {
            sb.AppendLine("## Ground-truth metrics");
            sb.AppendLine($"| Metric | Value |");
            sb.AppendLine($"|--------|-------|");
            sb.AppendLine($"| Precision | {r.precision:0.000} |");
            sb.AppendLine($"| Recall | {r.recall:0.000} |");
            sb.AppendLine($"| F1 | {r.f1:0.000} |");
            sb.AppendLine($"| mAP@0.5 | {r.map50:0.000} |");
            sb.AppendLine($"| MOTA | {r.mota:0.000} |");
            sb.AppendLine($"| MOTP | {r.motp:0.000} |");
            sb.AppendLine($"| Distance RMSE (m) | {r.rmseMeters:0.000} |");
            sb.AppendLine($"| Distance MAE (m) | {r.maeMeters:0.000} |");
            sb.AppendLine($"| Nav success | {r.navSuccessRate:0.00} |");
        }
        else
        {
            sb.AppendLine("## Telemetry-only (no IEEE detection metrics)");
            sb.AppendLine(r.note);
        }
        sb.AppendLine();
        sb.AppendLine("*Offline module — not displayed as live runtime metrics.*");
        return sb.ToString();
    }

    [Serializable]
    private sealed class GroundTruthBundle
    {
        public int truePositives;
        public int falsePositives;
        public int falseNegatives;
        public int framesLabeled;
        public float map50;
        public float mota;
        public float motp;
        public float distanceRmseMeters;
        public float distanceMaeMeters;
        public bool navigationSuccess;
    }
}
