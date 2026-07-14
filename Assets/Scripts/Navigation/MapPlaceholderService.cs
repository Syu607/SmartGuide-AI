using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.UI;

/// <summary>
/// Polished corner mini-map: procedural/OSM background, route polyline, user/destination markers,
/// turn arrow, and deviation tint. MapLibre SDK is not bundled — this is the production map UX.
/// </summary>
public sealed class MapPlaceholderService : MonoBehaviour
{
    private const int MapSize = 280;
    private const string OsmAttribution = FreeMapServices.OsmAttribution;

    private UIManager _ui;
    private RawImage _mapImage;
    private Image _mapFrame;
    private TextMeshProUGUI _attributionText;
    private TextMeshProUGUI _turnArrow;
    private Image _userDot;
    private Image _destMarker;
    private Texture2D _routeTexture;
    private NavigationState _lastState;
    private bool _fetchingTile;
    private string _lastTileKey = string.Empty;

    public void Wire(UIManager ui) => _ui = ui;

    public void UpdateDisplay(NavigationState state)
    {
        _lastState = state;
        EnsurePanel();

        bool show = state != null &&
                    (state.HasActiveRoute ||
                     state.status == RouteStatus.Searching ||
                     state.status == RouteStatus.Routing ||
                     state.status == RouteStatus.Navigating ||
                     state.status == RouteStatus.Rerouting);

        if (_mapFrame != null && _mapFrame.gameObject.activeSelf != show)
            _mapFrame.gameObject.SetActive(show);

        if (_ui?.MapHudRoot != null && show)
            RaiseMapAboveCamera();

        if (!show || state == null)
            return;

        float dev = state.routeDeviationMeters;
        float t = state.HasActiveRoute ? Mathf.Clamp01(dev / 25f) : 0f;
        Color frameColor = Color.Lerp(
            new Color(0.15f, 0.85f, 0.45f, 0.95f),
            new Color(0.95f, 0.55f, 0.2f, 0.95f),
            t);
        if (_mapFrame != null)
            _mapFrame.color = frameColor;

        if (state.status == RouteStatus.Rerouting && _turnArrow != null)
            _turnArrow.text = "↻";

        if (state.route?.polyline != null && state.route.polyline.Count > 1)
        {
            DrawRouteMap(state);
            UpdateMarkers(state);
            UpdateTurnArrow(state);
            TryFetchOsmTile(state);
        }
        else if (state.currentLocation != null && state.route?.destination != null &&
                 (state.currentLocation.latitude != 0 || state.currentLocation.longitude != 0))
        {
            DrawStraightLinePreview(state);
            if (_turnArrow != null)
                _turnArrow.text = stateIconForStatus(state);
        }
        else
        {
            DrawIdleGrid(state.statusMessage);
            HideMarkers();
        }
    }

    private void DrawStraightLinePreview(NavigationState state)
    {
        EnsureTexture();
        var start = state.currentLocation;
        var end = state.route.destination;
        var preview = new List<GeoCoordinate> { start, end };

        GetBounds(preview, start, end, out double minLat, out double maxLat, out double minLon, out double maxLon);

        var pixels = new Color32[MapSize * MapSize];
        FillGridBackground(pixels, MapSize);

        double latSpan = System.Math.Max(0.00008, maxLat - minLat);
        double lonSpan = System.Math.Max(0.00008, maxLon - minLon);

        int x0 = LonToX(start.longitude, minLon, lonSpan);
        int y0 = LatToY(start.latitude, minLat, latSpan);
        int x1 = LonToX(end.longitude, minLon, lonSpan);
        int y1 = LatToY(end.latitude, minLat, latSpan);
        DrawThickLine(pixels, MapSize, x0, y0, x1, y1, new Color32(120, 180, 255, 220), 2);

        _routeTexture.SetPixels32(pixels);
        _routeTexture.Apply(false);

        if (_attributionText != null)
            _attributionText.text = string.IsNullOrWhiteSpace(state.statusMessage) ? OsmAttribution : state.statusMessage;

        var mapRt = (RectTransform)_mapImage.transform;
        PlaceMarker(_userDot, start, minLat, minLon, latSpan, lonSpan, mapRt);
        PlaceMarker(_destMarker, end, minLat, minLon, latSpan, lonSpan, mapRt);
    }

