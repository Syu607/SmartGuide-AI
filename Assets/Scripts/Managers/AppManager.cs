using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;

public sealed class AppManager : MonoBehaviour
{
    public static AppManager Instance { get; private set; }

    private SettingsManager _settings;
    private PerformanceManager _performance;
    private LoggingManager _logging;
    private AudioGuidanceManager _audio;
    private UIManager _ui;

    private ARManager _ar;
    private DetectionManager _detection;
    private DepthManager _depth;
    private MotionManager _motion;
    private RiskManager _risk;
    private ARGuidanceRenderer _guidance;

    // Layer 1: Global navigation
    private GpsLocationProvider _gps;
    private OpenRouteServiceClient _ors;
    private DestinationSearchService _destinationSearch;
    private RouteCache _routeCache;
    private MapPlaceholderService _mapPlaceholder;
    private NavigationOrchestrator _orchestrator;

    // Voice
    private AndroidSpeechRecognizer _speech;
    private VoiceAssistantManager _voice;

    // Accessibility
    private AccessibilityManager _accessibility;
    private EmergencyManager _emergency;
    private HybridObstaclePerception _hybrid;
    private EvaluationMetricsCollector _eval;
    private CameraFrameSyncMonitor _frameSync;
    private SequentialScanManager _sequentialScan;
    private SceneGraph _sceneGraph;
    private SemanticSceneUnderstanding _semantics;
    private NavigationDecisionEngine _decisionEngine;
    private GuidanceDialogueManager _dialogue;
    private PersonalizationManager _personalization;
    private OfflineResearchEvaluator _offlineEval;

    private Coroutine _navAnnounceRoutine;
    private Coroutine _evalMetricsRoutine;
    private Coroutine _voiceFlowRoutine;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        Instance = this;
        DontDestroyOnLoad(gameObject);

        Application.targetFrameRate = 30;
        QualitySettings.vSyncCount = 0;

        _settings = GetOrAdd<SettingsManager>();
        _performance = GetOrAdd<PerformanceManager>();
        _logging = GetOrAdd<LoggingManager>();
        _audio = GetOrAdd<AudioGuidanceManager>();
        _ui = GetOrAdd<UIManager>();

        _routeCache = new RouteCache();
        _gps = GetOrAdd<GpsLocationProvider>();
        _ors = GetOrAdd<OpenRouteServiceClient>();
        _destinationSearch = GetOrAdd<DestinationSearchService>();
        _mapPlaceholder = GetOrAdd<MapPlaceholderService>();
        _orchestrator = GetOrAdd<NavigationOrchestrator>();
        _speech = GetOrAdd<AndroidSpeechRecognizer>();
        _voice = GetOrAdd<VoiceAssistantManager>();
        _accessibility = GetOrAdd<AccessibilityManager>();
        _emergency = GetOrAdd<EmergencyManager>();
        _eval = GetOrAdd<EvaluationMetricsCollector>();
        _frameSync = GetOrAdd<CameraFrameSyncMonitor>();
        _sequentialScan = GetOrAdd<SequentialScanManager>();
        _semantics = GetOrAdd<SemanticSceneUnderstanding>();
        _sceneGraph = GetOrAdd<SceneGraph>();
        _decisionEngine = GetOrAdd<NavigationDecisionEngine>();
        _dialogue = GetOrAdd<GuidanceDialogueManager>();
        _personalization = GetOrAdd<PersonalizationManager>();
        _offlineEval = GetOrAdd<OfflineResearchEvaluator>();

        WireGlobalServices();
        EnsureEventSystem();

