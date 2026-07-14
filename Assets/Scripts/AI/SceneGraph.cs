using System;
using System.Collections.Generic;
using UnityEngine;

public enum SceneNodeType
{
    Unknown = 0,
    Object = 1,
    Person = 2,
    Vehicle = 3,
    Structure = 4,
    DepthCluster = 5,
    MotionProxy = 6,
    Doorway = 7
}

public enum NavigationEffect
{
    None = 0,
    BlockPath = 1,
    PartialBlock = 2,
    Passable = 3,
    Caution = 4,
    Opportunity = 5
}

[Serializable]
public sealed class SceneNode
{
    public int id;
    public SceneNodeType type;
    public string className;
    public string semanticLabel;
    public Vector3 positionWorld;
    public Vector2 centerViewport;
    public float distanceMeters;
    public string directionLabel = "ahead";
    public Vector2 velocityViewport;
    public float velocityMetersPerSecond;
    public float confidence01;
    public float ttcSeconds = 9999f;
    public RiskLevel riskLevel = RiskLevel.Safe;
    public float riskScore01;
    public NavigationEffect navigationEffect = NavigationEffect.Caution;
    public string source = "unknown";
    public Rect bbox;
}

/// <summary>
/// Unified scene graph fusing YOLO tracks, hybrid structure, depth clusters, and motion proxies.
/// </summary>
public sealed class SceneGraph : MonoBehaviour
{
    public event Action<IReadOnlyList<SceneNode>> GraphUpdated;

    public IReadOnlyList<SceneNode> Nodes => _nodes;
    public int NodeCount => _nodes.Count;
    public float LastUpdateTime { get; private set; }

    private readonly List<SceneNode> _nodes = new List<SceneNode>(48);

    private DetectionManager _det;
    private RiskManager _risk;
    private HybridObstaclePerception _hybrid;
    private MotionManager _motion;
    private DepthManager _depth;
    private SemanticSceneUnderstanding _semantics;

    public void Wire(
        DetectionManager det,
        RiskManager risk,
        HybridObstaclePerception hybrid,
        MotionManager motion,
        DepthManager depth,
        SemanticSceneUnderstanding semantics = null)
    {
        _det = det;
        _risk = risk;
        _hybrid = hybrid;
        _motion = motion;
        _depth = depth;
        _semantics = semantics;
    }

