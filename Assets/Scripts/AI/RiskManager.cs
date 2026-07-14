using System.Collections;
using System.Collections.Generic;
using UnityEngine;

public sealed class RiskManager : MonoBehaviour
{
    public sealed class ObstacleInfo
    {
        public Detection detection;
        public TrackedObstacle trackedObstacle;
        public Vector2 centerViewport;
        public float distanceMeters;
        public float ttcSeconds;
        public float confidence;
        public float uncertainty01;
        public RiskLevel riskLevel;
        public float riskScore01;
    }

    public IReadOnlyList<ObstacleInfo> Obstacles => _obstacles;
    public IReadOnlyList<TrackedObstacle> TrackedObstacles => _trackedObstacles;
    public RiskLevel CurrentRiskLevel { get; private set; } = RiskLevel.Safe;
    public float CurrentTtcSeconds { get; private set; } = 9999f;
    public float CurrentUncertainty01 { get; private set; } = 1f;
    public float CurrentRiskScore01 { get; private set; } = 0f;
    public NavigationDecision CurrentDecision => _currentDecision;
    public bool VoiceSuppressed { get; set; }

    private DetectionManager _det;
    private DepthManager _depth;
    private MotionManager _motion;
    private HybridObstaclePerception _hybrid;
    private AudioGuidanceManager _audio;
    private UIManager _ui;
    private LoggingManager _log;
    private PerformanceManager _perf;
    private SettingsManager _settings;
    private SequentialScanManager _sequentialScan;
    private SceneGraph _sceneGraph;
    private SafeCorridorPlanner _corridorPlanner;

    private readonly List<ObstacleInfo> _obstacles = new List<ObstacleInfo>(32);
    private readonly List<TrackedObstacle> _trackedObstacles = new List<TrackedObstacle>(32);
    private readonly List<DepthState> _depthStates = new List<DepthState>(64);
    private readonly NavigationDecision _currentDecision = new NavigationDecision();

    private float _smoothedUncertainty = 1f;
    private float _smoothedRisk = 0f;
    private float _nextVoiceTime;
    private float _nextHapticTime;
    private RiskLevel _lastSpokenLevel = RiskLevel.Safe;
    private string _lastGuidanceMessage;
    private Coroutine _hapticRoutine;

    private sealed class DepthState
    {
        public int id;
        public float lastDistanceMeters;
        public float lastTime;
        public float closingSpeedMetersPerSecond;
        public float lastSeenTime;
    }

    public void Wire(
        DetectionManager det,
        DepthManager depth,
        MotionManager motion,
        AudioGuidanceManager audio,
        UIManager ui,
        LoggingManager log,
        PerformanceManager perf,
        SettingsManager settings,
        HybridObstaclePerception hybrid = null,
        SequentialScanManager sequentialScan = null,
        SceneGraph sceneGraph = null)
    {
        UnsubscribeFromDetections();
        UnsubscribeFromHybrid();
        _det = det;
        _depth = depth;
        _motion = motion;
        _hybrid = hybrid;
        _audio = audio;
        _ui = ui;
        _log = log;
        _perf = perf;
        _settings = settings;
        _sequentialScan = sequentialScan;
        _sceneGraph = sceneGraph;
        _corridorPlanner = new SafeCorridorPlanner(_depth, _motion);
        SubscribeToDetections();
        SubscribeToHybrid();
    }

    public void SetCorridorPersonalization(PersonalizationManager personalization) =>
        _corridorPlanner?.SetPersonalization(personalization);

    public void ApplyEngineDecision(NavigationDecision decision)
    {
        if (decision == null)
            return;

        _currentDecision.action = decision.action;
        _currentDecision.safeCorridor = decision.safeCorridor;
        _currentDecision.riskLevel = decision.riskLevel;
        _currentDecision.leftScore01 = decision.leftScore01;
        _currentDecision.centerScore01 = decision.centerScore01;
        _currentDecision.rightScore01 = decision.rightScore01;
        _currentDecision.riskScore01 = decision.riskScore01;
        _currentDecision.nearestDistanceMeters = decision.nearestDistanceMeters;
        _currentDecision.ttcSeconds = decision.ttcSeconds;
        _currentDecision.reason = decision.reason;
    }

