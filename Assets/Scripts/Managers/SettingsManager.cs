using System;
using UnityEngine;

public enum AppMode
{
    Presentation = 0,
    Research = 1,
    Developer = 2
}

public sealed class SettingsManager : MonoBehaviour
{
    public event Action<AppMode> AppModeChanged;

    public float DetectionConfidenceThreshold { get; private set; } = 0.10f;
    public int DetectionFrameInterval { get; private set; } = 5;
    public float RiskTtcHighSeconds { get; private set; } = 2f;
    public float RiskTtcMediumSeconds { get; private set; } = 5f;
    public float AudioVolume { get; private set; } = 1f;
    public bool AudioEnabled { get; private set; } = true;
    public bool HapticsEnabled { get; private set; } = true;
    public bool DebugVisualization { get; private set; } = true;
    public int FpsCap { get; private set; } = 30;
    public string DestinationQuery { get; private set; } = "hospital";
    public string GoogleDirectionsApiKey { get; private set; } = string.Empty;
    public string OpenRouteServiceApiKey { get; private set; } = string.Empty;
    public string MapLibreToken { get; private set; } = string.Empty;

    /// <summary>True when an optional ORS key is configured; otherwise free OSM routing is used.</summary>
    public bool HasPremiumRoutingKey => !string.IsNullOrWhiteSpace(OpenRouteServiceApiKey);
    public string EmergencyContact { get; private set; } = string.Empty;
    public string HomeLatitude { get; private set; } = string.Empty;
    public string HomeLongitude { get; private set; } = string.Empty;
    public bool HighContrast { get; private set; }
    public bool LargeFonts { get; private set; }
    public bool VoiceFirstMode { get; private set; }
    public string PreferredVoiceLanguage { get; private set; } = "auto";
    public AppMode CurrentAppMode { get; private set; } = AppMode.Presentation;

    public bool ShowDetectionBoxes => CurrentAppMode != AppMode.Presentation && DebugVisualization;
    public bool ShowResearchOverlays => CurrentAppMode == AppMode.Research || CurrentAppMode == AppMode.Developer;
    public bool ShowDeveloperOverlay => CurrentAppMode == AppMode.Developer;
    public bool ShowGuidanceOverlays => CurrentAppMode != AppMode.Presentation && DebugVisualization;

    private const string KeyPrefix = "ua_ar_nav.";

    private void Awake()
    {
        Load();
        Apply();
    }