    public void Rebuild()
    {
        _nodes.Clear();

        if (_risk != null)
        {
            var obstacles = _risk.Obstacles;
            for (int i = 0; i < obstacles.Count; i++)
            {
                RiskManager.ObstacleInfo info = obstacles[i];
                TrackedObstacle t = info.trackedObstacle;
                if (t == null)
                    continue;

                var node = new SceneNode
                {
                    id = t.id,
                    className = t.className,
                    centerViewport = t.centerViewport,
                    bbox = t.bbox,
                    distanceMeters = t.distanceMeters,
                    velocityViewport = t.velocityViewportPerSecond,
                    velocityMetersPerSecond = t.closingSpeedMetersPerSecond,
                    confidence01 = Mathf.Clamp01(t.detectionConfidence01),
                    ttcSeconds = t.ttcSeconds,
                    riskLevel = t.riskLevel,
                    riskScore01 = t.riskScore01,
                    directionLabel = ObjectLabelHelper.DirectionPhrase(t.centerViewport.x),
                    source = t.id < 0 ? "hybrid" : "yolo"
                };
                node.type = ClassifyType(t.className);
                node.navigationEffect = ClassifyEffect(node.type, t.className, t.distanceMeters);
                _nodes.Add(node);
            }
        }

        if (_hybrid != null)
        {
            var hybridList = _hybrid.LatestObstacles;
            for (int i = 0; i < hybridList.Count; i++)
            {
                HybridObstacle h = hybridList[i];
                if (h == null || HasNearbyNode(h.centerViewport, 0.10f))
                    continue;

                var node = new SceneNode
                {
                    id = -200 - i,
                    className = h.label,
                    centerViewport = h.centerViewport,
                    bbox = h.bbox,
                    distanceMeters = h.distanceMeters,
                    confidence01 = h.confidence01,
                    ttcSeconds = h.distanceMeters / 0.55f,
                    riskLevel = ClassifyRiskFromTtc(h.distanceMeters / 0.55f),
                    riskScore01 = Mathf.Clamp01(1f - h.distanceMeters / 5f) * h.confidence01,
                    directionLabel = ObjectLabelHelper.DirectionPhrase(h.centerViewport.x),
                    type = string.Equals(h.label, "doorway", StringComparison.OrdinalIgnoreCase)
                        ? SceneNodeType.Doorway
                        : SceneNodeType.Structure,
                    navigationEffect = string.Equals(h.label, "doorway", StringComparison.OrdinalIgnoreCase)
                        ? NavigationEffect.Opportunity
                        : NavigationEffect.BlockPath,
                    source = "hybrid"
                };
                _nodes.Add(node);
            }
        }

        float motion01 = _motion != null ? _motion.MotionIntensity01 : 0f;
        if (motion01 > 0.35f && _nodes.Count == 0)
        {
            _nodes.Add(new SceneNode
            {
                id = -900,
                type = SceneNodeType.MotionProxy,
                className = "motion",
                semanticLabel = "Moving area detected ahead",
                centerViewport = new Vector2(0.5f, 0.55f),
                distanceMeters = 2.5f,
                confidence01 = motion01 * 0.6f,
                ttcSeconds = 4f,
                riskLevel = RiskLevel.Low,
                riskScore01 = motion01 * 0.35f,
                navigationEffect = NavigationEffect.Caution,
                source = "motion"
            });
        }

        if (_semantics != null)
            _semantics.EnrichNodes(_nodes);

        LastUpdateTime = Time.unscaledTime;
        GraphUpdated?.Invoke(_nodes);
    }

    private bool HasNearbyNode(Vector2 center, float radius)
    {
        for (int i = 0; i < _nodes.Count; i++)
        {
            if (Vector2.Distance(_nodes[i].centerViewport, center) < radius)
                return true;
        }
        return false;
    }

    private static SceneNodeType ClassifyType(string className)
    {
        if (string.IsNullOrEmpty(className))
            return SceneNodeType.Unknown;

        string n = className.ToLowerInvariant();
        if (n == "person")
            return SceneNodeType.Person;
        if (n is "car" or "bus" or "truck" or "motorcycle" or "bicycle" or "train")
            return SceneNodeType.Vehicle;
        if (n is "wall" or "pillar")
            return SceneNodeType.Structure;
        if (n is "doorway" or "door")
            return SceneNodeType.Doorway;
        if (n == "obstacle")
            return SceneNodeType.DepthCluster;
        return SceneNodeType.Object;
    }

    private static NavigationEffect ClassifyEffect(SceneNodeType type, string className, float distance)
    {
        if (type == SceneNodeType.Doorway)
            return NavigationEffect.Opportunity;
        if (type == SceneNodeType.Structure)
        {
            if (string.Equals(className, "pillar", StringComparison.OrdinalIgnoreCase))
                return NavigationEffect.PartialBlock;
            return NavigationEffect.BlockPath;
        }
        if (type == SceneNodeType.Person || type == SceneNodeType.Vehicle)
            return distance < 2f ? NavigationEffect.BlockPath : NavigationEffect.Caution;
        if (distance < 1.2f)
            return NavigationEffect.BlockPath;
        return NavigationEffect.Caution;
    }

    private static RiskLevel ClassifyRiskFromTtc(float ttc)
    {
        if (ttc < 1f) return RiskLevel.Critical;
        if (ttc < 2f) return RiskLevel.High;
        if (ttc < 5f) return RiskLevel.Medium;
        if (ttc < 8f) return RiskLevel.Low;
        return RiskLevel.Safe;
    }
}
