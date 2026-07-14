using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEngine;

/// <summary>
/// Offline route + tile cache hooks under persistentDataPath/UA_AR_NAV/cache/.
/// MapLibre tile cache is stubbed (metadata only) until SDK is integrated.
/// </summary>
public sealed class RouteCache
{
    private readonly string _routeDir;
    private readonly string _geocodeDir;
    private readonly string _tileMetaDir;

    public RouteCache()
    {
        string root = Path.Combine(Application.persistentDataPath, "UA_AR_NAV", "cache");
        _routeDir = Path.Combine(root, "routes");
        _geocodeDir = Path.Combine(root, "geocode");
        _tileMetaDir = Path.Combine(root, "tiles");
        Directory.CreateDirectory(_routeDir);
        Directory.CreateDirectory(_geocodeDir);
        Directory.CreateDirectory(_tileMetaDir);
    }

    public string BuildRouteKey(GeoCoordinate start, GeoCoordinate end, string profile = "foot-walking")
    {
        string raw = $"{profile}|{start.latitude:F5},{start.longitude:F5}|{end.latitude:F5},{end.longitude:F5}";
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
        var sb = new StringBuilder(16);
        for (int i = 0; i < 8; i++)
            sb.Append(hash[i].ToString("x2"));
        return sb.ToString();
    }

    public bool TryLoadRoute(string key, out NavigationRoute route)
    {
        route = null;
        if (string.IsNullOrEmpty(key))
            return false;

        string path = Path.Combine(_routeDir, key + ".json");
        if (!File.Exists(path))
            return false;

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            route = JsonUtility.FromJson<NavigationRoute>(json);
            return route != null && route.polyline != null && route.polyline.Count > 0;
        }
        catch
        {
            return false;
        }
    }

    public void SaveRoute(string key, NavigationRoute route)
    {
        if (string.IsNullOrEmpty(key) || route == null)
            return;

        route.cachedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        string path = Path.Combine(_routeDir, key + ".json");
        File.WriteAllText(path, JsonUtility.ToJson(route), Encoding.UTF8);
    }

    public string BuildGeocodeKey(string query, GeoCoordinate near)
    {
        string nearPart = near != null ? $"{near.latitude:F3},{near.longitude:F3}" : "0,0";
        string raw = $"geocode|{query?.Trim().ToLowerInvariant()}|{nearPart}";
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
        var sb = new StringBuilder(16);
        for (int i = 0; i < 8; i++)
            sb.Append(hash[i].ToString("x2"));
        return sb.ToString();
    }

    public bool TryLoadGeocode(string key, out List<SavedPlace> places)
    {
        places = null;
        if (string.IsNullOrEmpty(key))
            return false;

        string path = Path.Combine(_geocodeDir, key + ".json");
        if (!File.Exists(path))
            return false;

        try
        {
            string json = File.ReadAllText(path, Encoding.UTF8);
            var wrapper = JsonUtility.FromJson<GeocodeCacheWrapper>(json);
            if (wrapper?.places == null || wrapper.places.Length == 0)
                return false;

            places = new List<SavedPlace>(wrapper.places);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void SaveGeocode(string key, IReadOnlyList<SavedPlace> places)
    {
        if (string.IsNullOrEmpty(key) || places == null || places.Count == 0)
            return;

        var copy = new SavedPlace[places.Count];
        for (int i = 0; i < places.Count; i++)
            copy[i] = places[i];

        string path = Path.Combine(_geocodeDir, key + ".json");
        var wrapper = new GeocodeCacheWrapper
        {
            cachedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            places = copy
        };
        File.WriteAllText(path, JsonUtility.ToJson(wrapper), Encoding.UTF8);
    }

    public void RecordTileRequest(string tileKey, bool hit)
    {
        if (string.IsNullOrEmpty(tileKey))
            return;

        string path = Path.Combine(_tileMetaDir, "tile_index.txt");
        string line = $"{DateTime.UtcNow:O}\t{tileKey}\t{(hit ? "hit" : "miss")}{Environment.NewLine}";
        try { File.AppendAllText(path, line, Encoding.UTF8); } catch { }
    }

    public void ClearGeocodeCache()
    {
        if (!Directory.Exists(_geocodeDir))
            return;

        try
        {
            foreach (string file in Directory.GetFiles(_geocodeDir, "*.json"))
                File.Delete(file);
        }
        catch { }
    }

    public void InvalidateGeocodeNotMatchingCell(string cellKey)
    {
        if (string.IsNullOrEmpty(cellKey))
            return;

        ClearGeocodeCache();
    }

    public IReadOnlyList<string> ListCachedRouteKeys()
    {
        var keys = new List<string>();
        if (!Directory.Exists(_routeDir))
            return keys;

        foreach (string file in Directory.GetFiles(_routeDir, "*.json"))
            keys.Add(Path.GetFileNameWithoutExtension(file));
        return keys;
    }

    [Serializable] private sealed class GeocodeCacheWrapper
    {
        public long cachedAtUnixMs;
        public SavedPlace[] places;
    }
}
