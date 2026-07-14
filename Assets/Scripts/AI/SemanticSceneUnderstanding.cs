using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Transforms raw scene graph nodes into blind-friendly semantic descriptions.
/// </summary>
public sealed class SemanticSceneUnderstanding : MonoBehaviour
{
    public void EnrichNodes(List<SceneNode> nodes)
    {
        if (nodes == null)
            return;

        for (int i = 0; i < nodes.Count; i++)
        {
            SceneNode node = nodes[i];
            if (node == null)
                continue;

            if (!string.IsNullOrEmpty(node.semanticLabel))
                continue;

            node.semanticLabel = DescribeNode(node);
        }
    }

    public string DescribeNode(SceneNode node)
    {
        if (node == null)
            return "Unknown obstacle";

        string label = node.className ?? "obstacle";
        float vx = node.velocityViewport.x;
        float vy = node.velocityViewport.y;
        bool hasMotion = node.velocityMetersPerSecond > 0.15f ||
                         node.velocityViewport.sqrMagnitude > 0.0004f;

        if (node.type == SceneNodeType.Doorway || string.Equals(label, "doorway", StringComparison.OrdinalIgnoreCase))
            return "Possible accessible passage — pass carefully";

        if (string.Equals(label, "wall", StringComparison.OrdinalIgnoreCase))
            return "Large planar obstacle blocking forward movement";

        if (string.Equals(label, "pillar", StringComparison.OrdinalIgnoreCase))
            return "Thin vertical obstacle — slight avoidance";

        if (node.type == SceneNodeType.Person || string.Equals(label, "person", StringComparison.OrdinalIgnoreCase))
        {
            if (hasMotion && Mathf.Abs(vx) > Mathf.Abs(vy) * 0.5f)
            {
                string cross = vx < 0f ? "right to left" : "left to right";
                return $"Person crossing from {cross}";
            }
            return "Person ahead on walking path";
        }

        if (node.navigationEffect == NavigationEffect.BlockPath && node.centerViewport.x > 0.35f && node.centerViewport.x < 0.65f)
        {
            string name = ObjectLabelHelper.FriendlyName(label);
            return $"{Capitalize(name)} blocking walking path";
        }

        if (node.type == SceneNodeType.MotionProxy)
            return "Moving area detected ahead — proceed with caution";

        if (node.type == SceneNodeType.DepthCluster)
            return "Obstacle detected by depth ahead";

        return ObjectLabelHelper.DescribeObject(label, node.distanceMeters, node.centerViewport.x);
    }

    public string DescribeHighestRisk(IReadOnlyList<SceneNode> nodes)
    {
        if (nodes == null || nodes.Count == 0)
            return "Path clear";

        SceneNode best = null;
        float bestScore = -1f;
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].riskScore01 > bestScore)
            {
                bestScore = nodes[i].riskScore01;
                best = nodes[i];
            }
        }

        return best != null ? DescribeNode(best) : "Path clear";
    }

    private static string Capitalize(string s)
    {
        if (string.IsNullOrEmpty(s))
            return s;
        if (char.IsUpper(s[0]))
            return s;
        return char.ToUpperInvariant(s[0]) + s.Substring(1);
    }
}
