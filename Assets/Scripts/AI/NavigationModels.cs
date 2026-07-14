using System;
using System.Collections.Generic;
using UnityEngine;

public enum NavigationAction
{
    MoveForward = 0,
    SlowDown = 1,
    GoLeft = 2,
    GoRight = 3,
    Stop = 4
}

public enum CorridorZone
{
    Left = 0,
    Center = 1,
    Right = 2
}

[Serializable]
public sealed class TrackedObject
{
    public int id;
    public int classId;
    public string className;
    public Rect bbox;
    public Vector2 center;
    public Vector2 velocityViewportPerSecond;
    public float confidence;
    public int ageFrames;
    public int missedFrames;
    public int consecutiveHits;
    public float lastSeenTime;
    public bool isConfirmed;

    // Enriched by RiskManager / depth fusion (IEEE evaluation attributes)
    public float distanceMeters;
    public float closingSpeedMetersPerSecond;
    public float ttcSeconds = 9999f;
    public float riskScore01;
    public RiskLevel riskLevel = RiskLevel.Safe;
    public float stability01;
    public string directionLabel = "ahead";

    public string DirectionFromVelocity
    {
        get
        {
            Vector2 v = velocityViewportPerSecond;
            if (v.sqrMagnitude < 0.0004f)
                return "stationary";
            if (Mathf.Abs(v.x) >= Mathf.Abs(v.y))
                return v.x < 0f ? "moving left" : "moving right";
            return v.y < 0f ? "approaching" : "receding";
        }
    }

    public Detection ToDetection()
    {
        return new Detection(
            bbox.xMin,
            bbox.yMin,
            bbox.xMax,
            bbox.yMax,
            confidence,
            classId,
            className
        )
        {
            trackId = id,
            velocityX = velocityViewportPerSecond.x,
            velocityY = velocityViewportPerSecond.y
        };
    }
}

[Serializable]
public sealed class TrackedObstacle
{
    public int id;
    public string className;
    public Rect bbox;
    public Vector2 centerViewport;
    public Vector2 velocityViewportPerSecond;
    public float distanceMeters;
    public float depthConfidence01;
    public float detectionConfidence01;
    public float closingSpeedMetersPerSecond;
    public float ttcSeconds;
    public float uncertainty01;
    public RiskLevel riskLevel;
    public float riskScore01;
    public int ageFrames;
    public int missedFrames;
}

[Serializable]
public sealed class NavigationDecision
{
    public NavigationAction action = NavigationAction.MoveForward;
    public CorridorZone safeCorridor = CorridorZone.Center;
    public RiskLevel riskLevel = RiskLevel.Safe;
    public float leftScore01;
    public float centerScore01;
    public float rightScore01;
    public float riskScore01;
    public float nearestDistanceMeters = 9999f;
    public float ttcSeconds = 9999f;
    public string reason = "Path clear";

    public string ActionLabel
    {
        get
        {
            return action switch
            {
                NavigationAction.Stop => "STOP",
                NavigationAction.GoLeft => "GO LEFT",
                NavigationAction.GoRight => "GO RIGHT",
                NavigationAction.SlowDown => "SLOW DOWN",
                _ => "MOVE FORWARD"
            };
        }
    }
}

[Serializable]
public sealed class CorridorPlan
{
    public float leftScore01;
    public float centerScore01;
    public float rightScore01;
    public CorridorZone safestCorridor = CorridorZone.Center;
    public float predictionHorizonSeconds = 2.5f;
    public float confidence01;
    public string summary = "clear";
}

/// <summary>
/// Confidence-weighted L/C/R corridor scoring with 2–3 second prediction horizon.
/// </summary>
public sealed class SafeCorridorPlanner
{
    public const float DefaultHorizonSeconds = 2.5f;

    private readonly DepthManager _depth;
    private readonly MotionManager _motion;
    private PersonalizationManager _personalization;

    public SafeCorridorPlanner(DepthManager depth, MotionManager motion, PersonalizationManager personalization = null)
    {
        _depth = depth;
        _motion = motion;
        _personalization = personalization;
    }

    public void SetPersonalization(PersonalizationManager personalization) => _personalization = personalization;

