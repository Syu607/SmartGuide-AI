using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Progressive obstacle scan: observe one target, wait for user motion (~1 m), then advance.
/// </summary>
public sealed class SequentialScanManager : MonoBehaviour
{
    public enum ScanPhase
    {
        Observe,
        Advance,
        Next
    }

    public ScanPhase Phase { get; private set; } = ScanPhase.Observe;
    public int FocusTrackId { get; private set; } = -1;
    public TrackedObstacle FocusObstacle { get; private set; }

    [SerializeField] private float advanceDistanceMeters = 1.0f;
    [SerializeField] private float motionIntensityThreshold = 0.18f;
    [SerializeField] private float observeMinSeconds = 1.5f;
    [SerializeField] private float advanceTimeoutSeconds = 45f;

    private RiskManager _risk;
    private MotionManager _motion;
    private GpsLocationProvider _gps;
    private AudioGuidanceManager _audio;
    private SettingsManager _settings;

    private readonly HashSet<int> _announcedTrackIds = new HashSet<int>();
    private GeoCoordinate _advanceStartLocation;
    private float _phaseStartTime;
    private float _nextSpeakTime;
    private string _lastSpokenMessage;
    private bool _wired;
    private string _pendingGuidance;
    private float _pendingGuidanceInterval = 2f;

    /// <summary>When VoiceSuppressed (orchestrator active), guidance is consumed here instead of direct TTS.</summary>
    public bool TryConsumeGuidance(out string message, out float interval)
    {
        message = null;
        interval = 2f;
        if (string.IsNullOrWhiteSpace(_pendingGuidance))
            return false;

        message = _pendingGuidance;
        interval = _pendingGuidanceInterval;
        _pendingGuidance = null;
        return true;
    }

    public void Wire(
        RiskManager risk,
        MotionManager motion,
        GpsLocationProvider gps,
        AudioGuidanceManager audio,
        SettingsManager settings)
    {
        _risk = risk;
        _motion = motion;
        _gps = gps;
        _audio = audio;
        _settings = settings;
        _wired = true;
        ResetScan();
    }

    public void ResetScan()
    {
        _announcedTrackIds.Clear();
        FocusTrackId = -1;
        FocusObstacle = null;
        Phase = ScanPhase.Observe;
        _phaseStartTime = Time.unscaledTime;
        _advanceStartLocation = null;
        _lastSpokenMessage = null;
    }

    private void Update()
    {
        if (!_wired || _risk == null)
            return;

        switch (Phase)
        {
            case ScanPhase.Observe:
                TickObserve();
                break;
            case ScanPhase.Advance:
                TickAdvance();
                break;
            case ScanPhase.Next:
                PickNextTarget();
                Phase = ScanPhase.Observe;
                _phaseStartTime = Time.unscaledTime;
                break;
        }
    }

