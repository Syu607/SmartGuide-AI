using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Lightweight personalization stub: walking speed EMA, guidance frequency, safety bias, recent destinations.
/// </summary>
public sealed class PersonalizationManager : MonoBehaviour
{
    public float WalkingSpeedMps { get; private set; } = 1.2f;
    public float GuidanceFrequencyMultiplier { get; private set; } = 1f;
    public float SafetyThresholdBias { get; private set; }
    public float CorridorMarginBias { get; private set; }

    private const string KeyPrefix = "ua_ar_nav.personal.";
    private const int MaxRecentDestinations = 8;
    private readonly List<string> _recentDestinations = new List<string>(MaxRecentDestinations);

    private GpsLocationProvider _gps;
    private float _speedEma;
    private bool _hasSpeedSample;
    private Vector2 _lastGpsSample;
    private float _lastGpsTime;

    public void Wire(GpsLocationProvider gps) => _gps = gps;

    private void Awake()
    {
        Load();
    }

    private void Update()
    {
        UpdateWalkingSpeedEma();
    }

    private void UpdateWalkingSpeedEma()
    {
        if (_gps == null || !_gps.HasFix)
            return;

        var loc = _gps.SmoothedLocation;
        if (loc == null)
            return;

        float now = Time.unscaledTime;
        if (_lastGpsTime <= 0f)
        {
            _lastGpsSample = new Vector2((float)loc.latitude, (float)loc.longitude);
            _lastGpsTime = now;
            return;
        }

        float dt = now - _lastGpsTime;
        if (dt < 0.8f)
            return;

        var prev = new GeoCoordinate(_lastGpsSample.x, _lastGpsSample.y);
        float dist = prev.DistanceMetersTo(loc);
        float speed = dist / Mathf.Max(0.1f, dt);
        speed = Mathf.Clamp(speed, 0.2f, 2.5f);

        _speedEma = _hasSpeedSample ? Mathf.Lerp(_speedEma, speed, 0.25f) : speed;
        _hasSpeedSample = true;
        WalkingSpeedMps = _speedEma;

        _lastGpsSample = new Vector2((float)loc.latitude, (float)loc.longitude);
        _lastGpsTime = now;
        Save();
    }

    public void RecordDestination(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return;

        string q = query.Trim();
        _recentDestinations.RemoveAll(s => string.Equals(s, q, StringComparison.OrdinalIgnoreCase));
        _recentDestinations.Insert(0, q);
        while (_recentDestinations.Count > MaxRecentDestinations)
            _recentDestinations.RemoveAt(_recentDestinations.Count - 1);
        Save();
    }

    public IReadOnlyList<string> GetRecentDestinations() => _recentDestinations;

    public void SetGuidanceFrequency(float multiplier01)
    {
        GuidanceFrequencyMultiplier = Mathf.Clamp(multiplier01, 0.5f, 2f);
        Save();
    }

    public void SetSafetyThresholdBias(float bias01)
    {
        SafetyThresholdBias = Mathf.Clamp(bias01, -0.2f, 0.35f);
        CorridorMarginBias = SafetyThresholdBias * 0.15f;
        Save();
    }

    private void Load()
    {
        WalkingSpeedMps = PlayerPrefs.GetFloat(KeyPrefix + "walk.speed", WalkingSpeedMps);
        GuidanceFrequencyMultiplier = PlayerPrefs.GetFloat(KeyPrefix + "guidance.freq", GuidanceFrequencyMultiplier);
        SafetyThresholdBias = PlayerPrefs.GetFloat(KeyPrefix + "safety.bias", SafetyThresholdBias);
        CorridorMarginBias = SafetyThresholdBias * 0.15f;

        string recent = PlayerPrefs.GetString(KeyPrefix + "dest.recent", string.Empty);
        _recentDestinations.Clear();
        if (!string.IsNullOrEmpty(recent))
        {
            string[] parts = recent.Split('|');
            for (int i = 0; i < parts.Length && i < MaxRecentDestinations; i++)
            {
                if (!string.IsNullOrWhiteSpace(parts[i]))
                    _recentDestinations.Add(parts[i]);
            }
        }
    }

    private void Save()
    {
        PlayerPrefs.SetFloat(KeyPrefix + "walk.speed", WalkingSpeedMps);
        PlayerPrefs.SetFloat(KeyPrefix + "guidance.freq", GuidanceFrequencyMultiplier);
        PlayerPrefs.SetFloat(KeyPrefix + "safety.bias", SafetyThresholdBias);
        PlayerPrefs.SetString(KeyPrefix + "dest.recent", string.Join("|", _recentDestinations));
        PlayerPrefs.Save();
    }
}
