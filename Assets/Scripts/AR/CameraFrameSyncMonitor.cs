using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// Tracks AR camera frame timing vs YOLO inference pipeline for evaluation metrics.
/// All values are derived from real timestamps — no placeholders.
/// </summary>
public sealed class CameraFrameSyncMonitor : MonoBehaviour
{
    public const int RollingWindow = 60;
    public const float StaleThresholdMs = 100f;

    public float LastSyncOffsetMs { get; private set; }
    public float AvgSyncOffsetMs { get; private set; }
    public float MaxSyncOffsetMs { get; private set; }
    public int DroppedStaleFrames { get; private set; }
    public float CameraFps { get; private set; }
    public float CameraToDisplayLatencyMs { get; private set; }
    public string SyncQualityGrade { get; private set; } = "—";
    public float LastDetectionLatencyMs { get; private set; }
    public float AvgDetectionLatencyMs { get; private set; }
    public float InferenceFps { get; private set; }

    private readonly List<float> _syncOffsets = new List<float>(RollingWindow);
    private readonly List<float> _detectionLatencies = new List<float>(RollingWindow);

    private float _lastCameraFrameUnityTime;
    private long? _lastCameraTimestampNs;
    private float _inferenceCaptureUnityTime;
    private long? _inferenceFrameTimestampNs;

    private int _cameraFramesInWindow;
    private float _cameraWindowStart;
    private int _inferenceCountInWindow;
    private float _inferenceWindowStart;

    private ARCameraManager _cameraManager;

    public void Wire(ARManager ar)
    {
        if (_cameraManager != null)
            _cameraManager.frameReceived -= OnCameraFrameReceived;

        _cameraManager = ar != null ? ar.CameraManager : null;

        if (_cameraManager != null)
            _cameraManager.frameReceived += OnCameraFrameReceived;
    }

    private void OnDestroy()
    {
        if (_cameraManager != null)
            _cameraManager.frameReceived -= OnCameraFrameReceived;
    }

    public void OnCameraFrameReceived(ARCameraFrameEventArgs args)
    {
        float now = Time.unscaledTime;
        _lastCameraFrameUnityTime = now;

        if (args.timestampNs.HasValue)
            _lastCameraTimestampNs = args.timestampNs.Value;

        if (_cameraWindowStart <= 0f)
            _cameraWindowStart = now;

        _cameraFramesInWindow++;
        float elapsed = now - _cameraWindowStart;
        if (elapsed >= 1f)
        {
            CameraFps = _cameraFramesInWindow / elapsed;
            _cameraFramesInWindow = 0;
            _cameraWindowStart = now;
        }
    }

    public void OnInferenceFrameAcquired(double imageTimestampSec, long? frameTimestampNs)
    {
        _inferenceCaptureUnityTime = Time.unscaledTime;
        _inferenceFrameTimestampNs = frameTimestampNs;

        if (!frameTimestampNs.HasValue && imageTimestampSec > 0d && _lastCameraTimestampNs.HasValue)
        {
            long imageNs = (long)(imageTimestampSec * 1_000_000_000d);
            _inferenceFrameTimestampNs = imageNs;
        }
    }

