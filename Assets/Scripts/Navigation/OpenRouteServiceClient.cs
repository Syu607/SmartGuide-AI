using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// Multi-provider routing client: ORS (optional API key) → OSRM (free) → straight-line fallback.
/// Geocoding: ORS (optional) → Nominatim (free, rate-limited).
/// </summary>
public sealed class OpenRouteServiceClient : MonoBehaviour
{
    public event Action<NavigationRoute> RouteReceived;
    public event Action<string> RouteFailed;

    public string LastRoutingProvider { get; private set; } = "none";
    public string LastGeocodeProvider { get; private set; } = "none";

    private SettingsManager _settings;
    private RouteCache _cache;
    private Coroutine _activeRequest;
    private Coroutine _activeSearch;
    private string _detectedCountryCode = string.Empty;

    public void Wire(SettingsManager settings, RouteCache cache)
    {
        _settings = settings;
        _cache = cache ?? new RouteCache();
    }

    public bool UsesFreeNavigation =>
        _settings == null || string.IsNullOrWhiteSpace(_settings.OpenRouteServiceApiKey);

    public void RequestWalkingRoute(GeoCoordinate start, GeoCoordinate end, string destinationName, bool allowCache = true)
    {
        if (_activeRequest != null)
            StopCoroutine(_activeRequest);

        _activeRequest = StartCoroutine(FetchRouteCoroutine(start, end, destinationName, allowCache));
    }

    public void SearchDestination(string query, GeoCoordinate near, Action<IReadOnlyList<SavedPlace>> onResults)
    {
        if (_activeSearch != null)
            StopCoroutine(_activeSearch);

        _activeSearch = StartCoroutine(SearchCoroutine(query, near, onResults));
    }

    private IEnumerator FetchRouteCoroutine(GeoCoordinate start, GeoCoordinate end, string destinationName, bool allowCache)
    {
        string profile = "foot-walking";
        string key = _cache.BuildRouteKey(start, end, profile);
        if (allowCache && _cache.TryLoadRoute(key, out NavigationRoute cached))
        {
            cached.destinationName = destinationName ?? cached.destinationName;
            LastRoutingProvider = "cache";
            RouteReceived?.Invoke(cached);
            _activeRequest = null;
            yield break;
        }

        NavigationRoute route = null;
        string apiKey = _settings != null ? _settings.OpenRouteServiceApiKey : string.Empty;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            yield return FetchOrsRoute(start, end, destinationName, apiKey, r => route = r);
            if (route != null && route.polyline.Count >= 2)
                LastRoutingProvider = "openrouteservice";
        }

        if (route == null || route.polyline.Count < 2)
        {
            if (FreeMapServices.IsOffline)
            {
                route = BuildFallbackRoute(start, end, destinationName);
                if (route != null)
                    LastRoutingProvider = "straight-line-offline";
            }
            else
            {
                yield return FetchOsrmRoute(start, end, destinationName, r => route = r);
                if (route != null && route.polyline.Count >= 2)
                    LastRoutingProvider = "osrm";
            }
        }

        if (route == null || route.polyline.Count < 2)
            route = BuildFallbackRoute(start, end, destinationName);

        if (route == null || route.polyline.Count < 2)
        {
            string msg = FreeMapServices.IsOffline
                ? "Offline — no walking route available. Move online or closer to destination."
                : "Could not compute walking route.";
            RouteFailed?.Invoke(msg);
            _activeRequest = null;
            yield break;
        }

        if (LastRoutingProvider == "straight-line-offline" || LastRoutingProvider == "none")
            LastRoutingProvider = route.polyline.Count == 2 ? "straight-line" : LastRoutingProvider;