    private void OnEnable()
    {
        SubscribeToDetections();
    }

    private void OnDisable()
    {
        UnsubscribeFromDetections();
        UnsubscribeFromHybrid();
    }

    private void SubscribeToHybrid()
    {
        if (_hybrid != null)
            _hybrid.ObstaclesUpdated -= OnHybridObstacles;

        if (isActiveAndEnabled && _hybrid != null)
            _hybrid.ObstaclesUpdated += OnHybridObstacles;
    }

    private void UnsubscribeFromHybrid()
    {
        if (_hybrid != null)
            _hybrid.ObstaclesUpdated -= OnHybridObstacles;
    }

    private readonly List<HybridObstacle> _hybridObstacles = new List<HybridObstacle>(16);

    private void OnHybridObstacles(IReadOnlyList<HybridObstacle> obstacles)
    {
        _hybridObstacles.Clear();
        if (obstacles != null)
        {
            for (int i = 0; i < obstacles.Count; i++)
                _hybridObstacles.Add(obstacles[i]);
        }
        if (_latestTrackedForHybrid != null)
            RebuildFromAllSources(_latestTrackedForHybrid);
    }

    private IReadOnlyList<TrackedObject> _latestTrackedForHybrid;

    private void SubscribeToDetections()
    {
        if (_det != null)
            _det.TrackedObjectsUpdated -= OnTrackedObjects;

        if (isActiveAndEnabled && _det != null)
            _det.TrackedObjectsUpdated += OnTrackedObjects;
    }

    private void UnsubscribeFromDetections()
    {
        if (_det != null)
            _det.TrackedObjectsUpdated -= OnTrackedObjects;
    }

    private void Update()
    {
        if (_ui != null)
            _ui.SetRisk(CurrentRiskLevel, CurrentTtcSeconds, CurrentUncertainty01, _obstacles.Count);

        if (_log != null && _perf != null)
            _log.LogFrame(Time.unscaledTime, _perf.SmoothedFps, _perf.LastDetectionMs, _perf.LastDepthMs, _perf.LastMotionMs, CurrentRiskLevel, CurrentRiskScore01, CurrentTtcSeconds, CurrentUncertainty01, _obstacles.Count, _trackedObstacles.Count, _currentDecision);

        CullOldDepthStates();
        MaybeHaptic();
    }

    private void OnTrackedObjects(IReadOnlyList<TrackedObject> trackedObjects)
    {
        _latestTrackedForHybrid = trackedObjects;
        RebuildFromAllSources(trackedObjects);
    }

