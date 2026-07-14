using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Manual OSRM route JSON parser — Unity JsonUtility cannot parse nested coordinate arrays.
/// </summary>
internal static class OsrmJsonParser
{
    public static NavigationRoute Parse(string json, string destinationName, GeoCoordinate end)
    {
        if (string.IsNullOrEmpty(json) || json.IndexOf("\"routes\"", StringComparison.Ordinal) < 0)
            return null;

        try
        {
            var route = new NavigationRoute
            {
                destinationName = destinationName ?? "Destination",
                destination = end ?? new GeoCoordinate()
            };

            int routesIdx = json.IndexOf("\"routes\"", StringComparison.Ordinal);
            route.totalDistanceMeters = ReadFirstFloatAfterKey(json, routesIdx, "\"distance\"");
            route.totalDurationSeconds = ReadFirstFloatAfterKey(json, routesIdx, "\"duration\"");

            OrsJsonParser.ParseLineString(json, route.polyline);
            ParseOsrmSteps(json, route);

            if (route.instructions.Count == 0 && route.polyline.Count >= 2)
            {
                route.instructions.Add(new RouteInstruction
                {
                    index = 0,
                    maneuver = TurnManeuver.Continue,
                    text = "Continue toward destination",
                    distanceMeters = route.totalDistanceMeters,
                    durationSeconds = route.totalDurationSeconds,
                    location = route.polyline[route.polyline.Count - 1]
                });
            }

            return route.polyline.Count >= 2 ? route : null;
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[OSRM] Parse error: {e.Message}");
            return null;
        }
    }

    private static void ParseOsrmSteps(string json, NavigationRoute route)
    {
        if (route == null)
            return;

        route.instructions.Clear();
        int searchFrom = 0;
        int idx = 0;

        while (idx < 64)
        {
            int maneuverIdx = json.IndexOf("\"maneuver\"", searchFrom, StringComparison.Ordinal);
            if (maneuverIdx < 0)
                break;

            string type = ReadStringField(json, maneuverIdx, "\"type\"");
            string modifier = ReadStringField(json, maneuverIdx, "\"modifier\"");
            GeoCoordinate loc = ReadLocationField(json, maneuverIdx);

            float dist = ReadFloatNear(json, maneuverIdx, "\"distance\"");
            float dur = ReadFloatNear(json, maneuverIdx, "\"duration\"");
            string roadName = ReadStringField(json, maneuverIdx, "\"name\"");

            string text = BuildInstructionText(type, modifier, roadName);
            route.instructions.Add(new RouteInstruction
            {
                index = idx++,
                text = text,
                distanceMeters = dist,
                durationSeconds = dur,
                maneuver = MapOsrmManeuver(type, modifier),
                location = loc.latitude != 0 || loc.longitude != 0
                    ? loc
                    : route.polyline.Count > 0 ? route.polyline[Mathf.Min(idx, route.polyline.Count - 1)] : new GeoCoordinate()
            });

            searchFrom = maneuverIdx + 12;
        }
    }

    private static string BuildInstructionText(string type, string modifier, string roadName)
    {
        string turn = MapOsrmManeuver(type, modifier) switch
        {
            TurnManeuver.TurnLeft => "Turn left",
            TurnManeuver.TurnRight => "Turn right",
            TurnManeuver.TurnSharpLeft => "Turn sharp left",
            TurnManeuver.TurnSharpRight => "Turn sharp right",
            TurnManeuver.UTurn => "Make a U-turn",
            TurnManeuver.Arrive => "Arrive at destination",
            _ => "Continue"
        };

        if (!string.IsNullOrWhiteSpace(roadName) && turn != "Continue" && turn != "Arrive at destination")
            return $"{turn} onto {roadName}";
        if (!string.IsNullOrWhiteSpace(roadName) && turn == "Continue")
            return $"Continue on {roadName}";
        return turn;
    }

    private static TurnManeuver MapOsrmManeuver(string type, string modifier)
    {
        string mod = modifier?.ToLowerInvariant() ?? string.Empty;
        string t = type?.ToLowerInvariant() ?? string.Empty;

        if (t == "arrive")
            return TurnManeuver.Arrive;

        if (mod.Contains("uturn") || mod == "uturn")
            return TurnManeuver.UTurn;

        if (mod.Contains("sharp left"))
            return TurnManeuver.TurnSharpLeft;
        if (mod.Contains("sharp right"))
            return TurnManeuver.TurnSharpRight;
        if (mod.Contains("left"))
            return TurnManeuver.TurnLeft;
        if (mod.Contains("right"))
            return TurnManeuver.TurnRight;

        return TurnManeuver.Continue;
    }

    private static GeoCoordinate ReadLocationField(string json, int anchor)
    {
        int locKey = json.IndexOf("\"location\"", anchor, StringComparison.Ordinal);
        if (locKey < 0 || locKey > anchor + 400)
            return new GeoCoordinate();

        int start = json.IndexOf('[', locKey);
        int end = json.IndexOf(']', start);
        if (start < 0 || end <= start)
            return new GeoCoordinate();

        string pair = json.Substring(start + 1, end - start - 1);
        string[] parts = pair.Split(',');
        if (parts.Length >= 2 &&
            double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) &&
            double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
        {
            return new GeoCoordinate(lat, lon);
        }

        return new GeoCoordinate();
    }

    private static string ReadStringField(string json, int anchor, string key)
    {
        int idx = json.IndexOf(key, anchor, StringComparison.Ordinal);
        if (idx < 0 || idx > anchor + 500)
            return string.Empty;

        int colon = json.IndexOf(':', idx);
        if (colon < 0)
            return string.Empty;

        int quote = json.IndexOf('"', colon + 1);
        if (quote < 0)
            return string.Empty;

        int end = json.IndexOf('"', quote + 1);
        if (end < 0)
            return string.Empty;

        return json.Substring(quote + 1, end - quote - 1);
    }

    private static float ReadFirstFloatAfterKey(string json, int startFrom, string key)
    {
        int idx = json.IndexOf(key, startFrom, StringComparison.Ordinal);
        return idx >= 0 ? ReadFloatAfterKey(json, idx) : 0f;
    }

    private static float ReadFloatAfterKey(string json, int keyIndex)
    {
        int colon = json.IndexOf(':', keyIndex);
        if (colon < 0)
            return 0f;

        int end = colon + 1;
        while (end < json.Length && char.IsWhiteSpace(json[end]))
            end++;

        int stop = end;
        while (stop < json.Length && (char.IsDigit(json[stop]) || json[stop] == '.' || json[stop] == '-'))
            stop++;

        if (stop <= end)
            return 0f;

        return float.TryParse(json.Substring(end, stop - end), NumberStyles.Float, CultureInfo.InvariantCulture, out float v) ? v : 0f;
    }

    private static float ReadFloatNear(string json, int anchor, string key)
    {
        int windowEnd = Mathf.Min(json.Length, anchor + 600);
        int idx = json.IndexOf(key, anchor, windowEnd - anchor, StringComparison.Ordinal);
        return idx >= 0 ? ReadFloatAfterKey(json, idx) : 0f;
    }
}
