using System;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Voice assistant wiring: speech in → intent → navigation/risk, reply in same language.
/// Hands-free: auto language ID, destination search, route start, progress TTS.
/// </summary>
public sealed class VoiceAssistantManager : MonoBehaviour
{
    public event Action<VoiceIntent> IntentRecognized;

    public bool IsPaused { get; private set; }
    public VoiceIntent LastIntent { get; private set; }
    public string LastReply { get; private set; }
    public bool HasPendingNavigation =>
        _awaitingGpsForRoute || !string.IsNullOrWhiteSpace(_pendingDestinationQuery);
    public string LastRecognitionError { get; private set; } = string.Empty;
    public bool IsProcessing { get; private set; }

    private AndroidSpeechRecognizer _recognizer;
    private AudioGuidanceManager _audio;
    private SettingsManager _settings;
    private NavigationOrchestrator _orchestrator;
    private DestinationSearchService _search;
    private EvaluationMetricsCollector _eval;
    private bool _wired;
    private bool _awaitingGpsForRoute;
    private string _pendingDestinationQuery;
    private VoiceLanguage _activeLanguage = VoiceLanguage.English;
    private float _nextResumeAttemptTime;
    private bool _routeFailed;
    private bool _userRequestedListen;
    private static bool _initialVoiceFirstListenDone;

    public void Wire(
        AndroidSpeechRecognizer recognizer,
        AudioGuidanceManager audio,
        SettingsManager settings,
        NavigationOrchestrator orchestrator,
        DestinationSearchService search,
        EvaluationMetricsCollector eval = null)
    {
        _recognizer = recognizer;
        _audio = audio;
        _settings = settings;
        _orchestrator = orchestrator;
        _search = search;
        _eval = eval;

        if (_wired)
            return;

        if (_recognizer != null)
        {
            _recognizer.PhraseRecognized += OnPhrase;
            _recognizer.RecognitionError += OnRecognitionError;
        }

        if (_search != null)
            _search.DestinationSelected += OnDestinationSelected;

        if (_orchestrator != null)
            _orchestrator.RouteFailed += OnRouteFailed;

        _wired = true;
    }

    private void OnDestroy()
    {
        if (_recognizer != null)
        {
            _recognizer.PhraseRecognized -= OnPhrase;
            _recognizer.RecognitionError -= OnRecognitionError;
        }
        if (_search != null)
            _search.DestinationSelected -= OnDestinationSelected;
        if (_orchestrator != null)
            _orchestrator.RouteFailed -= OnRouteFailed;
    }

    private void OnRouteFailed(string error)
    {
        _routeFailed = true;
        _awaitingGpsForRoute = false;
        _pendingDestinationQuery = null;
        _nextResumeAttemptTime = Time.unscaledTime + 30f;
    }

    private void Update()
    {
        if (_awaitingGpsForRoute && !string.IsNullOrWhiteSpace(_pendingDestinationQuery) &&
            Time.unscaledTime >= _nextResumeAttemptTime)
            TryResumePendingRoute();
    }

    public void ToggleListening()
    {
        if (_recognizer == null)
            return;

        if (_recognizer.IsListening)
            CancelUserListen();
        else
            RequestUserListen();
    }

    /// <summary>One-time auto-listen when voice-first mode is enabled at app start.</summary>
    public bool TryStartInitialVoiceFirstListen()
    {
        if (_initialVoiceFirstListenDone || _settings == null || !_settings.VoiceFirstMode)
            return false;

        _initialVoiceFirstListenDone = true;
        IsPaused = false;
        RequestUserListen(allowIntentUi: true);
        return true;
    }

    public void StartDestinationListening() => RequestUserListen();

    public void RequestUserListen(bool allowIntentUi = true)
    {
        IsPaused = false;
        _userRequestedListen = true;
        StartListeningAutoLanguage(allowIntentUi);
    }

    public void CancelUserListen()
    {
        _userRequestedListen = false;
        _recognizer?.StopListening();
    }

