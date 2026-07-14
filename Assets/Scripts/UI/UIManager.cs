using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class UIManager : MonoBehaviour
{
    private static class Theme
    {
        public static readonly Color BgDark = new Color(0.02f, 0.02f, 0.05f, 1f);
        public static readonly Color Panel = new Color(0.07f, 0.08f, 0.12f, 0.96f);
        public static readonly Color AccentSafe = new Color(0.2f, 0.92f, 0.45f, 1f);
        public static readonly Color AccentCaution = new Color(1f, 0.82f, 0.15f, 1f);
        public static readonly Color AccentDanger = new Color(1f, 0.22f, 0.22f, 1f);
        public static readonly Color AccentPrimary = new Color(0.15f, 0.55f, 1f, 1f);
        public static readonly Color TextMuted = new Color(0.72f, 0.74f, 0.8f, 1f);
        public static readonly Color BarTrack = new Color(0.14f, 0.15f, 0.2f, 1f);
    }

    private SettingsManager _settings;
    private PerformanceManager _perf;

    private Canvas _canvas;
    private GameObject _root;
    private RawImage _cameraPreview;

    private GameObject _splashPanel;
    private GameObject _menuPanel;
    private GameObject _arHudPanel;
    private GameObject _settingsPanel;
    private GameObject _evalPanel;

    private TextMeshProUGUI _riskText;
    private Image _riskBarFill;
    private TextMeshProUGUI _fpsText;
    private TextMeshProUGUI _statusText;
    private TextMeshProUGUI _arStatusText;
    private TextMeshProUGUI _evalMetricsText;
    private TextMeshProUGUI _menuVoiceChip;
    private TextMeshProUGUI _turnInstructionText;
    private TextMeshProUGUI _turnMetaText;
    private TextMeshProUGUI _voiceStatusText;
    private TextMeshProUGUI _voiceLastCommandText;
    private TextMeshProUGUI _audioStatusText;
    private TextMeshProUGUI _devDebugText;
    private GameObject _devPanel;
    private Button _devToggleBtn;
    private TextMeshProUGUI _modeBadgeText;
    private TextMeshProUGUI _appModeLabel;
    private Image _voiceMicIcon;
    private TextMeshProUGUI _voiceLangBadge;
    private TextMeshProUGUI _orsKeyWarning;
    private Button _menuVoiceMicBtn;
    private TMP_InputField _menuDestinationField;
    private float _fontScale = 1f;
    private string _toastMessage = string.Empty;
    private float _toastUntilTime;

    private const float ScreenPad = 24f;
    private const float TopBarHeight = 120f;
    private const float VoiceBarHeight = 160f;

    public BoundingBoxRenderer BoxRenderer { get; private set; }
    public RectTransform HudRoot { get; private set; }
    public RectTransform MapHudRoot { get; private set; }

    private void Awake()
    {
        _settings = UnityEngine.Object.FindAnyObjectByType<SettingsManager>();
        _perf = UnityEngine.Object.FindAnyObjectByType<PerformanceManager>();
        BuildUi();
        DontDestroyOnLoad(_root);
        if (_settings != null)
            _settings.AppModeChanged += OnAppModeChanged;
        ApplyAppModeVisuals(_settings != null ? _settings.CurrentAppMode : AppMode.Presentation);
    }

    private void OnDestroy()
    {
        if (_settings != null)
            _settings.AppModeChanged -= OnAppModeChanged;
    }

    private void OnAppModeChanged(AppMode mode) => ApplyAppModeVisuals(mode);

    private void Update()
    {
        if (_fpsText != null && _perf != null && _devPanel != null && _devPanel.activeSelf)
            _fpsText.text = $"FPS: {_perf.SmoothedFps:0}";

        RefreshVoiceAudioStatus();
    }

    public void OnSceneChanged(string sceneName)
    {
        SetActivePanel(_splashPanel, sceneName == "SplashScene");
        SetActivePanel(_menuPanel, sceneName == "MainMenuScene");
        SetActivePanel(_arHudPanel, sceneName == "ARNavigationScene");
        SetActivePanel(_settingsPanel, sceneName == "SettingsScene");
        SetActivePanel(_evalPanel, sceneName == "EvaluationScene");
        RefreshMenuVoiceChip();
        RefreshOrsKeyWarning();

        if (sceneName == "ARNavigationScene" && MapHudRoot != null)
        {
            var overlay = MapHudRoot.parent != null ? MapHudRoot.parent.Find("DetectionOverlay") : null;
            int target = overlay != null ? overlay.GetSiblingIndex() : MapHudRoot.parent.childCount - 1;
            MapHudRoot.SetSiblingIndex(Mathf.Max(1, target - 1));
        }

        if (sceneName == "EvaluationScene")
        {
            var eval = EvaluationMetricsCollector.Instance;
            if (eval != null)
            {
                string metrics = eval.BuildDashboardText();
                UpdateEvaluationMetrics(metrics, eval.Latest);
            }
        }

        ApplyAppModeVisuals(_settings != null ? _settings.CurrentAppMode : AppMode.Presentation);
    }

    public void ApplyAppModeVisuals(AppMode mode)
    {
        bool showBoxes = mode != AppMode.Presentation && (_settings == null || _settings.DebugVisualization);
        bool showDev = mode == AppMode.Developer;
        bool showResearchHud = mode == AppMode.Research || mode == AppMode.Developer;

        if (BoxRenderer != null && BoxRenderer.detectionPanel != null)
            BoxRenderer.detectionPanel.gameObject.SetActive(showBoxes);

        if (_devToggleBtn != null)
            _devToggleBtn.gameObject.SetActive(showDev || mode == AppMode.Research);

        if (_devPanel != null && !showDev)
            _devPanel.SetActive(false);

        if (_modeBadgeText != null)
        {
            _modeBadgeText.text = mode switch
            {
                AppMode.Research => "RESEARCH",
                AppMode.Developer => "DEV",
                _ => "DEMO"
            };
            _modeBadgeText.color = mode switch
            {
                AppMode.Research => Theme.AccentCaution,
                AppMode.Developer => Theme.AccentPrimary,
                _ => Theme.AccentSafe
            };
        }

        if (_appModeLabel != null)
            _appModeLabel.text = $"App Mode: {mode}";

        if (_riskText != null)
            _riskText.gameObject.SetActive(true);

        if (_fpsText != null && !showResearchHud && !showDev)
            _fpsText.text = string.Empty;

        if (_devPanel != null && mode == AppMode.Presentation)
            _devPanel.SetActive(false);

        _ = showResearchHud;
    }

    public void ShowSplash(bool show) => SetActivePanel(_splashPanel, show);

    public void SetRisk(RiskLevel level, float ttcSeconds, float uncertainty, int obstacles)
    {
        if (_riskText == null)
            return;

        string label = level switch
        {
            RiskLevel.Critical => "DANGER",
            RiskLevel.High => "STOP",
            RiskLevel.Medium => "CAUTION",
            RiskLevel.Low => "LOW",
            _ => "SAFE"
        };

        string ttc = ttcSeconds > 999f ? "—" : $"{ttcSeconds:0.0}s";
        _riskText.text = $"{label}  ·  TTC {ttc}  ·  {obstacles} ahead";

        Color color = level switch
        {
            RiskLevel.Critical => Theme.AccentDanger,
            RiskLevel.High => Theme.AccentDanger,
            RiskLevel.Medium => Theme.AccentCaution,
            RiskLevel.Low => Theme.AccentSafe,
            _ => Theme.AccentSafe
        };
        _riskText.color = color;

        if (_riskBarFill != null)
        {
            float fill = level switch
            {
                RiskLevel.Critical => 1f,
                RiskLevel.High => 0.85f,
                RiskLevel.Medium => 0.55f,
                RiskLevel.Low => 0.3f,
                _ => 0.12f
            };
            var rt = _riskBarFill.rectTransform;
            rt.anchorMax = new Vector2(fill, 1f);
            _riskBarFill.color = color;
        }
    }

    public void SetNavigationStatus(string text) => SetStatus(text);

    public void UpdateNavigationHud(NavigationState state)
    {
        if (state == null)
            return;

        if (_turnInstructionText != null)
        {
            string turn = state.NextInstructionText;
            if (state.status == RouteStatus.Rerouting)
                turn = "Recalculating route…";
            else if (state.status == RouteStatus.Arrived)
                turn = "You have arrived";
            else if (state.status == RouteStatus.Error)
                turn = state.statusMessage;
            else if (!state.HasActiveRoute && !string.IsNullOrWhiteSpace(state.statusMessage))
                turn = state.statusMessage;

            _turnInstructionText.text = turn;
        }

        if (_turnMetaText != null)
        {
            if (state.HasActiveRoute)
            {
                float etaMin = state.etaSeconds / 60f;
                _turnMetaText.text = $"{state.route.destinationName}  ·  {state.remainingDistanceMeters:0} m  ·  ETA {etaMin:0} min";
            }
            else
            {
                _turnMetaText.text = state.status switch
                {
                    RouteStatus.Searching => "Searching destination…",
                    RouteStatus.Routing => "Computing walking route…",
                    RouteStatus.Rerouting => "Updating route…",
                    RouteStatus.Error => string.IsNullOrWhiteSpace(state.statusMessage)
                        ? "Navigation unavailable — check connection"
                        : state.statusMessage,
                    _ => "Awaiting route"
                };
            }
        }

        if (_arStatusText != null && _arHudPanel != null && _arHudPanel.activeInHierarchy)
        {
            string compact = state.HasActiveRoute
                ? $"{state.remainingDistanceMeters:0}m · dev {state.routeDeviationMeters:0}m"
                : (state.statusMessage ?? string.Empty);
            if (!string.IsNullOrWhiteSpace(compact))
                _arStatusText.text = compact;
        }
    }

    public void SetVoiceStatus(bool listening, string languageCode, string lastCommand, bool voiceFirst,
        bool processing = false, string errorMessage = null)
    {
        if (_voiceMicIcon != null)
        {
            if (!string.IsNullOrWhiteSpace(errorMessage))
                _voiceMicIcon.color = Theme.AccentDanger;
            else if (processing)
                _voiceMicIcon.color = Theme.AccentCaution;
            else
                _voiceMicIcon.color = listening ? Theme.AccentSafe : Color.white;
        }

        if (_voiceStatusText != null)
        {
            if (!string.IsNullOrWhiteSpace(errorMessage))
                _voiceStatusText.text = SanitizeVoiceError(errorMessage);
            else if (processing)
                _voiceStatusText.text = "Processing…";
            else if (listening)
                _voiceStatusText.text = voiceFirst ? "Listening… (Voice-first)" : "Listening…";
            else
                _voiceStatusText.text = voiceFirst ? "Voice-first — tap mic to speak" : "Tap mic to speak";
        }

        if (_voiceLangBadge != null)
            _voiceLangBadge.text = languageCode == "kn" ? "KN" : "EN";

        if (_voiceLastCommandText != null && !string.IsNullOrWhiteSpace(lastCommand))
            _voiceLastCommandText.text = $"\"{lastCommand}\"";
    }

    public void SetAudioGuidanceStatus(bool ready, string statusLabel, bool usingFallback)
    {
        if (_audioStatusText == null)
            return;

        _audioStatusText.text = usingFallback
            ? $"Audio: beep fallback — {statusLabel}"
            : ready ? "Audio: TTS ready" : $"Audio: {statusLabel}";
        _audioStatusText.color = ready && !usingFallback ? Theme.AccentSafe : Theme.AccentCaution;
    }

    public void SetDeveloperDebug(string text)
    {
        if (_devDebugText != null)
            _devDebugText.text = text ?? string.Empty;

        if (_settings != null && _settings.ShowDeveloperOverlay && _devPanel != null && !_devPanel.activeSelf)
            _devPanel.SetActive(true);
    }

    public void ApplyAccessibility(bool highContrast, bool largeFonts)
    {
        _fontScale = largeFonts ? 1.35f : 1f;
        if (highContrast)
        {
            ApplyPanelBg(_menuPanel, Color.black);
            ApplyPanelBg(_settingsPanel, Color.black);
            ApplyPanelBg(_evalPanel, Color.black);
        }
        RefreshFontSizes();
    }

    private static void ApplyPanelBg(GameObject panel, Color color)
    {
        if (panel == null) return;
        var img = panel.GetComponent<Image>();
        if (img != null) img.color = color;
    }

    private void RefreshFontSizes()
    {
        float s = _fontScale;
        if (_riskText != null) _riskText.fontSize = 28f * s;
        if (_fpsText != null) _fpsText.fontSize = 22f * s;
        if (_arStatusText != null) _arStatusText.fontSize = 20f * s;
        if (_turnInstructionText != null) _turnInstructionText.fontSize = 30f * s;
        if (_turnMetaText != null) _turnMetaText.fontSize = 22f * s;
        if (_voiceStatusText != null) _voiceStatusText.fontSize = 24f * s;
        if (_audioStatusText != null) _audioStatusText.fontSize = 20f * s;
    }

    private void RefreshVoiceAudioStatus()
    {
        var voice = UnityEngine.Object.FindAnyObjectByType<VoiceAssistantManager>();
        var audio = UnityEngine.Object.FindAnyObjectByType<AudioGuidanceManager>();
        var speech = UnityEngine.Object.FindAnyObjectByType<AndroidSpeechRecognizer>();

        bool listening = speech != null && speech.IsListening;
        bool processing = voice != null && voice.IsProcessing;
        string lang = _settings != null ? _settings.PreferredVoiceLanguage : "en";
        bool voiceFirst = _settings != null && _settings.VoiceFirstMode;
        string lastCmd = voice?.LastIntent?.rawPhrase ?? string.Empty;
        string voiceError = SanitizeVoiceError(!string.IsNullOrWhiteSpace(voice?.LastRecognitionError)
            ? voice.LastRecognitionError
            : speech?.LastError);

#if UNITY_ANDROID && !UNITY_EDITOR
        if (!AndroidSpeechRecognizer.HasMicrophonePermission())
            voiceError = "Microphone permission denied";
#endif

        if (_menuPanel != null && _menuPanel.activeInHierarchy)
        {
            RefreshMenuVoiceChip(listening, processing, lang, voiceFirst, voiceError);
            if (_menuVoiceMicBtn != null)
            {
                var micImg = _menuVoiceMicBtn.GetComponent<Image>();
                if (micImg != null)
                {
                    if (!string.IsNullOrWhiteSpace(voiceError))
                        micImg.color = new Color(0.55f, 0.12f, 0.12f, 0.98f);
                    else if (processing)
                        micImg.color = new Color(0.55f, 0.45f, 0.1f, 0.98f);
                    else
                        micImg.color = listening
                            ? new Color(0.12f, 0.55f, 0.28f, 1f)
                            : new Color(0.1f, 0.42f, 0.22f, 0.98f);
                }
            }
        }
        else if (_arHudPanel != null && _arHudPanel.activeInHierarchy)
            SetVoiceStatus(listening, lang, lastCmd, voiceFirst, processing, voiceError);

        if (audio != null)
        {
            bool ready = audio.IsReady;
            string label = audio.GetStatusLabel();
            bool fallback = !ready || !string.IsNullOrEmpty(audio.LastError);
            SetAudioGuidanceStatus(ready, label, fallback && (_settings == null || _settings.AudioEnabled));
        }
    }

    private void RefreshMenuVoiceChip(bool listening, bool processing, string lang, bool voiceFirst, string voiceError)
    {
        if (_menuVoiceChip == null)
            return;

        var audio = UnityEngine.Object.FindAnyObjectByType<AudioGuidanceManager>();
        string tts = audio != null ? (audio.IsReady ? "TTS ✓" : "TTS ✗") : "TTS —";

        if (!string.IsNullOrWhiteSpace(voiceError))
            _menuVoiceChip.text = $"⚠ {voiceError}  ·  {tts}";
        else if (processing)
            _menuVoiceChip.text = $"Processing… ({lang.ToUpperInvariant()})  ·  {tts}";
        else if (listening)
            _menuVoiceChip.text = $"🎤 Listening ({lang.ToUpperInvariant()})  ·  {tts}";
        else
            _menuVoiceChip.text = voiceFirst
                ? $"Voice-first ({lang.ToUpperInvariant()})  ·  {tts}"
                : $"Voice ready ({lang.ToUpperInvariant()})  ·  {tts}";

        _menuVoiceChip.color = !string.IsNullOrWhiteSpace(voiceError)
            ? Theme.AccentCaution
            : listening || processing ? Theme.AccentSafe : Theme.TextMuted;
    }

    private static string SanitizeVoiceError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return string.Empty;

        if (error.IndexOf("NoSuchMethodError", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("java.lang.", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("android.", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("JNI", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("at com.", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("at android.", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Voice unavailable — tap mic to retry";

        if (error.Length > 100)
            return "Voice error — tap mic to retry";

        return error;
    }

    private void RefreshMenuVoiceChip()
    {
        var speech = UnityEngine.Object.FindAnyObjectByType<AndroidSpeechRecognizer>();
        var voice = UnityEngine.Object.FindAnyObjectByType<VoiceAssistantManager>();
        bool listening = speech != null && speech.IsListening;
        bool processing = voice != null && voice.IsProcessing;
        string lang = _settings != null ? _settings.PreferredVoiceLanguage : "en";
        bool voiceFirst = _settings != null && _settings.VoiceFirstMode;
        string voiceError = SanitizeVoiceError(voice?.LastRecognitionError ?? speech?.LastError);
        RefreshMenuVoiceChip(listening, processing, lang, voiceFirst, voiceError);
    }

    private void RefreshOrsKeyWarning()
    {
        if (_orsKeyWarning == null)
            return;

        bool hasOrsKey = _settings != null && _settings.HasPremiumRoutingKey;
        _orsKeyWarning.gameObject.SetActive(true);
        _orsKeyWarning.color = hasOrsKey ? Theme.TextMuted : Theme.AccentSafe;
        _orsKeyWarning.text = hasOrsKey
            ? "OpenRouteService key set — premium routing active. Free OSM services used as fallback."
            : "Free navigation (OpenStreetMap) — Nominatim search + OSRM walking routes. No API key needed.";
    }

    public void ShowToast(string message, float seconds = 4f)
    {
        _toastMessage = message ?? string.Empty;
        _toastUntilTime = Time.unscaledTime + Mathf.Max(1f, seconds);
        if (_menuPanel != null && _menuPanel.activeInHierarchy)
            SetStatus(_toastMessage);
    }

    public void SetStatus(string text)
    {
        string t = text ?? string.Empty;
        if (_menuPanel != null && _menuPanel.activeInHierarchy &&
            !string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime < _toastUntilTime)
            t = _toastMessage;

        if (_splashPanel != null && _splashPanel.activeInHierarchy && _statusText != null)
            _statusText.text = t;

        if (_menuPanel != null && _menuPanel.activeInHierarchy && _menuVoiceChip != null &&
            !string.IsNullOrEmpty(_toastMessage) && Time.unscaledTime < _toastUntilTime)
        {
            _menuVoiceChip.text = _toastMessage;
            _menuVoiceChip.color = Theme.AccentCaution;
        }
    }

    public void UpdateEvaluationMetrics(string metrics, EvaluationSnapshot snapshot = null)
    {
        if (_evalMetricsText != null)
            _evalMetricsText.text = metrics ?? string.Empty;

        if (snapshot != null)
            UpdateEvaluationBars(snapshot);
    }

    private Image _fpsBar;
    private Image _inferenceBar;
    private Image _syncBar;
    private Image _riskBar;
    private Image _navBar;
    private Image _voiceBar;
    private TextMeshProUGUI _syncGradeText;
    private LoggingManager _loggingRef;

    private void UpdateEvaluationBars(EvaluationSnapshot s)
    {
        SetBarFill(_fpsBar, Mathf.Clamp01(s.fps / 30f));
        SetBarFill(_inferenceBar, Mathf.Clamp01(s.inferenceMs / 150f));
        float syncFill = s.syncOffsetMs > 0f
            ? Mathf.Clamp01(1f - s.syncOffsetMs / CameraFrameSyncMonitor.StaleThresholdMs)
            : 0f;
        SetBarFill(_syncBar, syncFill);
        if (_syncBar != null)
            _syncBar.color = CameraFrameSyncMonitor.SyncGradeColor(s.syncQualityGrade);
        SetBarFill(_riskBar, s.riskScore);
        SetBarFill(_navBar, s.trackedCount > 0 ? Mathf.Clamp01(s.trackedCount / 10f) : 0f);
        SetBarFill(_voiceBar, s.voiceCommands > 0 ? Mathf.Clamp01((float)s.voiceIntentHits / s.voiceCommands) : 0f);

        if (_syncGradeText != null)
        {
            _syncGradeText.text = string.IsNullOrEmpty(s.syncQualityGrade) || s.syncQualityGrade == "—"
                ? "Sync: awaiting AR frames"
                : $"Sync: {s.syncQualityGrade} ({s.syncOffsetMs:0.0}ms)";
            _syncGradeText.color = CameraFrameSyncMonitor.SyncGradeColor(s.syncQualityGrade);
        }
    }

    private static void SetBarFill(Image bar, float value01)
    {
        if (bar == null) return;
        var rt = bar.rectTransform;
        rt.anchorMax = new Vector2(Mathf.Clamp01(value01), 1f);
    }

    private Image CreateMetricBar(Transform parent, string label, Vector2 anchor, Color color)
    {
        var row = new GameObject("Bar_" + label, typeof(RectTransform));
        row.transform.SetParent(parent, false);
        var rt = (RectTransform)row.transform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(880, 40);

        var lbl = CreateText(row.transform, label, 22, FontStyles.Bold, TextAlignmentOptions.Left);
        lbl.rectTransform.anchorMin = new Vector2(0, 0.5f);
        lbl.rectTransform.anchorMax = new Vector2(0.32f, 0.5f);
        lbl.rectTransform.offsetMin = Vector2.zero;
        lbl.rectTransform.offsetMax = Vector2.zero;
        lbl.color = Theme.TextMuted;

        var track = new GameObject("Track", typeof(RectTransform), typeof(Image));
        track.transform.SetParent(row.transform, false);
        var trt = (RectTransform)track.transform;
        trt.anchorMin = new Vector2(0.34f, 0.2f);
        trt.anchorMax = new Vector2(1f, 0.8f);
        trt.offsetMin = Vector2.zero;
        trt.offsetMax = Vector2.zero;
        track.GetComponent<Image>().color = Theme.BarTrack;

        var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(track.transform, false);
        var frt = (RectTransform)fill.transform;
        frt.anchorMin = Vector2.zero;
        frt.anchorMax = new Vector2(0.5f, 1f);
        frt.offsetMin = Vector2.zero;
        frt.offsetMax = Vector2.zero;
        fill.GetComponent<Image>().color = color;
        return fill.GetComponent<Image>();
    }

    public void SetCameraPreview(Texture texture, bool active)
    {
        if (_cameraPreview == null)
            return;

        if (active)
        {
            _cameraPreview.texture = texture;
            if (!_cameraPreview.enabled)
                _cameraPreview.enabled = true;
        }
        else
        {
            if (_cameraPreview.enabled)
                _cameraPreview.enabled = false;
            _cameraPreview.texture = null;
        }
    }

    private void BuildUi()
    {
        _root = new GameObject("[UI]");
        _canvas = _root.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.sortingOrder = short.MaxValue;

        var scaler = _root.AddComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 1920);
        scaler.matchWidthOrHeight = 0.5f;
        _root.AddComponent<GraphicRaycaster>();

        _splashPanel = CreatePanel("SplashPanel");
        _menuPanel = CreatePanel("MenuPanel");
        _arHudPanel = CreatePanel("ARHudPanel");
        _settingsPanel = CreatePanel("SettingsPanel");
        _evalPanel = CreatePanel("EvaluationPanel");

        BuildSplash(_splashPanel);
        BuildMenu(_menuPanel);
        BuildArHud(_arHudPanel);
        BuildSettings(_settingsPanel);
        BuildEvaluation(_evalPanel);

        OnSceneChanged(UnityEngine.SceneManagement.SceneManager.GetActiveScene().name);
    }

    private GameObject CreatePanel(string name)
    {
        var go = new GameObject(name, typeof(RectTransform));
        go.transform.SetParent(_root.transform, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = Vector2.zero;
        rt.anchorMax = Vector2.one;
        rt.offsetMin = Vector2.zero;
        rt.offsetMax = Vector2.zero;
        return go;
    }

    private void BuildSplash(GameObject panel)
    {
        var bg = panel.AddComponent<Image>();
        bg.color = Theme.BgDark;

        var accent = CreateAccentBar(panel.transform, 0.72f);

        var title = CreateText(panel.transform, "SmartGuide AI", 58, FontStyles.Bold);
        title.rectTransform.anchorMin = new Vector2(0.5f, 0.62f);
        title.rectTransform.anchorMax = new Vector2(0.5f, 0.62f);
        title.color = Theme.AccentSafe;

        var sub = CreateText(panel.transform, "Initializing assistive navigation…", 26, FontStyles.Normal);
        sub.rectTransform.anchorMin = new Vector2(0.5f, 0.52f);
        sub.rectTransform.anchorMax = new Vector2(0.5f, 0.52f);
        sub.rectTransform.anchoredPosition = new Vector2(0, -20);
        sub.color = Theme.TextMuted;
        _statusText = sub;

        _ = accent;
    }

    private void BuildMenu(GameObject panel)
    {
        var bg = panel.AddComponent<Image>();
        bg.color = Theme.BgDark;

        var title = CreateText(panel.transform, "SmartGuide AI", 48, FontStyles.Bold);
        title.rectTransform.anchorMin = new Vector2(0.5f, 0.84f);
        title.rectTransform.anchorMax = new Vector2(0.5f, 0.84f);
        title.color = Theme.AccentSafe;

        var subtitle = CreateText(panel.transform, "Predictive AR navigation for visually impaired users", 22, FontStyles.Normal);
        subtitle.rectTransform.anchorMin = new Vector2(0.5f, 0.78f);
        subtitle.rectTransform.anchorMax = new Vector2(0.5f, 0.78f);
        subtitle.rectTransform.sizeDelta = new Vector2(900, 80);
        subtitle.color = Theme.TextMuted;

        _menuVoiceChip = CreateText(panel.transform, "Voice ready", 22, FontStyles.Bold);
        _menuVoiceChip.rectTransform.anchorMin = new Vector2(0.5f, 0.68f);
        _menuVoiceChip.rectTransform.anchorMax = new Vector2(0.5f, 0.68f);
        _menuVoiceChip.rectTransform.sizeDelta = new Vector2(900, 50);
        _menuVoiceChip.color = Theme.TextMuted;

        _menuVoiceMicBtn = CreateVoiceMicButton(panel.transform, new Vector2(0.5f, 0.56f), () => AppManager.Instance.StartVoiceDestinationFlow());
        var micRt = _menuVoiceMicBtn.GetComponent<RectTransform>();
        micRt.sizeDelta = new Vector2(176, 176);

        var micHint = CreateText(panel.transform, "Tap mic · say destination · or type below", 20, FontStyles.Italic);
        micHint.rectTransform.anchorMin = new Vector2(0.5f, 0.48f);
        micHint.rectTransform.anchorMax = new Vector2(0.5f, 0.48f);
        micHint.rectTransform.sizeDelta = new Vector2(900, 44);
        micHint.color = Theme.TextMuted;

        _menuDestinationField = CreateInputField(panel.transform, "Destination (type if voice unavailable)",
            new Vector2(0.5f, 0.40f),
            _settings != null ? _settings.DestinationQuery : "hospital",
            v => { if (_settings != null) _settings.SetDestinationQuery(v); });
        _menuDestinationField.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 72);

        var startBtn = CreatePrimaryButton(panel.transform, "Start Navigation", new Vector2(0.5f, 0.30f), () =>
        {
            string query = _menuDestinationField != null ? _menuDestinationField.text : null;
            if (!string.IsNullOrWhiteSpace(query) && _settings != null)
                _settings.SetDestinationQuery(query.Trim());
            AppManager.Instance.StartNavigation();
        });
        startBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 110);

        CreateButton(panel.transform, "Settings", new Vector2(0.5f, 0.18f), () => AppManager.Instance.OpenSettings());
        CreateButton(panel.transform, "Evaluation Dashboard", new Vector2(0.5f, 0.10f), () => AppManager.Instance.OpenEvaluation());

        var quitBtn = CreateButton(panel.transform, "Exit", new Vector2(0.5f, 0.03f), () => Application.Quit());
        quitBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(400, 72);
        var quitImg = quitBtn.GetComponent<Image>();
        if (quitImg != null) quitImg.color = new Color(0.08f, 0.08f, 0.1f, 0.8f);
    }

    private void BuildArHud(GameObject panel)
    {
        HudRoot = (RectTransform)panel.transform;

        var previewGo = new GameObject("CameraPreview", typeof(RectTransform), typeof(RawImage));
        previewGo.transform.SetParent(panel.transform, false);
        previewGo.transform.SetAsFirstSibling();
        var prt = (RectTransform)previewGo.transform;
        prt.anchorMin = Vector2.zero;
        prt.anchorMax = Vector2.one;
        prt.offsetMin = Vector2.zero;
        prt.offsetMax = Vector2.zero;
        _cameraPreview = previewGo.GetComponent<RawImage>();
        _cameraPreview.color = Color.black;
        _cameraPreview.raycastTarget = false;
        _cameraPreview.enabled = false;

        // Risk bar — top
        var topBar = new GameObject("RiskBar", typeof(RectTransform), typeof(Image));
        topBar.transform.SetParent(panel.transform, false);
        var topRt = (RectTransform)topBar.transform;
        topRt.anchorMin = new Vector2(0, 1);
        topRt.anchorMax = new Vector2(1, 1);
        topRt.pivot = new Vector2(0.5f, 1);
        topRt.sizeDelta = new Vector2(0, TopBarHeight);
        topBar.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.72f);

        var riskTrack = new GameObject("RiskTrack", typeof(RectTransform), typeof(Image));
        riskTrack.transform.SetParent(topBar.transform, false);
        var trackRt = (RectTransform)riskTrack.transform;
        trackRt.anchorMin = new Vector2(0, 0);
        trackRt.anchorMax = new Vector2(1, 0);
        trackRt.pivot = new Vector2(0.5f, 0);
        trackRt.sizeDelta = new Vector2(-48, 8);
        trackRt.anchoredPosition = new Vector2(0, 10);
        riskTrack.GetComponent<Image>().color = Theme.BarTrack;

        var riskFill = new GameObject("RiskFill", typeof(RectTransform), typeof(Image));
        riskFill.transform.SetParent(riskTrack.transform, false);
        var fillRt = (RectTransform)riskFill.transform;
        fillRt.anchorMin = Vector2.zero;
        fillRt.anchorMax = new Vector2(0.15f, 1f);
        fillRt.offsetMin = Vector2.zero;
        fillRt.offsetMax = Vector2.zero;
        _riskBarFill = riskFill.GetComponent<Image>();
        _riskBarFill.color = Theme.AccentSafe;

        _riskText = CreateText(topBar.transform, "SAFE", 28, FontStyles.Bold, TextAlignmentOptions.Left);
        _riskText.rectTransform.anchorMin = new Vector2(0, 0.35f);
        _riskText.rectTransform.anchorMax = new Vector2(1, 1);
        _riskText.rectTransform.offsetMin = new Vector2(24, 0);
        _riskText.rectTransform.offsetMax = new Vector2(-24, -8);
        _riskText.color = Theme.AccentSafe;

        _arStatusText = CreateText(topBar.transform, string.Empty, 20, FontStyles.Normal, TextAlignmentOptions.Right);
        _arStatusText.rectTransform.anchorMin = new Vector2(0, 0);
        _arStatusText.rectTransform.anchorMax = new Vector2(1, 0.4f);
        _arStatusText.rectTransform.offsetMin = new Vector2(24, 8);
        _arStatusText.rectTransform.offsetMax = new Vector2(-24, 0);
        _arStatusText.color = Theme.TextMuted;

        // Mini-map container — top-right corner
        var mapContainer = new GameObject("MapHud", typeof(RectTransform), typeof(Image));
        mapContainer.transform.SetParent(panel.transform, false);
        MapHudRoot = (RectTransform)mapContainer.transform;
        MapHudRoot.anchorMin = new Vector2(1, 1);
        MapHudRoot.anchorMax = new Vector2(1, 1);
        MapHudRoot.pivot = new Vector2(1, 1);
        MapHudRoot.sizeDelta = new Vector2(280, 280);
        MapHudRoot.anchoredPosition = new Vector2(-ScreenPad, -(TopBarHeight + ScreenPad));
        mapContainer.GetComponent<Image>().color = new Color(0, 0, 0, 0.45f);
        mapContainer.GetComponent<Image>().raycastTarget = false;

        CreateTopRightBackButton(panel.transform, () => AppManager.Instance.BackToMenu());

        // Turn-by-turn card — above voice bar, clear of mini-map
        var turnCard = new GameObject("TurnCard", typeof(RectTransform), typeof(Image));
        turnCard.transform.SetParent(panel.transform, false);
        var turnRt = (RectTransform)turnCard.transform;
        turnRt.anchorMin = new Vector2(0, 0);
        turnRt.anchorMax = new Vector2(0, 0);
        turnRt.pivot = new Vector2(0, 0);
        turnRt.anchoredPosition = new Vector2(ScreenPad, VoiceBarHeight + ScreenPad);
        turnRt.sizeDelta = new Vector2(640, 120);
        turnCard.GetComponent<Image>().color = Theme.Panel;

        _turnInstructionText = CreateText(turnCard.transform, "Awaiting route", 30, FontStyles.Bold, TextAlignmentOptions.Left);
        _turnInstructionText.rectTransform.anchorMin = new Vector2(0, 0.45f);
        _turnInstructionText.rectTransform.anchorMax = new Vector2(1, 1);
        _turnInstructionText.rectTransform.offsetMin = new Vector2(20, 0);
        _turnInstructionText.rectTransform.offsetMax = new Vector2(-16, -8);

        _turnMetaText = CreateText(turnCard.transform, string.Empty, 22, FontStyles.Normal, TextAlignmentOptions.Left);
        _turnMetaText.rectTransform.anchorMin = new Vector2(0, 0);
        _turnMetaText.rectTransform.anchorMax = new Vector2(1, 0.45f);
        _turnMetaText.rectTransform.offsetMin = new Vector2(20, 8);
        _turnMetaText.rectTransform.offsetMax = new Vector2(-16, 0);
        _turnMetaText.color = Theme.TextMuted;

        // Voice control bar — bottom
        var voiceBar = new GameObject("VoiceBar", typeof(RectTransform), typeof(Image));
        voiceBar.transform.SetParent(panel.transform, false);
        var voiceRt = (RectTransform)voiceBar.transform;
        voiceRt.anchorMin = new Vector2(0, 0);
        voiceRt.anchorMax = new Vector2(1, 0);
        voiceRt.pivot = new Vector2(0.5f, 0);
        voiceRt.sizeDelta = new Vector2(0, VoiceBarHeight);
        voiceBar.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.78f);

        var micBtn = CreateVoiceMicButton(voiceBar.transform, new Vector2(0.12f, 0.58f), () => AppManager.Instance.ToggleVoiceListening());
        micBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(128, 128);
        _voiceMicIcon = micBtn.GetComponent<Image>();

        _voiceLangBadge = CreateText(voiceBar.transform, "EN", 22, FontStyles.Bold);
        _voiceLangBadge.rectTransform.anchorMin = new Vector2(0.24f, 0.58f);
        _voiceLangBadge.rectTransform.anchorMax = new Vector2(0.24f, 0.58f);
        _voiceLangBadge.rectTransform.sizeDelta = new Vector2(60, 50);
        _voiceLangBadge.color = Theme.AccentPrimary;

        _voiceStatusText = CreateText(voiceBar.transform, "Tap to speak", 24, FontStyles.Bold, TextAlignmentOptions.Left);
        _voiceStatusText.rectTransform.anchorMin = new Vector2(0.30f, 0.52f);
        _voiceStatusText.rectTransform.anchorMax = new Vector2(0.98f, 0.88f);
        _voiceStatusText.rectTransform.offsetMin = Vector2.zero;
        _voiceStatusText.rectTransform.offsetMax = Vector2.zero;

        _voiceLastCommandText = CreateText(voiceBar.transform, string.Empty, 20, FontStyles.Italic, TextAlignmentOptions.Left);
        _voiceLastCommandText.rectTransform.anchorMin = new Vector2(0.30f, 0.12f);
        _voiceLastCommandText.rectTransform.anchorMax = new Vector2(0.98f, 0.48f);
        _voiceLastCommandText.rectTransform.offsetMin = Vector2.zero;
        _voiceLastCommandText.rectTransform.offsetMax = Vector2.zero;
        _voiceLastCommandText.color = Theme.TextMuted;

        _audioStatusText = CreateText(voiceBar.transform, "Audio: checking…", 20, FontStyles.Normal, TextAlignmentOptions.Left);
        _audioStatusText.rectTransform.anchorMin = new Vector2(0.04f, 0.08f);
        _audioStatusText.rectTransform.anchorMax = new Vector2(0.98f, 0.28f);
        _audioStatusText.rectTransform.offsetMin = Vector2.zero;
        _audioStatusText.rectTransform.offsetMax = Vector2.zero;
        _audioStatusText.color = Theme.TextMuted;

        _modeBadgeText = CreateText(panel.transform, "DEMO", 20, FontStyles.Bold);
        _modeBadgeText.rectTransform.anchorMin = new Vector2(1f, 1f);
        _modeBadgeText.rectTransform.anchorMax = new Vector2(1f, 1f);
        _modeBadgeText.rectTransform.pivot = new Vector2(1f, 1f);
        _modeBadgeText.rectTransform.anchoredPosition = new Vector2(-ScreenPad, -TopBarHeight - 8f);
        _modeBadgeText.rectTransform.sizeDelta = new Vector2(160, 40);
        _modeBadgeText.color = Theme.AccentSafe;

        _devToggleBtn = CreateButton(panel.transform, "Dev", new Vector2(1f, 0), () =>
        {
            if (_devPanel != null)
                _devPanel.SetActive(!_devPanel.activeSelf);
        });
        var devToggleRt = _devToggleBtn.GetComponent<RectTransform>();
        devToggleRt.pivot = new Vector2(1f, 0);
        devToggleRt.anchorMin = new Vector2(1f, 0);
        devToggleRt.anchorMax = new Vector2(1f, 0);
        devToggleRt.anchoredPosition = new Vector2(-ScreenPad, VoiceBarHeight + ScreenPad);
        devToggleRt.sizeDelta = new Vector2(100, 56);

        _devPanel = new GameObject("DevPanel", typeof(RectTransform), typeof(Image));
        _devPanel.transform.SetParent(panel.transform, false);
        var devRt = (RectTransform)_devPanel.transform;
        devRt.anchorMin = new Vector2(0, 0);
        devRt.anchorMax = new Vector2(0, 0);
        devRt.pivot = new Vector2(0, 0);
        devRt.anchoredPosition = new Vector2(ScreenPad, VoiceBarHeight + ScreenPad + 136);
        devRt.sizeDelta = new Vector2(640, 180);
        _devPanel.GetComponent<Image>().color = new Color(0.05f, 0.05f, 0.08f, 0.92f);

        _fpsText = CreateText(_devPanel.transform, "FPS: --", 22, FontStyles.Normal, TextAlignmentOptions.TopLeft);
        _fpsText.rectTransform.anchorMin = Vector2.zero;
        _fpsText.rectTransform.anchorMax = Vector2.one;
        _fpsText.rectTransform.offsetMin = new Vector2(16, 12);
        _fpsText.rectTransform.offsetMax = new Vector2(-16, -12);
        _fpsText.alignment = TextAlignmentOptions.TopLeft;

        _devDebugText = CreateText(_devPanel.transform, string.Empty, 18, FontStyles.Normal, TextAlignmentOptions.TopLeft);
        _devDebugText.rectTransform.anchorMin = Vector2.zero;
        _devDebugText.rectTransform.anchorMax = Vector2.one;
        _devDebugText.rectTransform.offsetMin = new Vector2(16, 48);
        _devDebugText.rectTransform.offsetMax = new Vector2(-16, -12);
        _devDebugText.color = Theme.TextMuted;
        _devPanel.SetActive(false);

        var overlayRoot = new GameObject("DetectionOverlay", typeof(RectTransform));
        overlayRoot.transform.SetParent(panel.transform, false);
        var overlayRt = (RectTransform)overlayRoot.transform;
        overlayRt.anchorMin = Vector2.zero;
        overlayRt.anchorMax = Vector2.one;
        overlayRt.offsetMin = Vector2.zero;
        overlayRt.offsetMax = Vector2.zero;

        BoxRenderer = overlayRoot.AddComponent<BoundingBoxRenderer>();
        BoxRenderer.detectionPanel = overlayRt;
        BoxRenderer.poolSize = 30;
    }

    private void BuildSettings(GameObject panel)
    {
        var bg = panel.AddComponent<Image>();
        bg.color = Theme.BgDark;

        CreateTopRightBackButton(panel.transform, () => AppManager.Instance.BackToMenu());

        var title = CreateText(panel.transform, "Settings", 44, FontStyles.Bold);
        title.rectTransform.anchorMin = new Vector2(0.08f, 0.92f);
        title.rectTransform.anchorMax = new Vector2(0.08f, 0.92f);
        title.rectTransform.pivot = new Vector2(0, 0.5f);
        title.alignment = TextAlignmentOptions.Left;
        title.color = Theme.AccentSafe;

        var scrollGo = new GameObject("SettingsScroll", typeof(RectTransform), typeof(ScrollRect));
        scrollGo.transform.SetParent(panel.transform, false);
        var scrollRt = (RectTransform)scrollGo.transform;
        scrollRt.anchorMin = Vector2.zero;
        scrollRt.anchorMax = Vector2.one;
        scrollRt.offsetMin = new Vector2(ScreenPad, ScreenPad);
        scrollRt.offsetMax = new Vector2(-ScreenPad, -96f);

        var viewport = new GameObject("Viewport", typeof(RectTransform), typeof(Image), typeof(Mask));
        viewport.transform.SetParent(scrollGo.transform, false);
        var viewportRt = (RectTransform)viewport.transform;
        viewportRt.anchorMin = Vector2.zero;
        viewportRt.anchorMax = Vector2.one;
        viewportRt.offsetMin = Vector2.zero;
        viewportRt.offsetMax = Vector2.zero;
        viewport.GetComponent<Image>().color = new Color(0, 0, 0, 0.01f);
        viewport.GetComponent<Mask>().showMaskGraphic = false;

        var content = new GameObject("Content", typeof(RectTransform));
        content.transform.SetParent(viewport.transform, false);
        var contentRt = (RectTransform)content.transform;
        contentRt.anchorMin = new Vector2(0, 1);
        contentRt.anchorMax = new Vector2(1, 1);
        contentRt.pivot = new Vector2(0.5f, 1);
        contentRt.sizeDelta = new Vector2(0, 2600);

        var scroll = scrollGo.GetComponent<ScrollRect>();
        scroll.viewport = viewportRt;
        scroll.content = contentRt;
        scroll.horizontal = false;
        scroll.vertical = true;
        scroll.movementType = ScrollRect.MovementType.Clamped;

        float y = 0.97f;
        CreateSectionHeader(content.transform, "App Mode", y); y -= 0.07f;
        _appModeLabel = CreateText(content.transform,
            $"App Mode: {(_settings != null ? _settings.CurrentAppMode : AppMode.Presentation)}",
            24, FontStyles.Bold);
        _appModeLabel.rectTransform.anchorMin = new Vector2(0.5f, y);
        _appModeLabel.rectTransform.anchorMax = new Vector2(0.5f, y);
        _appModeLabel.rectTransform.sizeDelta = new Vector2(860, 50);
        _appModeLabel.color = Theme.AccentCaution;
        y -= 0.06f;

        var modeHint = CreateText(content.transform,
            "Presentation: clean guidance  ·  Research: metrics + boxes  ·  Developer: FPS/coords",
            18, FontStyles.Italic);
        modeHint.rectTransform.anchorMin = new Vector2(0.5f, y);
        modeHint.rectTransform.anchorMax = new Vector2(0.5f, y);
        modeHint.rectTransform.sizeDelta = new Vector2(860, 60);
        modeHint.color = Theme.TextMuted;
        y -= 0.07f;

        var modePres = CreateButton(content.transform, "Presentation", new Vector2(0.20f, y), () =>
        {
            _settings?.SetAppMode(AppMode.Presentation);
            ApplyAppModeVisuals(AppMode.Presentation);
        });
        modePres.GetComponent<RectTransform>().sizeDelta = new Vector2(260, 72);
        var modeRes = CreateButton(content.transform, "Research", new Vector2(0.50f, y), () =>
        {
            _settings?.SetAppMode(AppMode.Research);
            ApplyAppModeVisuals(AppMode.Research);
        });
        modeRes.GetComponent<RectTransform>().sizeDelta = new Vector2(260, 72);
        var modeDev = CreateButton(content.transform, "Developer", new Vector2(0.80f, y), () =>
        {
            _settings?.SetAppMode(AppMode.Developer);
            ApplyAppModeVisuals(AppMode.Developer);
        });
        modeDev.GetComponent<RectTransform>().sizeDelta = new Vector2(260, 72);
        y -= 0.10f;

        CreateSectionHeader(content.transform, "Navigation", y); y -= 0.07f;
        var dest = CreateInputField(content.transform, "Destination", new Vector2(0.5f, y), _settings != null ? _settings.DestinationQuery : "hospital", v =>
        {
            _settings?.SetDestinationQuery(v);
        });
        y -= 0.11f;
        var confSlider = CreateSlider(content.transform, "Detection Confidence", new Vector2(0.5f, y), _settings != null ? _settings.DetectionConfidenceThreshold : 0.4f, v =>
        {
            _settings?.SetDetectionConfidence(v);
        });
        y -= 0.11f;

        CreateSectionHeader(content.transform, "Voice", y); y -= 0.07f;
        var audioToggle = CreateToggle(content.transform, "Audio Guidance (TTS)", new Vector2(0.5f, y), _settings == null || _settings.AudioEnabled, v =>
        {
            _settings?.SetAudio(v, _settings.AudioVolume);
        });
        y -= 0.09f;
        var voiceFirstToggle = CreateToggle(content.transform, "Voice-First Mode", new Vector2(0.5f, y), _settings != null && _settings.VoiceFirstMode, v =>
        {
            _settings?.SetVoiceFirstMode(v);
        });
        y -= 0.09f;

        CreateSectionHeader(content.transform, "Accessibility", y); y -= 0.07f;
        var contrastToggle = CreateToggle(content.transform, "High Contrast", new Vector2(0.5f, y), _settings != null && _settings.HighContrast, v =>
        {
            _settings?.SetHighContrast(v);
            ApplyAccessibility(v, _settings != null && _settings.LargeFonts);
        });
        y -= 0.09f;
        var largeFontToggle = CreateToggle(content.transform, "Larger Fonts", new Vector2(0.5f, y), _settings != null && _settings.LargeFonts, v =>
        {
            _settings?.SetLargeFonts(v);
            ApplyAccessibility(_settings != null && _settings.HighContrast, v);
        });
        y -= 0.09f;

        CreateSectionHeader(content.transform, "Advanced (Optional)", y); y -= 0.07f;
        var orsKey = CreateInputField(content.transform, "OpenRouteService API Key (optional)", new Vector2(0.5f, y), _settings != null ? _settings.OpenRouteServiceApiKey : "", v =>
        {
            _settings?.SetOpenRouteServiceApiKey(v);
            RefreshOrsKeyWarning();
        });
        y -= 0.08f;
        _orsKeyWarning = CreateText(content.transform, string.Empty, 20, FontStyles.Italic);
        _orsKeyWarning.rectTransform.anchorMin = new Vector2(0.5f, y);
        _orsKeyWarning.rectTransform.anchorMax = new Vector2(0.5f, y);
        _orsKeyWarning.rectTransform.sizeDelta = new Vector2(860, 70);
        _orsKeyWarning.color = Theme.AccentSafe;
        RefreshOrsKeyWarning();
        y -= 0.07f;

        var emergency = CreateInputField(content.transform, "Emergency Contact", new Vector2(0.5f, y), _settings != null ? _settings.EmergencyContact : "", v =>
        {
            _settings?.SetEmergencyContact(v);
        });
        y -= 0.11f;

        var debugToggle = CreateToggle(content.transform, "Debug Visualization", new Vector2(0.5f, y), _settings == null || _settings.DebugVisualization, v =>
        {
            _settings?.SetDebugVisualization(v);
        });
        y -= 0.09f;

        var mapsBtn = CreateButton(content.transform, "Open in Google Maps", new Vector2(0.5f, y), () => AppManager.Instance.StartMapsNavigation());
        mapsBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 90);

        _ = modePres; _ = modeRes; _ = modeDev; _ = modeHint;
        _ = dest; _ = confSlider; _ = audioToggle; _ = voiceFirstToggle;
        _ = contrastToggle; _ = largeFontToggle; _ = orsKey; _ = emergency; _ = debugToggle; _ = mapsBtn;
    }

    private void BuildEvaluation(GameObject panel)
    {
        var bg = panel.AddComponent<Image>();
        bg.color = Theme.BgDark;

        CreateTopRightBackButton(panel.transform, () => AppManager.Instance.BackToMenu());

        var title = CreateText(panel.transform, "Evaluation", 44, FontStyles.Bold);
        title.rectTransform.anchorMin = new Vector2(0.08f, 0.90f);
        title.rectTransform.anchorMax = new Vector2(0.08f, 0.90f);
        title.rectTransform.pivot = new Vector2(0, 0.5f);
        title.alignment = TextAlignmentOptions.Left;
        title.color = Theme.AccentSafe;

        var info = CreateText(panel.transform, "LIVE: AR Performance · Camera Frame Sync · Perception · Navigation · Voice", 20, FontStyles.Normal);
        info.rectTransform.anchorMin = new Vector2(0.5f, 0.86f);
        info.rectTransform.anchorMax = new Vector2(0.5f, 0.86f);
        info.rectTransform.sizeDelta = new Vector2(960, 50);
        info.color = Theme.TextMuted;

        var barsRoot = new GameObject("EvalBars", typeof(RectTransform));
        barsRoot.transform.SetParent(panel.transform, false);
        var barsRt = (RectTransform)barsRoot.transform;
        barsRt.anchorMin = new Vector2(0.5f, 0.68f);
        barsRt.anchorMax = new Vector2(0.5f, 0.68f);
        barsRt.sizeDelta = new Vector2(900, 300);

        _fpsBar = CreateMetricBar(barsRoot.transform, "FPS (live)", new Vector2(0.5f, 0.92f), Theme.AccentPrimary);
        _inferenceBar = CreateMetricBar(barsRoot.transform, "Inference ms", new Vector2(0.5f, 0.74f), Theme.AccentSafe);
        _syncBar = CreateMetricBar(barsRoot.transform, "Frame sync", new Vector2(0.5f, 0.56f), Theme.AccentSafe);
        _riskBar = CreateMetricBar(barsRoot.transform, "Risk score", new Vector2(0.5f, 0.38f), Theme.AccentDanger);
        _navBar = CreateMetricBar(barsRoot.transform, "Tracked objects", new Vector2(0.5f, 0.20f), new Color(0.5f, 0.6f, 1f));
        _voiceBar = CreateMetricBar(barsRoot.transform, "Voice intent hits", new Vector2(0.5f, 0.02f), Theme.AccentCaution);

        _syncGradeText = CreateText(panel.transform, "Sync: awaiting AR frames", 22, FontStyles.Bold);
        _syncGradeText.rectTransform.anchorMin = new Vector2(0.5f, 0.58f);
        _syncGradeText.rectTransform.anchorMax = new Vector2(0.5f, 0.58f);
        _syncGradeText.rectTransform.sizeDelta = new Vector2(900, 40);
        _syncGradeText.color = Theme.TextMuted;

        _evalMetricsText = CreateText(panel.transform, "Collecting live metrics…", 20, FontStyles.Normal, TextAlignmentOptions.TopLeft);
        _evalMetricsText.rectTransform.anchorMin = new Vector2(0.5f, 0.36f);
        _evalMetricsText.rectTransform.anchorMax = new Vector2(0.5f, 0.36f);
        _evalMetricsText.rectTransform.sizeDelta = new Vector2(920, 360);
        _evalMetricsText.color = Theme.TextMuted;

        _loggingRef = UnityEngine.Object.FindAnyObjectByType<LoggingManager>();

        var exportReport = CreatePrimaryButton(panel.transform, "Export Evaluation Report", new Vector2(0.5f, 0.14f), () =>
        {
            var eval = EvaluationMetricsCollector.Instance;
            var log = _loggingRef ?? UnityEngine.Object.FindAnyObjectByType<LoggingManager>();
            if (eval != null && log != null)
            {
                string path = eval.ExportIeeeReport(log.SessionDirectory);
                ShowToast(string.IsNullOrEmpty(path) ? "Export failed" : $"Report saved: {path}", 6f);
                if (_evalMetricsText != null && !string.IsNullOrEmpty(path))
                    _evalMetricsText.text = eval.BuildDashboardText() + "\n── EXPORT ──\n" + path;
            }
        });
        exportReport.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 88);

        var offlineBtn = CreateButton(panel.transform, "Run Offline Analysis", new Vector2(0.5f, 0.22f), () =>
        {
            var offline = UnityEngine.Object.FindAnyObjectByType<OfflineResearchEvaluator>();
            var log = _loggingRef ?? UnityEngine.Object.FindAnyObjectByType<LoggingManager>();
            string dir = log != null ? log.SessionDirectory : null;
            var report = offline != null
                ? (string.IsNullOrEmpty(dir) ? offline.RunOnLatestSession() : offline.RunOfflineAnalysis(dir))
                : null;
            string msg = report != null
                ? (report.hasGroundTruth
                    ? $"Offline GT: P={report.precision:0.00} R={report.recall:0.00} F1={report.f1:0.00}"
                    : $"Offline telemetry: {report.framesAnalyzed} frames (no ground truth)")
                : "Offline analysis unavailable";
            ShowToast(msg, 8f);
            if (_evalMetricsText != null && report != null)
                _evalMetricsText.text = EvaluationMetricsCollector.Instance?.BuildDashboardText() + "\n── OFFLINE ──\n" + report.note;
        });
        offlineBtn.GetComponent<RectTransform>().sizeDelta = new Vector2(720, 72);

        var exportJson = CreateButton(panel.transform, "JSON", new Vector2(0.28f, 0.05f), () =>
        {
            var eval = EvaluationMetricsCollector.Instance;
            var log = _loggingRef ?? UnityEngine.Object.FindAnyObjectByType<LoggingManager>();
            if (eval != null && log != null)
                eval.ExportJson(log.SessionDirectory);
        });
        exportJson.GetComponent<RectTransform>().sizeDelta = new Vector2(220, 64);

        var exportCsv = CreateButton(panel.transform, "CSV", new Vector2(0.50f, 0.05f), () =>
        {
            var eval = EvaluationMetricsCollector.Instance;
            var log = _loggingRef ?? UnityEngine.Object.FindAnyObjectByType<LoggingManager>();
            if (eval != null && log != null)
                eval.ExportCsv(log.SessionDirectory);
        });
        exportCsv.GetComponent<RectTransform>().sizeDelta = new Vector2(220, 64);

        var exportTracks = CreateButton(panel.transform, "Tracks", new Vector2(0.72f, 0.05f), () =>
        {
            var eval = EvaluationMetricsCollector.Instance;
            var log = _loggingRef ?? UnityEngine.Object.FindAnyObjectByType<LoggingManager>();
            var det = UnityEngine.Object.FindAnyObjectByType<DetectionManager>();
            if (eval != null && log != null)
                eval.ExportTrackAttributes(log.SessionDirectory, det);
        });
        exportTracks.GetComponent<RectTransform>().sizeDelta = new Vector2(220, 64);
    }

    private static Button CreateVoiceMicButton(Transform parent, Vector2 anchor, Action onClick)
    {
        var btn = CreatePrimaryButton(parent, "🎤", anchor, onClick);
        var rt = btn.GetComponent<RectTransform>();
        rt.sizeDelta = new Vector2(128, 128);

        var img = btn.GetComponent<Image>();
        if (img != null)
            img.raycastTarget = true;

        var label = btn.GetComponentInChildren<TextMeshProUGUI>();
        if (label != null)
        {
            label.fontSize = 52;
            label.text = "🎤";
            label.raycastTarget = false;
        }

        return btn;
    }

    private static void CreateTopRightBackButton(Transform parent, Action onClick)
    {
        var btn = CreateButton(parent, "Back →", new Vector2(1f, 1f), onClick);
        var rt = btn.GetComponent<RectTransform>();
        rt.pivot = new Vector2(1f, 1f);
        rt.anchorMin = new Vector2(1f, 1f);
        rt.anchorMax = new Vector2(1f, 1f);
        rt.anchoredPosition = new Vector2(-ScreenPad, -ScreenPad);
        rt.sizeDelta = new Vector2(200, 72);
    }

    private static void CreateSectionHeader(Transform parent, string label, float anchorY)
    {
        var hdr = CreateText(parent, label, 26, FontStyles.Bold, TextAlignmentOptions.Left);
        hdr.rectTransform.anchorMin = new Vector2(0.08f, anchorY);
        hdr.rectTransform.anchorMax = new Vector2(0.08f, anchorY);
        hdr.rectTransform.pivot = new Vector2(0, 0.5f);
        hdr.rectTransform.sizeDelta = new Vector2(400, 50);
        hdr.color = Theme.AccentPrimary;
    }

    private static Image CreateAccentBar(Transform parent, float anchorY)
    {
        var go = new GameObject("Accent", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.anchorMin = new Vector2(0.3f, anchorY);
        rt.anchorMax = new Vector2(0.7f, anchorY);
        rt.sizeDelta = new Vector2(0, 6);
        var img = go.GetComponent<Image>();
        img.color = Theme.AccentSafe;
        return img;
    }

    private static void SetActivePanel(GameObject panel, bool active)
    {
        if (panel != null && panel.activeSelf != active)
            panel.SetActive(active);
    }

    private static TextMeshProUGUI CreateText(Transform parent, string text, int fontSize, FontStyles style,
        TextAlignmentOptions alignment = TextAlignmentOptions.Center)
    {
        var go = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        go.transform.SetParent(parent, false);
        var tmp = go.GetComponent<TextMeshProUGUI>();
        tmp.text = text;
        tmp.fontSize = fontSize;
        tmp.fontStyle = style;
        tmp.color = Color.white;
        tmp.raycastTarget = false;
        tmp.alignment = alignment;

        var rt = tmp.rectTransform;
        rt.anchorMin = new Vector2(0.5f, 0.5f);
        rt.anchorMax = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(900, 120);
        rt.anchoredPosition = Vector2.zero;

        return tmp;
    }

    private static Button CreateButton(Transform parent, string label, Vector2 anchor, Action onClick)
    {
        var go = new GameObject("Button_" + label.Replace(" ", ""), typeof(RectTransform), typeof(Image), typeof(Button));
        go.transform.SetParent(parent, false);

        var rt = (RectTransform)go.transform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(640, 100);
        rt.anchoredPosition = Vector2.zero;

        var img = go.GetComponent<Image>();
        img.color = Theme.Panel;

        var btn = go.GetComponent<Button>();
        btn.targetGraphic = img;
        btn.onClick.AddListener(() => onClick?.Invoke());

        var text = CreateText(go.transform, label, 28, FontStyles.Bold);
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = Vector2.one;
        text.rectTransform.offsetMin = Vector2.zero;
        text.rectTransform.offsetMax = Vector2.zero;

        return btn;
    }

    private static Button CreatePrimaryButton(Transform parent, string label, Vector2 anchor, Action onClick)
    {
        var btn = CreateButton(parent, label, anchor, onClick);
        var img = btn.GetComponent<Image>();
        if (img != null) img.color = new Color(0.1f, 0.45f, 0.22f, 0.98f);
        return btn;
    }

    private static Button CreateIconButton(Transform parent, string icon, Vector2 anchor, Action onClick)
    {
        var btn = CreateButton(parent, icon, anchor, onClick);
        btn.GetComponent<RectTransform>().sizeDelta = new Vector2(88, 88);
        return btn;
    }

    private static Toggle CreateToggle(Transform parent, string label, Vector2 anchor, bool initial, Action<bool> onChanged)
    {
        var container = new GameObject("Toggle_" + label.Replace(" ", ""), typeof(RectTransform));
        container.transform.SetParent(parent, false);
        var rt = (RectTransform)container.transform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(820, 88);

        var bg = new GameObject("Bg", typeof(RectTransform), typeof(Image));
        bg.transform.SetParent(container.transform, false);
        var bgRt = (RectTransform)bg.transform;
        bgRt.anchorMin = Vector2.zero;
        bgRt.anchorMax = Vector2.one;
        bgRt.offsetMin = Vector2.zero;
        bgRt.offsetMax = Vector2.zero;
        bg.GetComponent<Image>().color = Theme.Panel;

        var toggleGo = new GameObject("Toggle", typeof(RectTransform), typeof(Toggle));
        toggleGo.transform.SetParent(container.transform, false);
        var toggleRt = (RectTransform)toggleGo.transform;
        toggleRt.anchorMin = new Vector2(0, 0.5f);
        toggleRt.anchorMax = new Vector2(0, 0.5f);
        toggleRt.pivot = new Vector2(0, 0.5f);
        toggleRt.sizeDelta = new Vector2(64, 64);
        toggleRt.anchoredPosition = new Vector2(20, 0);

        var box = new GameObject("Box", typeof(RectTransform), typeof(Image));
        box.transform.SetParent(toggleGo.transform, false);
        var boxRt = (RectTransform)box.transform;
        boxRt.anchorMin = Vector2.zero;
        boxRt.anchorMax = Vector2.one;
        boxRt.offsetMin = Vector2.zero;
        boxRt.offsetMax = Vector2.zero;
        box.GetComponent<Image>().color = Theme.BarTrack;

        var check = new GameObject("Check", typeof(RectTransform), typeof(Image));
        check.transform.SetParent(box.transform, false);
        var checkRt = (RectTransform)check.transform;
        checkRt.anchorMin = new Vector2(0.2f, 0.2f);
        checkRt.anchorMax = new Vector2(0.8f, 0.8f);
        checkRt.offsetMin = Vector2.zero;
        checkRt.offsetMax = Vector2.zero;
        check.GetComponent<Image>().color = Theme.AccentSafe;

        var t = toggleGo.GetComponent<Toggle>();
        t.targetGraphic = box.GetComponent<Image>();
        t.graphic = check.GetComponent<Image>();
        t.isOn = initial;
        t.onValueChanged.AddListener(v => onChanged?.Invoke(v));

        var labelText = CreateText(container.transform, label, 26, FontStyles.Bold, TextAlignmentOptions.Left);
        labelText.rectTransform.anchorMin = new Vector2(0, 0);
        labelText.rectTransform.anchorMax = new Vector2(1, 1);
        labelText.rectTransform.offsetMin = new Vector2(100, 0);
        labelText.rectTransform.offsetMax = new Vector2(-16, 0);

        return t;
    }

    private TMP_InputField CreateInputField(Transform parent, string label, Vector2 anchor, string initial, Action<string> onChanged)
    {
        var container = new GameObject("Input_" + label.Replace(" ", ""), typeof(RectTransform));
        container.transform.SetParent(parent, false);
        var rt = (RectTransform)container.transform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(820, 140);

        var title = CreateText(container.transform, label, 24, FontStyles.Bold, TextAlignmentOptions.Left);
        title.rectTransform.anchorMin = new Vector2(0, 1);
        title.rectTransform.anchorMax = new Vector2(1, 1);
        title.rectTransform.pivot = new Vector2(0.5f, 1);
        title.rectTransform.sizeDelta = new Vector2(0, 44);
        title.rectTransform.anchoredPosition = Vector2.zero;
        title.rectTransform.offsetMin = new Vector2(16, 0);
        title.rectTransform.offsetMax = new Vector2(-16, 0);
        title.color = Theme.TextMuted;

        var fieldGo = new GameObject("Field", typeof(RectTransform), typeof(Image), typeof(TMP_InputField));
        fieldGo.transform.SetParent(container.transform, false);
        var frt = (RectTransform)fieldGo.transform;
        frt.anchorMin = new Vector2(0, 0);
        frt.anchorMax = new Vector2(1, 0);
        frt.pivot = new Vector2(0.5f, 0);
        frt.sizeDelta = new Vector2(-32, 76);
        frt.anchoredPosition = new Vector2(0, 14);

        var bg = fieldGo.GetComponent<Image>();
        bg.color = Theme.Panel;

        var placeholderGo = new GameObject("Placeholder", typeof(RectTransform), typeof(TextMeshProUGUI));
        placeholderGo.transform.SetParent(fieldGo.transform, false);
        var ph = placeholderGo.GetComponent<TextMeshProUGUI>();
        ph.text = "Enter value…";
        ph.fontSize = 22;
        ph.color = new Color(1f, 1f, 1f, 0.35f);
        ph.alignment = TextAlignmentOptions.Left;
        ph.raycastTarget = false;
        var phRt = ph.rectTransform;
        phRt.anchorMin = Vector2.zero;
        phRt.anchorMax = Vector2.one;
        phRt.offsetMin = new Vector2(16, 8);
        phRt.offsetMax = new Vector2(-16, -8);

        var textGo = new GameObject("Text", typeof(RectTransform), typeof(TextMeshProUGUI));
        textGo.transform.SetParent(fieldGo.transform, false);
        var txt = textGo.GetComponent<TextMeshProUGUI>();
        txt.text = initial ?? string.Empty;
        txt.fontSize = 24;
        txt.color = Color.white;
        txt.alignment = TextAlignmentOptions.Left;
        txt.raycastTarget = false;
        var txtRt = txt.rectTransform;
        txtRt.anchorMin = Vector2.zero;
        txtRt.anchorMax = Vector2.one;
        txtRt.offsetMin = new Vector2(16, 8);
        txtRt.offsetMax = new Vector2(-16, -8);

        var input = fieldGo.GetComponent<TMP_InputField>();
        input.textViewport = frt;
        input.textComponent = txt;
        input.placeholder = ph;
        input.text = initial ?? string.Empty;
        input.onEndEdit.AddListener(v => onChanged?.Invoke(v));

        return input;
    }

    private static Slider CreateSlider(Transform parent, string label, Vector2 anchor, float initial01, Action<float> onChanged)
    {
        var container = new GameObject("Slider_" + label.Replace(" ", ""), typeof(RectTransform));
        container.transform.SetParent(parent, false);
        var rt = (RectTransform)container.transform;
        rt.anchorMin = anchor;
        rt.anchorMax = anchor;
        rt.pivot = new Vector2(0.5f, 0.5f);
        rt.sizeDelta = new Vector2(820, 130);

        var labelText = CreateText(container.transform, label, 24, FontStyles.Bold, TextAlignmentOptions.Left);
        labelText.rectTransform.anchorMin = new Vector2(0, 1);
        labelText.rectTransform.anchorMax = new Vector2(1, 1);
        labelText.rectTransform.pivot = new Vector2(0.5f, 1);
        labelText.rectTransform.sizeDelta = new Vector2(0, 46);
        labelText.rectTransform.offsetMin = new Vector2(16, 0);
        labelText.rectTransform.offsetMax = new Vector2(-16, 0);
        labelText.color = Theme.TextMuted;

        var sliderGo = new GameObject("Slider", typeof(RectTransform), typeof(Slider));
        sliderGo.transform.SetParent(container.transform, false);
        var srt = (RectTransform)sliderGo.transform;
        srt.anchorMin = new Vector2(0, 0);
        srt.anchorMax = new Vector2(1, 0);
        srt.pivot = new Vector2(0.5f, 0);
        srt.sizeDelta = new Vector2(-32, 64);
        srt.anchoredPosition = new Vector2(0, 16);

        var bg = new GameObject("Background", typeof(RectTransform), typeof(Image));
        bg.transform.SetParent(sliderGo.transform, false);
        var bgRt = (RectTransform)bg.transform;
        bgRt.anchorMin = Vector2.zero;
        bgRt.anchorMax = Vector2.one;
        bgRt.offsetMin = Vector2.zero;
        bgRt.offsetMax = Vector2.zero;
        bg.GetComponent<Image>().color = Theme.BarTrack;

        var fillArea = new GameObject("FillArea", typeof(RectTransform));
        fillArea.transform.SetParent(sliderGo.transform, false);
        var faRt = (RectTransform)fillArea.transform;
        faRt.anchorMin = new Vector2(0, 0);
        faRt.anchorMax = new Vector2(1, 1);
        faRt.offsetMin = new Vector2(8, 8);
        faRt.offsetMax = new Vector2(-8, -8);

        var fill = new GameObject("Fill", typeof(RectTransform), typeof(Image));
        fill.transform.SetParent(fillArea.transform, false);
        var fillRt = (RectTransform)fill.transform;
        fillRt.anchorMin = new Vector2(0, 0);
        fillRt.anchorMax = new Vector2(1, 1);
        fillRt.offsetMin = Vector2.zero;
        fillRt.offsetMax = Vector2.zero;
        fill.GetComponent<Image>().color = Theme.AccentSafe;

        var handle = new GameObject("Handle", typeof(RectTransform), typeof(Image));
        handle.transform.SetParent(sliderGo.transform, false);
        var hr = (RectTransform)handle.transform;
        hr.sizeDelta = new Vector2(36, 72);
        handle.GetComponent<Image>().color = Color.white;

        var slider = sliderGo.GetComponent<Slider>();
        slider.minValue = 0.05f;
        slider.maxValue = 0.95f;
        slider.value = Mathf.Clamp(initial01, slider.minValue, slider.maxValue);
        slider.targetGraphic = handle.GetComponent<Image>();
        slider.fillRect = fillRt;
        slider.handleRect = hr;
        slider.onValueChanged.AddListener(v => onChanged?.Invoke(v));

        return slider;
    }
}
