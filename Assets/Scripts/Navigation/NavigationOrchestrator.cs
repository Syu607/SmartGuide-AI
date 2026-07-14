using System;
using System.Collections;
using UnityEngine;

/// <summary>
/// Central coordinator: global GPS/route layer + local obstacle/TTC/corridor layer.
/// Priority: STOP/Critical > steering > route turn instructions.
/// Local layer always overrides global on immediate danger (TTC &lt; 2s).
/// </summary>
public sealed class NavigationOrchestrator : MonoBehaviour
{
    public event Action<string> GuidanceSpoken;
    public event Action<string> RouteFailed;
    public NavigationState State { get; private set; } = new NavigationState();

    public bool IsPaused { get; private set; }
    public string LastGuidanceMessage { get; private set; }
    public VoiceLanguage ActiveVoiceLanguage { get; private set; } = VoiceLanguage.English;

    private GpsLocationProvider _gps;
    private OpenRouteServiceClient _ors;
    private DestinationSearchService _search;
    private RiskManager _risk;
    private AudioGuidanceManager _audio;
    private UIManager _ui;
    private LoggingManager _log;
    private SettingsManager _settings;
    private MapPlaceholderService _mapPlaceholder;
    private SequentialScanManager _sequentialScan;
    private NavigationDecisionEngine _decisionEngine;
    private GuidanceDialogueManager _dialogue;
    private PersonalizationManager _personalization;
    private MotionManager _motion;
    private readonly GuidancePriorityQueue _guidanceQueue = new GuidancePriorityQueue();

    private float _nextRouteCheckTime;
    private float _nextGuidanceTime;
    private float _rerouteCooldown;
    private int _instructionIndex;
    private VoiceIntentType _voiceSteer = VoiceIntentType.None;
    private bool _pathWasBlocked;
    private string _pendingVoiceQuery;
    private bool _wired;
    private bool _distanceWarningSpoken;
    private bool _routeFailureHandled;
    private string _lastRouteFailureMessage;
    private float _lastObstacleEnqueueTime;
    private string _lastObstacleMessage;
    private Coroutine _gpsWaitRoutine;
    private string _pendingSearchQuery;
    private bool _pendingSearchAnnounce;

    private const float RerouteDeviationMeters = 20f;
    private const float ArrivalMeters = 12f;
    private const float CriticalTtcSeconds = 1.0f;
    private const float HighTtcSeconds = 2.0f;
    private const float MaxDestinationMeters = 500_000f;
    private const float GpsAccuracyWaitMeters = 100f;
    private const float GpsAccuracyTimeoutSeconds = 15f;

    public void Wire(
        GpsLocationProvider gps,
        OpenRouteServiceClient ors,
        DestinationSearchService search,
        RiskManager risk,
        AudioGuidanceManager audio,
        UIManager ui,
        LoggingManager log,
        SettingsManager settings,
        MapPlaceholderService mapPlaceholder,
        SequentialScanManager sequentialScan = null,
        NavigationDecisionEngine decisionEngine = null,
        GuidanceDialogueManager dialogue = null,
        PersonalizationManager personalization = null,
        MotionManager motion = null)
    {
        Unwire();

        _gps = gps;
        _ors = ors;
        _search = search;
        _risk = risk;
        _audio = audio;
        _ui = ui;
        _log = log;
        _settings = settings;
        _mapPlaceholder = mapPlaceholder;
        _sequentialScan = sequentialScan;
        _decisionEngine = decisionEngine;
        _dialogue = dialogue;
        _personalization = personalization;
        _motion = motion;

        if (_risk != null)
            _risk.VoiceSuppressed = State != null && State.HasActiveRoute;

        if (_gps != null)
            _gps.LocationUpdated += OnLocationUpdated;

        if (_ors != null)
        {
            _ors.RouteReceived += OnRouteReceived;
            _ors.RouteFailed += OnRouteFailed;
        }

        if (_search != null)
            _search.DestinationSelected += OnDestinationSelected;

        _wired = true;
    }

    private void Unwire()
    {
        if (!_wired)
            return;

        if (_gps != null)
            _gps.LocationUpdated -= OnLocationUpdated;
        if (_ors != null)
        {
            _ors.RouteReceived -= OnRouteReceived;
            _ors.RouteFailed -= OnRouteFailed;
        }
        if (_search != null)
            _search.DestinationSelected -= OnDestinationSelected;
        if (_risk != null)
            _risk.VoiceSuppressed = false;

        _wired = false;
    }