    private void StartListeningAutoLanguage(bool allowIntentUi = true)
    {
        if (_recognizer == null)
            return;

#if UNITY_ANDROID && !UNITY_EDITOR
        if (!AndroidSpeechRecognizer.HasMicrophonePermission())
        {
            AndroidSpeechRecognizer.RequestMicrophonePermission();
            LastRecognitionError = "Microphone permission required";
            _userRequestedListen = false;
            return;
        }
#endif

        string lang = ResolveListeningLocale();
        LastRecognitionError = string.Empty;
        IsProcessing = false;
        _recognizer.StartListening(lang, allowIntentUi);
    }

    private string ResolveListeningLocale()
    {
        string pref = _settings != null ? _settings.PreferredVoiceLanguage : "auto";
        if (string.Equals(pref, "kn", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pref, "kn-in", StringComparison.OrdinalIgnoreCase))
            return "kn-IN";
        if (string.Equals(pref, "en", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pref, "en-in", StringComparison.OrdinalIgnoreCase))
            return "en-IN";

        // Auto: use last detected language so TTS/ASR stay aligned.
        return _activeLanguage == VoiceLanguage.Kannada ? "kn-IN" : "en-IN";
    }

    private void OnPhrase(string phrase)
    {
        IsProcessing = true;
        LastRecognitionError = string.Empty;

        string locale = _recognizer != null ? _recognizer.LastRequestedLanguageCode : null;
        VoiceIntent intent = VoiceIntentRecognizer.Recognize(phrase, locale);
        LastIntent = intent;
        if (intent.language != VoiceLanguage.Unknown)
            _activeLanguage = intent.language;
        ApplyDetectedLanguage(intent.language);
        IntentRecognized?.Invoke(intent);
        _eval?.RecordVoiceCommand(phrase, intent.type != VoiceIntentType.None);
        HandleIntent(intent);
        IsProcessing = false;
        _userRequestedListen = false;
    }

    private void ApplyDetectedLanguage(VoiceLanguage language)
    {
        if (_settings == null || language == VoiceLanguage.Unknown)
            return;

        // Keep "auto" preference; only pin language when user explicitly set en/kn.
        string pref = _settings.PreferredVoiceLanguage ?? "auto";
        if (string.Equals(pref, "auto", StringComparison.OrdinalIgnoreCase))
            return;

        string code = language == VoiceLanguage.Kannada ? "kn" : "en";
        if (_settings.PreferredVoiceLanguage != code)
            _settings.SetPreferredVoiceLanguage(code);
    }

