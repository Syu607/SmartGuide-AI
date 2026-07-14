using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

/// <summary>
/// Live session metrics for evaluation dashboard and research export.
/// </summary>
public sealed class EvaluationMetricsCollector : MonoBehaviour
{
    public static EvaluationMetricsCollector Instance { get; private set; }

    public string SessionId { get; private set; }
    public EvaluationSnapshot Latest { get; private set; } = new EvaluationSnapshot();

    private readonly List<float> _fpsHistory = new List<float>(120);
    private readonly List<float> _ttcHistory = new List<float>(120);
    private int _detectionFrames;
    private int _trackIdSwitches;
    private int _lastTrackCount;
    private int _voiceCommands;
    private int _voiceIntentHits;
    private int _routeDeviations;
    private int _collisionsPrevented;
    private int _falseAlarms;
    private int _missedHazards;
    private float _sessionStartTime;
    private string _destination = string.Empty;
    private bool _navCompleted;
    private float _navStartTime;
    private float _totalNavDistance;
    private float _confidenceSum;
    private int _confidenceSamples;
    private float _stabilitySum;
    private int _stabilitySamples;
    private YOLODetector _yoloCached;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(this);
            return;
        }
        Instance = this;
        SessionId = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        _sessionStartTime = Time.unscaledTime;
    }

    private void OnDestroy()
    {
        if (Instance == this)
            Instance = null;
    }

    public void RecordDestination(string dest)
    {
        _destination = dest ?? string.Empty;
        _navStartTime = Time.unscaledTime;
    }

    public void RecordNavigationComplete()
    {
        _navCompleted = true;
    }

    public void RecordVoiceCommand(string phrase, bool intentMatched)
    {
        _voiceCommands++;
        if (intentMatched) _voiceIntentHits++;
    }

    public void RecordRouteDeviation()
    {
        _routeDeviations++;
    }

    public void RecordCollisionPrevented()
    {
        _collisionsPrevented++;
    }

    public void RecordFalseAlarm()
    {
        _falseAlarms++;
    }

    public void RecordMissedHazard()
    {
        _missedHazards++;
    }

    public void UpdateFromPipeline(
        PerformanceManager perf,
        DetectionManager det,
        RiskManager risk,
        DepthManager depth,
        NavigationOrchestrator nav,
        VoiceAssistantManager voice,
        LoggingManager log,
        CameraFrameSyncMonitor sync = null,
        ARManager ar = null)
    {
        var snap = new EvaluationSnapshot { sessionId = SessionId, timestampUtc = DateTime.UtcNow.ToString("o") };

        if (perf != null)
        {
            snap.fps = perf.CurrentFps > 0f ? perf.CurrentFps : perf.SmoothedFps;
            snap.fpsAvg = perf.AvgFps > 0f ? perf.AvgFps : perf.SmoothedFps;
            snap.inferenceMs = perf.LastDetectionMs;
            snap.depthMs = perf.LastDepthMs;
            snap.motionMs = perf.LastMotionMs;
            snap.frameTimeMs = perf.LastFrameTimeMs;
            snap.frameTimeAvgMs = perf.AvgFrameTimeMs;
            snap.frameTimeMinMs = perf.MinFrameTimeMs;
            snap.frameTimeMaxMs = perf.MaxFrameTimeMs;
            _fpsHistory.Add(snap.fps);
            if (_fpsHistory.Count > 60) _fpsHistory.RemoveAt(0);
            snap.fpsMin = MinList(_fpsHistory);
            if (snap.fpsAvg <= 0f)
                snap.fpsAvg = AvgList(_fpsHistory);
        }

        if (sync != null)
        {
            snap.cameraFps = sync.CameraFps;
            snap.syncOffsetMs = sync.LastSyncOffsetMs;
            snap.syncOffsetAvgMs = sync.AvgSyncOffsetMs;
            snap.syncOffsetMaxMs = sync.MaxSyncOffsetMs;
            snap.staleFrames = sync.DroppedStaleFrames;
            snap.cameraToDisplayMs = sync.CameraToDisplayLatencyMs;
            snap.syncQualityGrade = sync.SyncQualityGrade;
            snap.detectionLatencyMs = sync.LastDetectionLatencyMs;
            snap.detectionLatencyAvgMs = sync.AvgDetectionLatencyMs;
            snap.inferenceFps = sync.InferenceFps;
        }

        snap.arSessionState = CameraFrameSyncMonitor.GetArSessionStateLabel();
        snap.arTrackingQuality = CameraFrameSyncMonitor.GetArTrackingQualityLabel();
        snap.arTrackingQuality01 = CameraFrameSyncMonitor.GetArTrackingQuality01();
        if (ar != null && ar.Session != null && !ar.Session.enabled)
            snap.arSessionState = "None";

        if (det != null)
        {
            int count = det.LatestDetections?.Count ?? 0;
            int tracked = det.LatestTrackedObjects?.Count ?? 0;
            _detectionFrames++;
            snap.detectionCount = count;
            snap.trackedCount = tracked;
            if (snap.inferenceFps <= 0f && snap.inferenceMs > 0f)
                snap.inferenceFps = 1000f / snap.inferenceMs;
            snap.detFpsProxy = snap.inferenceFps;

            float frameStability = 0f;
            int n = det.LatestTrackedObjects != null ? det.LatestTrackedObjects.Count : 0;
            for (int i = 0; i < n; i++)
            {
                TrackedObject t = det.LatestTrackedObjects[i];
                if (t == null) continue;
                frameStability += t.stability01;
                _confidenceSum += t.confidence;
                _confidenceSamples++;
                _stabilitySum += t.stability01;
                _stabilitySamples++;
            }
            snap.avgConfidence = _confidenceSamples > 0 ? _confidenceSum / _confidenceSamples : 0f;
            snap.avgTrackStability = _stabilitySamples > 0 ? _stabilitySum / _stabilitySamples : 0f;
            if (n > 0)
                frameStability /= n;
            snap.trackingStabilityProxy = tracked > 0
                ? Mathf.Clamp01(0.5f * frameStability + 0.5f * (1f - Mathf.Clamp01(Mathf.Abs(tracked - _lastTrackCount) / 5f)))
                : 0f;
            if (Mathf.Abs(tracked - _lastTrackCount) > 2) _trackIdSwitches++;
            _lastTrackCount = tracked;
            snap.idSwitchProxy = _trackIdSwitches;
            snap.metricsNote = "Live runtime metrics only. Precision/recall/F1/mAP require Offline Research Analysis with ground_truth.json.";

            if (_yoloCached == null)
                _yoloCached = UnityEngine.Object.FindAnyObjectByType<YOLODetector>();
            if (_yoloCached != null)
            {
                snap.yoloStatus = _yoloCached.CurrentStatus;
                if (snap.inferenceMs <= 0f)
                    snap.inferenceMs = _yoloCached.LastInferenceMs;
            }
        }

        if (risk != null)
        {
            snap.riskLevel = risk.CurrentRiskLevel.ToString();
            snap.ttcSeconds = risk.CurrentTtcSeconds;
            snap.riskScore = risk.CurrentRiskScore01;
            _ttcHistory.Add(snap.ttcSeconds > 9000f ? 10f : snap.ttcSeconds);
            if (_ttcHistory.Count > 120) _ttcHistory.RemoveAt(0);
            snap.ttcMaeProxy = AvgList(_ttcHistory);
            if (risk.CurrentDecision != null)
            {
                snap.corridor = risk.CurrentDecision.safeCorridor.ToString();
                snap.navAction = risk.CurrentDecision.ActionLabel;
                snap.leftScore = risk.CurrentDecision.leftScore01;
                snap.centerScore = risk.CurrentDecision.centerScore01;
                snap.rightScore = risk.CurrentDecision.rightScore01;
            }
        }

        if (depth != null)
            snap.depthConfidenceProxy = 1f - (risk != null ? risk.CurrentUncertainty01 : 0.5f);

        if (nav?.State != null)
        {
            snap.routeStatus = nav.State.status.ToString();
            snap.remainingMeters = nav.State.remainingDistanceMeters;
            snap.routeDeviationMeters = nav.State.routeDeviationMeters;
            snap.etaSeconds = nav.State.etaSeconds;
            if (nav.State.routeDeviationMeters > 20f) RecordRouteDeviation();
            if (nav.State.status == RouteStatus.Arrived) RecordNavigationComplete();
            _totalNavDistance = nav.State.route?.totalDistanceMeters ?? _totalNavDistance;
        }

        snap.voiceCommands = _voiceCommands;
        snap.voiceIntentHits = _voiceIntentHits;
        snap.voiceIntentAccuracyProxy = _voiceCommands > 0 ? _voiceIntentHits / (float)_voiceCommands : 0f;
        snap.voiceLanguage = voice?.LastIntent?.language.ToString() ?? "Unknown";
        snap.collisionsPrevented = _collisionsPrevented;
        snap.falseAlarms = _falseAlarms;
        snap.missedHazards = _missedHazards;
        snap.destination = _destination;
        snap.sessionDurationSec = Time.unscaledTime - _sessionStartTime;
        snap.navDurationSec = _navStartTime > 0f ? Time.unscaledTime - _navStartTime : 0f;
        snap.navSuccessRateProxy = _navCompleted ? 1f : (nav?.State?.status == RouteStatus.Arrived ? 1f : (nav?.State?.HasActiveRoute == true ? 0f : 0f));
        snap.logPath = log != null ? log.SessionDirectory : string.Empty;

        Latest = snap;
    }

    public string BuildDashboardText()
    {
        var s = Latest;
        if (s == null) return "No metrics yet.";

        var sb = new StringBuilder(3072);
        sb.AppendLine("── AR PERFORMANCE (live) ──");
        sb.AppendLine($"FPS: {s.fps:0.0}  Avg: {s.fpsAvg:0.0}  Min: {s.fpsMin:0.0}");
        sb.AppendLine($"Frame time: {s.frameTimeMs:0.0}ms  Avg: {s.frameTimeAvgMs:0.0}  Min: {s.frameTimeMinMs:0.0}  Max: {s.frameTimeMaxMs:0.0}ms");
        sb.AppendLine($"Inference: {s.inferenceMs:0.0}ms  Depth: {s.depthMs:0.0}ms  Motion: {s.motionMs:0.0}ms");
        sb.AppendLine($"AR session: {s.arSessionState}  Tracking: {s.arTrackingQuality} ({s.arTrackingQuality01 * 100f:0}%)");
        sb.AppendLine($"Camera FPS: {s.cameraFps:0.0}  Session: {s.sessionDurationSec:0}s");
        if (!string.IsNullOrEmpty(s.yoloStatus))
            sb.AppendLine($"YOLO: {s.yoloStatus}");

        sb.AppendLine("── CAMERA FRAME SYNC (live) ──");
        sb.AppendLine($"Offset: {s.syncOffsetMs:0.0}ms  Avg: {s.syncOffsetAvgMs:0.0}  Max: {s.syncOffsetMaxMs:0.0}ms");
        sb.AppendLine($"Stale frames (>{CameraFrameSyncMonitor.StaleThresholdMs:0}ms): {s.staleFrames}");
        sb.AppendLine($"Cam→display: {s.cameraToDisplayMs:0.0}ms  Grade: {s.syncQualityGrade}");
        sb.AppendLine($"Log: {s.logPath}");

        sb.AppendLine("── PERCEPTION (live) ──");
        sb.AppendLine($"Detections: {s.detectionCount}  Tracked: {s.trackedCount}  Avg conf: {s.avgConfidence:0.00}");
        sb.AppendLine($"Inference FPS: {s.inferenceFps:0.0}  Detection latency: {s.detectionLatencyMs:0.0}ms (avg {s.detectionLatencyAvgMs:0.0}ms)");
        sb.AppendLine($"Track stability: {s.avgTrackStability:0.00}  ID switches: {s.idSwitchProxy}");

        sb.AppendLine("── NAVIGATION (live) ──");
        sb.AppendLine($"Status: {s.routeStatus}  Rem: {s.remainingMeters:0}m  Dev: {s.routeDeviationMeters:0}m  ETA: {s.etaSeconds / 60f:0.0}m");
        sb.AppendLine($"Corridor L/C/R: {s.leftScore:0.00}/{s.centerScore:0.00}/{s.rightScore:0.00}  Action: {s.navAction}");
        sb.AppendLine($"Risk: {s.riskLevel}  TTC: {(s.ttcSeconds > 9000 ? "∞" : s.ttcSeconds.ToString("0.0"))}s  Score: {s.riskScore:0.00}");
        sb.AppendLine($"Arrived: {(_navCompleted ? "yes" : "no")}  STOP events prevented: {s.collisionsPrevented}");

        sb.AppendLine("── VOICE (live) ──");
        sb.AppendLine($"Commands: {s.voiceCommands}  Intent matched: {s.voiceIntentHits}/{Mathf.Max(1, s.voiceCommands)} ({s.voiceIntentAccuracyProxy * 100f:0}%)  Lang: {s.voiceLanguage}");
        sb.AppendLine($"Dest: {s.destination}");

        sb.AppendLine("── OFFLINE ONLY ──");
        sb.AppendLine("Precision, recall, F1, mAP, MOTA, MOTP, RMSE → Run Offline Analysis with ground_truth.json");
        if (!string.IsNullOrEmpty(s.metricsNote))
            sb.AppendLine(s.metricsNote);
        return sb.ToString();
    }

    public void ExportJson(string directory)
    {
        if (string.IsNullOrEmpty(directory) || Latest == null)
            return;

        string path = Path.Combine(directory, "evaluation_summary.json");
        File.WriteAllText(path, JsonUtility.ToJson(Latest, true), Encoding.UTF8);
    }

    public void ExportCsv(string directory)
    {
        if (string.IsNullOrEmpty(directory) || Latest == null)
            return;

        string path = Path.Combine(directory, "evaluation_summary.csv");
        var s = Latest;
        var sb = new StringBuilder();
        sb.AppendLine("metric,value,kind");
        sb.AppendLine($"session_id,{s.sessionId},live");
        sb.AppendLine($"timestamp_utc,{s.timestampUtc},live");
        sb.AppendLine($"fps,{s.fps:F1},live");
        sb.AppendLine($"fps_avg,{s.fpsAvg:F1},live");
        sb.AppendLine($"fps_min,{s.fpsMin:F1},live");
        sb.AppendLine($"frame_time_ms,{s.frameTimeMs:F1},live");
        sb.AppendLine($"frame_time_avg_ms,{s.frameTimeAvgMs:F1},live");
        sb.AppendLine($"frame_time_min_ms,{s.frameTimeMinMs:F1},live");
        sb.AppendLine($"frame_time_max_ms,{s.frameTimeMaxMs:F1},live");
        sb.AppendLine($"inference_ms,{s.inferenceMs:F1},live");
        sb.AppendLine($"depth_ms,{s.depthMs:F1},live");
        sb.AppendLine($"camera_fps,{s.cameraFps:F1},live");
        sb.AppendLine($"ar_session_state,{s.arSessionState},live");
        sb.AppendLine($"ar_tracking_quality,{s.arTrackingQuality},live");
        sb.AppendLine($"sync_offset_ms,{s.syncOffsetMs:F1},live");
        sb.AppendLine($"sync_offset_avg_ms,{s.syncOffsetAvgMs:F1},live");
        sb.AppendLine($"sync_offset_max_ms,{s.syncOffsetMaxMs:F1},live");
        sb.AppendLine($"sync_quality_grade,{s.syncQualityGrade},live");
        sb.AppendLine($"stale_frames,{s.staleFrames},live");
        sb.AppendLine($"camera_to_display_ms,{s.cameraToDisplayMs:F1},live");
        sb.AppendLine($"detection_latency_ms,{s.detectionLatencyMs:F1},live");
        sb.AppendLine($"inference_fps,{s.inferenceFps:F1},live");
        sb.AppendLine($"detection_count,{s.detectionCount},live");
        sb.AppendLine($"tracked_count,{s.trackedCount},live");
        sb.AppendLine($"avg_confidence,{s.avgConfidence:F3},live");
        sb.AppendLine($"avg_track_stability,{s.avgTrackStability:F3},live");
        sb.AppendLine($"tracking_stability,{s.trackingStabilityProxy:F3},live");
        sb.AppendLine($"id_switches,{s.idSwitchProxy},live");
        sb.AppendLine($"risk_level,{s.riskLevel},live");
        sb.AppendLine($"risk_score,{s.riskScore:F3},live");
        sb.AppendLine($"ttc_s,{s.ttcSeconds:F2},live");
        sb.AppendLine($"corridor,{s.corridor},live");
        sb.AppendLine($"nav_action,{s.navAction},live");
        sb.AppendLine($"left_score,{s.leftScore:F3},live");
        sb.AppendLine($"center_score,{s.centerScore:F3},live");
        sb.AppendLine($"right_score,{s.rightScore:F3},live");
        sb.AppendLine($"route_status,{s.routeStatus},live");
        sb.AppendLine($"remaining_m,{s.remainingMeters:F1},live");
        sb.AppendLine($"route_deviation_m,{s.routeDeviationMeters:F1},live");
        sb.AppendLine($"voice_commands,{s.voiceCommands},live");
        sb.AppendLine($"voice_intent_hits,{s.voiceIntentHits},live");
        sb.AppendLine($"collisions_prevented,{s.collisionsPrevented},live");
        sb.AppendLine($"session_duration_s,{s.sessionDurationSec:F1},live");
        sb.AppendLine($"destination,\"{EscapeCsv(s.destination)}\",live");
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    /// <summary>One-click IEEE-oriented package: JSON + CSV + markdown summary in session folder.</summary>
    public string ExportIeeeReport(string directory)
    {
        if (string.IsNullOrEmpty(directory) || Latest == null)
            return string.Empty;

        Directory.CreateDirectory(directory);
        ExportJson(directory);
        ExportCsv(directory);

        var s = Latest;
        var md = new StringBuilder(2048);
        md.AppendLine("# SmartGuide AI — Evaluation Report");
        md.AppendLine();
        md.AppendLine($"- Session: `{s.sessionId}`");
        md.AppendLine($"- UTC: {s.timestampUtc}");
        md.AppendLine($"- Destination: {s.destination}");
        md.AppendLine($"- Duration: {s.sessionDurationSec:0}s");
        md.AppendLine();
        md.AppendLine("## Live metrics");
        md.AppendLine($"| Metric | Value |");
        md.AppendLine($"|--------|-------|");
        md.AppendLine($"| FPS (current/avg/min) | {s.fps:0.0} / {s.fpsAvg:0.0} / {s.fpsMin:0.0} |");
        md.AppendLine($"| Frame time ms (avg/min/max) | {s.frameTimeAvgMs:0.0} / {s.frameTimeMinMs:0.0} / {s.frameTimeMaxMs:0.0} |");
        md.AppendLine($"| Inference ms | {s.inferenceMs:0.0} |");
        md.AppendLine($"| AR session / tracking | {s.arSessionState} / {s.arTrackingQuality} |");
        md.AppendLine($"| Camera FPS | {s.cameraFps:0.0} |");
        md.AppendLine($"| Sync offset ms (last/avg/max) | {s.syncOffsetMs:0.0} / {s.syncOffsetAvgMs:0.0} / {s.syncOffsetMaxMs:0.0} |");
        md.AppendLine($"| Sync grade / stale frames | {s.syncQualityGrade} / {s.staleFrames} |");
        md.AppendLine($"| Detections / tracked | {s.detectionCount} / {s.trackedCount} |");
        md.AppendLine($"| Inference FPS / det latency ms | {s.inferenceFps:0.0} / {s.detectionLatencyMs:0.0} |");
        md.AppendLine($"| Avg confidence | {s.avgConfidence:0.00} |");
        md.AppendLine($"| Risk / TTC | {s.riskLevel} / {(s.ttcSeconds > 9000 ? "inf" : s.ttcSeconds.ToString("0.0"))}s |");
        md.AppendLine($"| Corridor L/C/R | {s.leftScore:0.00}/{s.centerScore:0.00}/{s.rightScore:0.00} |");
        md.AppendLine($"| Nav action | {s.navAction} |");
        md.AppendLine($"| Route | {s.routeStatus} rem {s.remainingMeters:0}m dev {s.routeDeviationMeters:0}m |");
        md.AppendLine($"| Voice commands / intent hits | {s.voiceCommands} / {s.voiceIntentHits} |");
        md.AppendLine();
        md.AppendLine("## Offline-only metrics");
        md.AppendLine("Precision, recall, F1, mAP, MOTA, MOTP, RMSE require `ground_truth.json` and **Run Offline Analysis**.");
        md.AppendLine();
        md.AppendLine("Files: `evaluation_summary.json`, `evaluation_summary.csv`, `telemetry.csv`, `telemetry.jsonl`, `telemetry.db.jsonl`.");
        md.AppendLine();
        md.AppendLine("*SmartGuide AI research export — OpenStreetMap © contributors.*");

        string reportPath = Path.Combine(directory, "ieee_evaluation_report.md");
        File.WriteAllText(reportPath, md.ToString(), Encoding.UTF8);

        string metaPath = Path.Combine(directory, "ieee_evaluation_bundle.json");
        string bundle = "{" +
                        $"\"session_id\":\"{EscapeJson(s.sessionId)}\"," +
                        $"\"report_md\":\"ieee_evaluation_report.md\"," +
                        $"\"summary_json\":\"evaluation_summary.json\"," +
                        $"\"summary_csv\":\"evaluation_summary.csv\"," +
                        $"\"telemetry_csv\":\"telemetry.csv\"," +
                        $"\"telemetry_jsonl\":\"telemetry.jsonl\"," +
                        $"\"telemetry_db\":\"telemetry.db.jsonl\"," +
                        $"\"note\":\"{EscapeJson(s.metricsNote)}\"" +
                        "}";
        File.WriteAllText(metaPath, bundle, Encoding.UTF8);
        return reportPath;
    }

    public void ExportTrackAttributes(string directory, DetectionManager det)
    {
        if (string.IsNullOrEmpty(directory))
            return;

        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "track_attributes.csv");
        var sb = new StringBuilder();
        sb.AppendLine("id,class,confidence,distance_m,velocity_x,velocity_y,direction,stability,ttc_s,risk_score,risk_level");
        if (det?.LatestTrackedObjects != null)
        {
            for (int i = 0; i < det.LatestTrackedObjects.Count; i++)
            {
                TrackedObject t = det.LatestTrackedObjects[i];
                if (t == null) continue;
                sb.Append(t.id).Append(',')
                    .Append(EscapeCsv(t.className)).Append(',')
                    .Append(t.confidence.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.distanceMeters.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.velocityViewportPerSecond.x.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.velocityViewportPerSecond.y.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(EscapeCsv(t.directionLabel)).Append(',')
                    .Append(t.stability01.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.ttcSeconds.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.riskScore01.ToString("0.000", CultureInfo.InvariantCulture)).Append(',')
                    .Append(t.riskLevel).AppendLine();
            }
        }
        File.WriteAllText(path, sb.ToString(), Encoding.UTF8);
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0) return value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string EscapeJson(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        return value.Replace("\\", "\\\\").Replace("\"", "\\\"");
    }

    private static float EstimatePrecisionProxy(int detections, int tracked)
    {
        if (detections <= 0) return tracked > 0 ? 0.5f : 1f;
        return Mathf.Clamp01(tracked / (float)Mathf.Max(1, detections));
    }

    private static float EstimateRecallProxy(int tracked, int obstacles)
    {
        if (obstacles <= 0) return tracked > 0 ? 0.6f : 1f;
        return Mathf.Clamp01(tracked / (float)Mathf.Max(1, obstacles));
    }

    private static float HarmonicMean(float a, float b)
    {
        if (a + b <= 0.0001f) return 0f;
        return 2f * a * b / (a + b);
    }

    private static float AvgList(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float sum = 0f;
        for (int i = 0; i < values.Count; i++) sum += values[i];
        return sum / values.Count;
    }

    private static float MinList(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float min = values[0];
        for (int i = 1; i < values.Count; i++)
            if (values[i] < min) min = values[i];
        return min;
    }
}