    private void OnDestroy() => Unwire();

    private void Update()
    {
        RefreshHudAndMap();

        if (IsPaused)
            return;

        UpdateRouteProgress();
        EvaluateLocalDecision();
        EnqueueFusedGuidance();
        FlushGuidanceQueue();
    }

    private void EvaluateLocalDecision()
    {
        if (_decisionEngine == null || _risk == null)
            return;

        float accuracy = State.locationAccuracyMeters;
        EngineDecision engine = _decisionEngine.Evaluate(State, _voiceSteer, accuracy);
        _risk.ApplyEngineDecision(NavigationDecisionEngine.ToLegacyDecision(engine));

        int obstacleCount = _risk.Obstacles?.Count ?? 0;
        float motion01 = _motion != null ? _motion.MotionIntensity01 : 0f;
        _dialogue?.UpdateContext(accuracy, obstacleCount, motion01);
    }

    private void RefreshHudAndMap()
    {
        if (_risk != null)
            _risk.VoiceSuppressed = State.HasActiveRoute;

        _mapPlaceholder?.UpdateDisplay(State);
        _ui?.UpdateNavigationHud(State);
        if (State.status != RouteStatus.Error)
            _ui?.SetNavigationStatus(BuildHudStatus());
    }

    public void SetPaused(bool paused) => IsPaused = paused;

    public void RepeatLastGuidance()
    {
        if (!string.IsNullOrEmpty(LastGuidanceMessage))
            Speak(LastGuidanceMessage, 0.5f, GuidancePriorityQueue.Priority.Route);
    }

    public void ApplyVoiceSteer(VoiceIntentType steer)
    {
        _voiceSteer = steer;
        _nextGuidanceTime = 0f;
    }

    public bool TryStartVoiceNavigation(string query, VoiceLanguage language)
    {
        ActiveVoiceLanguage = language;
        _pendingVoiceQuery = query;
        return StartRouteToQuery(query, announce: true);
    }

    public bool StartRouteToQuery(string query, bool announce = false)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        _routeFailureHandled = false;
        _lastRouteFailureMessage = null;
        State.destinationQuery = query;
        if (_settings != null)
            _settings.SetDestinationQuery(query);
        _personalization?.RecordDestination(query);

        if (_gps == null || !_gps.HasFix)
        {
            State.status = RouteStatus.Searching;
            State.statusMessage = "Waiting for GPS fix…";
            if (announce)
                Speak(VoiceIntentRecognizer.ProgressMessage("gps_wait", ActiveVoiceLanguage), 2f, GuidancePriorityQueue.Priority.Route);
            _ui?.ShowToast("Waiting for GPS — move near a window or outdoors", 5f);
            RefreshHudAndMap();
            return false;
        }

        if (_gpsWaitRoutine != null)
            StopCoroutine(_gpsWaitRoutine);

