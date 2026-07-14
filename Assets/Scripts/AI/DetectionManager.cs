using System;
using System.Collections.Generic;
using Unity.InferenceEngine;
using UnityEngine;

public sealed class DetectionManager : MonoBehaviour
{
    public event Action<IReadOnlyList<Detection>> DetectionsUpdated;
    public event Action<IReadOnlyList<TrackedObject>> TrackedObjectsUpdated;

    public IReadOnlyList<Detection> LatestDetections => _latestDetections;
    public IReadOnlyList<TrackedObject> LatestTrackedObjects => _latestTrackedObjects;

    [Header("Model")]
    [Tooltip("If left empty, the system tries to find an asset named 'yolov8n' (type ModelAsset).")]
    public ModelAsset yoloModel;

    [Header("Backend")]
    public BackendType backendType = BackendType.GPUCompute;

    [Header("Labels")]
    [Tooltip("Optional custom label list (one entry per class). If empty, COCO-80 labels are used.")]
    public string[] customLabels;

    [Header("Tracking")]
    [Range(0.05f, 0.95f)]
    public float trackIouThreshold = 0.25f;
    [Range(0.02f, 0.5f)]
    public float trackCenterDistanceThreshold = 0.16f;
    [Range(1, 15)]
    public int maxMissedFrames = 5;
    [Range(1, 6)]
    public int minConfirmedHits = 2;

    private readonly List<Detection> _latestDetections = new List<Detection>(64);
    private readonly List<TrackedObject> _latestTrackedObjects = new List<TrackedObject>(64);
    private readonly List<TrackState> _tracks = new List<TrackState>(64);
    private readonly List<Detection> _trackedRenderDetections = new List<Detection>(64);
    private readonly HashSet<int> _matchedTrackIndices = new HashSet<int>();
    private readonly HashSet<int> _matchedDetectionIndices = new HashSet<int>();

    private ARManager _ar;
    private PerformanceManager _perf;
    private SettingsManager _settings;
    private UIManager _ui;

    private YOLODetector _detector;
    private SequentialScanManager _sequentialScan;
    private CameraFrameSyncMonitor _syncMonitor;
    private int _nextTrackId = 1;

    private sealed class TrackState
    {
        public readonly TrackedObject data = new TrackedObject();
        public Rect smoothedRect;
        public Rect rawRect;
        public Vector2 center;
        public Vector2 velocity;
        public float lastUpdateTime;
    }

    public void Wire(ARManager ar, PerformanceManager perf, SettingsManager settings, SequentialScanManager sequentialScan = null)
    {
        _ar = ar;
        _perf = perf;
        _settings = settings;
        _sequentialScan = sequentialScan;
        _ui = UnityEngine.Object.FindAnyObjectByType<UIManager>();
    }

    public void WireSyncMonitor(CameraFrameSyncMonitor sync)
    {
        _syncMonitor = sync;
        if (_detector != null)
            _detector.WireSyncMonitor(sync);
    }

    private void OnEnable()
    {
        EnsureDetector();
    }

    private void OnDisable()
    {
        if (_detector != null)
            _detector.DetectionsAvailable -= OnDetectionsAvailable;
    }

    private void EnsureDetector()
    {
        if (_detector == null)
            _detector = GetComponent<YOLODetector>() ?? gameObject.AddComponent<YOLODetector>();

        _detector.arCameraManager = _ar != null ? _ar.CameraManager : UnityEngine.Object.FindAnyObjectByType<UnityEngine.XR.ARFoundation.ARCameraManager>();
        _detector.modelAsset = ResolveModelAsset();
        _detector.backendType = backendType;
        _detector.confidenceThreshold = ResolveAdaptiveConfidence();
        _detector.inferenceInterval = _settings != null ? _settings.DetectionFrameInterval : _detector.inferenceInterval;
        _detector.boxRenderer = _ui != null ? _ui.BoxRenderer : _detector.boxRenderer;
        _detector.customLabels = customLabels;
        _detector.WireSyncMonitor(_syncMonitor);

        _detector.DetectionsAvailable -= OnDetectionsAvailable;
        _detector.DetectionsAvailable += OnDetectionsAvailable;

        _detector.TryInitialize();
    }

    private void OnDetectionsAvailable(IReadOnlyList<Detection> detections, float inferenceMs)
    {
        _perf?.MarkDetectionMs(inferenceMs);
        if (_detector != null && _settings != null)
            _detector.confidenceThreshold = ResolveAdaptiveConfidence();

        _latestDetections.Clear();
        for (int i = 0; i < detections.Count; i++)
            _latestDetections.Add(detections[i]);

        UpdateTracks(_latestDetections);

        DetectionsUpdated?.Invoke(_latestDetections);
        TrackedObjectsUpdated?.Invoke(_latestTrackedObjects);
    }