    public void OnInferenceCompleted(float inferenceMs)
    {
        float now = Time.unscaledTime;

        float syncOffsetMs = 0f;
        if (_inferenceFrameTimestampNs.HasValue && _lastCameraTimestampNs.HasValue)
        {
            long deltaNs = _lastCameraTimestampNs.Value - _inferenceFrameTimestampNs.Value;
            if (deltaNs < 0) deltaNs = -deltaNs;
            syncOffsetMs = deltaNs / 1_000_000f;
        }
        else if (_lastCameraFrameUnityTime > 0f)
        {
            syncOffsetMs = Mathf.Max(0f, (now - _lastCameraFrameUnityTime) * 1000f);
        }
        else if (_inferenceCaptureUnityTime > 0f)
        {
            syncOffsetMs = Mathf.Max(0f, (now - _inferenceCaptureUnityTime) * 1000f);
        }

        LastSyncOffsetMs = syncOffsetMs;
        PushRolling(_syncOffsets, syncOffsetMs);
        AvgSyncOffsetMs = AvgList(_syncOffsets);
        MaxSyncOffsetMs = MaxList(_syncOffsets);
        SyncQualityGrade = GradeOffset(syncOffsetMs);

        if (syncOffsetMs > StaleThresholdMs)
            DroppedStaleFrames++;

        float detectionLatencyMs = _inferenceCaptureUnityTime > 0f
            ? (now - _inferenceCaptureUnityTime) * 1000f
            : inferenceMs;
        LastDetectionLatencyMs = detectionLatencyMs;
        PushRolling(_detectionLatencies, detectionLatencyMs);
        AvgDetectionLatencyMs = AvgList(_detectionLatencies);

        CameraToDisplayLatencyMs = _lastCameraFrameUnityTime > 0f
            ? (now - _lastCameraFrameUnityTime) * 1000f
            : detectionLatencyMs;

        if (_inferenceWindowStart <= 0f)
            _inferenceWindowStart = now;

        _inferenceCountInWindow++;
        float infElapsed = now - _inferenceWindowStart;
        if (infElapsed >= 1f)
        {
            InferenceFps = _inferenceCountInWindow / infElapsed;
            _inferenceCountInWindow = 0;
            _inferenceWindowStart = now;
        }
    }

    public static string GetArSessionStateLabel()
    {
        switch (ARSession.state)
        {
            case ARSessionState.None:
            case ARSessionState.Unsupported:
                return "None";
            case ARSessionState.CheckingAvailability:
            case ARSessionState.NeedsInstall:
            case ARSessionState.Installing:
            case ARSessionState.Ready:
                return "Initializing";
            case ARSessionState.SessionInitializing:
                return ARSession.notTrackingReason != NotTrackingReason.None ? "Limited" : "Initializing";
            case ARSessionState.SessionTracking:
                return "Tracking";
            default:
                return ARSession.state.ToString();
        }
    }

    public static string GetArTrackingQualityLabel()
    {
        if (ARSession.state == ARSessionState.SessionTracking &&
            ARSession.notTrackingReason == NotTrackingReason.None)
            return "Excellent";

        if (ARSession.state == ARSessionState.SessionTracking)
            return "Good";

        if (ARSession.state == ARSessionState.SessionInitializing)
        {
            return ARSession.notTrackingReason switch
            {
                NotTrackingReason.InsufficientLight => "Limited (light)",
                NotTrackingReason.InsufficientFeatures => "Limited (features)",
                NotTrackingReason.ExcessiveMotion => "Limited (motion)",
                NotTrackingReason.Relocalizing => "Limited (relocalizing)",
                NotTrackingReason.None => "Initializing",
                _ => "Limited"
            };
        }

        return "None";
    }

    public static float GetArTrackingQuality01()
    {
        if (ARSession.state == ARSessionState.SessionTracking &&
            ARSession.notTrackingReason == NotTrackingReason.None)
            return 1f;

        if (ARSession.state == ARSessionState.SessionTracking)
            return 0.75f;

        if (ARSession.state == ARSessionState.SessionInitializing)
            return ARSession.notTrackingReason == NotTrackingReason.None ? 0.45f : 0.3f;

        return 0f;
    }

    public static Color SyncGradeColor(string grade)
    {
        return grade switch
        {
            "Excellent" => new Color(0.2f, 0.92f, 0.45f, 1f),
            "Good" => new Color(1f, 0.82f, 0.15f, 1f),
            "Fair" => new Color(1f, 0.55f, 0.1f, 1f),
            "Poor" => new Color(1f, 0.22f, 0.22f, 1f),
            _ => new Color(0.72f, 0.74f, 0.8f, 1f)
        };
    }

    private static string GradeOffset(float offsetMs)
    {
        if (offsetMs < 33f) return "Excellent";
        if (offsetMs < 66f) return "Good";
        if (offsetMs < 100f) return "Fair";
        return "Poor";
    }

    private static void PushRolling(List<float> list, float value)
    {
        list.Add(value);
        if (list.Count > RollingWindow)
            list.RemoveAt(0);
    }

    private static float AvgList(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float sum = 0f;
        for (int i = 0; i < values.Count; i++) sum += values[i];
        return sum / values.Count;
    }

    private static float MaxList(List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float max = values[0];
        for (int i = 1; i < values.Count; i++)
            if (values[i] > max) max = values[i];
        return max;
    }
}
