using System;
using UnityEngine;

public enum GuidanceDialoguePriority
{
    Informational = 0,
    Normal = 1,
    High = 2,
    Critical = 3,
    Emergency = 4
}

public enum GuidanceEnvironmentContext
{
    Unknown = 0,
    OutdoorOpen = 1,
    OutdoorUrban = 2,
    Indoor = 3,
    Crowded = 4
}

/// <summary>
/// Context-aware voice guidance: speaks only when guidance changes or risk increases.
/// Integrates with AudioGuidanceManager without breaking TTS throttling.
/// </summary>
public sealed class GuidanceDialogueManager : MonoBehaviour
{
    public GuidanceEnvironmentContext CurrentContext { get; private set; } = GuidanceEnvironmentContext.Unknown;
    public string LastSpokenMessage { get; private set; }

    private AudioGuidanceManager _audio;
    private SettingsManager _settings;
    private PersonalizationManager _personalization;
    private RiskManager _risk;
    private NavigationDecisionEngine _engine;

    private NavigationEngineAction _lastAction = NavigationEngineAction.CONTINUE;
    private RiskLevel _lastRisk = RiskLevel.Safe;
    private float _nextSpeakTime;
    private string _lastSemantic;

    public void Wire(
        AudioGuidanceManager audio,
        SettingsManager settings,
        RiskManager risk,
        NavigationDecisionEngine engine,
        PersonalizationManager personalization = null)
    {
        _audio = audio;
        _settings = settings;
        _risk = risk;
        _engine = engine;
        _personalization = personalization;
    }

    public void UpdateContext(float gpsAccuracyMeters, int obstacleCount, float motionIntensity01)
    {
        if (gpsAccuracyMeters > 60f || gpsAccuracyMeters <= 0f)
            CurrentContext = obstacleCount >= 4 ? GuidanceEnvironmentContext.Crowded : GuidanceEnvironmentContext.Indoor;
        else if (gpsAccuracyMeters > 25f)
            CurrentContext = GuidanceEnvironmentContext.OutdoorUrban;
        else if (obstacleCount >= 5)
            CurrentContext = GuidanceEnvironmentContext.Crowded;
        else
            CurrentContext = motionIntensity01 < 0.15f ? GuidanceEnvironmentContext.OutdoorOpen : GuidanceEnvironmentContext.OutdoorUrban;
    }

    public bool TrySpeakGuidance(
        string message,
        GuidanceDialoguePriority priority,
        NavigationEngineAction action,
        RiskLevel risk,
        string semanticContext = null,
        bool force = false)
    {
        if (_audio == null || _settings == null || !_settings.AudioEnabled)
            return false;

        if (string.IsNullOrWhiteSpace(message))
            return false;

        _audio.EnsureInitialized();

        bool riskIncreased = risk > _lastRisk;
        bool actionChanged = action != _lastAction;
        bool semanticChanged = !string.IsNullOrEmpty(semanticContext) &&
                               !string.Equals(semanticContext, _lastSemantic, StringComparison.Ordinal);

        if (!force && !riskIncreased && !actionChanged && !semanticChanged &&
            string.Equals(message, LastSpokenMessage, StringComparison.Ordinal))
            return false;

        float cooldown = BaseCooldown(priority);
        if (_personalization != null)
            cooldown *= _personalization.GuidanceFrequencyMultiplier;

        if (!force && priority < GuidanceDialoguePriority.Critical && Time.unscaledTime < _nextSpeakTime)
            return false;

        if (priority >= GuidanceDialoguePriority.Emergency)
            _audio.SpeakInterrupt(message, cooldown);
        else
            _audio.Speak(message, cooldown);

        LastSpokenMessage = message;
        _lastAction = action;
        _lastRisk = risk;
        _lastSemantic = semanticContext;
        _nextSpeakTime = Time.unscaledTime + cooldown;
        return true;
    }

