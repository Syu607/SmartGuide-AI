using System;
using UnityEngine;

/// <summary>
/// GPS provider with exponential smoothing. Targets 30 FPS nav updates without blocking AR.
/// </summary>
public sealed class GpsLocationProvider : MonoBehaviour
{
    public event Action<GeoCoordinate, float, float> LocationUpdated;

    public GeoCoordinate SmoothedLocation { get; private set; } = new GeoCoordinate();
    public float AccuracyMeters { get; private set; }
    public float HeadingDegrees { get; private set; }
    public bool HasFix { get; private set; }
    public bool HasAccurateFix => HasFix && AccuracyMeters <= accurateFixMeters;
    public float LastUpdateTime { get; private set; }
    public string GeocodeCellKey { get; private set; } = string.Empty;

    [SerializeField] private float updateIntervalSeconds = 1.0f;
    [SerializeField] private float smoothingAlpha = 0.35f;
    [SerializeField] private float accurateFixMeters = 100f;

    private float _nextUpdateTime;
    private bool _serviceEnabled;
    private int _sampleCount;
    private string _lastGeocodeCellKey;

    private void OnEnable()
    {
        RequestLocationPermission();
        TryStartService();
    }

    private void OnDisable()
    {
        if (_serviceEnabled)
        {
            Input.location.Stop();
            _serviceEnabled = false;
        }
    }

    private void Update()
    {
        if (!_serviceEnabled)
            TryStartService();

        if (Time.unscaledTime < _nextUpdateTime)
            return;

        _nextUpdateTime = Time.unscaledTime + updateIntervalSeconds;

        if (Input.location.status != LocationServiceStatus.Running)
            return;

        var raw = Input.location.lastData;
        if (raw.timestamp <= 0.001)
            return;

        var sample = new GeoCoordinate(raw.latitude, raw.longitude);
        float accuracy = Mathf.Max(1f, raw.horizontalAccuracy);

        if (!HasFix)
        {
            SmoothedLocation = sample;
            HasFix = true;
        }
        else
        {
            SmoothedLocation.latitude = Lerp(SmoothedLocation.latitude, sample.latitude, smoothingAlpha);
            SmoothedLocation.longitude = Lerp(SmoothedLocation.longitude, sample.longitude, smoothingAlpha);
        }

        AccuracyMeters = accuracy;
        HeadingDegrees = Input.compass.enabled ? Input.compass.trueHeading : 0f;
        LastUpdateTime = Time.unscaledTime;
        _sampleCount++;
        GeocodeCellKey = BuildGeocodeCell(SmoothedLocation);

        LocationUpdated?.Invoke(SmoothedLocation, AccuracyMeters, HeadingDegrees);
    }

    public bool HasCellChangedSignificantly()
    {
        if (string.IsNullOrEmpty(_lastGeocodeCellKey))
        {
            _lastGeocodeCellKey = GeocodeCellKey;
            return false;
        }

        bool changed = !string.Equals(_lastGeocodeCellKey, GeocodeCellKey, StringComparison.Ordinal);
        _lastGeocodeCellKey = GeocodeCellKey;
        return changed;
    }

    public static string BuildGeocodeCell(GeoCoordinate loc)
    {
        if (loc == null)
            return "0,0";

        // ~1.1 km grid — invalidate geocode cache when user moves to a new area.
        int latCell = (int)Math.Round(loc.latitude * 100.0);
        int lonCell = (int)Math.Round(loc.longitude * 100.0);
        return $"{latCell},{lonCell}";
    }

    public string FormatDebugCoords()
    {
        if (!HasFix)
            return "GPS: waiting…";

        return $"GPS: {SmoothedLocation.latitude:F5}, {SmoothedLocation.longitude:F5} ±{AccuracyMeters:0}m";
    }

    public void RequestLocationPermission()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.FineLocation))
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.FineLocation);
        if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.CoarseLocation))
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.CoarseLocation);
#endif
    }

    private void TryStartService()
    {
        if (_serviceEnabled)
            return;

        if (!Input.location.isEnabledByUser)
            return;

#if UNITY_ANDROID && !UNITY_EDITOR
        bool fine = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.FineLocation);
        bool coarse = UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.CoarseLocation);
        if (!fine && !coarse)
            return;
#endif

        Input.compass.enabled = true;
        Input.location.Start(5f, 5f);
        _serviceEnabled = true;
        _nextUpdateTime = Time.unscaledTime + 0.5f;
    }

    private static double Lerp(double a, double b, float t) => a + (b - a) * Mathf.Clamp01(t);
}
