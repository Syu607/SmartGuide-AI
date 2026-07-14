using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

/// <summary>
/// Manual ORS GeoJSON parser — Unity JsonUtility cannot reliably parse nested coordinate arrays.
/// </summary>
internal static class OrsJsonParser
{
    public static void ParseSummary(string json, out float distanceMeters, out float durationSeconds)
    {
        distanceMeters = ReadFloatAfterKey(json, "\"distance\"");
        durationSeconds = ReadFloatAfterKey(json, "\"duration\"");
    }

    public static void ParseLineString(string json, List<GeoCoordinate> polyline)
    {
        if (polyline == null)
            return;

        polyline.Clear();
        int coordIdx = json.IndexOf("\"coordinates\"", StringComparison.Ordinal);
        if (coordIdx < 0)
            return;

        int start = json.IndexOf('[', coordIdx);
        if (start < 0)
            return;

        int depth = 0;
        int end = -1;
        for (int i = start; i < json.Length; i++)
        {
            if (json[i] == '[') depth++;
            else if (json[i] == ']')
            {
                depth--;
                if (depth == 0)
                {
                    end = i;
                    break;
                }
            }
        }

        if (end <= start)
            return;

        string block = json.Substring(start, end - start + 1);
        int pos = 0;
        while (pos < block.Length)
        {
            int pairStart = block.IndexOf('[', pos);
            if (pairStart < 0)
                break;

            int pairEnd = block.IndexOf(']', pairStart);
            if (pairEnd < 0)
                break;

            string pair = block.Substring(pairStart + 1, pairEnd - pairStart - 1);
            string[] parts = pair.Split(',');
            if (parts.Length >= 2 &&
                double.TryParse(parts[0].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lon) &&
                double.TryParse(parts[1].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double lat))
            {
                if (Math.Abs(lat) <= 90 && Math.Abs(lon) <= 180)
                    polyline.Add(new GeoCoordinate(lat, lon));
            }

            pos = pairEnd + 1;
        }
    }

    public static void ParseSteps(string json, NavigationRoute route)
    {
        if (route == null)
            return;

        route.instructions.Clear();
        int searchFrom = 0;
        int idx = 0;

        while (true)
        {
            int stepIdx = json.IndexOf("\"steps\"", searchFrom, StringComparison.Ordinal);
            if (stepIdx < 0)
                break;

            int instrKey = json.IndexOf("\"instruction\"", stepIdx, StringComparison.Ordinal);
            if (instrKey < 0)
            {
                searchFrom = stepIdx + 7;
                continue;
            }

            string instruction = ReadQuotedString(json, instrKey + "\"instruction\"".Length);
            float dist = ReadFloatNear(json, instrKey, "\"distance\"");
            float dur = ReadFloatNear(json, instrKey, "\"duration\"");
            int type = (int)ReadFloatNear(json, instrKey, "\"type\"");

            int wpKey = json.IndexOf("\"way_points\"", instrKey, StringComparison.Ordinal);
            GeoCoordinate loc = route.polyline.Count > 0 ? route.polyline[0] : new GeoCoordinate();
            if (wpKey >= 0 && wpKey < instrKey + 400)
            {
                int wpStart = json.IndexOf('[', wpKey);
                if (wpStart >= 0)
                {
                    int wpEnd = json.IndexOf(']', wpStart);
                    if (wpEnd > wpStart)
                    {
                        string wp = json.Substring(wpStart + 1, wpEnd - wpStart - 1);
                        string[] wpParts = wp.Split(',');
                        if (wpParts.Length > 0 && int.TryParse(wpParts[0].Trim(), out int wpIndex))
                        {
                            int pi = Mathf.Clamp(wpIndex, 0, route.polyline.Count - 1);
                            if (route.polyline.Count > 0)
                                loc = route.polyline[pi];
                        }
                    }
                }
            }

            route.instructions.Add(new RouteInstruction
            {
                index = idx++,
                text = string.IsNullOrWhiteSpace(instruction) ? "Continue" : instruction,
                distanceMeters = dist,
                durationSeconds = dur,
                maneuver = MapOrsType(type),
                location = loc
            });

            searchFrom = instrKey + 20;
            if (idx > 64)
                break;
        }
    }

    private static TurnManeuver MapOrsType(int type) => type switch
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

    private static float ReadFloatAfterKey(string json, string key)
    {
        int idx = json.IndexOf(key, StringComparison.Ordinal);
        if (idx < 0)
            return 0f;

        int colon = json.IndexOf(':', idx);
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
        int windowEnd = Mathf.Min(json.Length, anchor + 500);
        int idx = json.IndexOf(key, anchor, windowEnd - anchor, StringComparison.Ordinal);
        return idx >= 0 ? ReadFloatAfterKey(json.Substring(idx), key) : 0f;
    }

    private static string ReadQuotedString(string json, int valueStart)
    {
        int quote = json.IndexOf('"', valueStart);
        if (quote < 0)
            return string.Empty;

        int end = json.IndexOf('"', quote + 1);
        if (end < 0)
            return string.Empty;

        return json.Substring(quote + 1, end - quote - 1);
    }
}
