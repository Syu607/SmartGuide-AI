using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

/// <summary>
/// Hybrid wall/pillar perception: AR planes + depth discontinuities + vertical clustering.
/// Feeds non-COCO obstacles into RiskManager.
/// </summary>
public sealed class HybridObstaclePerception : MonoBehaviour
{
    public event Action<IReadOnlyList<HybridObstacle>> ObstaclesUpdated;

    public IReadOnlyList<HybridObstacle> LatestObstacles => _latest;

    [Range(0.3f, 4f)] public float wallMaxDistanceMeters = 3.5f;
    [Range(0.3f, 3f)] public float pillarMaxDistanceMeters = 2.5f;
    [Range(0.05f, 0.5f)] public float depthJumpThresholdMeters = 0.35f;

    private readonly List<HybridObstacle> _latest = new List<HybridObstacle>(24);
    private ARManager _ar;
    private DepthManager _depth;
    private Camera _camera;
    private int _frame;

    public void Wire(ARManager ar, DepthManager depth)
    {
        _ar = ar;
        _depth = depth;
        _camera = ar != null ? ar.ArCamera : null;
    }

    private void Update()
    {
        _frame++;
        if (_frame % 2 != 0)
            return;

        _latest.Clear();
        if (_depth == null || !_depth.HasDepthCache)
        {
            ObstaclesUpdated?.Invoke(_latest);
            return;
        }

        ScanPlanes();
        ScanDepthDiscontinuities();
        ScanPillarClusters();
        ObstaclesUpdated?.Invoke(_latest);
    }

    private void ScanPlanes()
    {
        ARPlaneManager pm = _ar != null ? _ar.PlaneManager : null;
        if (pm == null || _camera == null)
            return;

        foreach (var trackable in pm.trackables)
        {
            ARPlane plane = trackable;
            if (plane == null)
                continue;

            Vector3 camPos = _camera.transform.position;
            float dist = Vector3.Distance(camPos, plane.center);
            if (dist > wallMaxDistanceMeters || dist < 0.25f)
                continue;

            bool vertical = plane.alignment == PlaneAlignment.Vertical;
            bool largeHorizontal = plane.alignment == PlaneAlignment.HorizontalUp && plane.size.magnitude > 1.2f;
            bool doorway = vertical && plane.size.x > 0.6f && plane.size.y > 1.4f && plane.size.x < 2.5f;
            if (!vertical && !largeHorizontal)
                continue;

            Vector3 view = _camera.WorldToViewportPoint(plane.center);
            if (view.z <= 0.05f || view.x < -0.1f || view.x > 1.1f || view.y < -0.1f || view.y > 1.1f)
                continue;

            string label = doorway ? "doorway" : (vertical ? "wall" : "obstacle");
            float conf = Mathf.Clamp01(1f - dist / wallMaxDistanceMeters) * 0.85f;
            float size = Mathf.Max(plane.size.x, plane.size.y);
            float boxSize = Mathf.Clamp(size / Mathf.Max(0.5f, dist) * 0.08f, 0.06f, 0.45f);

            AddObstacle(label, new Vector2(view.x, view.y), dist, conf, boxSize, HybridObstacleSource.ArPlane);
        }
    }

    private void ScanDepthDiscontinuities()
    {
        int w = _depth.CacheWidth;
        int h = _depth.CacheHeight;
        if (w < 8 || h < 8)
            return;

        int[] columns = { w / 4, w / 2, w * 3 / 4 };
        foreach (int cx in columns)
        {
            float prev = -1f;
            for (int y = h * 2 / 5; y < h * 4 / 5; y++)
            {
                if (!_depth.TryGetDepthAtGrid(cx, y, out float d, out float conf) || d <= 0.05f)
                    continue;

                if (prev > 0f && Mathf.Abs(d - prev) >= depthJumpThresholdMeters && d < wallMaxDistanceMeters)
                {
                    float vx = cx / (float)(w - 1);
                    float vy = y / (float)(h - 1);
                    float jumpConf = Mathf.Clamp01(Mathf.Abs(d - prev) / depthJumpThresholdMeters) * conf;
                    AddObstacle("wall", new Vector2(vx, vy), Mathf.Min(d, prev), jumpConf * 0.75f, 0.12f, HybridObstacleSource.DepthDiscontinuity);
                }
                prev = d;
            }
        }
    }

    private void ScanPillarClusters()
    {
        int w = _depth.CacheWidth;
        int h = _depth.CacheHeight;
        int step = Mathf.Max(2, w / 20);

        for (int x = step; x < w - step; x += step)
        {
            int valid = 0;
            float sumDist = 0f;
            float minD = 999f;
            float maxD = 0f;
            int yStart = h * 3 / 10;
            int yEnd = h * 7 / 10;

            for (int y = yStart; y < yEnd; y++)
            {
                if (!_depth.TryGetDepthAtGrid(x, y, out float d, out _) || d <= 0.1f || d > pillarMaxDistanceMeters)
                    continue;

                valid++;
                sumDist += d;
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }

            if (valid < (yEnd - yStart) / 3)
                continue;

            float span = maxD - minD;
            if (span > 0.55f)
                continue;

            float avg = sumDist / valid;
            float vx = x / (float)(w - 1);
            float vy = 0.55f;
            float pillarConf = Mathf.Clamp01(1f - span / 0.55f) * Mathf.Clamp01(1f - avg / pillarMaxDistanceMeters);
            AddObstacle("pillar", new Vector2(vx, vy), avg, pillarConf * 0.8f, 0.08f, HybridObstacleSource.DepthCluster);
        }
    }

    private void AddObstacle(string label, Vector2 center, float distMeters, float confidence, float boxSize, HybridObstacleSource source)
    {
        for (int i = 0; i < _latest.Count; i++)
        {
            if (Vector2.Distance(_latest[i].centerViewport, center) < boxSize * 0.9f)
            {
                if (confidence > _latest[i].confidence01)
                    _latest[i] = Build(label, center, distMeters, confidence, boxSize, source);
                return;
            }
        }

        _latest.Add(Build(label, center, distMeters, confidence, boxSize, source));
    }

    private static HybridObstacle Build(string label, Vector2 center, float dist, float conf, float boxSize, HybridObstacleSource source)
    {
        float half = boxSize * 0.5f;
        return new HybridObstacle
        {
            label = label,
            centerViewport = center,
            distanceMeters = dist,
            confidence01 = Mathf.Clamp01(conf),
            bbox = Rect.MinMaxRect(
                Mathf.Clamp01(center.x - half),
                Mathf.Clamp01(center.y - half),
                Mathf.Clamp01(center.x + half),
                Mathf.Clamp01(center.y + half)),
            source = source
        };
    }
}

public enum HybridObstacleSource
{
    ArPlane = 0,
    DepthDiscontinuity = 1,
    DepthCluster = 2,
    YoloAssist = 3
}

[Serializable]
public sealed class HybridObstacle
{
    public string label = "obstacle";
    public Vector2 centerViewport;
    public Rect bbox;
    public float distanceMeters;
    public float confidence01;
    public HybridObstacleSource source;
}