    private void RaiseMapAboveCamera()
    {
        if (_ui?.MapHudRoot == null)
            return;

        var mapRoot = _ui.MapHudRoot;
        var parent = mapRoot.parent;
        if (parent == null)
            return;

        var overlay = parent.Find("DetectionOverlay");
        int targetIndex = overlay != null ? overlay.GetSiblingIndex() : parent.childCount - 1;
        mapRoot.SetSiblingIndex(Mathf.Max(1, targetIndex - 1));
    }

    private void EnsurePanel()
    {
        if (_mapImage != null || _ui == null || _ui.MapHudRoot == null)
            return;

        var root = _ui.MapHudRoot;

        var frameGo = new GameObject("MapFrame", typeof(RectTransform), typeof(Image));
        frameGo.transform.SetParent(root, false);
        var frameRt = (RectTransform)frameGo.transform;
        frameRt.anchorMin = Vector2.zero;
        frameRt.anchorMax = Vector2.one;
        frameRt.offsetMin = Vector2.zero;
        frameRt.offsetMax = Vector2.zero;
        _mapFrame = frameGo.GetComponent<Image>();
        _mapFrame.color = new Color(0.15f, 0.85f, 0.45f, 0.95f);
        _mapFrame.raycastTarget = false;

        var mapGo = new GameObject("MapTexture", typeof(RectTransform), typeof(RawImage));
        mapGo.transform.SetParent(frameGo.transform, false);
        var mapRt = (RectTransform)mapGo.transform;
        mapRt.anchorMin = Vector2.zero;
        mapRt.anchorMax = Vector2.one;
        mapRt.offsetMin = new Vector2(4, 4);
        mapRt.offsetMax = new Vector2(-4, -22);
        _mapImage = mapGo.GetComponent<RawImage>();
        _mapImage.raycastTarget = false;
        _mapImage.color = Color.white;

        var attrGo = new GameObject("Attribution", typeof(RectTransform), typeof(TextMeshProUGUI));
        attrGo.transform.SetParent(frameGo.transform, false);
        var attrRt = (RectTransform)attrGo.transform;
        attrRt.anchorMin = new Vector2(0, 0);
        attrRt.anchorMax = new Vector2(1, 0);
        attrRt.pivot = new Vector2(0.5f, 0);
        attrRt.sizeDelta = new Vector2(0, 18);
        attrRt.anchoredPosition = new Vector2(0, 2);
        _attributionText = attrGo.GetComponent<TextMeshProUGUI>();
        _attributionText.text = OsmAttribution;
        _attributionText.fontSize = 11;
        _attributionText.color = new Color(1f, 1f, 1f, 0.55f);
        _attributionText.alignment = TextAlignmentOptions.Center;
        _attributionText.raycastTarget = false;

        _userDot = CreateMarker(frameGo.transform, "UserDot", new Color(0.2f, 0.6f, 1f, 1f), 14f);
        _destMarker = CreateMarker(frameGo.transform, "DestMarker", new Color(1f, 0.25f, 0.3f, 1f), 16f);

        var arrowGo = new GameObject("TurnArrow", typeof(RectTransform), typeof(TextMeshProUGUI));
        arrowGo.transform.SetParent(frameGo.transform, false);
        var arrowRt = (RectTransform)arrowGo.transform;
        arrowRt.anchorMin = new Vector2(0.5f, 0.5f);
        arrowRt.anchorMax = new Vector2(0.5f, 0.5f);
        arrowRt.sizeDelta = new Vector2(64, 64);
        arrowRt.anchoredPosition = new Vector2(0, 8);
        _turnArrow = arrowGo.GetComponent<TextMeshProUGUI>();
        _turnArrow.fontSize = 42;
        _turnArrow.fontStyle = FontStyles.Bold;
        _turnArrow.color = new Color(1f, 1f, 1f, 0.85f);
        _turnArrow.alignment = TextAlignmentOptions.Center;
        _turnArrow.raycastTarget = false;
        _turnArrow.text = "↑";

        frameGo.SetActive(false);
    }