    public void Load()
    {
        DetectionConfidenceThreshold = PlayerPrefs.GetFloat(KeyPrefix + "det.conf", DetectionConfidenceThreshold);
        DetectionFrameInterval = PlayerPrefs.GetInt(KeyPrefix + "det.interval", DetectionFrameInterval);
        RiskTtcHighSeconds = PlayerPrefs.GetFloat(KeyPrefix + "risk.ttc.high", RiskTtcHighSeconds);
        RiskTtcMediumSeconds = PlayerPrefs.GetFloat(KeyPrefix + "risk.ttc.med", RiskTtcMediumSeconds);
        AudioVolume = PlayerPrefs.GetFloat(KeyPrefix + "audio.vol", AudioVolume);
        AudioEnabled = PlayerPrefs.GetInt(KeyPrefix + "audio.enabled", AudioEnabled ? 1 : 0) != 0;
        HapticsEnabled = PlayerPrefs.GetInt(KeyPrefix + "haptics.enabled", HapticsEnabled ? 1 : 0) != 0;
        DebugVisualization = PlayerPrefs.GetInt(KeyPrefix + "debug.vis", DebugVisualization ? 1 : 0) != 0;
        FpsCap = PlayerPrefs.GetInt(KeyPrefix + "fps.cap", FpsCap);
        DestinationQuery = PlayerPrefs.GetString(KeyPrefix + "nav.dest", DestinationQuery);
        GoogleDirectionsApiKey = PlayerPrefs.GetString(KeyPrefix + "maps.apikey", GoogleDirectionsApiKey);
        OpenRouteServiceApiKey = PlayerPrefs.GetString(KeyPrefix + "ors.apikey", OpenRouteServiceApiKey);
        MapLibreToken = PlayerPrefs.GetString(KeyPrefix + "maplibre.token", MapLibreToken);
        EmergencyContact = PlayerPrefs.GetString(KeyPrefix + "emergency.contact", EmergencyContact);
        HomeLatitude = PlayerPrefs.GetString(KeyPrefix + "home.lat", HomeLatitude);
        HomeLongitude = PlayerPrefs.GetString(KeyPrefix + "home.lon", HomeLongitude);
        HighContrast = PlayerPrefs.GetInt(KeyPrefix + "a11y.contrast", HighContrast ? 1 : 0) != 0;
        LargeFonts = PlayerPrefs.GetInt(KeyPrefix + "a11y.largefont", LargeFonts ? 1 : 0) != 0;
        VoiceFirstMode = PlayerPrefs.GetInt(KeyPrefix + "voice.first", VoiceFirstMode ? 1 : 0) != 0;
        PreferredVoiceLanguage = PlayerPrefs.GetString(KeyPrefix + "voice.lang", PreferredVoiceLanguage);
        int mode = PlayerPrefs.GetInt(KeyPrefix + "app.mode", (int)CurrentAppMode);
        CurrentAppMode = (AppMode)Mathf.Clamp(mode, 0, 2);
        if (CurrentAppMode == AppMode.Presentation)
            DebugVisualization = false;
        else if (CurrentAppMode == AppMode.Research || CurrentAppMode == AppMode.Developer)
            DebugVisualization = true;
    }

    public void Save()
    {
        PlayerPrefs.SetFloat(KeyPrefix + "det.conf", DetectionConfidenceThreshold);
        PlayerPrefs.SetInt(KeyPrefix + "det.interval", DetectionFrameInterval);
        PlayerPrefs.SetFloat(KeyPrefix + "risk.ttc.high", RiskTtcHighSeconds);
        PlayerPrefs.SetFloat(KeyPrefix + "risk.ttc.med", RiskTtcMediumSeconds);
        PlayerPrefs.SetFloat(KeyPrefix + "audio.vol", AudioVolume);
        PlayerPrefs.SetInt(KeyPrefix + "audio.enabled", AudioEnabled ? 1 : 0);
        PlayerPrefs.SetInt(KeyPrefix + "haptics.enabled", HapticsEnabled ? 1 : 0);
        PlayerPrefs.SetInt(KeyPrefix + "debug.vis", DebugVisualization ? 1 : 0);
        PlayerPrefs.SetInt(KeyPrefix + "fps.cap", FpsCap);
        PlayerPrefs.SetString(KeyPrefix + "nav.dest", DestinationQuery ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "maps.apikey", GoogleDirectionsApiKey ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "ors.apikey", OpenRouteServiceApiKey ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "maplibre.token", MapLibreToken ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "emergency.contact", EmergencyContact ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "home.lat", HomeLatitude ?? string.Empty);
        PlayerPrefs.SetString(KeyPrefix + "home.lon", HomeLongitude ?? string.Empty);
        PlayerPrefs.SetInt(KeyPrefix + "a11y.contrast", HighContrast ? 1 : 0);
        PlayerPrefs.SetInt(KeyPrefix + "a11y.largefont", LargeFonts ? 1 : 0);
        PlayerPrefs.SetInt(KeyPrefix + "voice.first", VoiceFirstMode ? 1 : 0);
        PlayerPrefs.SetString(KeyPrefix + "voice.lang", PreferredVoiceLanguage ?? "auto");
        PlayerPrefs.SetInt(KeyPrefix + "app.mode", (int)CurrentAppMode);
        PlayerPrefs.Save();
    }

    public void Apply()
    {
        Application.targetFrameRate = Mathf.Clamp(FpsCap, 15, 120);
        UnityEngine.AudioListener.volume = Mathf.Clamp01(AudioVolume);
    }