    private void OnRecognitionError(string error)
    {
        IsProcessing = false;
        LastRecognitionError = error ?? string.Empty;
        if (_settings != null && _settings.DebugVisualization)
            Debug.LogWarning($"[Voice] {error}");

        if (!string.IsNullOrWhiteSpace(error) &&
            error.IndexOf("permission", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            Speak(_activeLanguage == VoiceLanguage.Kannada
                ? "ಮೈಕ್ರೋಫೋನ್ ಅನುಮತಿ ಅಗತ್ಯ."
                : "Microphone permission is required.", _activeLanguage);
        }
        else if (!string.IsNullOrWhiteSpace(error) &&
                 error.IndexOf("Install Google", StringComparison.OrdinalIgnoreCase) >= 0)
        {
            Speak(_activeLanguage == VoiceLanguage.Kannada
                ? "ಧ್ವನಿ ಸೇವೆ ಲಭ್ಯವಿಲ್ಲ. ಗಮ್ಯಸ್ಥಾನವನ್ನು ಟೈಪ್ ಮಾಡಿ."
                : "Speech unavailable. Type your destination instead.", _activeLanguage);
        }

        _userRequestedListen = false;
    }

    private void HandleIntent(VoiceIntent intent)
    {
        bool success = true;

        switch (intent.type)
        {
            case VoiceIntentType.Stop:
                IsPaused = true;
                _orchestrator?.SetPaused(true);
                break;

            case VoiceIntentType.Resume:
                IsPaused = false;
                _orchestrator?.SetPaused(false);
                break;

            case VoiceIntentType.Repeat:
                _orchestrator?.RepeatLastGuidance();
                return;

            case VoiceIntentType.GoLeft:
            case VoiceIntentType.GoRight:
                _orchestrator?.ApplyVoiceSteer(intent.type);
                break;

            case VoiceIntentType.NearestHospital:
            case VoiceIntentType.NearestAtm:
            case VoiceIntentType.NearestPharmacy:
            case VoiceIntentType.NearestBusStop:
            case VoiceIntentType.NearestRailway:
            case VoiceIntentType.GoHome:
            case VoiceIntentType.CustomDestination:
            case VoiceIntentType.StartNavigation:
                BeginDestinationFlow(intent);
                break;

            default:
                success = false;
                break;
        }

        string reply = VoiceIntentRecognizer.ReplyForIntent(intent, success);
        LastReply = reply;
        if (intent.type != VoiceIntentType.CustomDestination &&
            intent.type != VoiceIntentType.NearestHospital &&
            intent.type != VoiceIntentType.GoHome &&
            intent.type != VoiceIntentType.NearestAtm &&
            intent.type != VoiceIntentType.NearestPharmacy &&
            intent.type != VoiceIntentType.NearestBusStop &&
            intent.type != VoiceIntentType.NearestRailway)
            Speak(reply, intent.language);
    }

    private void BeginDestinationFlow(VoiceIntent intent)
    {
        string query = !string.IsNullOrWhiteSpace(intent.destinationQuery)
            ? intent.destinationQuery
            : (_settings != null ? _settings.DestinationQuery : "hospital");

        _pendingDestinationQuery = query;
        _routeFailed = false;
        _eval?.RecordDestination(query);

        Speak(VoiceIntentRecognizer.ProgressMessage("searching", intent.language), intent.language);

        bool inArScene = SceneManager.GetActiveScene().name == "ARNavigationScene";
        if (!inArScene && AppManager.Instance != null)
            AppManager.Instance.StartNavigation();

        if (_orchestrator != null && _orchestrator.TryStartVoiceNavigation(query, intent.language))
        {
            _awaitingGpsForRoute = false;
            return;
        }

        _awaitingGpsForRoute = true;
        Speak(VoiceIntentRecognizer.ProgressMessage("gps_wait", intent.language), intent.language);
    }

    private void TryResumePendingRoute()
    {
        if (_orchestrator == null || string.IsNullOrWhiteSpace(_pendingDestinationQuery))
            return;

        if (_orchestrator.TryStartVoiceNavigation(_pendingDestinationQuery, _activeLanguage))
        {
            _awaitingGpsForRoute = false;
            _pendingDestinationQuery = null;
        }
    }

    private void OnDestinationSelected(SavedPlace place)
    {
        if (place == null || _orchestrator == null)
            return;

        Speak(VoiceIntentRecognizer.ProgressMessage("routing", _activeLanguage), _activeLanguage);

        bool ok = _orchestrator.StartRouteToPlace(place);
        var intent = LastIntent ?? new VoiceIntent { language = _activeLanguage };
        if (ok)
        {
            _awaitingGpsForRoute = false;
            _pendingDestinationQuery = null;
            return;
        }

        string reply = VoiceIntentRecognizer.ReplyForIntent(intent, false);
        LastReply = reply;
        Speak(reply, intent.language);
    }

    public void ResetRouteFailureState() => _routeFailed = false;

    public void Speak(string text, VoiceLanguage language)
    {
        if (_audio == null || string.IsNullOrWhiteSpace(text))
            return;

        _audio.SetLanguage(language == VoiceLanguage.Kannada ? "kn-IN" : "en-IN");
        _audio.Speak(text, 1.5f);
    }
}
