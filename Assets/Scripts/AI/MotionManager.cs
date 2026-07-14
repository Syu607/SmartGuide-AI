using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

public sealed class MotionManager : MonoBehaviour
{
    public float MotionIntensity01 { get; private set; }
    public Vector2 MotionDirection { get; private set; }

    private ARManager _ar;
    private PerformanceManager _perf;
    private SettingsManager _settings;

    private ARCameraManager _cam;
    private Texture2D _tex;
    private byte[] _prevGray;
    private byte[] _currGray;

    private const int W = 128;
    private const int H = 72;
    private bool _hasPrev;

    public void Wire(ARManager ar, PerformanceManager perf, SettingsManager settings)
    {
        _ar = ar;
        _perf = perf;
        _settings = settings;
        _cam = _ar != null ? _ar.CameraManager : UnityEngine.Object.FindAnyObjectByType<ARCameraManager>();
    }

    private void Awake()
    {
        _tex = new Texture2D(W, H, TextureFormat.RGB24, false);
        _prevGray = new byte[W * H];
        _currGray = new byte[W * H];
    }

    private void OnDestroy()
    {
        if (_tex != null)
            Destroy(_tex);
        _tex = null;
    }

    private void Update()
    {
        if (_cam == null)
            return;

        if (Time.frameCount % 4 != 0)
            return;

        UpdateMotion();
    }

    private void UpdateMotion()
    {
        _perf?.BeginMeasure();

        if (!_cam.TryAcquireLatestCpuImage(out XRCpuImage image))
            return;

        try
        {
            var conversionParams = new XRCpuImage.ConversionParams
            {
                inputRect = new RectInt(0, 0, image.width, image.height),
                outputDimensions = new Vector2Int(W, H),
                outputFormat = TextureFormat.RGB24,
                transformation = XRCpuImage.Transformation.MirrorY
            };

            var raw = _tex.GetRawTextureData<byte>();
            image.Convert(conversionParams, raw);
            _tex.Apply(false);

            var pixels = _tex.GetRawTextureData<byte>();
            int count = W * H;
            for (int i = 0; i < count; i++)
            {
                int p = i * 3;
                byte r = pixels[p + 0];
                byte g = pixels[p + 1];
                byte b = pixels[p + 2];
                _currGray[i] = (byte)((r * 30 + g * 59 + b * 11) / 100);
            }

            if (!_hasPrev)
            {
                System.Array.Copy(_currGray, _prevGray, count);
                _hasPrev = true;
                MotionIntensity01 = 0f;
                MotionDirection = Vector2.zero;
                return;
            }

            float sum = 0f;
            float cx = 0f, cy = 0f, wsum = 0f;
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    int idx = y * W + x;
                    int diff = _currGray[idx] - _prevGray[idx];
                    if (diff < 0) diff = -diff;
                    if (diff < 10) continue;

                    float d = diff / 255f;
                    sum += d;
                    wsum += d;
                    cx += x * d;
                    cy += y * d;
                }
            }

            MotionIntensity01 = Mathf.Clamp01(sum / (W * H) * 5f);

            if (wsum > 0.001f)
            {
                cx /= wsum;
                cy /= wsum;
                Vector2 v = new Vector2((cx / (W - 1)) - 0.5f, (cy / (H - 1)) - 0.5f);
                MotionDirection = v.sqrMagnitude > 0.0001f ? v.normalized : Vector2.zero;
            }
            else
            {
                MotionDirection = Vector2.zero;
            }

            System.Array.Copy(_currGray, _prevGray, count);
        }
        finally
        {
            image.Dispose();
            float ms = _perf != null ? _perf.EndMeasureMs() : 0f;
            _perf?.MarkMotionMs(ms);
        }
    }
}
