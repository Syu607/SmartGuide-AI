using System;
using UnityEngine;

public enum NavigationEngineAction
{
    STOP = 0,
    MOVE_LEFT = 1,
    MOVE_RIGHT = 2,
    MOVE_SLIGHTLY_LEFT = 3,
    MOVE_SLIGHTLY_RIGHT = 4,
    CONTINUE = 5,
    WAIT = 6,
    REROUTE = 7
}

[Serializable]
public sealed class EngineDecision
{
    public NavigationEngineAction action = NavigationEngineAction.CONTINUE;
    public CorridorZone corridor = CorridorZone.Center;
    public RiskLevel riskLevel = RiskLevel.Safe;
    public float leftScore01;
    public float centerScore01;
    public float rightScore01;
    public float nearestDistanceMeters = 9999f;
    public float ttcSeconds = 9999f;
    public float confidence01;
    public string reason = "Path clear";
    public string semanticContext = string.Empty;

    public string ActionLabel => action switch
    {
        NavigationEngineAction.STOP => "STOP",
        NavigationEngineAction.MOVE_LEFT => "MOVE LEFT",
        NavigationEngineAction.MOVE_RIGHT => "MOVE RIGHT",
        NavigationEngineAction.MOVE_SLIGHTLY_LEFT => "SLIGHT LEFT",
        NavigationEngineAction.MOVE_SLIGHTLY_RIGHT => "SLIGHT RIGHT",
        NavigationEngineAction.WAIT => "WAIT",
        NavigationEngineAction.REROUTE => "REROUTE",
        _ => "CONTINUE"
    };
}

/// <summary>
/// Fuses route, GPS context, scene graph, risk, and corridor plan into navigation decisions.
/// Safety overrides shortest path when danger is imminent.
/// </summary>
public sealed class NavigationDecisionEngine : MonoBehaviour
{
    public EngineDecision Latest { get; private set; } = new EngineDecision();

    private SafeCorridorPlanner _corridorPlanner;
    private SemanticSceneUnderstanding _semantics;
    private PersonalizationManager _personalization;
    private SceneGraph _sceneGraph;
    private RiskManager _risk;

    public void Wire(
        SceneGraph sceneGraph,
        RiskManager risk,
        DepthManager depth,
        MotionManager motion,
        SemanticSceneUnderstanding semantics,
        PersonalizationManager personalization = null)
    {
        _sceneGraph = sceneGraph;
        _risk = risk;
        _semantics = semantics;
        _personalization = personalization;
        _corridorPlanner = new SafeCorridorPlanner(depth, motion, personalization);
    }

    public void SetPersonalization(PersonalizationManager personalization)
    {
        _personalization = personalization;
        _corridorPlanner?.SetPersonalization(personalization);
    }

