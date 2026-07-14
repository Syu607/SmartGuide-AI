using System.Collections;
using UnityEngine;

/// <summary>
/// Free OpenStreetMap ecosystem endpoints — no API keys required.
/// Nominatim usage policy: max 1 request/second + identifiable User-Agent.
/// </summary>
internal static class FreeMapServices
{
    public const string UserAgent = "SmartGuideAI/1.0 (assistive navigation research)";
    public const string OsmAttribution = "© OpenStreetMap contributors";

    public const string NominatimSearchUrl = "https://nominatim.openstreetmap.org/search";
    public const string OsrmRouteUrl = "https://router.project-osrm.org/route/v1/foot";

    private static float _lastNominatimRequestTime = -999f;

    public static IEnumerator WaitForNominatimSlot()
    {
        float elapsed = Time.unscaledTime - _lastNominatimRequestTime;
        if (elapsed < 1.05f)
            yield return new WaitForSecondsRealtime(1.05f - elapsed);
        _lastNominatimRequestTime = Time.unscaledTime;
    }

    public static void ApplyOsmUserAgent(UnityEngine.Networking.UnityWebRequest req)
    {
        if (req == null)
            return;
        req.SetRequestHeader("User-Agent", UserAgent);
    }

    public static bool IsOffline =>
        Application.internetReachability == NetworkReachability.NotReachable;
}