[Serializable]
public sealed class EvaluationSnapshot
{
    public string sessionId;
    public string timestampUtc;
    public float fps;
    public float fpsAvg;
    public float fpsMin;
    public float frameTimeMs;
    public float frameTimeAvgMs;
    public float frameTimeMinMs;
    public float frameTimeMaxMs;
    public float inferenceMs;
    public float depthMs;
    public float motionMs;
    public float cameraFps;
    public string arSessionState;
    public string arTrackingQuality;
    public float arTrackingQuality01;
    public float syncOffsetMs;
    public float syncOffsetAvgMs;
    public float syncOffsetMaxMs;
    public int staleFrames;
    public float cameraToDisplayMs;
    public string syncQualityGrade;
    public float detectionLatencyMs;
    public float detectionLatencyAvgMs;
    public float inferenceFps;
    public int detectionCount;
    public int trackedCount;
    public float detFpsProxy;
    public float avgConfidence;
    public float avgTrackStability;
    public float precisionProxy;
    public float recallProxy;
    public float f1Proxy;
    public float trackingStabilityProxy;
    public int idSwitchProxy;
    public string yoloStatus;
    public string metricsNote;
    public float depthConfidenceProxy;
    public float depthErrorProxy;
    public string riskLevel;
    public float ttcSeconds;
    public float ttcMaeProxy;
    public float riskScore;
    public float collisionPredAccuracyProxy;
    public string corridor;
    public string navAction;
    public float leftScore;
    public float centerScore;
    public float rightScore;
    public string routeStatus;
    public float remainingMeters;
    public float routeDeviationMeters;
    public float etaSeconds;
    public float navSuccessRateProxy;
    public int collisionsPrevented;
    public int falseAlarms;
    public int missedHazards;
    public int voiceCommands;
    public int voiceIntentHits;
    public float voiceIntentAccuracyProxy;
    public string voiceLanguage;
    public string destination;
    public float sessionDurationSec;
    public float navDurationSec;
    public string logPath;
}
