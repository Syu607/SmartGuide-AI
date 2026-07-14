using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

public sealed class DepthManager : MonoBehaviour
{
    private ARManager _ar;
    private PerformanceManager _perf;
    private SettingsManager _settings;

    private AROcclusionManager _occlusion;

    private int _frame;

    private int _cacheW = 160;
    private int _cacheH = 120;
    private float[] _depthMeters;
    private byte[] _confidence;
    private readonly float[] _sampleDistances = new float[16];
    private readonly float[] _sampleUncertainties = new float[16];
    private bool _hasDepth;
    private bool _hasConfidence;
    private float _lastUpdateTime;

    public bool HasDepthCache => _hasDepth;
    public int CacheWidth => _cacheW;
    public int CacheHeight => _cacheH;

    public void Wire(ARManager ar, PerformanceManager perf, SettingsManager settings)
    {
        _ar = ar;
        _perf = perf;
        _settings = settings;
        _occlusion = _ar != null ? _ar.OcclusionManager : UnityEngine.Object.FindAnyObjectByType<AROcclusionManager>();
    }

    private void Awake()
    {
        _depthMeters = new float[_cacheW * _cacheH];
        _confidence = new byte[_cacheW * _cacheH];
    }

    private void OnEnable()
    {
        _frame = 0;
        _hasDepth = false;
        _hasConfidence = false;
    }

    private void Update()
    {
        _frame++;
        if (_frame % 3 != 0)
            return;

        UpdateDepthCache();
    }

    public bool TryGetDepthAtGrid(int x, int y, out float meters, out float confidence01)
    {
        meters = 0f;
        confidence01 = 0f;
        if (!_hasDepth || _depthMeters == null)
            return false;

        x = Mathf.Clamp(x, 0, _cacheW - 1);
        y = Mathf.Clamp(y, 0, _cacheH - 1);
        int idx = y * _cacheW + x;
        float d = _depthMeters[idx];
        if (float.IsNaN(d) || float.IsInfinity(d) || d <= 0.01f)
            return false;

        meters = d;
        confidence01 = _hasConfidence ? _confidence[idx] / 255f : 0.5f;
        return true;
    }

    public bool TryGetDistanceMeters(Vector2 viewportPoint, out float meters, out float uncertainty01)
    {
        meters = 0f;
        uncertainty01 = 1f;

        if (!_hasDepth)
            return false;

        int x = Mathf.Clamp(Mathf.RoundToInt(viewportPoint.x * (_cacheW - 1)), 0, _cacheW - 1);
        int y = Mathf.Clamp(Mathf.RoundToInt(viewportPoint.y * (_cacheH - 1)), 0, _cacheH - 1);
        int idx = y * _cacheW + x;

        float d = _depthMeters[idx];
        if (float.IsNaN(d) || float.IsInfinity(d) || d <= 0.01f)
            return false;

        meters = d;

        if (_hasConfidence)
        {
            float conf01 = _confidence[idx] / 255f;
            uncertainty01 = 1f - conf01;
        }
        else
        {
            float age = Time.unscaledTime - _lastUpdateTime;
            uncertainty01 = Mathf.Clamp01(0.25f + age * 0.5f);
        }

        return true;
    }