        SceneManager.sceneLoaded += OnSceneLoaded;
    }

    private void WireGlobalServices()
    {
        _ors.Wire(_settings, _routeCache);
        _destinationSearch.Wire(_settings, _ors, _gps);
        _ors.ClearGeocodeCache();
        _mapPlaceholder.Wire(_ui);
        _accessibility.Wire(_settings, _ui);
        if (_gps != null)
            _gps.enabled = true;

        _destinationSearch.DestinationCandidates += OnDestinationCandidates;
        _personalization.Wire(_gps);
        _voice.Wire(_speech, _audio, _settings, _orchestrator, _destinationSearch, _eval);
        _voice.IntentRecognized += intent =>
        {
            _logging?.LogVoiceCommand(intent.rawPhrase);
            _eval?.RecordVoiceCommand(intent.rawPhrase, intent.type != VoiceIntentType.None);
        };
        _orchestrator.Wire(_gps, _ors, _destinationSearch, null, _audio, _ui, _logging, _settings, _mapPlaceholder, null, _decisionEngine, _dialogue, _personalization, null);
        _orchestrator.GuidanceSpoken += msg =>
        {
            if (_orchestrator.State != null)
                _logging?.SetNavigationContext(msg, _orchestrator.State.routeDeviationMeters, _orchestrator.State.remainingDistanceMeters);
        };
    }

    private void Start()
    {
        StartCoroutine(EnsureInitialSceneLoaded());
    }

    private void Update()
    {
        if (SceneManager.GetActiveScene().name == "EvaluationScene")
        {
            if (_evalMetricsRoutine == null)
                _evalMetricsRoutine = StartCoroutine(EvaluationMetricsLoop());
        }
        else if (_eval != null && _eval.Latest != null && _eval.Latest.sessionDurationSec > 0f)
        {
            _eval.UpdateFromPipeline(_performance, _detection, _risk, _depth, _orchestrator, _voice, _logging, _frameSync, _ar);
        }
    }

    private IEnumerator EvaluationMetricsLoop()
    {
        while (SceneManager.GetActiveScene().name == "EvaluationScene")
        {
            _eval?.UpdateFromPipeline(_performance, _detection, _risk, _depth, _orchestrator, _voice, _logging, _frameSync, _ar);
            string metrics = _eval != null ? _eval.BuildDashboardText() : BuildEvalMetrics();
            _ui?.UpdateEvaluationMetrics(metrics, _eval?.Latest);
            yield return new WaitForSecondsRealtime(0.4f);
        }
        _evalMetricsRoutine = null;
    }

    private string BuildEvalMetrics()
    {
        var sb = new System.Text.StringBuilder(512);
        if (_performance != null)
            sb.AppendLine($"FPS: {_performance.SmoothedFps:0.0}  Det: {_performance.LastDetectionMs:0}ms  Depth: {_performance.LastDepthMs:0}ms");
        if (_risk != null)
            sb.AppendLine($"Risk: {_risk.CurrentRiskLevel}  TTC: {_risk.CurrentTtcSeconds:0.0}s  Score: {_risk.CurrentRiskScore01:0.00}");
        if (_risk?.CurrentDecision != null)
            sb.AppendLine($"Local: {_risk.CurrentDecision.ActionLabel}  Corridor: {_risk.CurrentDecision.safeCorridor}");
        if (_orchestrator?.State != null)
            sb.AppendLine($"Route: {_orchestrator.State.status}  Dev: {_orchestrator.State.routeDeviationMeters:0}m  Remaining: {_orchestrator.State.remainingDistanceMeters:0}m");
        if (_logging != null)
            sb.AppendLine($"Log: {_logging.SessionDirectory}");
        return sb.ToString();
    }

    private IEnumerator EnsureInitialSceneLoaded()
    {
        yield return null;

        if (SceneManager.GetActiveScene().name == "SplashScene")
            yield break;

        if (SceneExistsInBuild("SplashScene"))
            SceneManager.LoadScene("SplashScene");
    }

    private void OnDestroy()
    {
        if (Instance == this)
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (_destinationSearch != null)
                _destinationSearch.DestinationCandidates -= OnDestinationCandidates;
        }
    }

    private void OnDestinationCandidates(System.Collections.Generic.IReadOnlyList<SavedPlace> candidates)
    {
        if (candidates == null || candidates.Count == 0 || _audio == null)
            return;

        string nearest = candidates[0].label;
        if (candidates.Count > 1)
            _audio.Speak($"Did you mean {nearest} nearby?", 8f);
    }

    private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
    {
        EnsureEventSystem();
        _ui?.OnSceneChanged(scene.name);

        bool isAr = scene.name == "ARNavigationScene";
        bool isEval = scene.name == "EvaluationScene";
        SetArPipelineEnabled(isAr || isEval);

        if (isEval)
        {
            if (_evalMetricsRoutine != null)
                StopCoroutine(_evalMetricsRoutine);
            _evalMetricsRoutine = StartCoroutine(EvaluationMetricsLoop());
        }

        if (isAr)
        {
            if (_navAnnounceRoutine != null)
                StopCoroutine(_navAnnounceRoutine);
            _navAnnounceRoutine = StartCoroutine(AnnounceNavigation());

            bool pendingVoiceNav = _voice != null && _voice.HasPendingNavigation;
            bool voiceFirst = _settings != null && _settings.VoiceFirstMode;

            if (!pendingVoiceNav && !voiceFirst)
            {
                string query = _settings != null ? _settings.DestinationQuery : "hospital";
                _orchestrator?.StartRouteToQuery(query);
            }
        }

        if (scene.name == "MainMenuScene" && _settings != null && _settings.VoiceFirstMode)
        {
            _audio?.Speak("Voice navigation ready. Tap the mic to speak.", 2f);
            _voice?.TryStartInitialVoiceFirstListen();
        }

        if (scene.name == "SplashScene")
            StartCoroutine(SplashFlow());
    }

    private IEnumerator SplashFlow()
    {
        _ui?.ShowSplash(true);
        yield return StartCoroutine(RequestPermissions());
        yield return new WaitForSeconds(0.25f);

        _ui?.ShowSplash(false);
        if (SceneExistsInBuild("MainMenuScene"))
            SceneManager.LoadScene("MainMenuScene");
    }

    private IEnumerator RequestPermissions()
    {
#if UNITY_ANDROID
        string[] perms =
        {
            UnityEngine.Android.Permission.Camera,
            UnityEngine.Android.Permission.Microphone,
            UnityEngine.Android.Permission.FineLocation,
            UnityEngine.Android.Permission.CoarseLocation
        };

        foreach (string p in perms)
        {
            if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(p))
                UnityEngine.Android.Permission.RequestUserPermission(p);
        }

        float timeout = Time.realtimeSinceStartup + 10f;
        while (Time.realtimeSinceStartup < timeout)
        {
            bool ok = true;
            foreach (string p in perms)
            {
                if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(p))
                {
                    ok = false;
                    break;
                }
            }
            if (ok) yield break;
            yield return null;
        }