    private static Image CreateMarker(Transform parent, string name, Color color, float size)
    {
        var go = new GameObject(name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rt = (RectTransform)go.transform;
        rt.sizeDelta = new Vector2(size, size);
        var img = go.GetComponent<Image>();
        img.color = color;
        img.raycastTarget = false;
        go.SetActive(false);
        return img;
    }

    private void HideMarkers()
    {
        if (_userDot != null) _userDot.gameObject.SetActive(false);
        if (_destMarker != null) _destMarker.gameObject.SetActive(false);
        if (_turnArrow != null) _turnArrow.text = "…";
    }

    private void UpdateMarkers(NavigationState state)
    {
        if (state.route?.polyline == null || state.route.polyline.Count < 2)
        {
            HideMarkers();
            return;
        }

        GetBounds(state.route.polyline, state.currentLocation, state.route.destination,
            out double minLat, out double maxLat, out double minLon, out double maxLon);

        double latSpan = System.Math.Max(0.00008, maxLat - minLat);
        double lonSpan = System.Math.Max(0.00008, maxLon - minLon);

        var mapRt = (RectTransform)_mapImage.transform;
        PlaceMarker(_userDot, state.currentLocation, minLat, minLon, latSpan, lonSpan, mapRt);
        PlaceMarker(_destMarker, state.route.destination, minLat, minLon, latSpan, lonSpan, mapRt);
    }

    private static void PlaceMarker(Image marker, GeoCoordinate coord, double minLat, double minLon, double latSpan, double lonSpan, RectTransform mapRt)
    {
        if (marker == null || coord == null)
            return;

        float nx = (float)((coord.longitude - minLon) / lonSpan);
        float ny = (float)(1.0 - (coord.latitude - minLat) / latSpan);
        nx = Mathf.Clamp01(nx);
        ny = Mathf.Clamp01(ny);

        var mrt = marker.rectTransform;
        mrt.anchorMin = new Vector2(nx, ny);
        mrt.anchorMax = new Vector2(nx, ny);
        mrt.anchoredPosition = Vector2.zero;
        marker.gameObject.SetActive(true);
    }

    private void UpdateTurnArrow(NavigationState state)
    {
        if (_turnArrow == null || state.nextInstruction == null)
            return;

        _turnArrow.text = state.nextInstruction.maneuver switch
        {
            TurnManeuver.TurnLeft => "↰",
            TurnManeuver.TurnRight => "↱",
            TurnManeuver.TurnSharpLeft => "↶",
            TurnManeuver.TurnSharpRight => "↷",
            TurnManeuver.UTurn => "↩",
            TurnManeuver.Arrive => "◎",
            _ => "↑"
        };
    }

    private void DrawRouteMap(NavigationState state)
    {
        EnsureTexture();
        var polyline = state.route.polyline;
        GetBounds(polyline, state.currentLocation, state.route.destination,
            out double minLat, out double maxLat, out double minLon, out double maxLon);

        var pixels = new Color32[MapSize * MapSize];
        FillGridBackground(pixels, MapSize);

        double latSpan = System.Math.Max(0.00008, maxLat - minLat);
        double lonSpan = System.Math.Max(0.00008, maxLon - minLon);

        for (int i = 0; i < polyline.Count - 1; i++)
        {
            int x0 = LonToX(polyline[i].longitude, minLon, lonSpan);
            int y0 = LatToY(polyline[i].latitude, minLat, latSpan);
            int x1 = LonToX(polyline[i + 1].longitude, minLon, lonSpan);
            int y1 = LatToY(polyline[i + 1].latitude, minLat, latSpan);
            DrawThickLine(pixels, MapSize, x0, y0, x1, y1, new Color32(50, 210, 100, 255), 3);
        }

        if (state.currentLocation != null)
        {
            int ux = LonToX(state.currentLocation.longitude, minLon, lonSpan);
            int uy = LatToY(state.currentLocation.latitude, minLat, latSpan);
            DrawFilledCircle(pixels, MapSize, ux, uy, 5, new Color32(60, 160, 255, 255));
        }

        if (state.route.destination != null)
        {
            int dx = LonToX(state.route.destination.longitude, minLon, lonSpan);
            int dy = LatToY(state.route.destination.latitude, minLat, latSpan);
            DrawFilledCircle(pixels, MapSize, dx, dy, 6, new Color32(255, 70, 80, 255));
        }

        _routeTexture.SetPixels32(pixels);
        _routeTexture.Apply(false);
    }

    private void DrawIdleGrid(string message)
    {
        EnsureTexture();
        var pixels = new Color32[MapSize * MapSize];
        FillGridBackground(pixels, MapSize);
        _routeTexture.SetPixels32(pixels);
        _routeTexture.Apply(false);
        if (_turnArrow != null)
            _turnArrow.text = stateIconForStatus(_lastState);
        if (_attributionText != null)
            _attributionText.text = string.IsNullOrWhiteSpace(message) ? OsmAttribution : message;
    }

    private static string stateIconForStatus(NavigationState state)
    {
        if (state == null) return "…";
        return state.status switch
        {
            RouteStatus.Searching => "🔍",
            RouteStatus.Routing => "⏳",
            RouteStatus.Rerouting => "↻",
            RouteStatus.Error => "!",
            _ => "…"
        };
    }

    private void EnsureTexture()
    {
        if (_routeTexture != null)
            return;

        _routeTexture = new Texture2D(MapSize, MapSize, TextureFormat.RGBA32, false);
        _routeTexture.filterMode = FilterMode.Bilinear;
        if (_mapImage != null)
            _mapImage.texture = _routeTexture;
    }

    private void TryFetchOsmTile(NavigationState state)
    {
        // Optional OSM background — only while route polyline is not yet rendered (avoids overwriting map texture).
        if (_fetchingTile || state?.currentLocation == null)
            return;
        if (state.route?.polyline != null && state.route.polyline.Count > 1)
            return;

        int zoom = 16;
        var (tx, ty) = LatLonToTile(state.currentLocation.latitude, state.currentLocation.longitude, zoom);
        string key = $"{zoom}_{tx}_{ty}";
        if (key == _lastTileKey)
            return;

        _lastTileKey = key;
        StartCoroutine(FetchOsmTileCoroutine(zoom, tx, ty));
    }

    private IEnumerator FetchOsmTileCoroutine(int zoom, int x, int y)
    {
        _fetchingTile = true;
        string url = $"https://tile.openstreetmap.org/{zoom}/{x}/{y}.png";
        using var req = UnityWebRequest.Get(url);
        FreeMapServices.ApplyOsmUserAgent(req);
        req.timeout = 8;
        yield return req.SendWebRequest();

        _fetchingTile = false;
        if (req.result != UnityWebRequest.Result.Success || _mapImage == null)
            yield break;

        var data = req.downloadHandler?.data;
        if (data == null || data.Length == 0)
            yield break;

        var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!tex.LoadImage(data))
        {
            Destroy(tex);
            yield break;
        }

        _mapImage.texture = tex;
        if (_attributionText != null)
            _attributionText.text = OsmAttribution;
    }