        _cache.SaveRoute(key, route);
        RouteReceived?.Invoke(route);
        _activeRequest = null;
    }

    private IEnumerator FetchOrsRoute(GeoCoordinate start, GeoCoordinate end, string destinationName, string apiKey, Action<NavigationRoute> onResult)
    {
        string url = "https://api.openrouteservice.org/v2/directions/foot-walking/geojson";
        string body = BuildDirectionsBody(start, end);

        using var req = new UnityWebRequest(url, "POST");
        byte[] payload = Encoding.UTF8.GetBytes(body);
        req.uploadHandler = new UploadHandlerRaw(payload);
        req.downloadHandler = new DownloadHandlerBuffer();
        req.SetRequestHeader("Content-Type", "application/json");
        req.SetRequestHeader("Authorization", apiKey);
        req.timeout = 20;

        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Debug.LogWarning($"[ORS] Routing failed: {req.error}");
            onResult?.Invoke(null);
            yield break;
        }

        NavigationRoute route = ParseOrsDirectionsJson(req.downloadHandler.text, destinationName, end);
        onResult?.Invoke(route);
    }

    private IEnumerator FetchOsrmRoute(GeoCoordinate start, GeoCoordinate end, string destinationName, Action<NavigationRoute> onResult)
    {
        string coords = string.Format(CultureInfo.InvariantCulture,
            "{0},{1};{2},{3}",
            start.longitude, start.latitude, end.longitude, end.latitude);
        string url = $"{FreeMapServices.OsrmRouteUrl}/{coords}?overview=full&geometries=geojson&steps=true";

        using var req = UnityWebRequest.Get(url);
        FreeMapServices.ApplyOsmUserAgent(req);
        req.timeout = 20;
        yield return req.SendWebRequest();

        if (req.result != UnityWebRequest.Result.Success)
        {
            Debug.LogWarning($"[OSRM] Routing failed: {req.error}");
            onResult?.Invoke(null);
            yield break;
        }

        string json = req.downloadHandler.text;
        if (json.IndexOf("\"code\":\"Ok\"", StringComparison.OrdinalIgnoreCase) < 0 &&
            json.IndexOf("\"code\": \"Ok\"", StringComparison.OrdinalIgnoreCase) < 0)
        {
            Debug.LogWarning("[OSRM] Route response not OK.");
            onResult?.Invoke(null);
            yield break;
        }

        NavigationRoute route = OsrmJsonParser.Parse(json, destinationName, end);
        onResult?.Invoke(route);
    }

    private IEnumerator SearchCoroutine(string query, GeoCoordinate near, Action<IReadOnlyList<SavedPlace>> onResults)
    {
        var results = new List<SavedPlace>();

        if (string.IsNullOrWhiteSpace(query))
        {
            onResults?.Invoke(results);
            _activeSearch = null;
            yield break;
        }

        string geoKey = _cache.BuildGeocodeKey(query, near);
        if (_cache.TryLoadGeocode(geoKey, out List<SavedPlace> cached) && cached.Count > 0)
        {
            LastGeocodeProvider = "cache";
            if (near != null && near.latitude != 0 && near.longitude != 0 && cached.Count > 1)
                SortAndFilterByProximity(cached, near, query);
            onResults?.Invoke(cached);
            yield break;
        }

        if (FreeMapServices.IsOffline)
        {
            results.Add(ResolveCategoryPlaceholder(query, near));
            LastGeocodeProvider = "offline-placeholder";
            onResults?.Invoke(results);
            yield break;
        }

        string apiKey = _settings != null ? _settings.OpenRouteServiceApiKey : string.Empty;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            yield return SearchOrsGeocode(query, near, apiKey, results);
            if (results.Count > 0)
                LastGeocodeProvider = "openrouteservice";
        }

        if (results.Count == 0)
        {
            yield return SearchNominatim(query, near, results, _detectedCountryCode);
            if (results.Count > 0)
                LastGeocodeProvider = "nominatim";
        }

        if (results.Count == 0)
            results.Add(ResolveCategoryPlaceholder(query, near));

        if (near != null && near.latitude != 0 && near.longitude != 0 && results.Count > 1)
            SortAndFilterByProximity(results, near, query);

        if (results.Count > 0)
            _cache.SaveGeocode(geoKey, results);

        onResults?.Invoke(results);
        _activeSearch = null;
    }

    private static IEnumerator SearchOrsGeocode(string query, GeoCoordinate near, string apiKey, List<SavedPlace> results)
    {
        string encoded = UnityWebRequest.EscapeURL(query);
        string url = $"https://api.openrouteservice.org/geocode/search?api_key={apiKey}&text={encoded}&size=5";
        if (near != null && near.latitude != 0 && near.longitude != 0)
            url += string.Format(CultureInfo.InvariantCulture, "&focus.point.lat={0}&focus.point.lon={1}", near.latitude, near.longitude);

        using var req = UnityWebRequest.Get(url);
        req.timeout = 15;
        yield return req.SendWebRequest();

        if (req.result == UnityWebRequest.Result.Success)
            ParseOrsGeocodeResults(req.downloadHandler.text, results);
    }

    public void DetectCountryFromGps(GeoCoordinate near, Action<string> onCountry)
    {
        if (near == null || near.latitude == 0 && near.longitude == 0)
        {
            onCountry?.Invoke(ResolveLocaleCountryCode());
            return;
        }

        StartCoroutine(ReverseGeocodeCountryCoroutine(near, onCountry));
    }

    private static IEnumerator ReverseGeocodeCountryCoroutine(GeoCoordinate near, Action<string> onCountry)
    {
        if (FreeMapServices.IsOffline)
        {
            onCountry?.Invoke(ResolveLocaleCountryCode());
            yield break;
        }

        yield return FreeMapServices.WaitForNominatimSlot();

        string url = string.Format(CultureInfo.InvariantCulture,
            "https://nominatim.openstreetmap.org/reverse?lat={0}&lon={1}&format=json&addressdetails=1&zoom=3",
            near.latitude, near.longitude);

        using var req = UnityWebRequest.Get(url);
        FreeMapServices.ApplyOsmUserAgent(req);
        req.timeout = 12;
        yield return req.SendWebRequest();

        string code = ResolveLocaleCountryCode();
        if (req.result == UnityWebRequest.Result.Success)
        {
            string json = req.downloadHandler.text ?? string.Empty;
            int idx = json.IndexOf("\"country_code\"", StringComparison.OrdinalIgnoreCase);
            if (idx >= 0)
            {
                int q1 = json.IndexOf('"', idx + 14);
                int q2 = q1 >= 0 ? json.IndexOf('"', q1 + 1) : -1;
                if (q1 >= 0 && q2 > q1)
                {
                    string cc = json.Substring(q1 + 1, q2 - q1 - 1).Trim().ToLowerInvariant();
                    if (cc.Length == 2)
                        code = cc;
                }
            }
        }

        onCountry?.Invoke(code);
    }

    private static string ResolveLocaleCountryCode()
    {
        try
        {
            var culture = System.Globalization.CultureInfo.CurrentCulture;
            if (culture != null && !string.IsNullOrEmpty(culture.Name))
            {
                if (culture.Name.EndsWith("-IN", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(culture.TwoLetterISOLanguageName, "kn", StringComparison.OrdinalIgnoreCase))
                    return "in";
            }
        }
        catch { }

        return string.Empty;
    }

    public void SetDetectedCountryCode(string code) => _detectedCountryCode = code ?? string.Empty;

    public void ClearGeocodeCache() => _cache?.ClearGeocodeCache();

    public void InvalidateGeocodeForCell(string cellKey) => _cache?.InvalidateGeocodeNotMatchingCell(cellKey);

    private static IEnumerator SearchNominatim(string query, GeoCoordinate near, List<SavedPlace> results, string countryCode)
    {
        yield return FreeMapServices.WaitForNominatimSlot();

        string searchQuery = ExpandCategoryQuery(query);
        string encoded = UnityWebRequest.EscapeURL(searchQuery);
        string url = $"{FreeMapServices.NominatimSearchUrl}?q={encoded}&format=json&limit=8&addressdetails=0";
        if (near != null && near.latitude != 0 && near.longitude != 0)
        {
            url += string.Format(CultureInfo.InvariantCulture, "&lat={0}&lon={1}", near.latitude, near.longitude);
            url = AppendNominatimViewbox(url, near);
        }

        string cc = string.IsNullOrWhiteSpace(countryCode) ? ResolveLocaleCountryCode() : countryCode;
        if (!string.IsNullOrWhiteSpace(cc))
            url += $"&countrycodes={cc}";

        using var req = UnityWebRequest.Get(url);
        FreeMapServices.ApplyOsmUserAgent(req);
        req.timeout = 15;
        yield return req.SendWebRequest();

        if (req.result == UnityWebRequest.Result.Success)
        {
            ParseNominatimResults(req.downloadHandler.text, results);
            if (results.Count == 0 && near != null && near.latitude != 0 && near.longitude != 0)
            {
                yield return FreeMapServices.WaitForNominatimSlot();
                string fallbackUrl = $"{FreeMapServices.NominatimSearchUrl}?q={encoded}&format=json&limit=8&addressdetails=0";
                fallbackUrl += string.Format(CultureInfo.InvariantCulture, "&lat={0}&lon={1}", near.latitude, near.longitude);
                if (!string.IsNullOrWhiteSpace(cc))
                    fallbackUrl += $"&countrycodes={cc}";
                using var fallbackReq = UnityWebRequest.Get(fallbackUrl);
                FreeMapServices.ApplyOsmUserAgent(fallbackReq);
                fallbackReq.timeout = 15;
                yield return fallbackReq.SendWebRequest();
                if (fallbackReq.result == UnityWebRequest.Result.Success)
                    ParseNominatimResults(fallbackReq.downloadHandler.text, results);
            }
        }
        else
            Debug.LogWarning($"[Nominatim] Search failed: {req.error}");
    }

    private const float ProximityFilterKm = 50f;
    private const float ViewboxRadiusKm = 50f;

    private static string AppendNominatimViewbox(string url, GeoCoordinate near)
    {
        double latDelta = ViewboxRadiusKm / 111.0;
        double lonDelta = ViewboxRadiusKm / (111.0 * Math.Max(0.3, Math.Cos(near.latitude * Math.PI / 180.0)));
        double left = near.longitude - lonDelta;
        double right = near.longitude + lonDelta;
        double top = near.latitude + latDelta;
        double bottom = near.latitude - latDelta;
        return url + string.Format(CultureInfo.InvariantCulture,
            "&viewbox={0},{1},{2},{3}&bounded=1", left, top, right, bottom);
    }

    private static string ExpandCategoryQuery(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return query;

        string q = query.Trim().ToLowerInvariant();
        return q switch
        {
            "hospital" => "hospital",
            "atm" => "atm",
            "pharmacy" => "pharmacy",
            "bus_stop" => "bus stop",
            "railway" => "train station",
            "home" => query,
            _ => query
        };
    }

    private static void SortAndFilterByProximity(List<SavedPlace> results, GeoCoordinate near, string query)
    {
        if (results == null || results.Count == 0 || near == null)
            return;

        results.Sort((a, b) =>
        {
            float da = DistanceKm(near, a);
            float db = DistanceKm(near, b);
            return da.CompareTo(db);
        });

        if (LooksLikeExplicitPlaceName(query))
            return;

        float maxKm = ProximityFilterKm;
        int within = 0;
        for (int i = 0; i < results.Count; i++)
        {
            if (DistanceKm(near, results[i]) <= maxKm)
                within++;
        }

        if (within == 0)
            return;

        results.RemoveAll(p => DistanceKm(near, p) > maxKm);
    }

    private static bool LooksLikeExplicitPlaceName(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return false;

        string q = query.Trim();
        if (q.Contains(','))
            return true;

        int spaces = 0;
        foreach (char c in q)
        {
            if (c == ' ')
                spaces++;
        }

        return spaces >= 2;
    }

    private static float DistanceKm(GeoCoordinate from, SavedPlace place)
    {
        if (from == null || place == null)
            return float.MaxValue;

        if (place.latitude == 0 && place.longitude == 0)
            return 0f;

        return from.DistanceMetersTo(new GeoCoordinate(place.latitude, place.longitude)) / 1000f;
    }

    private static string BuildDirectionsBody(GeoCoordinate start, GeoCoordinate end)
    {
        var sb = new StringBuilder(256);
        sb.Append("{\"coordinates\":[[");
        sb.Append(start.longitude.ToString(CultureInfo.InvariantCulture));
        sb.Append(',');
        sb.Append(start.latitude.ToString(CultureInfo.InvariantCulture));
        sb.Append("],[");
        sb.Append(end.longitude.ToString(CultureInfo.InvariantCulture));
        sb.Append(',');
        sb.Append(end.latitude.ToString(CultureInfo.InvariantCulture));
        sb.Append("]],\"instructions\":true,\"geometry\":true}");
        return sb.ToString();
    }

    private static NavigationRoute BuildFallbackRoute(GeoCoordinate start, GeoCoordinate end, string destinationName)
    {
        if (start == null || end == null)
            return null;

        var route = new NavigationRoute
        {
            destinationName = destinationName ?? "Destination",
            destination = end,
            totalDistanceMeters = start.DistanceMetersTo(end),
            totalDurationSeconds = start.DistanceMetersTo(end) / 1.2f
        };
        route.polyline.Add(start);
        route.polyline.Add(end);
        route.instructions.Add(new RouteInstruction
        {
            index = 0,
            maneuver = TurnManeuver.Continue,
            text = FreeMapServices.IsOffline
                ? "Offline — continue straight toward destination"
                : "Continue toward destination (approximate)",
            distanceMeters = route.totalDistanceMeters,
            durationSeconds = route.totalDurationSeconds,
            location = end
        });
        return route;
    }

    private static NavigationRoute ParseOrsDirectionsJson(string json, string destinationName, GeoCoordinate end)
    {
        if (string.IsNullOrEmpty(json))
            return null;

        try
        {
            var route = new NavigationRoute
            {
                destinationName = destinationName ?? "Destination",
                destination = end ?? new GeoCoordinate()
            };

            OrsJsonParser.ParseSummary(json, out route.totalDistanceMeters, out route.totalDurationSeconds);
            OrsJsonParser.ParseLineString(json, route.polyline);
            OrsJsonParser.ParseSteps(json, route);

            if (route.polyline.Count < 2)
            {
                var wrapper = JsonUtility.FromJson<OrsGeoJsonWrapper>(WrapOrsGeoJson(json));
                if (wrapper?.features != null && wrapper.features.Length > 0)
                    LegacyFillRoute(wrapper.features[0], route);
            }

            return route.polyline.Count >= 2 ? route : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[ORS] Parse error: {e.Message}");
            return null;
        }
    }

    private static void LegacyFillRoute(OrsFeature feature, NavigationRoute route)
    {
        if (feature == null)
            return;

        route.totalDistanceMeters = feature.properties?.summary?.distance ?? route.totalDistanceMeters;
        route.totalDurationSeconds = feature.properties?.summary?.duration ?? route.totalDurationSeconds;

        if (feature.geometry?.coordinates != null)
        {
            foreach (var coord in feature.geometry.coordinates)
            {
                if (coord == null || coord.Length < 2) continue;
                route.polyline.Add(new GeoCoordinate(coord[1], coord[0]));
            }
        }

        if (feature.properties?.segments != null)
        {
            int idx = 0;
            foreach (var seg in feature.properties.segments)
            {
                if (seg?.steps == null) continue;
                foreach (var step in seg.steps)
                {
                    route.instructions.Add(new RouteInstruction
                    {
                        index = idx++,
                        text = step.instruction ?? "Continue",
                        distanceMeters = step.distance,
                        durationSeconds = step.duration,
                        maneuver = MapOrsType(step.type),
                        location = step.way_points != null && step.way_points.Length > 0 && route.polyline.Count > step.way_points[0]
                            ? route.polyline[Mathf.Min(step.way_points[0], route.polyline.Count - 1)]
                            : new GeoCoordinate()
                    });
                }
            }
        }
    }

    private static void ParseOrsGeocodeResults(string json, List<SavedPlace> results)
    {
        try
        {
            var wrapper = JsonUtility.FromJson<OrsGeocodeWrapper>(json);
            if (wrapper?.features == null) return;

            foreach (var f in wrapper.features)
            {
                if (f?.geometry?.coordinates == null || f.geometry.coordinates.Length < 2)
                    continue;

                results.Add(new SavedPlace
                {
                    id = f.properties?.id ?? Guid.NewGuid().ToString("N"),
                    label = f.properties?.label ?? f.properties?.name ?? "Place",
                    category = f.properties?.layer ?? "poi",
                    longitude = f.geometry.coordinates[0],
                    latitude = f.geometry.coordinates[1]
                });
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[ORS] Geocode parse: {e.Message}");
        }
    }

    private static void ParseNominatimResults(string json, List<SavedPlace> results)
    {
        if (string.IsNullOrEmpty(json) || !json.TrimStart().StartsWith("["))
            return;

        ParseNominatimArray(json, results);
    }

    private static void ParseNominatimArray(string json, List<SavedPlace> results)
    {
        try
        {
            var wrapper = JsonUtility.FromJson<NominatimWrapper>("{\"items\":" + ExtractJsonArray(json) + "}");
            if (wrapper?.items == null)
                return;

            foreach (var item in wrapper.items)
            {
                if (item == null || string.IsNullOrEmpty(item.lat) || string.IsNullOrEmpty(item.lon))
                    continue;

                if (!double.TryParse(item.lat, NumberStyles.Float, CultureInfo.InvariantCulture, out double lat) ||
                    !double.TryParse(item.lon, NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                    continue;

                results.Add(new SavedPlace
                {
                    id = item.place_id > 0 ? item.place_id.ToString() : Guid.NewGuid().ToString("N"),
                    label = string.IsNullOrWhiteSpace(item.display_name) ? "Place" : item.display_name,
                    category = "poi",
                    latitude = lat,
                    longitude = lon
                });
            }
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Nominatim] Geocode parse: {e.Message}");
        }
    }

    private static string ExtractJsonArray(string json)
    {
        string trimmed = json?.Trim() ?? "[]";
        return trimmed.StartsWith("[") ? trimmed : "[]";
    }

    private static SavedPlace ResolveCategoryPlaceholder(string query, GeoCoordinate near)
    {
        double lat = near != null ? near.latitude : 0;
        double lon = near != null ? near.longitude : 0;
        return new SavedPlace
        {
            id = "local_" + query.ToLowerInvariant().Replace(" ", "_"),
            label = query,
            category = CategorizeQuery(query),
            latitude = lat,
            longitude = lon
        };
    }

    private static string CategorizeQuery(string query)
    {
        string q = query.ToLowerInvariant();
        if (q.Contains("hospital")) return "hospital";
        if (q.Contains("atm")) return "atm";
        if (q.Contains("pharmacy") || q.Contains("medical")) return "pharmacy";
        if (q.Contains("bus")) return "bus_stop";
        if (q.Contains("rail") || q.Contains("station")) return "railway";
        if (q.Contains("home")) return "home";
        return "poi";
    }

    private static TurnManeuver MapOrsType(int type)
    {
        return type switch
        {
            0 => TurnManeuver.Continue,
            1 => TurnManeuver.TurnRight,
            2 => TurnManeuver.TurnLeft,
            3 => TurnManeuver.TurnSharpRight,
            4 => TurnManeuver.TurnSharpLeft,
            5 => TurnManeuver.UTurn,
            10 => TurnManeuver.Arrive,
            _ => TurnManeuver.Unknown
        };
    }

    private static string WrapOrsGeoJson(string json) =>
        json.TrimStart().StartsWith("{\"type\"") ? "{\"features\":" + ExtractFeaturesArray(json) + "}" : json;

    private static string ExtractFeaturesArray(string json)
    {
        int idx = json.IndexOf("\"features\"", StringComparison.Ordinal);
        if (idx < 0) return "[]";
        int start = json.IndexOf('[', idx);
        if (start < 0) return "[]";
        int depth = 0;
        for (int i = start; i < json.Length; i++)
        {
            if (json[i] == '[') depth++;
            else if (json[i] == ']')
            {
                depth--;
                if (depth == 0)
                    return json.Substring(start, i - start + 1);
            }
        }
        return "[]";
    }

    [Serializable] private sealed class OrsGeoJsonWrapper { public OrsFeature[] features; }
    [Serializable] private sealed class OrsFeature { public OrsGeometry geometry; public OrsProperties properties; }
    [Serializable] private sealed class OrsGeometry { public double[][] coordinates; }
    [Serializable] private sealed class OrsProperties { public OrsSummary summary; public OrsSegment[] segments; }
    [Serializable] private sealed class OrsSummary { public float distance; public float duration; }
    [Serializable] private sealed class OrsSegment { public OrsStep[] steps; }
    [Serializable] private sealed class OrsStep { public string instruction; public float distance; public float duration; public int type; public int[] way_points; }
    [Serializable] private sealed class OrsGeocodeWrapper { public OrsGeocodeFeature[] features; }
    [Serializable] private sealed class OrsGeocodeFeature { public OrsGeocodeGeometry geometry; public OrsGeocodeProperties properties; }
    [Serializable] private sealed class OrsGeocodeGeometry { public double[] coordinates; }
    [Serializable] private sealed class OrsGeocodeProperties { public string id; public string label; public string name; public string layer; }
    [Serializable] private sealed class NominatimWrapper { public NominatimItem[] items; }
    [Serializable] private sealed class NominatimItem { public long place_id; public string lat; public string lon; public string display_name; }
}