    private void RebuildFromAllSources(IReadOnlyList<TrackedObject> trackedObjects)
    {
        _obstacles.Clear();
        _trackedObstacles.Clear();

        float bestScore = 0f;
        float bestTtc = 9999f;
        float bestUnc = 1f;
        RiskLevel bestLevel = RiskLevel.Safe;

        float now = Time.unscaledTime;
        int count = trackedObjects != null ? trackedObjects.Count : 0;
        for (int i = 0; i < count; i++)
        {
            TrackedObject tracked = trackedObjects[i];
            if (tracked == null || !IsTargetLabel(tracked.className))
                continue;

            float area = Mathf.Max(0f, tracked.bbox.width * tracked.bbox.height);
            if (area < 0.002f)
                continue;

            ProcessTrackedObject(tracked, now, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
        }

        for (int i = 0; i < _hybridObstacles.Count; i++)
            ProcessHybridObstacle(_hybridObstacles[i], now, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);

        if (_depth != null)
        {
            TryAddDepthOnlyObstacle(new Vector2(0.50f, 0.55f), 4.5f, 0.14f, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
            TryAddDepthOnlyObstacle(new Vector2(0.32f, 0.55f), 4.5f, 0.14f, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
            TryAddDepthOnlyObstacle(new Vector2(0.68f, 0.55f), 4.5f, 0.14f, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
        }

        float targetUnc = _obstacles.Count > 0 ? bestUnc : 1f;
        _smoothedUncertainty = Mathf.Lerp(_smoothedUncertainty, targetUnc, 0.25f);
        _smoothedRisk = Mathf.Lerp(_smoothedRisk, bestScore, 0.30f);

        CurrentRiskScore01 = _smoothedRisk;
        CurrentRiskLevel = bestLevel;
        CurrentTtcSeconds = bestTtc;
        CurrentUncertainty01 = _smoothedUncertainty;

        BuildNavigationDecision();
        _sceneGraph?.Rebuild();
        _det?.EnrichTrackAttributes(_trackedObstacles);
        MaybeSpeakGuidance();
    }

    private void ProcessTrackedObject(TrackedObject tracked, float now, ref float bestScore, ref float bestTtc, ref float bestUnc, ref RiskLevel bestLevel)
    {
        Vector2 center = tracked.center;
        float area = Mathf.Max(0f, tracked.bbox.width * tracked.bbox.height);
        float depthMeters = 0f;
        float depthUnc = 1f;
        float depthConf = 0f;
        bool hasDepth = _depth != null && _depth.TryEstimateDistanceMeters(tracked.bbox, out depthMeters, out depthUnc, out depthConf);

        if (!hasDepth)
        {
            float size01 = Mathf.Clamp01((area - 0.018f) / 0.20f);
            depthMeters = Mathf.Lerp(6.0f, 0.8f, size01);
            depthUnc = Mathf.Lerp(0.65f, 0.25f, size01);
            depthConf = 0.15f;
        }

        float conf = Mathf.Clamp01(tracked.confidence);
        float closingSpeed = EstimateClosingSpeed(tracked, depthMeters, hasDepth, now);
        float ttc = closingSpeed > 0.05f ? depthMeters / closingSpeed : 9999f;
        RiskLevel level = ClassifyRisk(ttc);
        float unc = CombineUncertainty(conf, depthUnc, _motion != null ? _motion.MotionIntensity01 : 0f);
        float score = RiskScore01(level, ttc, depthMeters, conf, unc);

        var obstacle = new TrackedObstacle
        {
            id = tracked.id,
            className = tracked.className,
            bbox = tracked.bbox,
            centerViewport = center,
            velocityViewportPerSecond = tracked.velocityViewportPerSecond,
            distanceMeters = depthMeters,
            depthConfidence01 = depthConf,
            detectionConfidence01 = conf,
            closingSpeedMetersPerSecond = closingSpeed,
            ttcSeconds = ttc,
            uncertainty01 = unc,
            riskLevel = level,
            riskScore01 = score,
            ageFrames = tracked.ageFrames,
            missedFrames = tracked.missedFrames
        };

        AddObstaclePair(tracked.ToDetection(), obstacle, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
    }

    private int _nextHybridId = -100;

    private void ProcessHybridObstacle(HybridObstacle hybrid, float now, ref float bestScore, ref float bestTtc, ref float bestUnc, ref RiskLevel bestLevel)
    {
        if (hybrid == null || hybrid.distanceMeters <= 0.05f)
            return;

        for (int i = 0; i < _obstacles.Count; i++)
        {
            if (Vector2.Distance(_obstacles[i].centerViewport, hybrid.centerViewport) < 0.12f)
                return;
        }

        float conf = Mathf.Clamp01(hybrid.confidence01);
        float closingSpeed = hybrid.label == "wall" ? 0.45f : 0.55f;
        float ttc = hybrid.distanceMeters / closingSpeed;
        RiskLevel level = ClassifyRisk(ttc);
        float unc = CombineUncertainty(conf, 1f - conf, _motion != null ? _motion.MotionIntensity01 : 0f);
        float score = RiskScore01(level, ttc, hybrid.distanceMeters, conf, unc) * 1.05f;

        var det = new Detection(
            hybrid.bbox.xMin, hybrid.bbox.yMin, hybrid.bbox.xMax, hybrid.bbox.yMax,
            conf, -1, hybrid.label);

        var obstacle = new TrackedObstacle
        {
            id = _nextHybridId--,
            className = hybrid.label,
            bbox = hybrid.bbox,
            centerViewport = hybrid.centerViewport,
            velocityViewportPerSecond = Vector2.zero,
            distanceMeters = hybrid.distanceMeters,
            depthConfidence01 = conf,
            detectionConfidence01 = conf * 0.7f,
            closingSpeedMetersPerSecond = closingSpeed,
            ttcSeconds = ttc,
            uncertainty01 = unc,
            riskLevel = level,
            riskScore01 = Mathf.Clamp01(score),
            ageFrames = 1,
            missedFrames = 0
        };

        AddObstaclePair(det, obstacle, ref bestScore, ref bestTtc, ref bestUnc, ref bestLevel);
    }

    private void AddObstaclePair(Detection det, TrackedObstacle obstacle, ref float bestScore, ref float bestTtc, ref float bestUnc, ref RiskLevel bestLevel)
    {
        _trackedObstacles.Add(obstacle);
        _obstacles.Add(new ObstacleInfo
        {
            detection = det,
            trackedObstacle = obstacle,
            centerViewport = obstacle.centerViewport,
            distanceMeters = obstacle.distanceMeters,
            ttcSeconds = obstacle.ttcSeconds,
            confidence = obstacle.detectionConfidence01,
            uncertainty01 = obstacle.uncertainty01,
            riskLevel = obstacle.riskLevel,
            riskScore01 = obstacle.riskScore01
        });

        if (obstacle.riskScore01 > bestScore)
        {
            bestScore = obstacle.riskScore01;
            bestTtc = obstacle.ttcSeconds;
            bestUnc = obstacle.uncertainty01;
            bestLevel = obstacle.riskLevel;
        }
    }

    private void TryAddDepthOnlyObstacle(Vector2 center, float maxMeters, float minCenterDist, ref float bestScore, ref float bestTtc, ref float bestUnc, ref RiskLevel bestLevel)
    {
        float meters;
        float depthUnc;
        if (!_depth.TryGetDistanceMeters(center, out meters, out depthUnc))
            return;

        if (meters <= 0.01f || meters > maxMeters)
            return;

        for (int i = 0; i < _obstacles.Count; i++)
        {
            if (Vector2.Distance(_obstacles[i].centerViewport, center) < minCenterDist)
                return;
        }

        float ttc = meters / 0.65f;
        RiskLevel level = ClassifyRisk(ttc);
        float conf = 0.75f;
        float unc = CombineUncertainty(conf, depthUnc, _motion != null ? _motion.MotionIntensity01 : 0f);
        float score = RiskScore01(level, ttc, meters, conf, unc);

        float boxSize = Mathf.Clamp(0.10f / Mathf.Max(0.5f, meters), 0.03f, 0.12f);
        var det = new Detection(
            Mathf.Clamp01(center.x - boxSize),
            Mathf.Clamp01(center.y - boxSize),
            Mathf.Clamp01(center.x + boxSize),
            Mathf.Clamp01(center.y + boxSize),
            conf,
            -1,
            "obstacle"
        );

        var obstacle = new TrackedObstacle
        {
            id = center.x < 0.40f ? -2 : (center.x > 0.60f ? -3 : -1),
            className = "obstacle",
            bbox = ToRect(det),
            centerViewport = center,
            velocityViewportPerSecond = Vector2.zero,
            distanceMeters = meters,
            depthConfidence01 = Mathf.Clamp01(1f - depthUnc),
            detectionConfidence01 = conf,
            closingSpeedMetersPerSecond = 0.65f,
            ttcSeconds = ttc,
            uncertainty01 = unc,
            riskLevel = level,
            riskScore01 = score,
            ageFrames = 1,
            missedFrames = 0
        };

        _trackedObstacles.Add(obstacle);
        _obstacles.Add(new ObstacleInfo
        {
            detection = det,
            trackedObstacle = obstacle,
            centerViewport = center,
            distanceMeters = meters,
            ttcSeconds = ttc,
            confidence = conf,
            uncertainty01 = unc,
            riskLevel = level,
            riskScore01 = score
        });

        if (score > bestScore)
        {
            bestScore = score;
            bestTtc = ttc;
            bestUnc = unc;
            bestLevel = level;
        }
    }

    private void MaybeSpeakGuidance()
    {
        if (VoiceSuppressed || _sequentialScan != null)
            return;

        if (_audio == null || _settings == null || !_settings.AudioEnabled)
            return;

        _audio.EnsureInitialized();

        if (Time.unscaledTime < _nextVoiceTime)
            return;

        if (_trackedObstacles.Count == 0)
        {
            if (_lastSpokenLevel != RiskLevel.Safe)
            {
                _audio.Speak("Path is clear.", 2.0f);
                _lastSpokenLevel = RiskLevel.Safe;
                _nextVoiceTime = Time.unscaledTime + 2.2f;
            }
            return;
        }

        TrackedObstacle best = null;
        float bestScore = -1f;
        for (int i = 0; i < _trackedObstacles.Count; i++)
        {
            if (_trackedObstacles[i].riskScore01 > bestScore)
            {
                bestScore = _trackedObstacles[i].riskScore01;
                best = _trackedObstacles[i];
            }
        }
        if (best == null)
            return;

        if (best.uncertainty01 > 0.82f && best.riskLevel != RiskLevel.High && best.riskLevel != RiskLevel.Critical)
        {
            _nextVoiceTime = Time.unscaledTime + 0.8f;
            return;
        }

        string label = ObjectLabelHelper.DescribeObject(best.className, best.distanceMeters, best.centerViewport.x);
        string uncertainty = best.depthConfidence01 < 0.25f ? " estimate" : string.Empty;
        string instruction = _currentDecision.action == NavigationAction.MoveForward ? string.Empty : $" {_currentDecision.ActionLabel.ToLowerInvariant()}.";
        string baseMsg = $"{label}{uncertainty}.{instruction}";
        string msg = best.riskLevel switch
        {
            RiskLevel.Critical => $"Emergency stop. {baseMsg}",
            RiskLevel.High => $"Stop. {baseMsg}",
            RiskLevel.Medium => $"Caution. {baseMsg}",
            _ => $"{baseMsg}"
        };

        if (string.Equals(_lastGuidanceMessage, msg, System.StringComparison.Ordinal) && Time.unscaledTime < _nextVoiceTime + 2.5f)
            return;

        float interval = best.riskLevel >= RiskLevel.High ? 1.5f : 4f;

        if (_lastSpokenLevel != best.riskLevel || best.riskLevel >= RiskLevel.High || !string.Equals(_lastGuidanceMessage, msg, System.StringComparison.Ordinal))
        {
            _audio.Speak(msg, interval);
            _lastSpokenLevel = best.riskLevel;
            _lastGuidanceMessage = msg;
            _nextVoiceTime = Time.unscaledTime + interval;
        }
        else
        {
            _nextVoiceTime = Time.unscaledTime + 0.8f;
        }
    }

    private void MaybeHaptic()
    {
#if UNITY_ANDROID || UNITY_IOS
        if (_settings == null || !_settings.HapticsEnabled)
            return;

        if (Time.unscaledTime < _nextHapticTime)
            return;

        if (_hapticRoutine != null)
            return;

        if (CurrentRiskLevel == RiskLevel.Critical || CurrentRiskLevel == RiskLevel.High)
        {
            _hapticRoutine = StartCoroutine(HapticPulse(CurrentRiskLevel == RiskLevel.Critical ? 3 : 2, 0.12f, 0.95f));
            _nextHapticTime = Time.unscaledTime + 1.0f;
        }
        else if (CurrentRiskLevel == RiskLevel.Medium)
        {
            _hapticRoutine = StartCoroutine(HapticPulse(1, 0.0f, 0.0f));
            _nextHapticTime = Time.unscaledTime + 1.6f;
        }
#endif
    }

    private IEnumerator HapticPulse(int pulses, float gapSeconds, float endDelaySeconds)
    {
#if UNITY_ANDROID || UNITY_IOS
        pulses = Mathf.Clamp(pulses, 1, 4);
        for (int i = 0; i < pulses; i++)
        {
            Handheld.Vibrate();
            if (i < pulses - 1 && gapSeconds > 0f)
                yield return new WaitForSecondsRealtime(gapSeconds);
        }

        if (endDelaySeconds > 0f)
            yield return new WaitForSecondsRealtime(endDelaySeconds);
#endif
        _hapticRoutine = null;
    }

    private float EstimateClosingSpeed(TrackedObject tracked, float distanceMeters, bool hasDepth, float now)
    {
        DepthState state = GetOrCreateDepthState(tracked.id, distanceMeters, now);
        float measuredClosing = 0f;
        float dt = Mathf.Max(0.001f, now - state.lastTime);
        if (state.lastTime > 0f && hasDepth)
        {
            measuredClosing = (state.lastDistanceMeters - distanceMeters) / dt;
            if (measuredClosing < 0f)
                measuredClosing = 0f;
        }

        float assumedWalkingClosing = tracked.center.x > 0.35f && tracked.center.x < 0.65f ? 0.65f : 0.25f;
        float targetClosing = hasDepth ? Mathf.Max(measuredClosing, assumedWalkingClosing) : assumedWalkingClosing;
        state.closingSpeedMetersPerSecond = Mathf.Lerp(state.closingSpeedMetersPerSecond, targetClosing, 0.35f);
        state.lastDistanceMeters = distanceMeters;
        state.lastTime = now;
        state.lastSeenTime = now;
        return state.closingSpeedMetersPerSecond;
    }

    private DepthState GetOrCreateDepthState(int id, float distanceMeters, float now)
    {
        for (int i = 0; i < _depthStates.Count; i++)
        {
            if (_depthStates[i].id == id)
                return _depthStates[i];
        }

        var state = new DepthState
        {
            id = id,
            lastDistanceMeters = distanceMeters,
            lastTime = 0f,
            closingSpeedMetersPerSecond = 0f,
            lastSeenTime = now
        };
        _depthStates.Add(state);
        return state;
    }

    private void CullOldDepthStates()
    {
        float now = Time.unscaledTime;
        for (int i = _depthStates.Count - 1; i >= 0; i--)
        {
            if (now - _depthStates[i].lastSeenTime > 2.5f)
                _depthStates.RemoveAt(i);
        }
    }

    private bool IsTargetLabel(string label)
    {
        return !string.IsNullOrEmpty(label);
    }

    private RiskLevel ClassifyRisk(float ttcSeconds)
    {
        if (_settings == null)
        {
            if (ttcSeconds < 1f) return RiskLevel.Critical;
            if (ttcSeconds < 2f) return RiskLevel.High;
            if (ttcSeconds < 5f) return RiskLevel.Medium;
            if (ttcSeconds < 8f) return RiskLevel.Low;
            return RiskLevel.Safe;
        }

        if (ttcSeconds < 1f) return RiskLevel.Critical;
        if (ttcSeconds < _settings.RiskTtcHighSeconds) return RiskLevel.High;
        if (ttcSeconds < _settings.RiskTtcMediumSeconds) return RiskLevel.Medium;
        if (ttcSeconds < _settings.RiskTtcMediumSeconds + 3f) return RiskLevel.Low;
        return RiskLevel.Safe;
    }

    private static float CombineUncertainty(float detConf01, float depthUnc01, float motion01)
    {
        float uDet = 1f - Mathf.Clamp01(detConf01);
        float uDepth = Mathf.Clamp01(depthUnc01);
        float uMotion = Mathf.Clamp01(motion01);

        float combined = 0.55f * uDet + 0.35f * uDepth + 0.10f * uMotion;
        return Mathf.Clamp01(combined);
    }

    private static float RiskScore01(RiskLevel level, float ttcSeconds, float distanceMeters, float detConf01, float uncertainty01)
    {
        float baseScore = level switch
        {
            RiskLevel.Critical => 1f,
            RiskLevel.High => 0.9f,
            RiskLevel.Medium => 0.6f,
            RiskLevel.Low => 0.3f,
            _ => 0.15f
        };

        float ttcFactor = ttcSeconds > 999f ? 0.15f : Mathf.Clamp01(1f - (ttcSeconds / 6f));
        float distanceFactor = distanceMeters > 0.01f ? Mathf.Clamp01(1f - (distanceMeters / 5.5f)) : 0f;
        float confFactor = Mathf.Clamp01(detConf01);
        float uncPenalty = Mathf.Lerp(1f, 0.55f, Mathf.Clamp01(uncertainty01));

        return Mathf.Clamp01(baseScore * (0.45f + 0.35f * ttcFactor + 0.20f * distanceFactor) * (0.55f + 0.45f * confFactor) * uncPenalty);
    }

    private void BuildNavigationDecision()
    {
        float nearest = 9999f;
        float bestTtc = 9999f;
        for (int i = 0; i < _trackedObstacles.Count; i++)
        {
            if (_trackedObstacles[i].distanceMeters > 0.01f && _trackedObstacles[i].distanceMeters < nearest)
                nearest = _trackedObstacles[i].distanceMeters;
            if (_trackedObstacles[i].ttcSeconds < bestTtc)
                bestTtc = _trackedObstacles[i].ttcSeconds;
        }

        CorridorPlan plan = _corridorPlanner != null
            ? _corridorPlanner.Plan(_sceneGraph != null ? _sceneGraph.Nodes : null, _trackedObstacles, -1f, -1f)
            : new CorridorPlan();

        float left = plan.leftScore01;
        float center = plan.centerScore01;
        float right = plan.rightScore01;
        CorridorZone safest = plan.safestCorridor;

        NavigationAction action = NavigationAction.MoveForward;
        float sideMargin = 0.06f;
        if (CurrentRiskLevel >= RiskLevel.High || (center >= 0.72f && Mathf.Min(left, right) >= 0.50f && nearest < 1.4f))
            action = NavigationAction.Stop;
        else if (safest == CorridorZone.Left && left + sideMargin < center)
            action = NavigationAction.GoLeft;
        else if (safest == CorridorZone.Right && right + sideMargin < center)
            action = NavigationAction.GoRight;
        else if (CurrentRiskLevel >= RiskLevel.Medium || center >= 0.38f || nearest < 2.2f)
            action = NavigationAction.SlowDown;

        _currentDecision.action = action;
        _currentDecision.safeCorridor = safest;
        _currentDecision.riskLevel = CurrentRiskLevel;
        _currentDecision.leftScore01 = left;
        _currentDecision.centerScore01 = center;
        _currentDecision.rightScore01 = right;
        _currentDecision.riskScore01 = CurrentRiskScore01;
        _currentDecision.nearestDistanceMeters = nearest;
        _currentDecision.ttcSeconds = bestTtc;
        _currentDecision.reason = BuildDecisionReason(action, safest, nearest, bestTtc);
    }

    private float ScoreZone(CorridorZone zone)
    {
        float xMin = zone == CorridorZone.Left ? 0f : (zone == CorridorZone.Center ? 0.35f : 0.65f);
        float xMax = zone == CorridorZone.Left ? 0.35f : (zone == CorridorZone.Center ? 0.65f : 1f);
        Vector2 depthPoint = new Vector2((xMin + xMax) * 0.5f, 0.58f);

        int count = 0;
        float sumDist = 0f;
        float sumRisk = 0f;
        float sumTtc = 0f;

        for (int i = 0; i < _trackedObstacles.Count; i++)
        {
            TrackedObstacle o = _trackedObstacles[i];
            if (o.centerViewport.x < xMin || o.centerViewport.x > xMax)
                continue;

            count++;
            sumDist += o.distanceMeters;
            sumRisk += o.riskScore01;
            sumTtc += o.ttcSeconds > 9000f ? 10f : o.ttcSeconds;
        }

        float avgDist = count > 0 ? sumDist / count : 6f;
        float avgRisk = count > 0 ? sumRisk / count : 0f;
        float avgTtc = count > 0 ? sumTtc / count : 10f;

        float freeSpace = 1f;
        if (_depth != null && _depth.TryGetDistanceMeters(depthPoint, out float depthMeters, out float depthUnc))
            freeSpace = Mathf.Clamp01(depthMeters / 5f) * (1f - Mathf.Clamp01(depthUnc));

        float score = SensorFusion.ScoreCorridorZone(count, avgDist, avgRisk, avgTtc, freeSpace);

        if (_depth != null)
        {
            float depthOnly = 0f;
            AddDepthCorridorScore(depthPoint, ref depthOnly);
            score = SensorFusion.CorridorFusionScore(score, depthOnly, 0.75f);
        }

        return Mathf.Clamp01(score);
    }

    private void AddDepthCorridorScore(Vector2 point, ref float score)
    {
        float meters;
        float uncertainty;
        if (_depth == null || !_depth.TryGetDistanceMeters(point, out meters, out uncertainty))
            return;

        if (meters <= 0.01f || meters > 5f)
            return;

        float depthScore = Mathf.Clamp01((1f - meters / 5f) * (1f - Mathf.Clamp01(uncertainty)));
        float motion01 = _motion != null ? _motion.MotionIntensity01 : 0f;
        float fused = SensorFusion.FusedConfidence01(0.7f, 1f - uncertainty, motion01);
        score = SensorFusion.CorridorFusionScore(score, depthScore, fused);
    }

    private static string BuildDecisionReason(NavigationAction action, CorridorZone corridor, float nearest, float ttc)
    {
        string distance = nearest < 999f ? $"{nearest:0.0}m" : "clear";
        string time = ttc < 999f ? $"{ttc:0.0}s" : "stable";
        return $"{action} via {corridor}: nearest {distance}, TTC {time}";
    }

    private static Rect ToRect(Detection d)
    {
        float x1 = Mathf.Clamp01(d.x1);
        float y1 = Mathf.Clamp01(d.y1);
        float x2 = Mathf.Clamp01(d.x2);
        float y2 = Mathf.Clamp01(d.y2);
        float w = Mathf.Max(0.0001f, x2 - x1);
        float h = Mathf.Max(0.0001f, y2 - y1);
        return new Rect(x1, y1, w, h);
    }

    private static float IoU01(Rect a, Rect b)
    {
        float ax2 = a.xMin + a.width;
        float ay2 = a.yMin + a.height;
        float bx2 = b.xMin + b.width;
        float by2 = b.yMin + b.height;

        float ix1 = Mathf.Max(a.xMin, b.xMin);
        float iy1 = Mathf.Max(a.yMin, b.yMin);
        float ix2 = Mathf.Min(ax2, bx2);
        float iy2 = Mathf.Min(ay2, by2);

        float iw = Mathf.Max(0f, ix2 - ix1);
        float ih = Mathf.Max(0f, iy2 - iy1);
        float inter = iw * ih;
        float union = (a.width * a.height) + (b.width * b.height) - inter;
        if (union <= 0.000001f)
            return 0f;
        return inter / union;
    }
}