    public CorridorPlan Plan(
        IReadOnlyList<SceneNode> nodes,
        IReadOnlyList<TrackedObstacle> obstacles,
        float userHeadingDegrees,
        float routeBearingDegrees,
        float horizonSeconds = DefaultHorizonSeconds)
    {
        horizonSeconds = Mathf.Clamp(horizonSeconds, 1.5f, 3f);
        float safetyBias = _personalization != null ? _personalization.SafetyThresholdBias : 0f;

        float left = ScoreZone(CorridorZone.Left, nodes, obstacles, horizonSeconds, userHeadingDegrees, routeBearingDegrees, safetyBias);
        float center = ScoreZone(CorridorZone.Center, nodes, obstacles, horizonSeconds, userHeadingDegrees, routeBearingDegrees, safetyBias);
        float right = ScoreZone(CorridorZone.Right, nodes, obstacles, horizonSeconds, userHeadingDegrees, routeBearingDegrees, safetyBias);

        CorridorZone safest = CorridorZone.Center;
        float safestScore = center;
        if (left < safestScore) { safest = CorridorZone.Left; safestScore = left; }
        if (right < safestScore) { safest = CorridorZone.Right; safestScore = right; }

        float conf = ComputeConfidence(nodes, obstacles);

        return new CorridorPlan
        {
            leftScore01 = left,
            centerScore01 = center,
            rightScore01 = right,
            safestCorridor = safest,
            predictionHorizonSeconds = horizonSeconds,
            confidence01 = conf,
            summary = $"L/C/R {left:0.00}/{center:0.00}/{right:0.00} h={horizonSeconds:0.0}s"
        };
    }

    private float ScoreZone(
        CorridorZone zone,
        IReadOnlyList<SceneNode> nodes,
        IReadOnlyList<TrackedObstacle> obstacles,
        float horizonSeconds,
        float userHeading,
        float routeBearing,
        float safetyBias)
    {
        float xMin = zone == CorridorZone.Left ? 0f : (zone == CorridorZone.Center ? 0.35f : 0.65f);
        float xMax = zone == CorridorZone.Left ? 0.35f : (zone == CorridorZone.Center ? 0.65f : 1f);
        Vector2 depthPoint = new Vector2((xMin + xMax) * 0.5f, 0.58f);

        int count = 0;
        float sumDist = 0f;
        float sumRisk = 0f;
        float sumTtc = 0f;
        float sumPred = 0f;
        float confWeight = 0f;

        AccumulateObstacles(obstacles, xMin, xMax, horizonSeconds, ref count, ref sumDist, ref sumRisk, ref sumTtc, ref sumPred, ref confWeight);
        AccumulateNodes(nodes, xMin, xMax, horizonSeconds, ref count, ref sumDist, ref sumRisk, ref sumTtc, ref sumPred, ref confWeight);

        float avgDist = count > 0 ? sumDist / count : 6f;
        float avgRisk = count > 0 ? sumRisk / count : 0f;
        float avgTtc = count > 0 ? sumTtc / count : 10f;
        float predFactor = count > 0 ? sumPred / Mathf.Max(1f, confWeight) : 0f;

        float freeSpace = 1f;
        if (_depth != null && _depth.TryGetDistanceMeters(depthPoint, out float depthMeters, out float depthUnc))
            freeSpace = Mathf.Clamp01(depthMeters / 5f) * (1f - Mathf.Clamp01(depthUnc));

        float score = SensorFusion.ScoreCorridorZone(count, avgDist, avgRisk, avgTtc, freeSpace);
        score = Mathf.Clamp01(score + predFactor * 0.22f + safetyBias * 0.08f);

        float routeAlign = RouteAlignmentBonus(zone, userHeading, routeBearing);
        score = Mathf.Clamp01(score - routeAlign * 0.06f);

        if (_depth != null)
        {
            float depthOnly = 0f;
            AddDepthCorridorScore(depthPoint, ref depthOnly);
            float motion01 = _motion != null ? _motion.MotionIntensity01 : 0f;
            float fused = SensorFusion.FusedConfidence01(0.7f, freeSpace, motion01);
            score = SensorFusion.CorridorFusionScore(score, depthOnly, fused);
        }

        return Mathf.Clamp01(score);
    }