    private void UpdateTracks(IReadOnlyList<Detection> detections)
    {
        float now = Time.unscaledTime;
        _matchedTrackIndices.Clear();
        _matchedDetectionIndices.Clear();

        for (int i = 0; i < detections.Count; i++)
        {
            Detection detection = detections[i];
            Rect detRect = ToRect(detection);
            Vector2 detCenter = detRect.center;

            int bestTrack = -1;
            float bestScore = 0f;
            for (int t = 0; t < _tracks.Count; t++)
            {
                if (_matchedTrackIndices.Contains(t))
                    continue;

                TrackState track = _tracks[t];
                if (!IsSameClass(track.data, detection))
                    continue;

                float iou = IoU01(track.smoothedRect, detRect);
                float centerDistance = Vector2.Distance(track.center, detCenter);
                if (iou < trackIouThreshold && centerDistance > trackCenterDistanceThreshold)
                    continue;

                float score = iou + Mathf.Clamp01(1f - centerDistance / Mathf.Max(0.001f, trackCenterDistanceThreshold)) * 0.35f;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestTrack = t;
                }
            }

            if (bestTrack >= 0)
            {
                ApplyDetectionToTrack(_tracks[bestTrack], detection, detRect, now);
                _matchedTrackIndices.Add(bestTrack);
                _matchedDetectionIndices.Add(i);
            }
        }

        for (int i = 0; i < detections.Count; i++)
        {
            if (!_matchedDetectionIndices.Contains(i))
                CreateTrack(detections[i], now);
        }

        for (int i = _tracks.Count - 1; i >= 0; i--)
        {
            if (!_matchedTrackIndices.Contains(i) && _tracks[i].data.lastSeenTime < now)
            {
                _tracks[i].data.missedFrames++;
                _tracks[i].data.consecutiveHits = 0;
            }

            if (_tracks[i].data.missedFrames > maxMissedFrames)
                _tracks.RemoveAt(i);
        }

