using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Priority queue for fused navigation guidance. STOP/Critical always wins over route turns.
/// </summary>
public sealed class GuidancePriorityQueue
{
    public enum Priority
    {
        Low = 0,
        Route = 1,
        Caution = 2,
        Steering = 3,
        Stop = 4,
        Emergency = 5
    }

    private readonly List<(Priority priority, string message, float interval)> _pending = new List<(Priority, string, float)>(8);
    private string _lastSpoken = string.Empty;
    private float _lastSpokenTime;
    private Priority _lastPriority = Priority.Low;
    private string _lastEnqueued = string.Empty;
    private float _lastEnqueueTime;

    public void Enqueue(Priority priority, string message, float intervalSeconds)
    {
        if (string.IsNullOrWhiteSpace(message))
            return;

        message = message.Trim();
        float now = UnityEngine.Time.unscaledTime;
        bool isEmergency = priority >= Priority.Stop;

        if (!isEmergency &&
            string.Equals(_lastEnqueued, message, StringComparison.Ordinal) &&
            now - _lastEnqueueTime < Math.Max(2f, intervalSeconds))
            return;

        for (int i = 0; i < _pending.Count; i++)
        {
            if (string.Equals(_pending[i].message, message, StringComparison.Ordinal))
                return;
        }

        _pending.Add((priority, message, Math.Max(0.5f, intervalSeconds)));
        _pending.Sort((a, b) => b.priority.CompareTo(a.priority));
        _lastEnqueued = message;
        _lastEnqueueTime = now;
    }

    public bool TryDequeue(float now, float minRepeatSeconds, out string message, out float interval, out Priority priority)
    {
        message = null;
        interval = 2f;
        priority = Priority.Low;

        if (_pending.Count == 0)
            return false;

        var top = _pending[0];
        _pending.RemoveAt(0);

        bool isEmergency = top.priority >= Priority.Stop;
        bool sameMessage = string.Equals(_lastSpoken, top.message, StringComparison.Ordinal);
        float sinceLast = now - _lastSpokenTime;
        float repeatWindow = isEmergency ? 1.2f : Math.Max(minRepeatSeconds, 3f);

        if (!isEmergency && sameMessage && sinceLast < repeatWindow)
            return false;

        if (!isEmergency && top.priority < _lastPriority && sinceLast < 1.5f)
            return false;

        message = top.message;
        interval = top.interval;
        priority = top.priority;
        _lastSpoken = top.message;
        _lastSpokenTime = now;
        _lastPriority = top.priority;
        return true;
    }

    public void Clear() => _pending.Clear();

    public void MarkPathClear()
    {
        _lastPriority = Priority.Low;
    }
}
