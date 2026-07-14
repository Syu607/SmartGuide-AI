using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Maps COCO / hybrid labels to blind-friendly spoken names and short UI text.
/// </summary>
public static class ObjectLabelHelper
{
    private static readonly Dictionary<string, string> FriendlyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["person"] = "person crossing",
        ["bicycle"] = "bicycle",
        ["car"] = "car",
        ["motorcycle"] = "motorcycle",
        ["bus"] = "bus",
        ["train"] = "train",
        ["truck"] = "truck",
        ["chair"] = "chair",
        ["couch"] = "couch",
        ["bed"] = "bed",
        ["dining table"] = "table",
        ["toilet"] = "toilet",
        ["tv"] = "television",
        ["laptop"] = "laptop",
        ["keyboard"] = "keyboard on desk",
        ["mouse"] = "computer mouse",
        ["cell phone"] = "phone",
        ["bottle"] = "bottle",
        ["cup"] = "cup",
        ["backpack"] = "backpack",
        ["handbag"] = "bag",
        ["suitcase"] = "suitcase",
        ["umbrella"] = "umbrella",
        ["potted plant"] = "plant",
        ["bench"] = "bench",
        ["dog"] = "dog",
        ["cat"] = "cat",
        ["stop sign"] = "stop sign",
        ["fire hydrant"] = "fire hydrant",
        ["traffic light"] = "traffic light",
        ["parking meter"] = "parking meter",
        ["wall"] = "wall",
        ["pillar"] = "pillar",
        ["obstacle"] = "obstacle",
        ["stairs"] = "stairs",
        ["door"] = "door",
        ["doorway"] = "doorway"
    };

    private static readonly HashSet<string> SignLabels = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "stop sign", "traffic light", "fire hydrant", "parking meter", "bench"
    };

    public static string FriendlyName(string rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel))
            return "obstacle";

        string key = rawLabel.Trim();
        if (FriendlyNames.TryGetValue(key, out string friendly))
            return friendly;

        if (key.Length > 0)
            return char.ToLowerInvariant(key[0]) + key.Substring(1);

        return "obstacle";
    }

    public static bool IsSignOrLandmark(string rawLabel) =>
        !string.IsNullOrWhiteSpace(rawLabel) && SignLabels.Contains(rawLabel.Trim());

    public static string DirectionPhrase(float centerViewportX)
    {
        if (centerViewportX < 0.38f)
            return "on your left";
        if (centerViewportX > 0.62f)
            return "on your right";
        return "ahead";
    }

    public static string DescribeObject(string rawLabel, float distanceMeters, float centerViewportX, bool includeDistance = true)
    {
        string name = FriendlyName(rawLabel);
        string dir = DirectionPhrase(centerViewportX);

        if (IsSignOrLandmark(rawLabel))
            name = AppendSignGuidance(rawLabel, name);

        if (string.Equals(rawLabel, "keyboard", StringComparison.OrdinalIgnoreCase))
            name = "keyboard on desk";

        if (string.Equals(rawLabel, "wall", StringComparison.OrdinalIgnoreCase))
            name = "wall blocking path";

        if (string.Equals(rawLabel, "pillar", StringComparison.OrdinalIgnoreCase))
            name = "pillar";

        if (string.Equals(rawLabel, "doorway", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(rawLabel, "door", StringComparison.OrdinalIgnoreCase))
            name = "doorway opening — pass carefully";

        if (includeDistance && distanceMeters > 0.01f)
            return $"{name}, {distanceMeters:0.0} meters {dir}";

        return $"{name} {dir}";
    }

    private static string AppendSignGuidance(string rawLabel, string name)
    {
        if (string.Equals(rawLabel, "stop sign", StringComparison.OrdinalIgnoreCase))
            return "stop sign — prepare to halt";
        if (string.Equals(rawLabel, "traffic light", StringComparison.OrdinalIgnoreCase))
            return "traffic light ahead";
        if (string.Equals(rawLabel, "fire hydrant", StringComparison.OrdinalIgnoreCase))
            return "fire hydrant near path";
        if (string.Equals(rawLabel, "bench", StringComparison.OrdinalIgnoreCase))
            return "bench on path";
        return name;
    }

    public static string SemanticPhrase(string rawLabel, float distanceMeters, float centerViewportX, Vector2 velocityViewport)
    {
        bool hasMotion = velocityViewport.sqrMagnitude > 0.0004f;
        if (string.Equals(rawLabel, "person", StringComparison.OrdinalIgnoreCase) && hasMotion)
        {
            string cross = velocityViewport.x < 0f ? "right to left" : "left to right";
            return $"Person crossing from {cross}";
        }
        return DescribeObject(rawLabel, distanceMeters, centerViewportX);
    }
}
