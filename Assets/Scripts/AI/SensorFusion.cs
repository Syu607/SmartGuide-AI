using UnityEngine;

/// <summary>
/// Fuses depth confidence, detection confidence, and motion for adaptive scoring.
/// </summary>
public static class SensorFusion
{
    public static float FusedConfidence01(float detectionConf, float depthConf, float motionIntensity01)
    {
        float det = Mathf.Clamp01(detectionConf);
        float depth = Mathf.Clamp01(depthConf);
        float motionPenalty = Mathf.Clamp01(motionIntensity01) * 0.15f;
        return Mathf.Clamp01(0.55f * det + 0.45f * depth - motionPenalty);
    }

    public static float AdaptiveConfidenceThreshold(float baseThreshold, float fps, float targetFps = 30f)
    {
        float baseT = Mathf.Clamp(baseThreshold, 0.05f, 0.9f);
        if (fps >= targetFps)
            return baseT;

        float deficit = (targetFps - fps) / targetFps;
        return Mathf.Clamp(baseT + deficit * 0.12f, baseT, 0.85f);
    }

    public static float CorridorFusionScore(float obstacleScore, float depthScore, float fusedConf)
    {
        return Mathf.Clamp01((obstacleScore * 0.6f + depthScore * 0.4f) * (0.5f + 0.5f * fusedConf));
    }

    /// <summary>
    /// Score a corridor zone: higher = more blocked. Uses count, avg distance, risk, free-space inverse.
    /// </summary>
    public static float ScoreCorridorZone(
        int obstacleCount,
        float avgDistanceMeters,
        float avgRiskScore,
        float avgTtcSeconds,
        float freeSpace01)
    {
        float countFactor = Mathf.Clamp01(obstacleCount / 3f);
        float distFactor = avgDistanceMeters > 0.01f ? Mathf.Clamp01(1f - avgDistanceMeters / 5f) : 0.2f;
        float ttcFactor = avgTtcSeconds > 9000f ? 0.1f : Mathf.Clamp01(1f - avgTtcSeconds / 6f);
        float freePenalty = 1f - Mathf.Clamp01(freeSpace01);
        return Mathf.Clamp01(
            0.30f * countFactor +
            0.25f * distFactor +
            0.25f * avgRiskScore +
            0.12f * ttcFactor +
            0.08f * freePenalty);
    }
}