    public bool TrySpeakFromEngine(EngineDecision decision, VoiceLanguage language, bool force = false)
    {
        if (decision == null)
            return false;

        string msg = BuildMessage(decision, language);
        GuidanceDialoguePriority priority = MapPriority(decision);
        return TrySpeakGuidance(msg, priority, decision.action, decision.riskLevel, decision.semanticContext, force);
    }

    private string BuildMessage(EngineDecision decision, VoiceLanguage language)
    {
        bool kn = language == VoiceLanguage.Kannada;
        string semantic = decision.semanticContext;
        if (string.IsNullOrEmpty(semantic))
            semantic = kn ? "ಮಾರ್ಗ ಮುಂದೆ" : "ahead";

        return decision.action switch
        {
            NavigationEngineAction.STOP => kn
                ? $"ನಿಲ್ಲಿ. {semantic}"
                : $"Stop. {semantic}",
            NavigationEngineAction.MOVE_LEFT => kn
                ? $"ಸ್ವಲ್ಪ ಎಡಕ್ಕೆ ಸರಿಯಿರಿ. {semantic}"
                : $"Move left. {semantic}",
            NavigationEngineAction.MOVE_RIGHT => kn
                ? $"ಸ್ವಲ್ಪ ಬಲಕ್ಕೆ ಸರಿಯಿರಿ. {semantic}"
                : $"Move right. {semantic}",
            NavigationEngineAction.MOVE_SLIGHTLY_LEFT => kn
                ? $"ಸ್ವಲ್ಪ ಎಡಕ್ಕೆ ಸರಿಯಿರಿ."
                : "Move slightly left.",
            NavigationEngineAction.MOVE_SLIGHTLY_RIGHT => kn
                ? $"ಸ್ವಲ್ಪ ಬಲಕ್ಕೆ ಸರಿಯಿರಿ."
                : "Move slightly right.",
            NavigationEngineAction.WAIT => kn
                ? $"ಎಚ್ಚರಿಕೆ. {semantic}"
                : $"Slow down. {semantic}",
            NavigationEngineAction.REROUTE => kn
                ? "ಮಾರ್ಗವನ್ನು ಮರುಹೊಂದಿಸಲಾಗುತ್ತಿದೆ."
                : "Recalculating route for safety.",
            _ => kn ? "ಮಾರ್ಗ ಸ್ಪಷ್ಟ. ಮುಂದುವರಿಯಿರಿ." : "Path clear. Continue."
        };
    }

    private static GuidanceDialoguePriority MapPriority(EngineDecision decision)
    {
        if (decision.riskLevel == RiskLevel.Critical || decision.action == NavigationEngineAction.STOP)
            return GuidanceDialoguePriority.Emergency;
        if (decision.riskLevel == RiskLevel.High)
            return GuidanceDialoguePriority.Critical;
        if (decision.action is NavigationEngineAction.MOVE_LEFT or NavigationEngineAction.MOVE_RIGHT
            or NavigationEngineAction.MOVE_SLIGHTLY_LEFT or NavigationEngineAction.MOVE_SLIGHTLY_RIGHT)
            return GuidanceDialoguePriority.High;
        if (decision.action == NavigationEngineAction.WAIT)
            return GuidanceDialoguePriority.Normal;
        return GuidanceDialoguePriority.Informational;
    }

    private float BaseCooldown(GuidanceDialoguePriority priority)
    {
        return priority switch
        {
            GuidanceDialoguePriority.Emergency => 1.2f,
            GuidanceDialoguePriority.Critical => 1.5f,
            GuidanceDialoguePriority.High => 2.2f,
            GuidanceDialoguePriority.Normal => 3.5f,
            _ => 5f
        };
    }

    public void ResetState()
    {
        _lastAction = NavigationEngineAction.CONTINUE;
        _lastRisk = RiskLevel.Safe;
        _lastSemantic = null;
        LastSpokenMessage = null;
    }
}