        _pendingVoiceQuery = null;
        _pendingSearchQuery = query;
        _pendingSearchAnnounce = announce;
        _gpsWaitRoutine = StartCoroutine(WaitForGpsThenSearch());
        return true;
    }

    private IEnumerator WaitForGpsThenSearch()
    {
        string query = _pendingSearchQuery;
        bool announce = _pendingSearchAnnounce;
        _pendingSearchQuery = null;
        _gpsWaitRoutine = null;

        if (string.IsNullOrWhiteSpace(query))
            yield break;

        float deadline = Time.unscaledTime + GpsAccuracyTimeoutSeconds;
        while (_gps != null && _gps.HasFix && _gps.AccuracyMeters > GpsAccuracyWaitMeters && Time.unscaledTime < deadline)
        {
            State.status = RouteStatus.Searching;
            State.statusMessage = $"Improving GPS ({_gps.AccuracyMeters:0}m)…";
            RefreshHudAndMap();
            yield return new WaitForSecondsRealtime(0.5f);
        }

        State.status = RouteStatus.Searching;
        State.statusMessage = $"Searching: {query}";
        if (announce)
            Speak(VoiceIntentRecognizer.ProgressMessage("searching", ActiveVoiceLanguage), 2f, GuidancePriorityQueue.Priority.Route);

        RefreshHudAndMap();
        _search?.Search(query);
    }

    public bool StartRouteToPlace(SavedPlace place)
    {
        if (place == null || _gps == null || !_gps.HasFix)
            return false;

        var end = new GeoCoordinate(place.latitude, place.longitude);
        if (place.latitude == 0 && place.longitude == 0)
        {
            _search?.Search(place.label);
            return false;
        }

        float distM = _gps.SmoothedLocation.DistanceMetersTo(end);
        if (distM > MaxDestinationMeters)
        {
            HandleInvalidDestination(distM, place.label);
            return false;
        }

        if (distM > 50_000f && !_distanceWarningSpoken)
        {
            _distanceWarningSpoken = true;
            bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
            string warn = kn
                ? $"ಗಮನಿಸಿ: ಗಮ್ಯಸ್ಥಾನ {distM / 1000f:0} ಕಿ.ಮೀ ದೂರದಲ್ಲಿದೆ. ಸರಿಯಾದ ಸ್ಥಳವೇ ಎಂದು ಖಚಿತಪಡಿಸಿ."
                : $"Warning: destination is {distM / 1000f:0} km away. Verify this is correct before continuing.";
            _ui?.ShowToast(warn, 8f);
            Speak(warn, 10f, GuidancePriorityQueue.Priority.Caution);
        }

        _routeFailureHandled = false;
        _lastRouteFailureMessage = null;
        State.route ??= new NavigationRoute();
        State.route.destination = end;
        State.route.destinationName = place.label;

        State.status = RouteStatus.Routing;
        State.destinationQuery = place.label;
        Speak(VoiceIntentRecognizer.ProgressMessage("routing", ActiveVoiceLanguage), 2f, GuidancePriorityQueue.Priority.Route);
        RefreshHudAndMap();
        _ors?.RequestWalkingRoute(_gps.SmoothedLocation, end, place.label);
        return true;
    }

    private void HandleInvalidDestination(float distMeters, string label)
    {
        bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
        string msg = kn
            ? "ಗಮ್ಯಸ್ಥಾನ ತುಂಬಾ ದೂರದಲ್ಲಿದೆ. ಹೆಚ್ಚು ನಿರ್ದಿಷ್ಟ ಹುಡುಕಾಟ ಮಾಡಿ."
            : "Destination seems too far — try a more specific search nearby.";

        State.status = RouteStatus.Error;
        State.statusMessage = msg;
        State.route = null;
        _pendingVoiceQuery = null;
        _guidanceQueue.Clear();
        _audio?.StopSpeaking();
        _audio?.ClearPending();

        if (!_routeFailureHandled || !string.Equals(_lastRouteFailureMessage, msg, StringComparison.Ordinal))
        {
            _routeFailureHandled = true;
            _lastRouteFailureMessage = msg;
            _ui?.ShowToast(msg, 10f);
            Speak(msg, 10f, GuidancePriorityQueue.Priority.Caution);
            RouteFailed?.Invoke(msg);
            _log?.LogNavigationEvent("route_failed", msg, distMeters, 0f);
        }

        RefreshHudAndMap();
    }

    private void OnLocationUpdated(GeoCoordinate loc, float accuracy, float heading)
    {
        State.currentLocation = loc;
        State.locationAccuracyMeters = accuracy;
        State.headingDegrees = heading;

        if (!string.IsNullOrWhiteSpace(_pendingVoiceQuery) && _gps != null && _gps.HasFix && _gpsWaitRoutine == null)
        {
            string q = _pendingVoiceQuery;
            _pendingVoiceQuery = null;
            StartRouteToQuery(q, announce: false);
        }
    }

    private void OnDestinationSelected(SavedPlace place) => StartRouteToPlace(place);

    private void OnRouteReceived(NavigationRoute route)
    {
        if (route.polyline.Count == 2 && route.totalDistanceMeters > MaxDestinationMeters)
        {
            string warnMsg = ActiveVoiceLanguage == VoiceLanguage.Kannada
                ? "ಗಮ್ಯಸ್ಥಾನ ತುಂಬಾ ದೂರದಲ್ಲಿದೆ. ಹೆಚ್ಚು ನಿರ್ದಿಷ್ಟ ಹುಡುಕಾಟ ಮಾಡಿ."
                : "Destination seems too far — try a more specific search nearby.";
            HandleInvalidDestination(route.totalDistanceMeters, route.destinationName);
            return;
        }

        if (route.totalDistanceMeters > MaxDestinationMeters)
        {
            HandleInvalidDestination(route.totalDistanceMeters, route.destinationName);
            return;
        }

        State.route = route;
        State.status = RouteStatus.Navigating;
        State.isOfflineCache = route.cachedAtUnixMs > 0;
        State.remainingDistanceMeters = route.totalDistanceMeters;
        State.etaSeconds = route.totalDurationSeconds;
        _instructionIndex = 0;
        State.nextInstruction = route.instructions.Count > 0 ? route.instructions[0] : null;
        State.statusMessage = $"Route to {route.destinationName}: {route.totalDistanceMeters:0}m";

        bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
        string msg = kn
            ? $"ಮಾರ್ಗ ಸಿಕ್ಕಿದೆ. {route.totalDistanceMeters:0} ಮೀಟರ್. ನ್ಯಾವಿಗೇಷನ್ ಪ್ರಾರಂಭವಾಗಿದೆ."
            : $"Route found. {route.totalDistanceMeters:0} meters. Navigation started.";

        if (_ors != null && (_ors.LastRoutingProvider == "straight-line" || _ors.LastRoutingProvider == "straight-line-offline"))
        {
            msg = kn
                ? $"ಆಫ್‌ಲೈನ್ ಅಥವಾ ಅಂದಾಜು ನೇರ ಮಾರ್ಗ. {route.totalDistanceMeters:0} ಮೀಟರ್ ದೂರ."
                : $"Approximate straight-line route. {route.totalDistanceMeters:0} meters to destination.";
        }
        Speak(msg, 2.5f, GuidancePriorityQueue.Priority.Route);
        _log?.LogNavigationEvent("route_received", route.destinationName, route.totalDistanceMeters, 0f);
        _log?.SetSessionDestination(route.destinationName, route.totalDistanceMeters);
        RefreshHudAndMap();
    }

    private void OnRouteFailed(string error)
    {
        if (_routeFailureHandled && string.Equals(_lastRouteFailureMessage, error, StringComparison.Ordinal))
            return;

        _routeFailureHandled = true;
        _lastRouteFailureMessage = error;
        State.status = RouteStatus.Error;
        State.statusMessage = error;
        State.route = null;
        _pendingVoiceQuery = null;
        _guidanceQueue.Clear();
        _audio?.StopSpeaking();
        _audio?.ClearPending();
        _ui?.ShowToast(error, 10f);
        Speak(error, 10f, GuidancePriorityQueue.Priority.Caution);
        RouteFailed?.Invoke(error);
        _log?.LogNavigationEvent("route_failed", error, 0f, 0f);
        RefreshHudAndMap();
    }

    public void CancelNavigation()
    {
        if (_gpsWaitRoutine != null)
        {
            StopCoroutine(_gpsWaitRoutine);
            _gpsWaitRoutine = null;
        }

        _pendingVoiceQuery = null;
        _pendingSearchQuery = null;
        _guidanceQueue.Clear();
        _audio?.StopSpeaking();
        _audio?.ClearPending();
        var voice = UnityEngine.Object.FindAnyObjectByType<VoiceAssistantManager>();
        voice?.CancelUserListen();
        var speech = UnityEngine.Object.FindAnyObjectByType<AndroidSpeechRecognizer>();
        speech?.StopListening();
        State.route = null;
        State.status = RouteStatus.Error;
        RefreshHudAndMap();
    }

    private void UpdateRouteProgress()
    {
        if (!State.HasActiveRoute || _gps == null || !_gps.HasFix)
            return;

        if (Time.unscaledTime < _nextRouteCheckTime)
            return;

        _nextRouteCheckTime = Time.unscaledTime + 1.5f;

        State.routeDeviationMeters = ComputeDeviationMeters(State.currentLocation, State.route.polyline);
        State.remainingDistanceMeters = EstimateRemainingDistance(State.currentLocation, State.route, _instructionIndex);
        State.etaSeconds = State.route.totalDurationSeconds > 0
            ? State.remainingDistanceMeters / Mathf.Max(0.5f, State.route.totalDistanceMeters / State.route.totalDurationSeconds)
            : 0f;

        AdvanceInstruction();

        if (State.remainingDistanceMeters <= ArrivalMeters)
        {
            State.status = RouteStatus.Arrived;
            Speak(VoiceIntentRecognizer.ProgressMessage("arrived", ActiveVoiceLanguage), 3f, GuidancePriorityQueue.Priority.Route);
            return;
        }

        if (State.routeDeviationMeters > RerouteDeviationMeters && Time.unscaledTime > _rerouteCooldown)
        {
            _rerouteCooldown = Time.unscaledTime + 30f;
            State.status = RouteStatus.Rerouting;
            _ors?.RequestWalkingRoute(State.currentLocation, State.route.destination, State.route.destinationName, allowCache: false);
        }
    }

    private void AdvanceInstruction()
    {
        if (State.route?.instructions == null || State.route.instructions.Count == 0)
            return;

        while (_instructionIndex < State.route.instructions.Count - 1)
        {
            var inst = State.route.instructions[_instructionIndex];
            if (State.currentLocation.DistanceMetersTo(inst.location) < 15f)
                _instructionIndex++;
            else
                break;
        }

        State.nextInstruction = State.route.instructions[Mathf.Min(_instructionIndex, State.route.instructions.Count - 1)];
    }

    private void EnqueueFusedGuidance()
    {
        EngineDecision engine = _decisionEngine?.Latest;
        NavigationDecision local = engine != null
            ? NavigationDecisionEngine.ToLegacyDecision(engine)
            : (_risk != null ? _risk.CurrentDecision : null);
        RiskLevel risk = _risk != null ? _risk.CurrentRiskLevel : RiskLevel.Safe;
        float ttc = local != null ? local.ttcSeconds : 9999f;
        NavigationEngineAction engineAction = engine?.action ?? NavigationEngineAction.CONTINUE;
        bool immediateDanger = risk == RiskLevel.Critical ||
                               risk == RiskLevel.High ||
                               ttc < HighTtcSeconds ||
                               engineAction == NavigationEngineAction.STOP ||
                               (local != null && local.action == NavigationAction.Stop);

        if (immediateDanger)
        {
            _pathWasBlocked = true;
            string obstacleMsg = BuildObstacleMessage(local, risk, ttc);
            var priority = risk == RiskLevel.Critical || ttc < CriticalTtcSeconds
                ? GuidancePriorityQueue.Priority.Emergency
                : GuidancePriorityQueue.Priority.Stop;

            float throttle = priority >= GuidancePriorityQueue.Priority.Stop ? 1.5f : 3.5f;
            if (!string.Equals(_lastObstacleMessage, obstacleMsg, StringComparison.Ordinal) ||
                Time.unscaledTime - _lastObstacleEnqueueTime >= throttle)
            {
                _lastObstacleMessage = obstacleMsg;
                _lastObstacleEnqueueTime = Time.unscaledTime;
                _guidanceQueue.Enqueue(priority, obstacleMsg, priority >= GuidancePriorityQueue.Priority.Stop ? 1.5f : 3.5f);
            }
            return;
        }

        if (_pathWasBlocked && risk == RiskLevel.Safe)
        {
            _pathWasBlocked = false;
            _guidanceQueue.MarkPathClear();
            bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Caution,
                kn ? "ಮಾರ್ಗ ಸ್ಪಷ್ಟ. ಮುಂದುವರಿಯಿರಿ." : "Path clear. Continue.",
                2f);
        }

        if (local != null && (local.action == NavigationAction.GoLeft || engineAction == NavigationEngineAction.MOVE_LEFT || engineAction == NavigationEngineAction.MOVE_SLIGHTLY_LEFT))
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Steering,
                BuildSteerMessage("left", local, engineAction), 2.2f);
            return;
        }

        if (local != null && (local.action == NavigationAction.GoRight || engineAction == NavigationEngineAction.MOVE_RIGHT || engineAction == NavigationEngineAction.MOVE_SLIGHTLY_RIGHT))
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Steering,
                BuildSteerMessage("right", local, engineAction), 2.2f);
            return;
        }

        if (engineAction == NavigationEngineAction.REROUTE && State.status != RouteStatus.Rerouting)
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Route,
                ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ಸುರಕ್ಷತೆಗಾಗಿ ಮಾರ್ಗ ಮರುಹೊಂದಿಸಲಾಗುತ್ತಿದೆ." : "Rerouting for safety.", 4f);
        }

        if (local != null && (local.action == NavigationAction.SlowDown || engineAction == NavigationEngineAction.WAIT))
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Caution,
                $"Slow down. Obstacle {local.nearestDistanceMeters:0.0} meters ahead.", 2.5f);
        }

        if (_sequentialScan != null && _sequentialScan.TryConsumeGuidance(out string seqMsg, out float seqInterval))
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Caution, seqMsg, seqInterval);
        }

        if (_voiceSteer == VoiceIntentType.GoLeft)
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Steering, "Steering left as requested.", 2f);
        else if (_voiceSteer == VoiceIntentType.GoRight)
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Steering, "Steering right as requested.", 2f);

        if (State.HasActiveRoute && (risk == RiskLevel.Safe || risk == RiskLevel.Low))
        {
            string routeHint = RouteHint();
            if (!string.IsNullOrEmpty(routeHint))
                _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Route, routeHint, 4f);
        }
        else if (risk == RiskLevel.Medium)
        {
            _guidanceQueue.Enqueue(GuidancePriorityQueue.Priority.Caution, "Caution ahead. " + RouteHint(), 3f);
        }
    }

    private void FlushGuidanceQueue()
    {
        if (Time.unscaledTime < _nextGuidanceTime || _audio == null || _settings == null || !_settings.AudioEnabled)
            return;

        if (!_guidanceQueue.TryDequeue(Time.unscaledTime, 2.5f, out string message, out float interval, out _))
            return;

        Speak(message, interval, GuidancePriorityQueue.Priority.Route);
    }

    private string BuildObstacleMessage(NavigationDecision local, RiskLevel risk, float ttc)
    {
        bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
        float dist = local != null ? local.nearestDistanceMeters : 0f;
        string rawLabel = _sequentialScan?.FocusObstacle != null
            ? (_sequentialScan.FocusObstacle.className ?? "obstacle")
            : (_risk != null && _risk.Obstacles.Count > 0
                ? (_risk.Obstacles[0].trackedObstacle?.className ?? "obstacle")
                : "obstacle");
        string label = ObjectLabelHelper.FriendlyName(rawLabel);
        float centerX = _sequentialScan?.FocusObstacle?.centerViewport.x
            ?? (_risk != null && _risk.Obstacles.Count > 0 ? _risk.Obstacles[0].centerViewport.x : 0.5f);
        string placement = ObjectLabelHelper.DirectionPhrase(centerX);

        if (risk == RiskLevel.Critical || ttc < CriticalTtcSeconds)
        {
            return kn
                ? $"ಅಪಾಯ! {label} ಮುಂದೆ. ದಯವಿಟ್ಟು ನಿಲ್ಲಿ."
                : $"Critical. {label} {dist:0.0} meters {placement}. Please stop immediately.";
        }

        if (risk == RiskLevel.High || ttc < HighTtcSeconds)
        {
            return kn
                ? $"{label} ಮುಂದೆ {dist:0.0} ಮೀಟರ್. ದಯವಿಟ್ಟು ನಿಲ್ಲಿ."
                : $"Stop. {label} {dist:0.0} meters {placement}.";
        }

        return kn
            ? $"ಎಚ್ಚರಿಕೆ. {label} ಮುಂದೆ."
            : $"Caution. {ObjectLabelHelper.DescribeObject(rawLabel, dist, centerX)}.";
    }

    private string BuildSteerMessage(string direction, NavigationDecision local, NavigationEngineAction engineAction)
    {
        bool kn = ActiveVoiceLanguage == VoiceLanguage.Kannada;
        float dist = local != null ? local.nearestDistanceMeters : 0f;
        string distPhrase = dist > 0.05f && dist < 50f
            ? (kn ? $" {dist:0.0} ಮೀಟರ್ ಮುಂದೆ." : $" Obstacle {dist:0.0} meters ahead.")
            : string.Empty;
        bool slight = engineAction is NavigationEngineAction.MOVE_SLIGHTLY_LEFT or NavigationEngineAction.MOVE_SLIGHTLY_RIGHT;
        string steer = kn
            ? (direction == "left" ? "ಸ್ವಲ್ಪ ಎಡಕ್ಕೆ ಸರಿಯಿರಿ." : "ಸ್ವಲ್ಪ ಬಲಕ್ಕೆ ಸರಿಯಿರಿ.")
            : (slight
                ? (direction == "left" ? "Move slightly left." : "Move slightly right.")
                : (direction == "left" ? "Move left." : "Move right."));
        return steer + distPhrase;
    }

    private string RouteHint()
    {
        if (!State.HasActiveRoute || State.nextInstruction == null)
            return string.Empty;

        string turn = State.nextInstruction.maneuver switch
        {
            TurnManeuver.TurnLeft => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ಎಡಕ್ಕೆ ತಿರುಗಿ" : "Turn left",
            TurnManeuver.TurnRight => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ಬಲಕ್ಕೆ ತಿರುಗಿ" : "Turn right",
            TurnManeuver.TurnSharpLeft => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ತೀವ್ರ ಎಡ" : "Turn sharp left",
            TurnManeuver.TurnSharpRight => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ತೀವ್ರ ಬಲ" : "Turn sharp right",
            TurnManeuver.Arrive => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ಗಮ್ಯಸ್ಥಾನ ಸಮೀಪ" : "Arriving",
            _ => ActiveVoiceLanguage == VoiceLanguage.Kannada ? "ನೇರವಾಗಿ ಮುಂದೆ" : "Continue straight"
        };

        float dist = State.nextInstruction.distanceMeters > 0
            ? State.nextInstruction.distanceMeters
            : State.remainingDistanceMeters;

        return ActiveVoiceLanguage == VoiceLanguage.Kannada
            ? $"{turn} {dist:0} ಮೀಟರ್ ದೂರದಲ್ಲಿ. ಉಳಿದಿದೆ {State.remainingDistanceMeters:0} ಮೀಟರ್."
            : $"{turn} in {dist:0} meters. {State.remainingDistanceMeters:0} meters remaining.";
    }

    private void Speak(string message, float interval, GuidancePriorityQueue.Priority priority)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        bool emergency = priority >= GuidancePriorityQueue.Priority.Stop;
        float dedup = emergency ? interval : Mathf.Max(interval, 2.5f);
        if (!emergency && string.Equals(LastGuidanceMessage, message, StringComparison.Ordinal) &&
            Time.unscaledTime < _nextGuidanceTime)
            return;

        _audio.EnsureInitialized();
        if (emergency)
            _audio.SpeakInterrupt(message, interval);
        else
            _audio.Speak(message, dedup);

        LastGuidanceMessage = message;
        _nextGuidanceTime = Time.unscaledTime + (emergency ? interval : dedup);
        GuidanceSpoken?.Invoke(message);
        _log?.LogNavigationEvent("guidance", message, State.remainingDistanceMeters, State.routeDeviationMeters);
    }

    private string BuildHudStatus()
    {
        if (State.status == RouteStatus.Error)
            return State.statusMessage;
        if (State.HasActiveRoute)
            return $"{State.route.destinationName} · {State.remainingDistanceMeters:0}m · dev {State.routeDeviationMeters:0}m · ETA {State.etaSeconds / 60f:0}m";
        if (_risk != null)
            return _risk.CurrentDecision?.ActionLabel ?? BuildFreeNavStatus();
        return string.IsNullOrWhiteSpace(State.statusMessage) ? BuildFreeNavStatus() : State.statusMessage;
    }

    private string BuildFreeNavStatus()
    {
        bool premium = _settings != null && _settings.HasPremiumRoutingKey;
        if (FreeMapServices.IsOffline)
            return "Offline — cached/straight-line routes only";
        return premium ? "Navigation · ORS + OSM fallback" : "Free navigation (OpenStreetMap)";
    }

    private static float ComputeDeviationMeters(GeoCoordinate pos, System.Collections.Generic.List<GeoCoordinate> polyline)
    {
        if (pos == null || polyline == null || polyline.Count == 0)
            return 0f;

        float best = float.MaxValue;
        for (int i = 0; i < polyline.Count; i++)
        {
            float d = pos.DistanceMetersTo(polyline[i]);
            if (d < best) best = d;
        }
        return best < float.MaxValue ? best : 0f;
    }

    private static float EstimateRemainingDistance(GeoCoordinate pos, NavigationRoute route, int instructionIndex)
    {
        if (route?.polyline == null || route.polyline.Count < 2 || pos == null)
            return route?.totalDistanceMeters ?? 0f;

        int nearest = 0;
        float best = float.MaxValue;
        for (int i = 0; i < route.polyline.Count; i++)
        {
            float d = pos.DistanceMetersTo(route.polyline[i]);
            if (d < best) { best = d; nearest = i; }
        }

        float remaining = pos.DistanceMetersTo(route.polyline[nearest]);
        for (int i = nearest; i < route.polyline.Count - 1; i++)
            remaining += route.polyline[i].DistanceMetersTo(route.polyline[i + 1]);

        return remaining;
    }
}