        PublishTrackedObjects();
    }

    private void CreateTrack(Detection detection, float now)
    {
        Rect rect = ToRect(detection);
        var track = new TrackState
        {
            smoothedRect = rect,
            rawRect = rect,
            center = rect.center,
            velocity = Vector2.zero,
            lastUpdateTime = now
        };

        track.data.id = _nextTrackId++;
        track.data.classId = detection.classId;
        track.data.className = string.IsNullOrWhiteSpace(detection.label) ? "object" : detection.label;
        track.data.bbox = rect;
        track.data.center = rect.center;
        track.data.velocityViewportPerSecond = Vector2.zero;
        track.data.confidence = Mathf.Clamp01(detection.confidence);
        track.data.ageFrames = 1;
        track.data.missedFrames = 0;
        track.data.consecutiveHits = 1;
        track.data.lastSeenTime = now;
        track.data.isConfirmed = minConfirmedHits <= 1;
        track.data.stability01 = 0.2f;
        track.data.directionLabel = "ahead";
        track.data.distanceMeters = 0f;
        track.data.ttcSeconds = 9999f;
        track.data.riskScore01 = 0f;
        track.data.riskLevel = RiskLevel.Safe;

        _tracks.Add(track);
    }

    private void ApplyDetectionToTrack(TrackState track, Detection detection, Rect detRect, float now)
    {
        float dt = Mathf.Max(0.001f, now - track.lastUpdateTime);
        Vector2 detCenter = detRect.center;
        Vector2 measuredVelocity = (detCenter - track.center) / dt;

        track.rawRect = detRect;
        track.smoothedRect = LerpRect(track.smoothedRect, detRect, 0.45f);
        track.velocity = Vector2.Lerp(track.velocity, measuredVelocity, 0.35f);
        track.center = track.smoothedRect.center;
        track.lastUpdateTime = now;

        TrackedObject data = track.data;
        data.classId = detection.classId;
        data.className = string.IsNullOrWhiteSpace(detection.label) ? data.className : detection.label;
        data.bbox = track.smoothedRect;
        data.center = track.center;
        data.velocityViewportPerSecond = track.velocity;
        data.confidence = Mathf.Lerp(data.confidence, Mathf.Clamp01(detection.confidence), 0.35f);
        data.ageFrames++;
        data.missedFrames = 0;
        data.consecutiveHits++;
        data.lastSeenTime = now;
        data.isConfirmed = data.isConfirmed || data.consecutiveHits >= minConfirmedHits || data.ageFrames >= minConfirmedHits + 1;
        float hitStability = Mathf.Clamp01(data.consecutiveHits / 6f);
        float missPenalty = Mathf.Clamp01(data.missedFrames / (float)Mathf.Max(1, maxMissedFrames));
        data.stability01 = Mathf.Clamp01(hitStability * (1f - missPenalty * 0.7f));
        data.directionLabel = data.DirectionFromVelocity;
    }

    private void PublishTrackedObjects()
    {
        _latestTrackedObjects.Clear();
        _trackedRenderDetections.Clear();

        for (int i = 0; i < _tracks.Count; i++)
        {
            TrackedObject data = _tracks[i].data;
            if (!data.isConfirmed && data.missedFrames > 0)
                continue;

            bool duplicate = false;
            for (int j = 0; j < _latestTrackedObjects.Count; j++)
            {
                if (IoU01(data.bbox, _latestTrackedObjects[j].bbox) > 0.55f &&
                    IsSameClass(data, _latestTrackedObjects[j]))
                {
                    duplicate = true;
                    break;
                }
            }
            if (duplicate)
                continue;

            _latestTrackedObjects.Add(data);
            _trackedRenderDetections.Add(data.ToDetection());
        }

        if (_settings != null && !_settings.ShowDetectionBoxes)
        {
            _detector?.boxRenderer?.Clear();
            return;
        }

        if (_sequentialScan != null && _detector?.boxRenderer != null)
        {
            _sequentialScan.FilterForRender(_latestTrackedObjects, _trackedRenderDetections, includeFaintOthers: true);
            int focusCount = _sequentialScan.FocusTrackId > 0 ? 1 : 0;
            if (focusCount == 0 && _trackedRenderDetections.Count > 0)
                focusCount = 1;
            _detector.boxRenderer.RenderFocused(_trackedRenderDetections, focusCount);
        }
        else
        {
            _detector?.boxRenderer?.Render(_trackedRenderDetections);
        }
    }

    /// <summary>Fills distance/TTC/risk on tracks after RiskManager fusion (called by RiskManager).</summary>
    public void EnrichTrackAttributes(IReadOnlyList<TrackedObstacle> obstacles)
    {
        if (obstacles == null)
            return;

        for (int i = 0; i < obstacles.Count; i++)
        {
            TrackedObstacle o = obstacles[i];
            if (o == null || o.id <= 0)
                continue;

            for (int t = 0; t < _tracks.Count; t++)
            {
                if (_tracks[t].data.id != o.id)
                    continue;

                TrackedObject data = _tracks[t].data;
                data.distanceMeters = o.distanceMeters;
                data.closingSpeedMetersPerSecond = o.closingSpeedMetersPerSecond;
                data.ttcSeconds = o.ttcSeconds;
                data.riskScore01 = o.riskScore01;
                data.riskLevel = o.riskLevel;
                data.directionLabel = ObjectLabelHelper.DirectionPhrase(o.centerViewport.x);
                break;
            }
        }
    }

    private static bool IsSameClass(TrackedObject a, TrackedObject b)
    {
        if (a.classId >= 0 || b.classId >= 0)
            return a.classId == b.classId;
        return string.Equals(a.className, b.className, StringComparison.Ordinal);
    }

    private static bool IsSameClass(TrackedObject track, Detection detection)
    {
        if (track.classId >= 0 || detection.classId >= 0)
            return track.classId == detection.classId;

        return string.Equals(track.className, detection.label, StringComparison.Ordinal);
    }

    private static Rect LerpRect(Rect from, Rect to, float t)
    {
        return new Rect(
            Mathf.Lerp(from.xMin, to.xMin, t),
            Mathf.Lerp(from.yMin, to.yMin, t),
            Mathf.Lerp(from.width, to.width, t),
            Mathf.Lerp(from.height, to.height, t)
        );
    }

    private static Rect ToRect(Detection d)
    {
        float x1 = Mathf.Clamp01(Mathf.Min(d.x1, d.x2));
        float y1 = Mathf.Clamp01(Mathf.Min(d.y1, d.y2));
        float x2 = Mathf.Clamp01(Mathf.Max(d.x1, d.x2));
        float y2 = Mathf.Clamp01(Mathf.Max(d.y1, d.y2));
        return Rect.MinMaxRect(x1, y1, x2, y2);
    }

    private static float IoU01(Rect a, Rect b)
    {
        float ix1 = Mathf.Max(a.xMin, b.xMin);
        float iy1 = Mathf.Max(a.yMin, b.yMin);
        float ix2 = Mathf.Min(a.xMax, b.xMax);
        float iy2 = Mathf.Min(a.yMax, b.yMax);
        float iw = Mathf.Max(0f, ix2 - ix1);
        float ih = Mathf.Max(0f, iy2 - iy1);
        float inter = iw * ih;
        float union = a.width * a.height + b.width * b.height - inter;
        return union > 0.000001f ? inter / union : 0f;
    }

    private static ModelAsset FindModelFallback()
    {
#if UNITY_EDITOR
        string[] guids = UnityEditor.AssetDatabase.FindAssets("yolov8n t:ModelAsset");
        if (guids.Length > 0)
        {
            string path = UnityEditor.AssetDatabase.GUIDToAssetPath(guids[0]);
            return UnityEditor.AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
        }
#endif
        return null;
    }

    private ModelAsset ResolveModelAsset()
    {
        if (yoloModel != null)
            return yoloModel;

        var all = UnityEngine.Object.FindObjectsByType<DetectionManager>(FindObjectsInactive.Include);
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null || all[i] == this)
                continue;

            if (all[i].yoloModel != null)
                return all[i].yoloModel;
        }

        return FindModelFallback();
    }

    private float ResolveAdaptiveConfidence()
    {
        float baseThreshold = _settings != null ? _settings.DetectionConfidenceThreshold : 0.1f;
        float fps = _perf != null ? _perf.SmoothedFps : 30f;
        return SensorFusion.AdaptiveConfidenceThreshold(baseThreshold, fps, 30f);
    }
}
