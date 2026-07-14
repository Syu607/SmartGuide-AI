using System.Diagnostics;
using UnityEngine;

public sealed class PerformanceManager : MonoBehaviour
{
    public const int FrameTimeWindow = 60;

    public float SmoothedFps { get; private set; }
    public float CurrentFps { get; private set; }
    public float AvgFps { get; private set; }
    public float LastFrameTimeMs { get; private set; }
    public float AvgFrameTimeMs { get; private set; }
    public float MinFrameTimeMs { get; private set; }
    public float MaxFrameTimeMs { get; private set; }
    public float LastDetectionMs { get; private set; }
    public float LastDepthMs { get; private set; }
    public float LastMotionMs { get; private set; }

    private float _fpsAccum;
    private int _fpsFrames;
    private float _fpsNextTime;
    private readonly System.Collections.Generic.List<float> _frameTimeHistory = new System.Collections.Generic.List<float>(FrameTimeWindow);
    private readonly System.Collections.Generic.List<float> _fpsHistory = new System.Collections.Generic.List<float>(FrameTimeWindow);

    private readonly Stopwatch _sw = new Stopwatch();

    private void Awake()
    {
        _fpsNextTime = Time.unscaledTime + 0.5f;
    }

    private void Update()
    {
        float dt = Time.unscaledDeltaTime;
        if (dt > 0f)
        {
            CurrentFps = 1f / dt;
            LastFrameTimeMs = dt * 1000f;
            PushRolling(_frameTimeHistory, LastFrameTimeMs);
            PushRolling(_fpsHistory, CurrentFps);
            AvgFrameTimeMs = AvgList(_frameTimeHistory);
            MinFrameTimeMs = MinList(_frameTimeHistory);
            MaxFrameTimeMs = MaxList(_frameTimeHistory);
            AvgFps = AvgList(_fpsHistory);
        }

        _fpsAccum += dt;
        _fpsFrames++;
        if (Time.unscaledTime >= _fpsNextTime)
        {
            float avgDt = _fpsFrames > 0 ? (_fpsAccum / _fpsFrames) : 0f;
            float fps = avgDt > 0 ? (1f / avgDt) : 0f;
            SmoothedFps = SmoothedFps <= 0 ? fps : Mathf.Lerp(SmoothedFps, fps, 0.35f);

            _fpsAccum = 0f;
            _fpsFrames = 0;
            _fpsNextTime = Time.unscaledTime + 0.5f;
        }
    }

    private static void PushRolling(System.Collections.Generic.List<float> list, float value)
    {
        list.Add(value);
        if (list.Count > FrameTimeWindow)
            list.RemoveAt(0);
    }

    private static float AvgList(System.Collections.Generic.List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float sum = 0f;
        for (int i = 0; i < values.Count; i++) sum += values[i];
        return sum / values.Count;
    }

    private static float MinList(System.Collections.Generic.List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float min = values[0];
        for (int i = 1; i < values.Count; i++)
            if (values[i] < min) min = values[i];
        return min;
    }

    private static float MaxList(System.Collections.Generic.List<float> values)
    {
        if (values == null || values.Count == 0) return 0f;
        float max = values[0];
        for (int i = 1; i < values.Count; i++)
            if (values[i] > max) max = values[i];
        return max;
    }

    public void MarkDetectionMs(float ms) => LastDetectionMs = ms;
    public void MarkDepthMs(float ms) => LastDepthMs = ms;
    public void MarkMotionMs(float ms) => LastMotionMs = ms;

    public void BeginMeasure()
    {
        _sw.Restart();
    }

    public float EndMeasureMs()
    {
        _sw.Stop();
        return (float)_sw.Elapsed.TotalMilliseconds;
    }
}