    public EngineDecision Evaluate(
        NavigationState navState,
        VoiceIntentType userSteer,
        float gpsAccuracyMeters)
    {
        RiskLevel risk = _risk != null ? _risk.CurrentRiskLevel : RiskLevel.Safe;
        float riskScore = _risk != null ? _risk.CurrentRiskScore01 : 0f;
        var obstacles = _risk != null ? _risk.TrackedObstacles : null;

        float nearest = 9999f;
        float bestTtc = 9999f;
        if (obstacles != null)
        {
            for (int i = 0; i < obstacles.Count; i++)
            {
                if (obstacles[i].distanceMeters > 0.01f && obstacles[i].distanceMeters < nearest)
                    nearest = obstacles[i].distanceMeters;
                if (obstacles[i].ttcSeconds < bestTtc)
                    bestTtc = obstacles[i].ttcSeconds;
            }
        }

        float routeBearing = navState?.nextInstruction != null ? navState.headingDegrees : -1f;
        float walkingSpeed = _personalization != null ? _personalization.WalkingSpeedMps : 1.2f;
        CorridorPlan plan = _corridorPlanner.Plan(
            _sceneGraph != null ? _sceneGraph.Nodes : null,
            obstacles,
            navState?.headingDegrees ?? -1f,
            routeBearing,
            SafeCorridorPlanner.DefaultHorizonSeconds);

        NavigationEngineAction action = NavigationEngineAction.CONTINUE;
        float sideMargin = 0.06f + (_personalization != null ? _personalization.CorridorMarginBias : 0f);

        bool immediateDanger = risk >= RiskLevel.High || bestTtc < GetHighTtcThreshold();
        bool centerBlocked = plan.centerScore01 >= 0.72f && nearest < 1.4f;
        bool deviationReroute = navState != null && navState.HasActiveRoute && navState.routeDeviationMeters > 25f;

        if (immediateDanger || centerBlocked)
            action = NavigationEngineAction.STOP;
        else if (deviationReroute && risk <= RiskLevel.Medium)
            action = NavigationEngineAction.REROUTE;
        else if (plan.safestCorridor == CorridorZone.Left && plan.leftScore01 + sideMargin < plan.centerScore01)
            action = plan.leftScore01 < 0.45f ? NavigationEngineAction.MOVE_LEFT : NavigationEngineAction.MOVE_SLIGHTLY_LEFT;
        else if (plan.safestCorridor == CorridorZone.Right && plan.rightScore01 + sideMargin < plan.centerScore01)
            action = plan.rightScore01 < 0.45f ? NavigationEngineAction.MOVE_RIGHT : NavigationEngineAction.MOVE_SLIGHTLY_RIGHT;
        else if (risk >= RiskLevel.Medium || plan.centerScore01 >= 0.38f || nearest < 2.2f)
            action = NavigationEngineAction.WAIT;
        else
            action = NavigationEngineAction.CONTINUE;

        if (userSteer == VoiceIntentType.GoLeft)
            action = NavigationEngineAction.MOVE_SLIGHTLY_LEFT;
        else if (userSteer == VoiceIntentType.GoRight)
            action = NavigationEngineAction.MOVE_SLIGHTLY_RIGHT;

        if (gpsAccuracyMeters > 80f && action == NavigationEngineAction.CONTINUE && navState?.HasActiveRoute == true)
        {
            // Indoor / poor GPS: rely more on local scene graph.
            if (nearest < 1.8f && plan.centerScore01 > 0.35f)
                action = NavigationEngineAction.WAIT;
        }

        string semantic = _semantics != null && _sceneGraph != null
            ? _semantics.DescribeHighestRisk(_sceneGraph.Nodes)
            : string.Empty;

        Latest.action = action;
        Latest.corridor = plan.safestCorridor;
        Latest.riskLevel = risk;
        Latest.leftScore01 = plan.leftScore01;
        Latest.centerScore01 = plan.centerScore01;
        Latest.rightScore01 = plan.rightScore01;
        Latest.nearestDistanceMeters = nearest;
        Latest.ttcSeconds = bestTtc;
        Latest.confidence01 = plan.confidence01;
        Latest.semanticContext = semantic;
        Latest.reason = $"{action} via {plan.safestCorridor}: nearest {nearest:0.0}m, TTC {(bestTtc > 9000f ? "stable" : bestTtc.ToString("0.0"))}s, {plan.summary}";

        return Latest;
    }

    public static NavigationDecision ToLegacyDecision(EngineDecision engine)
    {
        if (engine == null)
            return new NavigationDecision();

        return new NavigationDecision
        {
            action = MapToLegacyAction(engine.action),
            safeCorridor = engine.corridor,
            riskLevel = engine.riskLevel,
            leftScore01 = engine.leftScore01,
            centerScore01 = engine.centerScore01,
            rightScore01 = engine.rightScore01,
            riskScore01 = engine.riskLevel >= RiskLevel.High ? 0.9f : 0.3f,
            nearestDistanceMeters = engine.nearestDistanceMeters,
            ttcSeconds = engine.ttcSeconds,
            reason = engine.reason
        };
    }

    private static NavigationAction MapToLegacyAction(NavigationEngineAction action)
    {
        return action switch
        {
            NavigationEngineAction.STOP => NavigationAction.Stop,
            NavigationEngineAction.MOVE_LEFT or NavigationEngineAction.MOVE_SLIGHTLY_LEFT => NavigationAction.GoLeft,
            NavigationEngineAction.MOVE_RIGHT or NavigationEngineAction.MOVE_SLIGHTLY_RIGHT => NavigationAction.GoRight,
            NavigationEngineAction.WAIT => NavigationAction.SlowDown,
            _ => NavigationAction.MoveForward
        };
    }

    private float GetHighTtcThreshold()
    {
        float baseT = 2f;
        if (_personalization != null)
            baseT += _personalization.SafetyThresholdBias * 0.5f;
        return baseT;
    }
}