    public void SetDetectionConfidence(float value)
    {
        DetectionConfidenceThreshold = Mathf.Clamp01(value);
        Save();
    }

    public void SetDetectionInterval(int frames)
    {
        DetectionFrameInterval = Mathf.Clamp(frames, 1, 30);
        Save();
    }

    public void SetRiskThresholds(float highSeconds, float mediumSeconds)
    {
        RiskTtcHighSeconds = Mathf.Clamp(highSeconds, 0.5f, 10f);
        RiskTtcMediumSeconds = Mathf.Clamp(mediumSeconds, RiskTtcHighSeconds + 0.1f, 20f);
        Save();
    }

    public void SetAudio(bool enabled, float volume01)
    {
        AudioEnabled = enabled;
        AudioVolume = Mathf.Clamp01(volume01);
        Save();
        Apply();
    }

    public void SetHaptics(bool enabled)
    {
        HapticsEnabled = enabled;
        Save();
    }

    public void SetDebugVisualization(bool enabled)
    {
        DebugVisualization = enabled;
        Save();
    }

    public void SetFpsCap(int fps)
    {
        FpsCap = Mathf.Clamp(fps, 15, 120);
        Save();
        Apply();
    }

    public void SetDestinationQuery(string query)
    {
        DestinationQuery = string.IsNullOrWhiteSpace(query) ? "hospital" : query.Trim();
        Save();
    }

    public void SetGoogleDirectionsApiKey(string apiKey)
    {
        GoogleDirectionsApiKey = apiKey?.Trim() ?? string.Empty;
        Save();
    }

    public void SetEmergencyContact(string contact)
    {
        EmergencyContact = contact?.Trim() ?? string.Empty;
        Save();
    }

    public void SetOpenRouteServiceApiKey(string apiKey)
    {
        OpenRouteServiceApiKey = apiKey?.Trim() ?? string.Empty;
        Save();
    }

    public void SetMapLibreToken(string token)
    {
        MapLibreToken = token?.Trim() ?? string.Empty;
        Save();
    }

    public void SetHomeLocation(string lat, string lon)
    {
        HomeLatitude = lat?.Trim() ?? string.Empty;
        HomeLongitude = lon?.Trim() ?? string.Empty;
        Save();
    }

    public void SetHighContrast(bool enabled)
    {
        HighContrast = enabled;
        Save();
    }

    public void SetLargeFonts(bool enabled)
    {
        LargeFonts = enabled;
        Save();
    }

    public void SetVoiceFirstMode(bool enabled)
    {
        VoiceFirstMode = enabled;
        Save();
    }

    public void SetPreferredVoiceLanguage(string langCode)
    {
        PreferredVoiceLanguage = string.IsNullOrWhiteSpace(langCode) ? "auto" : langCode.Trim().ToLowerInvariant();
        Save();
    }

    public void SetAppMode(AppMode mode)
    {
        CurrentAppMode = mode;
        switch (mode)
        {
            case AppMode.Presentation:
                DebugVisualization = false;
                break;
            case AppMode.Research:
            case AppMode.Developer:
                DebugVisualization = true;
                break;
        }
        Save();
        Apply();
        AppModeChanged?.Invoke(CurrentAppMode);
    }

    public void CycleAppMode()
    {
        int next = ((int)CurrentAppMode + 1) % 3;
        SetAppMode((AppMode)next);
    }

    /// <summary>Stub: logs location share intent; integrate SMS/intent in production.</summary>
    public void ShareLocationStub(GeoCoordinate location, string reason)
    {
        if (location == null)
            return;

        string payload = $"{{\"reason\":\"{reason}\",\"lat\":{location.latitude},\"lon\":{location.longitude},\"contact\":\"{EmergencyContact}\"}}";
        string path = System.IO.Path.Combine(Application.persistentDataPath, "UA_AR_NAV", "emergency_share.jsonl");
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.AppendAllText(path, payload + System.Environment.NewLine);
        }
        catch { }
    }
}