    private static void GetBounds(List<GeoCoordinate> polyline, GeoCoordinate user, GeoCoordinate dest,
        out double minLat, out double maxLat, out double minLon, out double maxLon)
    {
        double boundsMinLat = double.MaxValue;
        double boundsMaxLat = double.MinValue;
        double boundsMinLon = double.MaxValue;
        double boundsMaxLon = double.MinValue;

        void Include(GeoCoordinate c)
        {
            if (c == null) return;
            boundsMinLat = System.Math.Min(boundsMinLat, c.latitude);
            boundsMaxLat = System.Math.Max(boundsMaxLat, c.latitude);
            boundsMinLon = System.Math.Min(boundsMinLon, c.longitude);
            boundsMaxLon = System.Math.Max(boundsMaxLon, c.longitude);
        }

        if (polyline != null)
        {
            for (int i = 0; i < polyline.Count; i++)
                Include(polyline[i]);
        }
        Include(user);
        Include(dest);

        double padLat = System.Math.Max(0.00015, (boundsMaxLat - boundsMinLat) * 0.12);
        double padLon = System.Math.Max(0.00015, (boundsMaxLon - boundsMinLon) * 0.12);
        minLat = boundsMinLat - padLat;
        maxLat = boundsMaxLat + padLat;
        minLon = boundsMinLon - padLon;
        maxLon = boundsMaxLon + padLon;
    }

