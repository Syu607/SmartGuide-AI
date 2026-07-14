using System;
using UnityEngine;

/// <summary>
/// Accessibility: high contrast, large fonts, voice-first mode hooks.
/// </summary>
public sealed class AccessibilityManager : MonoBehaviour
{
    public bool HighContrast { get; private set; }
    public bool LargeFonts { get; private set; }

    private SettingsManager _settings;
    private UIManager _ui;

    public void Wire(SettingsManager settings, UIManager ui)
    {
        _settings = settings;
        _ui = ui;
        ApplyFromSettings();
    }

    public void SetHighContrast(bool enabled)
    {
        HighContrast = enabled;
        _settings?.SetHighContrast(enabled);
        ApplyVisuals();
    }

    public void SetLargeFonts(bool enabled)
    {
        LargeFonts = enabled;
        _settings?.SetLargeFonts(enabled);
        ApplyVisuals();
    }

    public void SetVoiceFirst(bool enabled) => _settings?.SetVoiceFirstMode(enabled);

    private void ApplyFromSettings()
    {
        if (_settings == null)
            return;

        HighContrast = _settings.HighContrast;
        LargeFonts = _settings.LargeFonts;
        ApplyVisuals();
    }

    private void ApplyVisuals() => _ui?.ApplyAccessibility(HighContrast, LargeFonts);
}