    /// <summary>
    /// Builds render list: focused detection first, optional faint others.
    /// </summary>
    public void FilterForRender(IReadOnlyList<TrackedObject> tracked, List<Detection> output, bool includeFaintOthers = true)
    {
        output.Clear();
        if (tracked == null || tracked.Count == 0)
            return;

        TrackedObject focusTrack = null;
        if (FocusTrackId > 0)
        {
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].id == FocusTrackId)
                {
                    focusTrack = tracked[i];
                    break;
                }
            }
        }

        if (focusTrack == null && FocusObstacle != null)
        {
            for (int i = 0; i < tracked.Count; i++)
            {
                if (tracked[i].id == FocusObstacle.id)
                {
                    focusTrack = tracked[i];
                    break;
                }
            }
        }

        if (focusTrack != null)
        {
            var primary = focusTrack.ToDetection();
            primary.trackId = focusTrack.id;
            output.Add(primary);
        }

        if (!includeFaintOthers || focusTrack == null)
            return;

        for (int i = 0; i < tracked.Count; i++)
        {
            TrackedObject t = tracked[i];
            if (focusTrack != null && t.id == focusTrack.id)
                continue;
            if (!t.isConfirmed)
                continue;

            var faint = t.ToDetection();
            faint.trackId = t.id;
            faint.confidence *= 0.35f;
            output.Add(faint);
        }
    }

    private void TickObserve()
    {
        TrackedObstacle best = SelectBestObstacle();
        if (best == null)
        {
            FocusTrackId = -1;
            FocusObstacle = null;
            return;
        }

        FocusTrackId = best.id;
        FocusObstacle = best;

        if (Time.unscaledTime < _nextSpeakTime)
            return;

        if (Time.unscaledTime - _phaseStartTime < observeMinSeconds && !string.IsNullOrEmpty(_lastSpokenMessage))
            return;

        string msg = BuildObstacleSpeech(best);
        if (string.Equals(_lastSpokenMessage, msg, System.StringComparison.Ordinal))
            return;

        Speak(msg, best.riskLevel >= RiskLevel.High ? 1.5f : 4f);
        _lastSpokenMessage = msg;
        _announcedTrackIds.Add(best.id);
        _nextSpeakTime = Time.unscaledTime + (best.riskLevel >= RiskLevel.High ? 2f : 4f);

        if (Time.unscaledTime - _phaseStartTime >= observeMinSeconds)
        {
            Phase = ScanPhase.Advance;
            _phaseStartTime = Time.unscaledTime;
            CaptureAdvanceOrigin();
            Speak("Move forward.", 1.8f);
        }
    }

    private void TickAdvance()
    {
        if (HasAdvancedEnough())
        {
            Phase = ScanPhase.Next;
            _phaseStartTime = Time.unscaledTime;
            _lastSpokenMessage = null;
            return;
        }

        if (Time.unscaledTime - _phaseStartTime > advanceTimeoutSeconds)
        {
            Phase = ScanPhase.Next;
            _phaseStartTime = Time.unscaledTime;
            _lastSpokenMessage = null;
        }
    }

    private void PickNextTarget()
    {
        TrackedObstacle best = SelectBestObstacle(skipAnnounced: true);
        if (best == null)
        {
            _announcedTrackIds.Clear();
            best = SelectBestObstacle(skipAnnounced: false);
        }

        FocusTrackId = best != null ? best.id : -1;
        FocusObstacle = best;
        _lastSpokenMessage = null;
    }

    private TrackedObstacle SelectBestObstacle(bool skipAnnounced = false)
    {
        if (_risk?.TrackedObstacles == null || _risk.TrackedObstacles.Count == 0)
            return null;

        TrackedObstacle best = null;
        float bestScore = -1f;
        for (int i = 0; i < _risk.TrackedObstacles.Count; i++)
        {
            TrackedObstacle o = _risk.TrackedObstacles[i];
            if (o == null)
                continue;
            if (skipAnnounced && _announcedTrackIds.Contains(o.id))
                continue;

            float score = o.riskScore01;
            if (o.distanceMeters > 0.01f)
                score += Mathf.Clamp01(1f - o.distanceMeters / 8f) * 0.25f;

            if (score > bestScore)
            {
                bestScore = score;
                best = o;
            }
        }

        return best;
    }

    private void CaptureAdvanceOrigin()
    {
        if (_gps != null && _gps.HasFix)
            _advanceStartLocation = new GeoCoordinate(_gps.SmoothedLocation.latitude, _gps.SmoothedLocation.longitude);
        else
            _advanceStartLocation = null;
    }

    private bool HasAdvancedEnough()
    {
        if (_gps != null && _gps.HasFix && _advanceStartLocation != null)
        {
            float moved = _gps.SmoothedLocation.DistanceMetersTo(_advanceStartLocation);
            if (moved >= advanceDistanceMeters)
                return true;
        }

        if (_motion != null && _motion.MotionIntensity01 >= motionIntensityThreshold)
        {
            float elapsed = Time.unscaledTime - _phaseStartTime;
            if (elapsed >= 1.2f)
                return true;
        }

        return false;
    }

    private static string BuildObstacleSpeech(TrackedObstacle o)
    {
        return ObjectLabelHelper.DescribeObject(o.className, o.distanceMeters, o.centerViewport.x) + ".";
    }

    private void Speak(string msg, float interval)
    {
        if (string.IsNullOrWhiteSpace(msg) || _settings == null || !_settings.AudioEnabled)
            return;

        if (_risk != null && _risk.VoiceSuppressed)
        {
            _pendingGuidance = msg;
            _pendingGuidanceInterval = interval;
            return;
        }

        if (_audio == null)
            return;

        _audio.EnsureInitialized();
        _audio.Speak(msg, Mathf.Max(1.2f, interval));
    }
}