#endif
        yield break;
    }

    public void StartNavigation()
    {
        _voice?.ResetRouteFailureState();
        if (SceneExistsInBuild("ARNavigationScene"))
            SceneManager.LoadScene("ARNavigationScene");
    }

    public void OpenSettings()
    {
        if (SceneExistsInBuild("SettingsScene"))
            SceneManager.LoadScene("SettingsScene");
    }

    public void OpenEvaluation()
    {
        _eval?.UpdateFromPipeline(_performance, _detection, _risk, _depth, _orchestrator, _voice, _logging, _frameSync, _ar);
        if (SceneExistsInBuild("EvaluationScene"))
            SceneManager.LoadScene("EvaluationScene");
    }

    public void StartMapsNavigation()
    {
        string query = _settings != null ? _settings.DestinationQuery : "hospital";
        if (string.IsNullOrWhiteSpace(query))
            query = "hospital";

#if UNITY_ANDROID && !UNITY_EDITOR
        try
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            {
                var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                using (var intent = new AndroidJavaObject("android.content.Intent", "android.intent.action.VIEW"))
                {
                    using (var uriClass = new AndroidJavaClass("android.net.Uri"))
                    {
                        string encoded = uriClass.CallStatic<string>("encode", query);
                        using (var uri = uriClass.CallStatic<AndroidJavaObject>("parse", "google.navigation:q=" + encoded))
                        {
                            intent.Call<AndroidJavaObject>("setData", uri);
                            intent.Call<AndroidJavaObject>("setPackage", "com.google.android.apps.maps");
                            activity.Call("startActivity", intent);
                        }
                    }
                }
            }
        }
        catch
        {
            try
            {
                using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
                {
                    var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                    using (var intent = new AndroidJavaObject("android.content.Intent", "android.intent.action.VIEW"))
                    {
                        using (var uriClass = new AndroidJavaClass("android.net.Uri"))
                        {
                            string encoded = uriClass.CallStatic<string>("encode", query);
                            using (var uri = uriClass.CallStatic<AndroidJavaObject>("parse", "geo:0,0?q=" + encoded))
                            {
                                intent.Call<AndroidJavaObject>("setData", uri);
                                activity.Call("startActivity", intent);
                            }
                        }
                    }
                }
            }
            catch { }
        }