    private static int LatToY(double lat, double minLat, double latSpan)
    {
        int margin = 12;
        int range = MapSize - margin * 2;
        return (int)((1.0 - (lat - minLat) / latSpan) * range + margin);
    }

    private static int LonToX(double lon, double minLon, double lonSpan)
    {
        int margin = 12;
        int range = MapSize - margin * 2;
        return (int)((lon - minLon) / lonSpan * range + margin);
    }

    private static (int x, int y) LatLonToTile(double lat, double lon, int zoom)
    {
        int n = 1 << zoom;
        int x = (int)((lon + 180.0) / 360.0 * n);
        double latRad = lat * System.Math.PI / 180.0;
        int y = (int)((1.0 - System.Math.Log(System.Math.Tan(latRad) + 1.0 / System.Math.Cos(latRad)) / System.Math.PI) / 2.0 * n);
        return (x, y);
    }

    private static void FillGridBackground(Color32[] pixels, int size)
    {
        var bg = new Color32(18, 28, 38, 235);
        var grid = new Color32(28, 42, 56, 255);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool line = x % 28 == 0 || y % 28 == 0;
                pixels[y * size + x] = line ? grid : bg;
            }
        }
    }

    private static void DrawThickLine(Color32[] pixels, int size, int x0, int y0, int x1, int y1, Color32 color, int thickness)
    {
        for (int t = -thickness; t <= thickness; t++)
            DrawLine(pixels, size, x0 + t, y0, x1 + t, y1, color);
        for (int t = -thickness; t <= thickness; t++)
            DrawLine(pixels, size, x0, y0 + t, x1, y1 + t, color);
    }

    private static void DrawLine(Color32[] pixels, int size, int x0, int y0, int x1, int y1, Color32 color)
    {
        int dx = Mathf.Abs(x1 - x0);
        int dy = Mathf.Abs(y1 - y0);
        int sx = x0 < x1 ? 1 : -1;
        int sy = y0 < y1 ? 1 : -1;
        int err = dx - dy;

        while (true)
        {
            if (x0 >= 0 && x0 < size && y0 >= 0 && y0 < size)
                pixels[y0 * size + x0] = color;

            if (x0 == x1 && y0 == y1)
                break;

            int e2 = 2 * err;
            if (e2 > -dy) { err -= dy; x0 += sx; }
            if (e2 < dx) { err += dx; y0 += sy; }
        }
    }

    private static void DrawFilledCircle(Color32[] pixels, int size, int cx, int cy, int radius, Color32 color)
    {
        int r2 = radius * radius;
        for (int y = cy - radius; y <= cy + radius; y++)
        {
            for (int x = cx - radius; x <= cx + radius; x++)
            {
                if (x < 0 || x >= size || y < 0 || y >= size)
                    continue;
                int dx = x - cx;
                int dy = y - cy;
                if (dx * dx + dy * dy <= r2)
                    pixels[y * size + x] = color;
            }
        }
    }
}
