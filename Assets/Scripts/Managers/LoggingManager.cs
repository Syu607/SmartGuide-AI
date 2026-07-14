using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public sealed class LoggingManager : MonoBehaviour
{
    private string _sessionDir;
    private string _csvPath;
    private string _jsonPath;
    private StreamWriter _csv;
    private StreamWriter _json;
    private TelemetryDatabase _telemetryDb;

    private string _lastNavMessage = string.Empty;
    private string _lastVoiceCommand = string.Empty;
    private float _lastRouteDeviation;
    private float _lastRemainingDist;
    private string _sessionDestination = string.Empty;
    private float _sessionDistanceMeters;
    private float _sessionStartTime;
    private int _obstacleEventCount;
    private int _ttcEventCount;
    private int _routeDeviationCount;

    private readonly CultureInfo _ci = CultureInfo.InvariantCulture;

    private void Awake()
    {
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        _sessionDir = Path.Combine(Application.persistentDataPath, "UA_AR_NAV", stamp);
        Directory.CreateDirectory(_sessionDir);

        _csvPath = Path.Combine(_sessionDir, "telemetry.csv");
        _jsonPath = Path.Combine(_sessionDir, "telemetry.jsonl");
        _csv = new StreamWriter(_csvPath, false, Encoding.UTF8) { AutoFlush = true };
        _json = new StreamWriter(_jsonPath, false, Encoding.UTF8) { AutoFlush = true };
        _csv.WriteLine("t_unscaled,fps,det_ms,depth_ms,motion_ms,risk_level,risk_score,ttc_s,uncertainty,obstacles,tracked_count,nav_action,safe_corridor,left_score,center_score,right_score,nearest_m,decision_reason,nav_message,route_deviation_m,remaining_dist_m,voice_command");
        _telemetryDb = new TelemetryDatabase(_sessionDir);
        _sessionStartTime = Time.unscaledTime;
    }

    private void OnApplicationQuit()
    {
        WriteSessionSummary();
    }

    private void OnDestroy()
    {
        WriteSessionSummary();
        try { _csv?.Dispose(); } catch { }
        try { _json?.Dispose(); } catch { }
        try { _telemetryDb?.Dispose(); } catch { }
        _csv = null;
        _json = null;
        _telemetryDb = null;
    }

    public string SessionDirectory => _sessionDir;

    public void SetSessionDestination(string destination, float distanceMeters)
    {
        _sessionDestination = destination ?? string.Empty;
        _sessionDistanceMeters = distanceMeters;
    }

    public void WriteSessionSummary()
    {
        if (string.IsNullOrEmpty(_sessionDir))
            return;

        string path = Path.Combine(_sessionDir, "session_summary.json");
        if (File.Exists(path))
            return;

        float duration = Time.unscaledTime - _sessionStartTime;
        string json = "{" +
                      $"\"session_id\":\"{EscapeJson(Path.GetFileName(_sessionDir))}\"," +
                      $"\"start_time_utc\":\"{DateTime.UtcNow:O}\"," +
                      $"\"destination\":\"{EscapeJson(_sessionDestination)}\"," +
                      $"\"distance_m\":{_sessionDistanceMeters.ToString("0.0", _ci)}," +
                      $"\"duration_s\":{duration.ToString("0.0", _ci)}," +
                      $"\"obstacle_events\":{_obstacleEventCount}," +
                      $"\"ttc_events\":{_ttcEventCount}," +
                      $"\"route_deviations\":{_routeDeviationCount}," +
                      $"\"voice_commands\":\"{EscapeJson(_lastVoiceCommand)}\"" +
                      "}";
        try { File.WriteAllText(path, json, Encoding.UTF8); } catch { }
    }
    public void SetNavigationContext(string navMessage, float routeDeviationMeters, float remainingDistMeters)
    {
        _lastNavMessage = navMessage ?? string.Empty;
        _lastRouteDeviation = routeDeviationMeters;
        _lastRemainingDist = remainingDistMeters;
        if (routeDeviationMeters > 20f)
            _routeDeviationCount++;
    }

    public void LogVoiceCommand(string command)
    {
        _lastVoiceCommand = command ?? string.Empty;
        _telemetryDb?.InsertEvent("voice_command", _lastVoiceCommand);
    }

    public void LogNavigationEvent(string eventType, string payload, float v1, float v2)
    {
        _telemetryDb?.InsertEvent(eventType, payload ?? string.Empty, v1, v2);
    }

    public System.Collections.Generic.List<string> QueryRecentTelemetry(int maxRows = 30) =>
        _telemetryDb != null ? _telemetryDb.QueryRecent(maxRows) : new System.Collections.Generic.List<string>();

    public void LogFrame(float unscaledTime, float fps, float detMs, float depthMs, float motionMs, RiskLevel riskLevel, float riskScore, float ttcSeconds, float uncertainty, int obstacles)
    {
        LogFrame(unscaledTime, fps, detMs, depthMs, motionMs, riskLevel, riskScore, ttcSeconds, uncertainty, obstacles, obstacles, null);
    }

    public void LogFrame(float unscaledTime, float fps, float detMs, float depthMs, float motionMs, RiskLevel riskLevel, float riskScore, float ttcSeconds, float uncertainty, int obstacles, int trackedCount, NavigationDecision decision)
    {
        if (_csv == null)
            return;

        string action = decision != null ? decision.ActionLabel : string.Empty;
        string corridor = decision != null ? decision.safeCorridor.ToString() : string.Empty;
        float left = decision != null ? decision.leftScore01 : 0f;
        float center = decision != null ? decision.centerScore01 : 0f;
        float right = decision != null ? decision.rightScore01 : 0f;
        float nearest = decision != null ? decision.nearestDistanceMeters : 9999f;
        string reason = decision != null ? decision.reason : string.Empty;

        _csv.Write(unscaledTime.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(fps.ToString("0.0", _ci));
        _csv.Write(',');
        _csv.Write(detMs.ToString("0.0", _ci));
        _csv.Write(',');
        _csv.Write(depthMs.ToString("0.0", _ci));
        _csv.Write(',');
        _csv.Write(motionMs.ToString("0.0", _ci));
        _csv.Write(',');
        _csv.Write(riskLevel.ToString());
        _csv.Write(',');
        _csv.Write(riskScore.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(ttcSeconds.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(uncertainty.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(obstacles.ToString(_ci));
        _csv.Write(',');
        _csv.Write(trackedCount.ToString(_ci));
        _csv.Write(',');
        _csv.Write(EscapeCsv(action));
        _csv.Write(',');
        _csv.Write(corridor);
        _csv.Write(',');
        _csv.Write(left.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(center.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(right.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(nearest.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(EscapeCsv(reason));
        _csv.Write(',');
        _csv.Write(EscapeCsv(_lastNavMessage));
        _csv.Write(',');
        _csv.Write(_lastRouteDeviation.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(_lastRemainingDist.ToString("0.000", _ci));
        _csv.Write(',');
        _csv.Write(EscapeCsv(_lastVoiceCommand));
        _csv.WriteLine();

        _telemetryDb?.InsertFrame(unscaledTime, fps, detMs, depthMs, motionMs, riskLevel, riskScore, ttcSeconds, uncertainty, obstacles, trackedCount, decision, _lastNavMessage, _lastRouteDeviation, _lastRemainingDist, _lastVoiceCommand);

        if (obstacles > 0) _obstacleEventCount++;
        if (ttcSeconds < 5f) _ttcEventCount++;

        if (_json != null)
        {
            _json.Write("{\"t\":");
            _json.Write(unscaledTime.ToString("0.000", _ci));
            _json.Write(",\"fps\":");
            _json.Write(fps.ToString("0.0", _ci));
            _json.Write(",\"det_ms\":");
            _json.Write(detMs.ToString("0.0", _ci));
            _json.Write(",\"depth_ms\":");
            _json.Write(depthMs.ToString("0.0", _ci));
            _json.Write(",\"motion_ms\":");
            _json.Write(motionMs.ToString("0.0", _ci));
            _json.Write(",\"risk\":\"");
            _json.Write(EscapeJson(riskLevel.ToString()));
            _json.Write("\",\"risk_score\":");
            _json.Write(riskScore.ToString("0.000", _ci));
            _json.Write(",\"ttc_s\":");
            _json.Write(ttcSeconds.ToString("0.000", _ci));
            _json.Write(",\"uncertainty\":");
            _json.Write(uncertainty.ToString("0.000", _ci));
            _json.Write(",\"obstacles\":");
            _json.Write(obstacles.ToString(_ci));
            _json.Write(",\"tracked_count\":");
            _json.Write(trackedCount.ToString(_ci));
            _json.Write(",\"nav_action\":\"");
            _json.Write(EscapeJson(action));
            _json.Write("\",\"safe_corridor\":\"");
            _json.Write(EscapeJson(corridor));
            _json.Write("\",\"left_score\":");
            _json.Write(left.ToString("0.000", _ci));
            _json.Write(",\"center_score\":");
            _json.Write(center.ToString("0.000", _ci));
            _json.Write(",\"right_score\":");
            _json.Write(right.ToString("0.000", _ci));
            _json.Write(",\"nearest_m\":");
            _json.Write(nearest.ToString("0.000", _ci));
            _json.Write(",\"decision_reason\":\"");
            _json.Write(EscapeJson(reason));
            _json.Write("\",\"nav_message\":\"");
            _json.Write(EscapeJson(_lastNavMessage));
            _json.Write("\",\"route_deviation_m\":");
            _json.Write(_lastRouteDeviation.ToString("0.000", _ci));
            _json.Write(",\"remaining_dist_m\":");
            _json.Write(_lastRemainingDist.ToString("0.000", _ci));
            _json.Write(",\"voice_command\":\"");
            _json.Write(EscapeJson(_lastVoiceCommand));
            _json.WriteLine("\"}");
        }
    }

    public void WriteJson(string fileName, string json)
    {
        if (string.IsNullOrEmpty(fileName) || json == null)
            return;

        string path = Path.Combine(_sessionDir, fileName);
        File.WriteAllText(path, json, Encoding.UTF8);
    }

    public void SaveScreenshot(string fileName)
    {
        if (string.IsNullOrEmpty(fileName))
            return;

        string path = Path.Combine(_sessionDir, fileName);
        ScreenCapture.CaptureScreenshot(path);
    }

    private static string EscapeCsv(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        if (value.IndexOfAny(new[] { ',', '"', '\n', '\r' }) < 0)
            return value;

        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    private static string EscapeJson(string value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\n", "\\n")
            .Replace("\r", "\\r");
    }
}