#else
        Debug.Log($"[AppManager] StartMapsNavigation: {query}");
#endif
    }

    public void BackToMenu()
    {
        _speech?.StopListening();
        _voice?.CancelUserListen();
        _orchestrator?.CancelNavigation();
        if (SceneExistsInBuild("MainMenuScene"))
            SceneManager.LoadScene("MainMenuScene");
    }

    public void ToggleVoiceListening() => _voice?.ToggleListening();

    /// <summary>Prominent hands-free entry: listen for destination, then launch AR navigation.</summary>
    public void StartVoiceDestinationFlow()
    {
        if (_voiceFlowRoutine != null)
            StopCoroutine(_voiceFlowRoutine);
        _voiceFlowRoutine = StartCoroutine(StartVoiceDestinationFlowCoroutine());
    }

    private IEnumerator StartVoiceDestinationFlowCoroutine()
    {
        if (_gps != null)
            _gps.enabled = true;

#if UNITY_ANDROID && !UNITY_EDITOR
        if (!AndroidSpeechRecognizer.HasMicrophonePermission())
        {
            AndroidSpeechRecognizer.RequestMicrophonePermission();
            _ui?.ShowToast("Allow microphone access for voice navigation", 6f);
            float deadline = Time.realtimeSinceStartup + 12f;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (AndroidSpeechRecognizer.HasMicrophonePermission())
                    break;
                yield return null;
            }

            if (!AndroidSpeechRecognizer.HasMicrophonePermission())
            {
                _ui?.ShowToast("Microphone denied — use Start Navigation or type a destination", 8f);
                _audio?.Speak("Microphone permission denied. You can still start navigation manually.", 3f);
                _voiceFlowRoutine = null;
                yield break;
            }
        }

        _speech?.RefreshAvailability();
        if (_speech != null && !_speech.IsRecognitionAvailable)
        {
            _ui?.ShowToast("Speech unavailable — install Google app or type destination", 8f);
            _audio?.Speak("Speech services unavailable. Type your destination or tap Start Navigation.", 3f);
            _voiceFlowRoutine = null;
            yield break;
        }