    public bool TryEstimateDistanceMeters(Rect viewportRect, out float meters, out float uncertainty01, out float confidence01)
    {
        meters = 0f;
        uncertainty01 = 1f;
        confidence01 = 0f;

        if (!_hasDepth)
            return false;

        Rect r = ClampRect01(viewportRect);
        if (r.width <= 0.0001f || r.height <= 0.0001f)
            return TryGetDistanceMeters(r.center, out meters, out uncertainty01);

        int count = 0;
        AddDepthSample(r.center, ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.35f), Mathf.Lerp(r.yMin, r.yMax, 0.35f)), ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.65f), Mathf.Lerp(r.yMin, r.yMax, 0.35f)), ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.35f), Mathf.Lerp(r.yMin, r.yMax, 0.65f)), ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.65f), Mathf.Lerp(r.yMin, r.yMax, 0.65f)), ref count);
        AddDepthSample(new Vector2(r.center.x, Mathf.Lerp(r.yMin, r.yMax, 0.30f)), ref count);
        AddDepthSample(new Vector2(r.center.x, Mathf.Lerp(r.yMin, r.yMax, 0.70f)), ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.30f), r.center.y), ref count);
        AddDepthSample(new Vector2(Mathf.Lerp(r.xMin, r.xMax, 0.70f), r.center.y), ref count);

        if (count <= 0)
            return false;

        ArraySort(_sampleDistances, count);
        meters = _sampleDistances[count / 2];

        float unc = 0f;
        for (int i = 0; i < count; i++)
            unc += _sampleUncertainties[i];

        uncertainty01 = Mathf.Clamp01(unc / count);
        confidence01 = Mathf.Clamp01((count / 9f) * (1f - uncertainty01));
        return true;
    }

    private void AddDepthSample(Vector2 viewportPoint, ref int count)
    {
        if (count >= _sampleDistances.Length)
            return;

        float meters;
        float uncertainty;
        if (!TryGetDistanceMeters(viewportPoint, out meters, out uncertainty))
            return;

        if (meters <= 0.01f || meters > 20f || uncertainty > 0.95f)
            return;

        _sampleDistances[count] = meters;
        _sampleUncertainties[count] = uncertainty;
        count++;
    }

    private void UpdateDepthCache()
    {
        if (_occlusion == null || _occlusion.descriptor == null)
            return;

        _perf?.BeginMeasure();

        _hasDepth = TryUpdateDepth(_occlusion);
        _hasConfidence = TryUpdateConfidence(_occlusion);

        float ms = _perf != null ? _perf.EndMeasureMs() : 0f;
        _perf?.MarkDepthMs(ms);
        _lastUpdateTime = Time.unscaledTime;
    }

    private bool TryUpdateDepth(AROcclusionManager occlusion)
    {
        if (!occlusion.TryAcquireEnvironmentDepthCpuImage(out XRCpuImage depthImage))
            return false;

        try
        {
            var plane = depthImage.GetPlane(0);
            int srcW = depthImage.width;
            int srcH = depthImage.height;

            float scaleX = (srcW - 1) / (float)(_cacheW - 1);
            float scaleY = (srcH - 1) / (float)(_cacheH - 1);

            for (int y = 0; y < _cacheH; y++)
            {
                int sy = Mathf.Clamp(Mathf.RoundToInt(y * scaleY), 0, srcH - 1);
                for (int x = 0; x < _cacheW; x++)
                {
                    int sx = Mathf.Clamp(Mathf.RoundToInt(x * scaleX), 0, srcW - 1);
                    int idx = y * _cacheW + x;
                    _depthMeters[idx] = ReadDepthMeters(depthImage.format, plane, sx, sy);
                }
            }
            return true;
        }
        finally
        {
            depthImage.Dispose();
        }
    }

    private bool TryUpdateConfidence(AROcclusionManager occlusion)
    {
        if (!occlusion.TryAcquireEnvironmentDepthConfidenceCpuImage(out XRCpuImage confImage))
            return false;

        try
        {
            var plane = confImage.GetPlane(0);
            int srcW = confImage.width;
            int srcH = confImage.height;

            float scaleX = (srcW - 1) / (float)(_cacheW - 1);
            float scaleY = (srcH - 1) / (float)(_cacheH - 1);

            for (int y = 0; y < _cacheH; y++)
            {
                int sy = Mathf.Clamp(Mathf.RoundToInt(y * scaleY), 0, srcH - 1);
                for (int x = 0; x < _cacheW; x++)
                {
                    int sx = Mathf.Clamp(Mathf.RoundToInt(x * scaleX), 0, srcW - 1);
                    int idx = y * _cacheW + x;
                    _confidence[idx] = ReadByte(plane, sx, sy);
                }
            }

            return true;
        }
        finally
        {
            confImage.Dispose();
        }
    }

    private static float ReadDepthMeters(XRCpuImage.Format format, XRCpuImage.Plane plane, int x, int y)
    {
        int offset = y * plane.rowStride + x * plane.pixelStride;

        if (format == XRCpuImage.Format.DepthFloat32)
        {
            // ARCore Depth can provide per-pixel depth in meters as float32.
            if (offset + 4 > plane.data.Length)
                return 0f;

            byte b0 = plane.data[offset + 0];
            byte b1 = plane.data[offset + 1];
            byte b2 = plane.data[offset + 2];
            byte b3 = plane.data[offset + 3];
            int asInt = b0 | (b1 << 8) | (b2 << 16) | (b3 << 24);
            return System.BitConverter.Int32BitsToSingle(asInt);
        }

        if (format == XRCpuImage.Format.DepthUint16)
        {
            // Some devices expose depth as uint16 in millimeters. Convert to meters.
            if (offset + 2 > plane.data.Length)
                return 0f;

            ushort mm = (ushort)(plane.data[offset + 0] | (plane.data[offset + 1] << 8));
            return mm * 0.001f;
        }

        return 0f;
    }

    private static byte ReadByte(XRCpuImage.Plane plane, int x, int y)
    {
        int offset = y * plane.rowStride + x * plane.pixelStride;
        if (offset >= 0 && offset < plane.data.Length)
            return plane.data[offset];
        return 0;
    }

    private static Rect ClampRect01(Rect rect)
    {
        float xMin = Mathf.Clamp01(rect.xMin);
        float yMin = Mathf.Clamp01(rect.yMin);
        float xMax = Mathf.Clamp01(rect.xMax);
        float yMax = Mathf.Clamp01(rect.yMax);
        if (xMax < xMin)
        {
            float t = xMin;
            xMin = xMax;
            xMax = t;
        }
        if (yMax < yMin)
        {
            float t = yMin;
            yMin = yMax;
            yMax = t;
        }
        return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
    }

    private static void ArraySort(float[] values, int count)
    {
        for (int i = 1; i < count; i++)
        {
            float v = values[i];
            int j = i - 1;
            while (j >= 0 && values[j] > v)
            {
                values[j + 1] = values[j];
                j--;
            }
            values[j + 1] = v;
        }
    }
}