    private static void AccumulateObstacles(
        IReadOnlyList<TrackedObstacle> obstacles,
        float xMin, float xMax, float horizonSeconds,
        ref int count, ref float sumDist, ref float sumRisk, ref float sumTtc, ref float sumPred, ref float confWeight)
    {
        if (obstacles == null)
            return;

        for (int i = 0; i < obstacles.Count; i++)
        {
            TrackedObstacle o = obstacles[i];
            if (o.centerViewport.x < xMin || o.centerViewport.x > xMax)
                continue;

            count++;
            sumDist += o.distanceMeters;
            sumRisk += o.riskScore01;
            sumTtc += o.ttcSeconds > 9000f ? 10f : o.ttcSeconds;
            float pred = PredictCollision01(o.distanceMeters, o.closingSpeedMetersPerSecond, horizonSeconds);
            sumPred += pred * o.detectionConfidence01;
            confWeight += o.detectionConfidence01;
        }
    }

    private static void AccumulateNodes(
        IReadOnlyList<SceneNode> nodes,
        float xMin, float xMax, float horizonSeconds,
        ref int count, ref float sumDist, ref float sumRisk, ref float sumTtc, ref float sumPred, ref float confWeight)
    {
        if (nodes == null)
            return;

        for (int i = 0; i < nodes.Count; i++)
        {
            SceneNode n = nodes[i];
            if (n.centerViewport.x < xMin || n.centerViewport.x > xMax)
                continue;

            count++;
            sumDist += n.distanceMeters;
            sumRisk += n.riskScore01;
            sumTtc += n.ttcSeconds > 9000f ? 10f : n.ttcSeconds;
            float closing = n.velocityMetersPerSecond > 0.05f ? n.velocityMetersPerSecond : 0.55f;
            float pred = PredictCollision01(n.distanceMeters, closing, horizonSeconds);
            sumPred += pred * n.confidence01;
            confWeight += n.confidence01;
        }
    }

    private static float PredictCollision01(float distanceMeters, float closingSpeed, float horizonSeconds)
    {
        if (distanceMeters <= 0.01f || closingSpeed <= 0.01f)
            return distanceMeters < 0.8f ? 1f : 0.2f;

        float ttc = distanceMeters / closingSpeed;
        if (ttc <= horizonSeconds)
            return Mathf.Clamp01(1f - ttc / horizonSeconds);
        return Mathf.Clamp01(0.15f * (horizonSeconds / Mathf.Max(0.1f, ttc)));
    }

    private static float RouteAlignmentBonus(CorridorZone zone, float userHeading, float routeBearing)
    {
        if (routeBearing < 0f || userHeading < 0f)
            return 0f;

        float delta = Mathf.DeltaAngle(userHeading, routeBearing);
        if (delta < -25f && zone == CorridorZone.Left)
            return 0.5f;
        if (delta > 25f && zone == CorridorZone.Right)
            return 0.5f;
        if (Mathf.Abs(delta) < 15f && zone == CorridorZone.Center)
            return 0.35f;
        return 0f;
    }

    private void AddDepthCorridorScore(Vector2 point, ref float score)
    {
        float meters;
        float uncertainty;
        if (_depth == null || !_depth.TryGetDistanceMeters(point, out meters, out uncertainty))
            return;

        if (meters <= 0.01f || meters > 5f)
            return;

        float depthScore = Mathf.Clamp01((1f - meters / 5f) * (1f - Mathf.Clamp01(uncertainty)));
        float motion01 = _motion != null ? _motion.MotionIntensity01 : 0f;
        float fused = SensorFusion.FusedConfidence01(0.7f, 1f - uncertainty, motion01);
        score = SensorFusion.CorridorFusionScore(score, depthScore, fused);
    }

    private static float ComputeConfidence(IReadOnlyList<SceneNode> nodes, IReadOnlyList<TrackedObstacle> obstacles)
    {
        float sum = 0f;
        int n = 0;
        if (obstacles != null)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                sum += obstacles[i].detectionConfidence01;
                n++;
            }
        }
        if (nodes != null)
        {
            for (int i = 0; i < nodes.Count; i++)
            {
                sum += nodes[i].confidence01;
                n++;
            }
        }
        return n > 0 ? sum / n : 0.5f;
    }
}