#endif

        _audio?.EnsureInitialized();
        _audio?.Speak("Say your destination, for example take me to Nagasandra.", 2f);
        _voice?.RequestUserListen();
        _voiceFlowRoutine = null;
        yield break;
    }

    private void SetArPipelineEnabled(bool enabled)
    {
        if (!enabled)
        {
            if (_ar != null) _ar.enabled = false;
            if (_detection != null) _detection.enabled = false;
            if (_depth != null) _depth.enabled = false;
            if (_motion != null) _motion.enabled = false;
            if (_risk != null) _risk.enabled = false;
            if (_guidance != null) _guidance.enabled = false;
            if (_hybrid != null) _hybrid.enabled = false;
            if (_metricsRoutine != null)
            {
                StopCoroutine(_metricsRoutine);
                _metricsRoutine = null;
            }
            if (_navAnnounceRoutine != null)
            {
                StopCoroutine(_navAnnounceRoutine);
                _navAnnounceRoutine = null;
            }
            _orchestrator?.Wire(_gps, _ors, _destinationSearch, null, _audio, _ui, _logging, _settings, _mapPlaceholder, null, _decisionEngine, _dialogue, _personalization, null);
            return;
        }

        _ar = GetOrAdd<ARManager>();
        _detection = GetOrAdd<DetectionManager>();
        _depth = GetOrAdd<DepthManager>();
        _motion = GetOrAdd<MotionManager>();
        _risk = GetOrAdd<RiskManager>();
        _guidance = GetOrAdd<ARGuidanceRenderer>();
        _hybrid = GetOrAdd<HybridObstaclePerception>();

        _sceneGraph.Wire(_detection, _risk, _hybrid, _motion, _depth, _semantics);
        _decisionEngine.Wire(_sceneGraph, _risk, _depth, _motion, _semantics, _personalization);
        _dialogue.Wire(_audio, _settings, _risk, _decisionEngine, _personalization);

        _ar.enabled = true;
        _detection.enabled = true;
        _depth.enabled = true;
        _motion.enabled = true;
        _risk.enabled = true;
        _guidance.enabled = true;
        _hybrid.enabled = true;
        if (_gps != null) _gps.enabled = true;

        _detection.Wire(_ar, _performance, _settings, _sequentialScan);
        _detection.WireSyncMonitor(_frameSync);
        _depth.Wire(_ar, _performance, _settings);
        _frameSync.Wire(_ar);
        _motion.Wire(_ar, _performance, _settings);
        _hybrid.Wire(_ar, _depth);
        _risk.Wire(_detection, _depth, _motion, _audio, _ui, _logging, _performance, _settings, _hybrid, _sequentialScan, _sceneGraph);
        _risk.SetCorridorPersonalization(_personalization);
        _sequentialScan.Wire(_risk, _motion, _gps, _audio, _settings);
        _guidance.Wire(_ar, _risk, _ui, _settings);

        _orchestrator.Wire(_gps, _ors, _destinationSearch, _risk, _audio, _ui, _logging, _settings, _mapPlaceholder, _sequentialScan, _decisionEngine, _dialogue, _personalization, _motion);
        _emergency.Wire(_settings, _audio, _ar, _gps);
        _sequentialScan?.ResetScan();

        if (SceneManager.GetActiveScene().name == "ARNavigationScene" || SceneManager.GetActiveScene().name == "EvaluationScene")
        {
            if (_metricsRoutine != null)
                StopCoroutine(_metricsRoutine);
            _metricsRoutine = StartCoroutine(MetricsUpdateLoop());
        }
    }

    private Coroutine _metricsRoutine;

    private System.Collections.IEnumerator MetricsUpdateLoop()
    {
        while (_detection != null && _detection.enabled)
        {
            _eval?.UpdateFromPipeline(_performance, _detection, _risk, _depth, _orchestrator, _voice, _logging, _frameSync, _ar);
            if (_settings == null || _settings.ShowDeveloperOverlay || _settings.ShowResearchOverlays)
                _ui?.SetDeveloperDebug(BuildDeveloperDebugText());
            yield return new WaitForSecondsRealtime(1f);
        }
        _metricsRoutine = null;
    }

    private string BuildDeveloperDebugText()
    {
        var sb = new System.Text.StringBuilder(448);
        sb.AppendLine($"Mode: {(_settings != null ? _settings.CurrentAppMode : AppMode.Presentation)}");
        if (_gps != null)
            sb.AppendLine(_gps.FormatDebugCoords());
        if (_risk?.CurrentDecision != null)
            sb.AppendLine($"Local: {_risk.CurrentDecision.ActionLabel}  Corridor: {_risk.CurrentDecision.safeCorridor}  L/C/R {_risk.CurrentDecision.leftScore01:0.00}/{_risk.CurrentDecision.centerScore01:0.00}/{_risk.CurrentDecision.rightScore01:0.00}");
        if (_decisionEngine?.Latest != null)
            sb.AppendLine($"Engine: {_decisionEngine.Latest.ActionLabel}  Ctx: {_dialogue?.CurrentContext}");
        if (_orchestrator?.State != null)
            sb.AppendLine($"Route: {_orchestrator.State.status}  Dev: {_orchestrator.State.routeDeviationMeters:0}m");
        if (_performance != null)
            sb.AppendLine($"FPS: {_performance.SmoothedFps:0.0}  Det: {_performance.LastDetectionMs:0}ms  Depth: {_performance.LastDepthMs:0}ms");
        if (_detection?.LatestTrackedObjects != null)
            sb.AppendLine($"Tracks: {_detection.LatestTrackedObjects.Count}");
        if (_audio != null)
            sb.AppendLine($"TTS: {_audio.GetStatusLabel()}");
        if (_logging != null)
            sb.Append($"Log: {_logging.SessionDirectory}");
        return sb.ToString();
    }

    private IEnumerator AnnounceNavigation()
    {
        float deadline = Time.unscaledTime + 6f;
        while (Time.unscaledTime < deadline)
        {
            if (_settings != null && !_settings.AudioEnabled)
                _settings.SetAudio(true, _settings.AudioVolume);

            _audio?.EnsureInitialized();
            if (_audio != null && _settings != null && _settings.AudioEnabled)
            {
                _audio.Speak("SmartGuide navigation started.", 0.5f);
                break;
            }
            yield return new WaitForSecondsRealtime(0.25f);
        }

        _navAnnounceRoutine = null;
    }

    private static bool SceneExistsInBuild(string sceneName)
    {
        int count = SceneManager.sceneCountInBuildSettings;
        for (int i = 0; i < count; i++)
        {
            string path = SceneUtility.GetScenePathByBuildIndex(i);
            string name = System.IO.Path.GetFileNameWithoutExtension(path);
            if (string.Equals(name, sceneName, System.StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private T GetOrAdd<T>() where T : Component
    {
        var existing = GetComponent<T>();
        return existing != null ? existing : gameObject.AddComponent<T>();
    }

    private static void EnsureEventSystem()
    {
        var all = UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsInactive.Include);

        EventSystem keep = null;
        for (int i = 0; i < all.Length; i++)
        {
            if (all[i] == null)
                continue;

            if (keep == null)
            {
                keep = all[i];
                continue;
            }

            if (all[i].gameObject.activeInHierarchy)
                all[i].gameObject.SetActive(false);
        }

        if (keep == null)
        {
            var go = new GameObject("EventSystem");
            keep = go.AddComponent<EventSystem>();
        }

        if (!keep.gameObject.activeInHierarchy)
            keep.gameObject.SetActive(true);

        var inputSystemUiType = System.Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
        if (inputSystemUiType != null)
        {
            var module = keep.GetComponent(inputSystemUiType);
            if (module == null)
                module = keep.gameObject.AddComponent(inputSystemUiType);

            try
            {
                var assignDefaults = inputSystemUiType.GetMethod("AssignDefaultActions", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
                assignDefaults?.Invoke(module, null);
            }
            catch { }

            var standalone = keep.GetComponent<StandaloneInputModule>();
            if (standalone != null)
                Destroy(standalone);

            return;
        }

        if (keep.GetComponent<StandaloneInputModule>() == null)
            keep.gameObject.AddComponent<StandaloneInputModule>();
    }
}
