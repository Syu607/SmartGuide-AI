using System;
using System.Collections.Generic;
using UnityEngine;

public enum RouteStatus
{
    Idle = 0,
    Searching = 1,
    Routing = 2,
    Navigating = 3,
    Rerouting = 4,
    Arrived = 5,
    Error = 6
}

public enum TurnManeuver
{
    Unknown = 0,
    Continue = 1,
    TurnLeft = 2,
    TurnRight = 3,
    TurnSharpLeft = 4,
    TurnSharpRight = 5,
    UTurn = 6,
    Arrive = 7
}

[Serializable]
public sealed class GeoCoordinate
{
    public double latitude;
    public double longitude;

    public GeoCoordinate() { }

    public GeoCoordinate(double lat, double lon)
    {
        latitude = lat;
        longitude = lon;
    }

    public float DistanceMetersTo(GeoCoordinate other)
    {
        if (other == null) return float.MaxValue;
        const double earthRadius = 6371000.0;
        double dLat = (other.latitude - latitude) * Math.PI / 180.0;
        double dLon = (other.longitude - longitude) * Math.PI / 180.0;
        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                   Math.Cos(latitude * Math.PI / 180.0) * Math.Cos(other.latitude * Math.PI / 180.0) *
                   Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        double c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
        return (float)(earthRadius * c);
    }
}

[Serializable]
public sealed class RouteInstruction
{
    public int index;
    public TurnManeuver maneuver = TurnManeuver.Continue;
    public string text = string.Empty;
    public float distanceMeters;
    public float durationSeconds;
    public GeoCoordinate location = new GeoCoordinate();
}

[Serializable]
public sealed class NavigationRoute
{
    public string destinationName = string.Empty;
    public GeoCoordinate destination = new GeoCoordinate();
    public List<GeoCoordinate> polyline = new List<GeoCoordinate>(64);
    public List<RouteInstruction> instructions = new List<RouteInstruction>(16);
    public float totalDistanceMeters;
    public float totalDurationSeconds;
    public string encodedPolyline = string.Empty;
    public long cachedAtUnixMs;
}

[Serializable]
public sealed class NavigationState
{
    public RouteStatus status = RouteStatus.Idle;
    public NavigationRoute route;
    public RouteInstruction nextInstruction;
    public float remainingDistanceMeters;
    public float etaSeconds;
    public float routeDeviationMeters;
    public string destinationQuery = string.Empty;
    public string statusMessage = string.Empty;
    public GeoCoordinate currentLocation = new GeoCoordinate();
    public float locationAccuracyMeters;
    public float headingDegrees;
    public bool isOfflineCache;

    public bool HasActiveRoute =>
        route != null && route.polyline != null && route.polyline.Count > 1 &&
        (status == RouteStatus.Navigating || status == RouteStatus.Rerouting);

    public string NextInstructionText =>
        nextInstruction != null && !string.IsNullOrWhiteSpace(nextInstruction.text)
            ? nextInstruction.text
            : "Continue straight";
}

[Serializable]
public sealed class SavedPlace
{
    public string id;
    public string label;
    public string category;
    public double latitude;
    public double longitude;
}
