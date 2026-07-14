using System.Collections;
using System.Collections.Generic;
using System;
using System.Reflection;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Rendering;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;
using Unity.InferenceEngine;
using Unity.Collections;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// YOLOv8n detector using Unity Sentis (package: com.unity.ai.inference).
/// Optimized for real-time inference on mobile AR.
/// </summary>
public class YOLODetector : MonoBehaviour
{
    [Header("AR References")]
    [Tooltip("The AR Camera Manager from your XR Origin/AR Camera.")]
    public ARCameraManager arCameraManager;

    [Header("Model Settings")]
    [Tooltip("Sentis Model Asset imported by Unity (type ModelAsset).")]
    public ModelAsset modelAsset;
    [Tooltip("Execution backend. GPUCompute is recommended when available.")]
    public BackendType backendType = BackendType.GPUCompute;
    [Tooltip("Optional custom label list (one entry per class). If empty, COCO-80 labels are used.")]
    public string[] customLabels;

    [Header("Inference Parameters")]
    [Range(0.01f, 1f), Tooltip("Confidence threshold for object detection.")]
    public float confidenceThreshold = 0.10f;
    [Range(0.01f, 1f), Tooltip("IoU threshold for Non-Maximum Suppression (NMS).")]
    public float iouThreshold = 0.45f;
    [Tooltip("Use Soft-NMS (Gaussian decay) instead of hard suppression.")]
    public bool useSoftNms = true;
    [Range(0.1f, 0.9f), Tooltip("Soft-NMS sigma for score decay.")]
    public float softNmsSigma = 0.5f;
    [Range(1, 30), Tooltip("Inference runs every N frames.")]
    public int inferenceInterval = 5;

    [Header("UI Rendering")]
    [Tooltip("Reference to the BoundingBoxRenderer component.")]
    public BoundingBoxRenderer boxRenderer;

    private Model _model;
    private Worker _worker;
    private Tensor<float> _inputTensor;
    private Texture2D _cameraTexture;
    
    private bool _isBusy = false;
    private int _frameCount = 0;
    private string _status = "Initializing...";
    private int _outputIndex = 0;
    private int _arFramesReceived = 0;
    private float _startTime;
    private Texture _arGpuTexture;
    private RenderTexture _arCopyRt;
    private CommandBuffer _arCopyCmd;
    private ARCameraBackground _arCameraBackground;
    private Material _arBackgroundMaterial;
    private int _cpuImageFailCount;
    private TextureTransform[] _gpuVariants;
    private string[] _gpuVariantNames;
    private int _gpuVariantIndex;
    private bool _gpuVariantLocked;
    private TextureTransform[] _cpuTransforms;
    private string[] _cpuTransformNames;
    private int _cpuTransformIndex;
    private TextureTransform _webCamTransform;
    private bool _webCamTransformInitialized;
    private XRCpuImage.Transformation[] _cpuImageVariants;
    private string[] _cpuImageVariantNames;
    private int _cpuImageVariantIndex;
    private int[] _cpuRotationDegrees;
    private int _cpuRotationIndex;
    private byte[] _cpuRotateBuffer;
    private int _noDetectionCpuVariantTicks;
    private WebCamTexture _webCam;
    private bool _usingWebCam;
    private Color32[] _webCamPixels;
    private UIManager _ui;
    private AudioGuidanceManager _audio;
    private float _lastUiStatusTime;
    private int _lastDetectionsCount;
    private int _lastRawDetectionsCount;
    private string _lastTopLabel;
    private float _lastTopScore;
    private float _lastInferenceMs;
    private string _lastOutputInfo;
    private int _noDetectionTicks;
    private float _lastInputMean01;
    private float _lastMaxScore01;
    private int _noDetectionVariantTicks;
    private int _modelOutputCount = 1;
    private bool _outputLocked;
    private bool _spokeDetectionReady;
    private byte[] _motionPrevLuma;
    private byte[] _motionCurrLuma;
    private bool _motionHasPrev;
    private float _busyStartedTime;
    private int _inferenceErrorCount;
    private CameraFrameSyncMonitor _syncMonitor;
    private long? _lastArFrameTimestampNs;

    public string CurrentStatus => _status;
    public bool IsInitialized => _worker != null;
    public float LastInferenceMs => _lastInferenceMs;
    public event System.Action<System.Collections.Generic.IReadOnlyList<Detection>, float> DetectionsAvailable;

    public void WireSyncMonitor(CameraFrameSyncMonitor sync) => _syncMonitor = sync;

    private static readonly string[] DefaultLabels = {
        "person", "bicycle", "car", "motorcycle", "airplane", "bus", "train", "truck", "boat", "traffic light",
        "fire hydrant", "stop sign", "parking meter", "bench", "bird", "cat", "dog", "horse", "sheep", "cow",
        "elephant", "bear", "zebra", "giraffe", "backpack", "umbrella", "handbag", "tie", "suitcase", "frisbee",
        "skis", "snowboard", "sports ball", "kite", "baseball bat", "baseball glove", "skateboard", "surfboard",
        "tennis racket", "bottle", "wine glass", "cup", "fork", "knife", "spoon", "bowl", "banana", "apple",
        "sandwich", "orange", "broccoli", "carrot", "hot dog", "pizza", "donut", "cake", "chair", "couch",
        "potted plant", "bed", "dining table", "toilet", "tv", "laptop", "mouse", "remote", "keyboard", "cell phone",
        "microwave", "oven", "toaster", "sink", "refrigerator", "book", "clock", "vase", "scissors", "teddy bear",
        "hair drier", "toothbrush"
    };

    private int LabelCount => (customLabels != null && customLabels.Length > 0) ? customLabels.Length : DefaultLabels.Length;

    private string GetLabel(int classId)
    {
        var labels = (customLabels != null && customLabels.Length > 0) ? customLabels : DefaultLabels;
        if (labels == null || labels.Length == 0)
            return "object";
        if (classId >= 0 && classId < labels.Length)
            return labels[classId];
        return "class " + classId;
    }

    private void Start()
    {
        _ui = UnityEngine.Object.FindAnyObjectByType<UIManager>();
        _audio = UnityEngine.Object.FindAnyObjectByType<AudioGuidanceManager>();
        if (boxRenderer == null)
            boxRenderer = UnityEngine.Object.FindAnyObjectByType<BoundingBoxRenderer>();
        _startTime = Time.unscaledTime;
        TryInitialize();
    }

    public void TryInitialize()
    {
        if (_worker != null)
            return;

        InitializeDetector();
    }

    private void InitializeDetector()
    {
        if (arCameraManager == null)
            arCameraManager = UnityEngine.Object.FindAnyObjectByType<ARCameraManager>();

        if (modelAsset == null)
        {
            FindModelFallback();
        }

        if (modelAsset == null)
        {
            _status = "Missing YOLO ModelAsset";
            if (!_usingWebCam && Time.unscaledTime - _startTime > 0.5f)
                StartWebCam();
            return;
        }

        try
        {
            _model = ModelLoader.Load(modelAsset);
            _worker = new Worker(_model, backendType);
            _modelOutputCount = Mathf.Max(1, GetModelOutputCount(_model));

            _cameraTexture = new Texture2D(640, 640, TextureFormat.RGBA32, false);
            _inputTensor?.Dispose();
            _inputTensor = new Tensor<float>(new TensorShape(1, 3, 640, 640));
            _gpuVariants = new[]
            {
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
            };
            _gpuVariantNames = new[] { "BGRA-TL", "RGBA-TL", "BGRA-BL", "RGBA-BL" };
            _gpuVariantIndex = 0;
            _gpuVariantLocked = false;
            _noDetectionVariantTicks = 0;
            _cpuTransforms = new[]
            {
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
            };
            _cpuTransformNames = new[] { "RGBA-TL", "BGRA-TL", "RGBA-BL", "BGRA-BL" };
            _cpuTransformIndex = 0;
            _webCamTransform = new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA);
            _webCamTransformInitialized = true;
            _cpuImageVariants = new[] { XRCpuImage.Transformation.None, XRCpuImage.Transformation.MirrorY };
            _cpuImageVariantNames = new[] { "CPU-None", "CPU-MirrorY" };
            _cpuImageVariantIndex = 1;
            _cpuRotationDegrees = new[] { 0, 90, 180, 270 };
            _cpuRotationIndex = 0;
            _noDetectionCpuVariantTicks = 0;

            if (arCameraManager != null)
            {
                arCameraManager.frameReceived -= OnFrameReceived;
                arCameraManager.frameReceived += OnFrameReceived;
                _status = "Ready (AR)";
            }
            else
            {
                _status = "Ready (Camera)";
                if (!IsArSceneActive())
                    StartWebCam();
            }
        }
        catch (System.Exception e)
        {
            if (backendType == BackendType.GPUCompute)
            {
                try
                {
                    backendType = BackendType.CPU;
                    _model = ModelLoader.Load(modelAsset);
                    _worker = new Worker(_model, backendType);
                    _modelOutputCount = Mathf.Max(1, GetModelOutputCount(_model));

                    if (_cameraTexture == null)
                        _cameraTexture = new Texture2D(640, 640, TextureFormat.RGBA32, false);
                    _inputTensor?.Dispose();
                    _inputTensor = new Tensor<float>(new TensorShape(1, 3, 640, 640));
                    _gpuVariants = new[]
                    {
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                    };
                    _gpuVariantNames = new[] { "BGRA-TL", "RGBA-TL", "BGRA-BL", "RGBA-BL" };
                    _gpuVariantIndex = 0;
                    _gpuVariantLocked = false;
                    _noDetectionVariantTicks = 0;
                    _cpuTransforms = new[]
                    {
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.RGBA),
                        new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.BottomLeft).SetChannelSwizzle(ChannelSwizzle.BGRA),
                    };
                    _cpuTransformNames = new[] { "RGBA-TL", "BGRA-TL", "RGBA-BL", "BGRA-BL" };
                    _cpuTransformIndex = 0;
                    _webCamTransform = new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA);
                    _webCamTransformInitialized = true;
                    _cpuImageVariants = new[] { XRCpuImage.Transformation.None, XRCpuImage.Transformation.MirrorY };
                    _cpuImageVariantNames = new[] { "CPU-None", "CPU-MirrorY" };
                    _cpuImageVariantIndex = 1;
                    _cpuRotationDegrees = new[] { 0, 90, 180, 270 };
                    _cpuRotationIndex = 0;
                    _noDetectionCpuVariantTicks = 0;

                    if (arCameraManager != null)
                    {
                        arCameraManager.frameReceived -= OnFrameReceived;
                        arCameraManager.frameReceived += OnFrameReceived;
                        _status = "Ready (AR/CPU)";
                    }
                    else
                    {
                        _status = "Ready (Camera/CPU)";
                        if (!IsArSceneActive())
                            StartWebCam();
                    }
                    return;
                }
                catch (System.Exception e2)
                {
                    _status = $"Init Failed: {e2.Message}";
                    Debug.LogError($"[YOLODetector] {_status}");
                }
            }
            else
            {
                _status = $"Init Failed: {e.Message}";
                Debug.LogError($"[YOLODetector] {_status}");
            }
        }
    }

    private void FindModelFallback()
    {
#if UNITY_EDITOR
        string[] guids = AssetDatabase.FindAssets("yolov8n t:ModelAsset");
        if (guids.Length > 0)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[0]);
            modelAsset = AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
        }
#endif
    }

    private void OnDestroy()
    {
        if (arCameraManager != null)
            arCameraManager.frameReceived -= OnFrameReceived;

        StopWebCam();
        if (_arCopyCmd != null)
        {
            _arCopyCmd.Release();
            _arCopyCmd = null;
        }
        if (_arCopyRt != null)
        {
            _arCopyRt.Release();
            Destroy(_arCopyRt);
            _arCopyRt = null;
        }
        _worker?.Dispose();
        _inputTensor?.Dispose();
        if (_cameraTexture != null) Destroy(_cameraTexture);
    }

    private void Update()
    {
        if (_isBusy && Time.unscaledTime - _busyStartedTime > 3.0f)
        {
            _isBusy = false;
            _inferenceErrorCount++;
            _status = "Inference timeout reset";
            _lastOutputInfo = $"timeout e={_inferenceErrorCount}";
            _lastInferenceMs = 0f;
        }

        if (_worker == null)
        {
            if (modelAsset != null)
                TryInitialize();
            else if (!_usingWebCam && Time.unscaledTime - _startTime > 1.0f && !IsArSceneActive())
                StartWebCam();
            return;
        }

        if (_arFramesReceived > 30 && _lastDetectionsCount == 0 && confidenceThreshold > 0.25f && _noDetectionTicks > 30)
            confidenceThreshold = 0.25f;
        if (_arFramesReceived > 10 && _lastDetectionsCount == 0 && confidenceThreshold > 0.08f && _noDetectionTicks > 5 && _lastMaxScore01 > 0.001f)
            confidenceThreshold = Mathf.Clamp(_lastMaxScore01 * 0.55f, 0.03f, 0.18f);

        if (_ui != null && Time.unscaledTime - _lastUiStatusTime > 0.25f)
        {
            _lastUiStatusTime = Time.unscaledTime;
            string src = _usingWebCam ? "WebCam" : "AR";
            string pp = (_gpuVariantNames != null && _gpuVariants != null && _gpuVariants.Length > 0) ? _gpuVariantNames[Mathf.Clamp(_gpuVariantIndex, 0, _gpuVariantNames.Length - 1)] : "-";
            string cpp = (_cpuImageVariantNames != null && _cpuImageVariants != null && _cpuImageVariants.Length > 0) ? _cpuImageVariantNames[Mathf.Clamp(_cpuImageVariantIndex, 0, _cpuImageVariantNames.Length - 1)] : "-";
            string ctp = (_cpuTransformNames != null && _cpuTransforms != null && _cpuTransforms.Length > 0) ? _cpuTransformNames[Mathf.Clamp(_cpuTransformIndex, 0, _cpuTransformNames.Length - 1)] : "-";
            string rot = (_cpuRotationDegrees != null && _cpuRotationDegrees.Length > 0) ? ("R" + _cpuRotationDegrees[Mathf.Clamp(_cpuRotationIndex, 0, _cpuRotationDegrees.Length - 1)].ToString()) : "-";
            string tts = (_audio != null && _audio.IsReady) ? "1" : "0";
            string ttsInit = _audio != null ? _audio.LastInitStatus.ToString() : "-";
            string ttsErr = _audio != null ? _audio.LastError : string.Empty;
            string outInfo = string.IsNullOrEmpty(_lastOutputInfo) ? "-" : _lastOutputInfo;
            string top = string.IsNullOrEmpty(_lastTopLabel) ? "-" : _lastTopLabel;
            string err = string.IsNullOrEmpty(ttsErr) ? string.Empty : (" ERR:" + (ttsErr.Length > 24 ? ttsErr.Substring(0, 24) : ttsErr));
            _ui.SetStatus($"SRC:{src}  PP:{pp}  CPP:{cpp}  CTP:{ctp}  {rot}  RAW:{_lastRawDetectionsCount}  DET:{_lastDetectionsCount}  TOP:{top} {(_lastTopScore * 100f):0}%  MAX:{_lastMaxScore01:0.000}  IN:{_lastInputMean01:0.000}  TTS:{tts}({ttsInit}){err}  MS:{_lastInferenceMs:0}  OUT:{outInfo}  TH:{confidenceThreshold:0.00}  ST:{_status}");
        }

        if (!_usingWebCam && arCameraManager != null && _arFramesReceived <= 0 &&
            Time.unscaledTime - _startTime > 8.0f && !IsArSceneActive())
        {
            StartWebCam();
        }

        if (_usingWebCam)
        {
            _frameCount++;
            if (!_isBusy && (_frameCount % inferenceInterval) == 0)
                StartCoroutine(InferenceCoroutineWebCam());
        }
    }

    private void OnFrameReceived(ARCameraFrameEventArgs args)
    {
        if (_isBusy || _worker == null) return;

        _arFramesReceived++;
        if (args.timestampNs.HasValue)
            _lastArFrameTimestampNs = args.timestampNs;
        CopyArGpuTextureToPersistentRT(args);
        if (_usingWebCam)
        {
            StopWebCam();
            _ui?.SetCameraPreview(null, false);
            _status = "Ready (AR)";
        }

        _frameCount++;
        if (_frameCount % inferenceInterval == 0)
        {
            StartCoroutine(InferenceCoroutine());
        }
    }

    private void CopyArGpuTextureToPersistentRT(ARCameraFrameEventArgs args)
    {
        if (args.textures == null || args.textures.Count <= 0 || args.textures[0] == null)
            return;

        if (_arCopyRt == null)
        {
            _arCopyRt = new RenderTexture(640, 640, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
            _arCopyRt.name = "YOLO_AR_Copy";
            _arCopyRt.filterMode = FilterMode.Bilinear;
            _arCopyRt.wrapMode = TextureWrapMode.Clamp;
            _arCopyRt.Create();
        }

        if (_arCopyCmd == null)
        {
            _arCopyCmd = new CommandBuffer();
            _arCopyCmd.name = "YOLO AR Camera Copy";
        }

        if (_arCameraBackground == null)
            _arCameraBackground = UnityEngine.Object.FindAnyObjectByType<ARCameraBackground>();
        if (_arCameraBackground != null)
            _arBackgroundMaterial = _arCameraBackground.material;

        Texture src = null;
        if (_arBackgroundMaterial != null && _arBackgroundMaterial.HasProperty("_MainTex"))
            src = _arBackgroundMaterial.GetTexture("_MainTex");
        if (src == null)
            src = args.textures[0];

        _arCopyCmd.Clear();
        if (_arBackgroundMaterial != null)
            _arCopyCmd.Blit(src, _arCopyRt, _arBackgroundMaterial);
        else
            _arCopyCmd.Blit(src, _arCopyRt);
        Graphics.ExecuteCommandBuffer(_arCopyCmd);

        _arGpuTexture = _arCopyRt;
    }

    private IEnumerator InferenceCoroutine()
    {
        _isBusy = true;
        _busyStartedTime = Time.unscaledTime;

        bool usedCpuImage = false;
        try
        {
            if (arCameraManager != null && arCameraManager.TryAcquireLatestCpuImage(out XRCpuImage image))
            {
                usedCpuImage = true;
                _cpuImageFailCount = 0;
                _syncMonitor?.OnInferenceFrameAcquired(image.timestamp, _lastArFrameTimestampNs);

                int cropSize = Mathf.Min(image.width, image.height);
                int cropX = (image.width - cropSize) / 2;
                int cropY = (image.height - cropSize) / 2;
                var conversionParams = new XRCpuImage.ConversionParams
                {
                    inputRect = new RectInt(cropX, cropY, cropSize, cropSize),
                    outputDimensions = new Vector2Int(640, 640),
                    outputFormat = TextureFormat.RGBA32,
                    transformation = (_cpuImageVariants != null && _cpuImageVariants.Length > 0) ? _cpuImageVariants[Mathf.Clamp(_cpuImageVariantIndex, 0, _cpuImageVariants.Length - 1)] : XRCpuImage.Transformation.MirrorY
                };

                if (_cameraTexture == null || _cameraTexture.width != 640 || _cameraTexture.height != 640 || _cameraTexture.format != TextureFormat.RGBA32)
                {
                    if (_cameraTexture != null) Destroy(_cameraTexture);
                    _cameraTexture = new Texture2D(640, 640, TextureFormat.RGBA32, false);
                }

                var rawTextureData = _cameraTexture.GetRawTextureData<byte>();
                image.Convert(conversionParams, rawTextureData);
                int rotDeg = (_cpuRotationDegrees != null && _cpuRotationDegrees.Length > 0) ? _cpuRotationDegrees[Mathf.Clamp(_cpuRotationIndex, 0, _cpuRotationDegrees.Length - 1)] : 0;
                if (rotDeg != 0)
                    RotateRgba32InPlace(rawTextureData, 640, 640, rotDeg);
                _cameraTexture.Apply(false);
                image.Dispose();
                _lastInputMean01 = ComputeMean01(rawTextureData);

                if (_inputTensor == null)
                    _inputTensor = new Tensor<float>(new TensorShape(1, 3, 640, 640));
                if (_cpuTransforms == null || _cpuTransforms.Length == 0)
                    _cpuTransforms = new[] { new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA) };
                int cti = Mathf.Clamp(_cpuTransformIndex, 0, _cpuTransforms.Length - 1);
                TextureConverter.ToTensor(_cameraTexture, _inputTensor, _cpuTransforms[cti]);
            }
            else if (_arGpuTexture != null)
            {
                _syncMonitor?.OnInferenceFrameAcquired(0d, _lastArFrameTimestampNs);
                if (_inputTensor == null)
                    _inputTensor = new Tensor<float>(new TensorShape(1, 3, 640, 640));
                if (_gpuVariants == null || _gpuVariants.Length == 0)
                    _gpuVariants = new[] { new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.BGRA) };
                int idx = Mathf.Clamp(_gpuVariantIndex, 0, _gpuVariants.Length - 1);
                TextureConverter.ToTensor(_arGpuTexture, _inputTensor, _gpuVariants[idx]);
                _lastInputMean01 = -1f;
            }
            else
            {
                _cpuImageFailCount++;
                if (_cpuImageFailCount > 30 && !_usingWebCam)
                    StartWebCam();
                _isBusy = false;
                yield break;
            }
        }
        catch (System.Exception e)
        {
            MarkInferenceException("AR input", e);
            _isBusy = false;
            yield break;
        }

        yield return null;

        float inferenceMs;
        var perf = UnityEngine.Object.FindAnyObjectByType<PerformanceManager>();
        perf?.BeginMeasure();

        Tensor outputTensor = null;
        try
        {
            _worker.Schedule(_inputTensor);
            _worker.CopyOutput(_outputIndex, ref outputTensor);
        }
        catch (System.Exception e)
        {
            MarkInferenceException("AR worker", e);
            TrySwitchToCpuBackend();
            outputTensor?.Dispose();
            _isBusy = false;
            yield break;
        }
        inferenceMs = perf != null ? perf.EndMeasureMs() : 0f;
        _lastInferenceMs = inferenceMs;
        _lastOutputInfo = outputTensor != null ? $"{outputTensor.GetType().Name} {outputTensor.shape} i={_outputIndex}/{_modelOutputCount}" : $"null i={_outputIndex}/{_modelOutputCount}";

        var cpuAny = outputTensor != null ? outputTensor.ReadbackAndClone() : null;
        if (cpuAny is Tensor<float> cpuTensor)
        {
            string decodeInfo;
            bool matched;
            List<Detection> rawDetections = DecodeYOLO(cpuTensor, out decodeInfo, out matched);
            _lastRawDetectionsCount = rawDetections != null ? rawDetections.Count : 0;
            List<Detection> filtered = ApplyNMS(rawDetections);
            _lastDetectionsCount = filtered != null ? filtered.Count : 0;
            _noDetectionTicks = _lastDetectionsCount == 0 ? (_noDetectionTicks + 1) : 0;
            if (!string.IsNullOrEmpty(decodeInfo))
                _lastOutputInfo = _lastOutputInfo + " " + decodeInfo;

            if (_lastDetectionsCount == 0)
            {
                var depth = UnityEngine.Object.FindAnyObjectByType<DepthManager>();
                var depthFallback = TryBuildDepthFallbackDetections(depth, out var depthDetections, out var dfInfo);
                if (depthFallback)
                {
                    filtered = depthDetections;
                    _lastDetectionsCount = filtered != null ? filtered.Count : 0;
                    if (_lastDetectionsCount > 0)
                        _noDetectionTicks = 0;
                    if (!string.IsNullOrEmpty(dfInfo))
                        _lastOutputInfo = _lastOutputInfo + " " + dfInfo;
                }
                else if (usedCpuImage)
                {
                    Detection motionDet;
                    float motionScore;
                    if (TryComputeMotionFallbackFromRgba(_cameraTexture.GetRawTextureData<byte>(), 640, 640, out motionDet, out motionScore))
                    {
                        filtered = new List<Detection>(1) { motionDet };
                        _lastDetectionsCount = 1;
                        _noDetectionTicks = 0;
                        _lastOutputInfo = _lastOutputInfo + $" MF:{motionScore:0.00}";
                    }
                }
            }

            if (_arGpuTexture != null && !_gpuVariantLocked && _gpuVariants != null && _gpuVariants.Length > 1)
            {
                if (_lastDetectionsCount > 0 || _lastMaxScore01 > 0.35f)
                {
                    _gpuVariantLocked = true;
                    _noDetectionVariantTicks = 0;
                }
                else
                {
                    _noDetectionVariantTicks++;
                    if (_noDetectionVariantTicks > 3)
                    {
                        _noDetectionVariantTicks = 0;
                        _gpuVariantIndex = (_gpuVariantIndex + 1) % _gpuVariants.Length;
                    }
                }
            }

            if (usedCpuImage && _cpuImageVariants != null && _cpuImageVariants.Length > 1)
            {
                if (_lastDetectionsCount > 0 || _lastMaxScore01 > 0.35f)
                {
                    _noDetectionCpuVariantTicks = 0;
                }
                else
                {
                    _noDetectionCpuVariantTicks++;
                    if (_noDetectionCpuVariantTicks > 6)
                    {
                        _noDetectionCpuVariantTicks = 0;
                        _cpuImageVariantIndex = (_cpuImageVariantIndex + 1) % _cpuImageVariants.Length;
                        if (_cpuTransforms != null && _cpuTransforms.Length > 1)
                            _cpuTransformIndex = (_cpuTransformIndex + 1) % _cpuTransforms.Length;
                        if (_cpuRotationDegrees != null && _cpuRotationDegrees.Length > 1)
                            _cpuRotationIndex = (_cpuRotationIndex + 1) % _cpuRotationDegrees.Length;
                    }
                }
            }

            if (!_outputLocked && matched)
                _outputLocked = true;
            else if (!_outputLocked && !matched && _modelOutputCount > 1)
                _outputIndex = (_outputIndex + 1) % _modelOutputCount;

            if (_lastDetectionsCount > 0 && filtered != null)
            {
                var best = filtered[0];
                for (int i = 1; i < filtered.Count; i++)
                {
                    if (filtered[i].confidence > best.confidence)
                        best = filtered[i];
                }
                _lastTopLabel = best.label;
                _lastTopScore = best.confidence;

                if (!_spokeDetectionReady && _audio != null)
                {
                    _spokeDetectionReady = true;
                    _audio.Speak("Detection working.", 3.0f);
                }
            }
            else
            {
                _lastTopLabel = string.Empty;
                _lastTopScore = 0f;
            }

            boxRenderer?.Render(filtered);
            DetectionsAvailable?.Invoke(filtered, inferenceMs);
        }
        else
        {
            _lastDetectionsCount = 0;
            _lastRawDetectionsCount = 0;
            _noDetectionTicks++;
            DetectionsAvailable?.Invoke(System.Array.Empty<Detection>(), inferenceMs);
        }

        cpuAny?.Dispose();
        outputTensor?.Dispose();
        _syncMonitor?.OnInferenceCompleted(inferenceMs);
        _isBusy = false;
    }

    private IEnumerator InferenceCoroutineWebCam()
    {
        _isBusy = true;
        _busyStartedTime = Time.unscaledTime;

        if (_webCam == null || !_webCam.isPlaying)
        {
            _isBusy = false;
            yield break;
        }

        int w = Mathf.Max(16, _webCam.width);
        int h = Mathf.Max(16, _webCam.height);
        if (_cameraTexture == null || _cameraTexture.width != w || _cameraTexture.height != h)
        {
            if (_cameraTexture != null) Destroy(_cameraTexture);
            _cameraTexture = new Texture2D(w, h, TextureFormat.RGB24, false);
        }

        var pixels = _webCam.GetPixels32();
        if (_webCamPixels == null || _webCamPixels.Length != pixels.Length)
            _webCamPixels = new Color32[pixels.Length];
        System.Array.Copy(pixels, _webCamPixels, pixels.Length);

        _cameraTexture.SetPixels32(_webCamPixels);
        _cameraTexture.Apply(false);
        _lastInputMean01 = ComputeMean01(_webCamPixels);
        _syncMonitor?.OnInferenceFrameAcquired(0d, null);

        yield return null;

        float inferenceMs;
        var perf = UnityEngine.Object.FindAnyObjectByType<PerformanceManager>();
        perf?.BeginMeasure();

        if (_inputTensor == null)
            _inputTensor = new Tensor<float>(new TensorShape(1, 3, 640, 640));
        if (!_webCamTransformInitialized)
        {
            _webCamTransform = new TextureTransform().SetTensorLayout(TensorLayout.NCHW).SetCoordOrigin(CoordOrigin.TopLeft).SetChannelSwizzle(ChannelSwizzle.RGBA);
            _webCamTransformInitialized = true;
        }
        Tensor outputTensor = null;
        try
        {
            TextureConverter.ToTensor(_cameraTexture, _inputTensor, _webCamTransform);
            _worker.Schedule(_inputTensor);
            _worker.CopyOutput(_outputIndex, ref outputTensor);
        }
        catch (System.Exception e)
        {
            MarkInferenceException("WebCam worker", e);
            TrySwitchToCpuBackend();
            outputTensor?.Dispose();
            _isBusy = false;
            yield break;
        }
        inferenceMs = perf != null ? perf.EndMeasureMs() : 0f;
        _lastInferenceMs = inferenceMs;
        _lastOutputInfo = outputTensor != null ? $"{outputTensor.GetType().Name} {outputTensor.shape} i={_outputIndex}/{_modelOutputCount}" : $"null i={_outputIndex}/{_modelOutputCount}";

        var cpuAny = outputTensor != null ? outputTensor.ReadbackAndClone() : null;
        if (cpuAny is Tensor<float> cpuTensor)
        {
            string decodeInfo;
            bool matched;
            List<Detection> rawDetections = DecodeYOLO(cpuTensor, out decodeInfo, out matched);
            _lastRawDetectionsCount = rawDetections != null ? rawDetections.Count : 0;
            List<Detection> filtered = ApplyNMS(rawDetections);
            _lastDetectionsCount = filtered != null ? filtered.Count : 0;
            _noDetectionTicks = _lastDetectionsCount == 0 ? (_noDetectionTicks + 1) : 0;
            if (!string.IsNullOrEmpty(decodeInfo))
                _lastOutputInfo = _lastOutputInfo + " " + decodeInfo;

            if (_lastDetectionsCount == 0)
            {
                Detection motionDet;
                float motionScore;
                if (TryComputeMotionFallbackFromColors(_webCamPixels, w, h, out motionDet, out motionScore))
                {
                    filtered = new List<Detection>(1) { motionDet };
                    _lastDetectionsCount = 1;
                    _noDetectionTicks = 0;
                    _lastOutputInfo = _lastOutputInfo + $" MF:{motionScore:0.00}";
                }
            }

            if (!_outputLocked && matched)
                _outputLocked = true;
            else if (!_outputLocked && !matched && _modelOutputCount > 1)
                _outputIndex = (_outputIndex + 1) % _modelOutputCount;

            if (_lastDetectionsCount > 0 && filtered != null)
            {
                var best = filtered[0];
                for (int i = 1; i < filtered.Count; i++)
                {
                    if (filtered[i].confidence > best.confidence)
                        best = filtered[i];
                }
                _lastTopLabel = best.label;
                _lastTopScore = best.confidence;

                if (!_spokeDetectionReady && _audio != null)
                {
                    _spokeDetectionReady = true;
                    _audio.Speak("Detection working.", 3.0f);
                }
            }
            else
            {
                _lastTopLabel = string.Empty;
                _lastTopScore = 0f;
            }

            boxRenderer?.Render(filtered);
            DetectionsAvailable?.Invoke(filtered, inferenceMs);
        }
        else
        {
            _lastDetectionsCount = 0;
            _lastRawDetectionsCount = 0;
            _noDetectionTicks++;
            DetectionsAvailable?.Invoke(System.Array.Empty<Detection>(), inferenceMs);
        }

        cpuAny?.Dispose();
        outputTensor?.Dispose();
        _syncMonitor?.OnInferenceCompleted(inferenceMs);
        _isBusy = false;
    }

    private bool TryBuildDepthFallbackDetections(DepthManager depth, out List<Detection> detections, out string info)
    {
        detections = null;
        info = string.Empty;
        if (depth == null)
            return false;

        var points = new[]
        {
            new Vector2(0.50f, 0.55f),
            new Vector2(0.32f, 0.55f),
            new Vector2(0.68f, 0.55f),
        };

        int added = 0;
        float closest = 999f;
        for (int i = 0; i < points.Length; i++)
        {
            float meters;
            float unc;
            if (!depth.TryGetDistanceMeters(points[i], out meters, out unc))
                continue;

            if (meters <= 0.01f || meters > 4.5f)
                continue;

            if (unc > 0.85f)
                continue;

            float boxSize = Mathf.Clamp(0.12f / Mathf.Max(0.5f, meters), 0.04f, 0.16f);
            var d = new Detection(
                Mathf.Clamp01(points[i].x - boxSize),
                Mathf.Clamp01(points[i].y - boxSize),
                Mathf.Clamp01(points[i].x + boxSize),
                Mathf.Clamp01(points[i].y + boxSize),
                Mathf.Clamp01(0.65f + 0.35f * (1f - unc)),
                -1,
                "obstacle"
            );

            detections ??= new List<Detection>(3);
            detections.Add(d);
            added++;
            if (meters < closest) closest = meters;
        }

        if (added <= 0)
            return false;

        info = closest < 999f ? $"DF:{added} D:{closest:0.0}m" : $"DF:{added}";
        return true;
    }

    private bool TryComputeMotionFallbackFromRgba(NativeArray<byte> rgba, int width, int height, out Detection detection, out float score01)
    {
        detection = default;
        score01 = 0f;

        const int dsW = 64;
        const int dsH = 64;
        int count = dsW * dsH;
        if (_motionPrevLuma == null || _motionPrevLuma.Length != count)
        {
            _motionPrevLuma = new byte[count];
            _motionCurrLuma = new byte[count];
            _motionHasPrev = false;
        }

        int stepX = Mathf.Max(1, width / dsW);
        int stepY = Mathf.Max(1, height / dsH);
        for (int y = 0; y < dsH; y++)
        {
            int sy = Mathf.Min(height - 1, y * stepY);
            int rowBase = y * dsW;
            int srcRow = sy * width;
            for (int x = 0; x < dsW; x++)
            {
                int sx = Mathf.Min(width - 1, x * stepX);
                int si = (srcRow + sx) * 4;
                int r = rgba[si + 0];
                int g = rgba[si + 1];
                int b = rgba[si + 2];
                int y8 = (r * 77 + g * 150 + b * 29) >> 8;
                _motionCurrLuma[rowBase + x] = (byte)y8;
            }
        }

        if (!_motionHasPrev)
        {
            var tmpInit = _motionPrevLuma;
            _motionPrevLuma = _motionCurrLuma;
            _motionCurrLuma = tmpInit;
            _motionHasPrev = true;
            return false;
        }

        const int diffThresh = 18;
        int minX = dsW, minY = dsH, maxX = -1, maxY = -1;
        int active = 0;
        int sumDiff = 0;
        for (int i = 0; i < count; i++)
        {
            int d = _motionCurrLuma[i] - _motionPrevLuma[i];
            if (d < 0) d = -d;
            if (d >= diffThresh)
            {
                int x = i % dsW;
                int y = i / dsW;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
                active++;
                sumDiff += d;
            }
        }

        var tmp = _motionPrevLuma;
        _motionPrevLuma = _motionCurrLuma;
        _motionCurrLuma = tmp;

        if (active < 14 || maxX < 0)
            return false;

        score01 = Mathf.Clamp01((sumDiff / (float)active) / 255f);
        if (score01 < 0.08f)
            return false;

        float x1 = (minX / (float)dsW) - 0.04f;
        float y1 = (minY / (float)dsH) - 0.04f;
        float x2 = ((maxX + 1) / (float)dsW) + 0.04f;
        float y2 = ((maxY + 1) / (float)dsH) + 0.04f;

        detection = new Detection(
            Mathf.Clamp01(x1),
            Mathf.Clamp01(y1),
            Mathf.Clamp01(x2),
            Mathf.Clamp01(y2),
            Mathf.Clamp01(0.55f + 0.45f * score01),
            -1,
            "obstacle"
        );
        return true;
    }

    private bool TryComputeMotionFallbackFromColors(Color32[] pixels, int width, int height, out Detection detection, out float score01)
    {
        detection = default;
        score01 = 0f;
        if (pixels == null || pixels.Length == 0)
            return false;

        const int dsW = 64;
        const int dsH = 64;
        int count = dsW * dsH;
        if (_motionPrevLuma == null || _motionPrevLuma.Length != count)
        {
            _motionPrevLuma = new byte[count];
            _motionCurrLuma = new byte[count];
            _motionHasPrev = false;
        }

        int stepX = Mathf.Max(1, width / dsW);
        int stepY = Mathf.Max(1, height / dsH);
        for (int y = 0; y < dsH; y++)
        {
            int sy = Mathf.Min(height - 1, y * stepY);
            int rowBase = y * dsW;
            int srcRow = sy * width;
            for (int x = 0; x < dsW; x++)
            {
                int sx = Mathf.Min(width - 1, x * stepX);
                Color32 c = pixels[srcRow + sx];
                int y8 = (c.r * 77 + c.g * 150 + c.b * 29) >> 8;
                _motionCurrLuma[rowBase + x] = (byte)y8;
            }
        }

        if (!_motionHasPrev)
        {
            var tmpInit = _motionPrevLuma;
            _motionPrevLuma = _motionCurrLuma;
            _motionCurrLuma = tmpInit;
            _motionHasPrev = true;
            return false;
        }

        const int diffThresh = 18;
        int minX = dsW, minY = dsH, maxX = -1, maxY = -1;
        int active = 0;
        int sumDiff = 0;
        for (int i = 0; i < count; i++)
        {
            int d = _motionCurrLuma[i] - _motionPrevLuma[i];
            if (d < 0) d = -d;
            if (d >= diffThresh)
            {
                int x = i % dsW;
                int y = i / dsW;
                if (x < minX) minX = x;
                if (y < minY) minY = y;
                if (x > maxX) maxX = x;
                if (y > maxY) maxY = y;
                active++;
                sumDiff += d;
            }
        }

        var tmp = _motionPrevLuma;
        _motionPrevLuma = _motionCurrLuma;
        _motionCurrLuma = tmp;

        if (active < 14 || maxX < 0)
            return false;

        score01 = Mathf.Clamp01((sumDiff / (float)active) / 255f);
        if (score01 < 0.08f)
            return false;

        float x1 = (minX / (float)dsW) - 0.04f;
        float y1 = (minY / (float)dsH) - 0.04f;
        float x2 = ((maxX + 1) / (float)dsW) + 0.04f;
        float y2 = ((maxY + 1) / (float)dsH) + 0.04f;

        detection = new Detection(
            Mathf.Clamp01(x1),
            Mathf.Clamp01(y1),
            Mathf.Clamp01(x2),
            Mathf.Clamp01(y2),
            Mathf.Clamp01(0.55f + 0.45f * score01),
            -1,
            "obstacle"
        );
        return true;
    }

    private static bool IsArSceneActive()
    {
        string scene = SceneManager.GetActiveScene().name;
        return scene == "ARNavigationScene" || scene == "EvaluationScene";
    }

    private void StartWebCam()
    {
        if (_usingWebCam || IsArSceneActive())
            return;

        if (WebCamTexture.devices == null || WebCamTexture.devices.Length == 0)
        {
            _status = "No Camera Device";
            return;
        }

        _webCam = new WebCamTexture(640, 480, 30);
        _webCam.Play();
        _usingWebCam = true;
        if (!IsArSceneActive())
            _ui?.SetCameraPreview(_webCam, true);
    }

    private void StopWebCam()
    {
        if (_webCam != null)
        {
            if (_webCam.isPlaying)
                _webCam.Stop();
            Destroy(_webCam);
            _webCam = null;
        }
        _usingWebCam = false;
        _webCamPixels = null;
    }

    private void MarkInferenceException(string stage, System.Exception e)
    {
        _inferenceErrorCount++;
        string message = e != null ? e.GetType().Name : "Unknown";
        if (e != null && !string.IsNullOrEmpty(e.Message))
            message += ":" + e.Message;
        if (message.Length > 64)
            message = message.Substring(0, 64);

        _status = $"{stage} failed";
        _lastOutputInfo = $"ERR:{stage}:{message} e={_inferenceErrorCount}";
        _lastInferenceMs = 0f;
        _lastRawDetectionsCount = 0;
        _lastDetectionsCount = 0;
        _lastMaxScore01 = 0f;
        Debug.LogError($"[YOLODetector] {_lastOutputInfo}");
    }

    private bool TrySwitchToCpuBackend()
    {
        if (backendType == BackendType.CPU || modelAsset == null)
            return false;

        try
        {
            _worker?.Dispose();
            backendType = BackendType.CPU;
            _model = ModelLoader.Load(modelAsset);
            _worker = new Worker(_model, backendType);
            _modelOutputCount = Mathf.Max(1, GetModelOutputCount(_model));
            _outputIndex = 0;
            _outputLocked = false;
            _status = "Switched to CPU backend";
            _lastOutputInfo += " CPU";
            return true;
        }
        catch (System.Exception e)
        {
            string message = e.Message;
            if (!string.IsNullOrEmpty(message) && message.Length > 48)
                message = message.Substring(0, 48);
            _status = "CPU backend failed";
            _lastOutputInfo += $" CPUERR:{message}";
            Debug.LogError($"[YOLODetector] CPU fallback failed: {e}");
            return false;
        }
    }

    private static int GetModelOutputCount(Model model)
    {
        if (model == null)
            return 1;

        try
        {
            var prop = model.GetType().GetProperty("outputs", BindingFlags.Instance | BindingFlags.Public);
            var outputsObj = prop?.GetValue(model);
            if (outputsObj == null)
                return 1;

            var countProp = outputsObj.GetType().GetProperty("Count", BindingFlags.Instance | BindingFlags.Public);
            if (countProp == null)
                return 1;

            object countValue = countProp.GetValue(outputsObj);
            if (countValue is int countInt)
                return countInt;
        }
        catch
        {
        }

        return 1;
    }

    private List<Detection> DecodeYOLO(Tensor<float> tensor, out string decodeInfo, out bool matched)
    {
        decodeInfo = string.Empty;
        matched = false;

        if (tensor == null)
            return new List<Detection>();

        var shape = tensor.shape;
        int rank = shape.rank;
        if (rank < 2)
        {
            decodeInfo = $"dec=rank{rank}";
            _lastMaxScore01 = 0f;
            return new List<Detection>();
        }

        if (rank == 3)
        {
            int d0 = shape[0];
            int d1 = shape[1];
            int d2 = shape[2];

            int expectedChannels = 4 + LabelCount;
            if (d0 == 1 && ((d1 == expectedChannels && d2 == 8400) || (d1 == 8400 && d2 == expectedChannels)))
            {
                float[] data = tensor.DownloadToArray();
                bool layoutCfirst = (d1 == expectedChannels);
                int boxes = 8400;
                int channels = expectedChannels;

                matched = true;

                List<Detection> dets = new List<Detection>(64);
                float maxScoreAllY84 = 0f;
                float maxCoordY84 = 0f;
                int coordSamplesY84 = Mathf.Min(12, boxes);
                if (layoutCfirst)
                {
                    for (int i = 0; i < coordSamplesY84; i += 3)
                    {
                        float cx = data[0 * boxes + i];
                        float cy = data[1 * boxes + i];
                        float w = data[2 * boxes + i];
                        float h = data[3 * boxes + i];
                        maxCoordY84 = Mathf.Max(maxCoordY84, Mathf.Abs(cx), Mathf.Abs(cy), Mathf.Abs(w), Mathf.Abs(h));
                    }
                }
                else
                {
                    for (int i = 0; i < coordSamplesY84; i += 3)
                    {
                        int rowStart = i * channels;
                        float cx = data[rowStart + 0];
                        float cy = data[rowStart + 1];
                        float w = data[rowStart + 2];
                        float h = data[rowStart + 3];
                        maxCoordY84 = Mathf.Max(maxCoordY84, Mathf.Abs(cx), Mathf.Abs(cy), Mathf.Abs(w), Mathf.Abs(h));
                    }
                }

                float GetValue(int ch, int box)
                {
                    return layoutCfirst ? data[ch * boxes + box] : data[box * channels + ch];
                }

                float Clamp01Safe(float v)
                {
                    if (v < 0f) return 0f;
                    if (v > 1f) return 1f;
                    return v;
                }

                int classCountY84 = channels - 4;
                float DecideScale(bool xyxy, float scale)
                {
                    int valid = 0;
                    float areaSum = 0f;
                    int samples = 256;
                    int step = Mathf.Max(1, boxes / samples);
                    for (int a = 0; a < boxes; a += step)
                    {
                        float best = 0f;
                        for (int c = 0; c < classCountY84; c++)
                        {
                            float score = EstimateScoreCeiling(GetValue(4 + c, a));
                            if (score > best) best = score;
                        }

                        if (best < Mathf.Min(confidenceThreshold, 0.10f))
                            continue;

                        float p0 = GetValue(0, a);
                        float p1 = GetValue(1, a);
                        float p2 = GetValue(2, a);
                        float p3 = GetValue(3, a);

                        float x1, y1, x2, y2;
                        if (xyxy)
                        {
                            x1 = p0 / scale; y1 = p1 / scale; x2 = p2 / scale; y2 = p3 / scale;
                        }
                        else
                        {
                            float cx = p0 / scale; float cy = p1 / scale; float w = p2 / scale; float h = p3 / scale;
                            x1 = cx - w * 0.5f; y1 = cy - h * 0.5f; x2 = cx + w * 0.5f; y2 = cy + h * 0.5f;
                        }

                        float xMin = Mathf.Min(x1, x2);
                        float xMax = Mathf.Max(x1, x2);
                        float yMin = Mathf.Min(y1, y2);
                        float yMax = Mathf.Max(y1, y2);

                        float w01 = xMax - xMin;
                        float h01 = yMax - yMin;
                        if (w01 <= 0.01f || h01 <= 0.01f)
                            continue;

                        if (xMax < 0f || yMax < 0f || xMin > 1f || yMin > 1f)
                            continue;

                        valid++;
                        areaSum += Mathf.Clamp01(w01) * Mathf.Clamp01(h01);
                        if (valid >= 20)
                            break;
                    }

                    return valid * 1000f + areaSum;
                }

                bool useXyxyY84 = false;
                float coordScaleY84 = 1f;
                string ppY84 = string.Empty;

                float s0 = DecideScale(false, 1f);
                float s1 = DecideScale(false, 640f);
                float s2 = DecideScale(true, 1f);
                float s3 = DecideScale(true, 640f);

                float bestS = s0;
                useXyxyY84 = false; coordScaleY84 = 1f; ppY84 = "cxcywh/1";

                if (s1 > bestS) { bestS = s1; useXyxyY84 = false; coordScaleY84 = 640f; ppY84 = "cxcywh/640"; }
                if (s2 > bestS) { bestS = s2; useXyxyY84 = true; coordScaleY84 = 1f; ppY84 = "xyxy/1"; }
                if (s3 > bestS) { bestS = s3; useXyxyY84 = true; coordScaleY84 = 640f; ppY84 = "xyxy/640"; }

                for (int a = 0; a < boxes; a++)
                {
                    float maxScore = 0f;
                    int classId = -1;

                    if (layoutCfirst)
                    {
                        int baseIdx = a;
                        for (int c = 0; c < classCountY84; c++)
                        {
                            float v = data[(4 + c) * boxes + baseIdx];
                            float score = EstimateScoreCeiling(v);
                            if (score > maxScore)
                            {
                                maxScore = score;
                                classId = c;
                            }
                        }

                        if (maxScore > maxScoreAllY84)
                            maxScoreAllY84 = maxScore;

                        if (maxScore < confidenceThreshold || classId < 0)
                            continue;

                        float cx = data[0 * boxes + baseIdx];
                        float cy = data[1 * boxes + baseIdx];
                        float w = data[2 * boxes + baseIdx];
                        float h = data[3 * boxes + baseIdx];

                        float x1, y1, x2, y2;
                        if (useXyxyY84)
                        {
                            x1 = cx / coordScaleY84;
                            y1 = cy / coordScaleY84;
                            x2 = w / coordScaleY84;
                            y2 = h / coordScaleY84;
                        }
                        else
                        {
                            x1 = (cx - w * 0.5f) / coordScaleY84;
                            y1 = (cy - h * 0.5f) / coordScaleY84;
                            x2 = (cx + w * 0.5f) / coordScaleY84;
                            y2 = (cy + h * 0.5f) / coordScaleY84;
                        }

                        float xMin = Mathf.Min(x1, x2);
                        float xMax = Mathf.Max(x1, x2);
                        float yMin = Mathf.Min(y1, y2);
                        float yMax = Mathf.Max(y1, y2);

                        string label = GetLabel(classId);
                        dets.Add(new Detection(
                            Clamp01Safe(xMin), Clamp01Safe(yMin),
                            Clamp01Safe(xMax), Clamp01Safe(yMax),
                            maxScore, classId, label
                        ));
                    }
                    else
                    {
                        int rowStart = a * channels;
                        for (int c = 0; c < classCountY84; c++)
                        {
                            float v = data[rowStart + 4 + c];
                            float score = EstimateScoreCeiling(v);
                            if (score > maxScore)
                            {
                                maxScore = score;
                                classId = c;
                            }
                        }

                        if (maxScore > maxScoreAllY84)
                            maxScoreAllY84 = maxScore;

                        if (maxScore < confidenceThreshold || classId < 0)
                            continue;

                        float cx = data[rowStart + 0];
                        float cy = data[rowStart + 1];
                        float w = data[rowStart + 2];
                        float h = data[rowStart + 3];

                        float x1, y1, x2, y2;
                        if (useXyxyY84)
                        {
                            x1 = cx / coordScaleY84;
                            y1 = cy / coordScaleY84;
                            x2 = w / coordScaleY84;
                            y2 = h / coordScaleY84;
                        }
                        else
                        {
                            x1 = (cx - w * 0.5f) / coordScaleY84;
                            y1 = (cy - h * 0.5f) / coordScaleY84;
                            x2 = (cx + w * 0.5f) / coordScaleY84;
                            y2 = (cy + h * 0.5f) / coordScaleY84;
                        }

                        float xMin = Mathf.Min(x1, x2);
                        float xMax = Mathf.Max(x1, x2);
                        float yMin = Mathf.Min(y1, y2);
                        float yMax = Mathf.Max(y1, y2);

                        string label = GetLabel(classId);
                        dets.Add(new Detection(
                            Clamp01Safe(xMin), Clamp01Safe(yMin),
                            Clamp01Safe(xMax), Clamp01Safe(yMax),
                            maxScore, classId, label
                        ));
                    }
                }

                _lastMaxScore01 = maxScoreAllY84;
                decodeInfo = $"dec=y84 b=8400 f={channels} pp={ppY84} mc={maxCoordY84:0.0} max={maxScoreAllY84:0.000}";
                return dets;
            }
        }

        int[] dims = new int[rank];
        int maxDim = -1;
        int axisBoxes = -1;
        for (int i = 0; i < rank; i++)
        {
            int d = shape[i];
            dims[i] = d;
            if (d > maxDim)
            {
                maxDim = d;
                axisBoxes = i;
            }
        }

        int boxesCount = maxDim;
        int axisFeatures = -1;
        int featuresCount = -1;
        for (int i = 0; i < rank; i++)
        {
            if (i == axisBoxes)
                continue;

            int d = dims[i];
            if (d >= 6 && d <= 512)
            {
                if (featuresCount < 0)
                {
                    featuresCount = d;
                    axisFeatures = i;
                }
                else
                {
                    int scoreNew = Mathf.Abs(d - 85);
                    int scoreOld = Mathf.Abs(featuresCount - 85);
                    if (scoreNew < scoreOld)
                    {
                        featuresCount = d;
                        axisFeatures = i;
                    }
                }
            }
        }

        if (axisBoxes < 0 || axisFeatures < 0 || axisBoxes == axisFeatures || boxesCount < 1 || featuresCount < 6)
        {
            decodeInfo = $"dec=shape_mismatch";
            _lastMaxScore01 = 0f;
            return new List<Detection>();
        }

        if (featuresCount == 6 && boxesCount <= 2000)
        {
            bool applySigmoid6 = false;
            float minS = 0f, maxS = 0f;
            int sample6 = Mathf.Min(32, boxesCount);
            for (int i = 0; i < sample6; i += 4)
            {
                float s = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 4);
                if (i == 0) { minS = s; maxS = s; }
                else { minS = Mathf.Min(minS, s); maxS = Mathf.Max(maxS, s); }
            }
            if (minS < 0f || maxS > 1.05f)
                applySigmoid6 = true;

            float maxCoord6 = 0f;
            int coordSamples6 = Mathf.Min(12, boxesCount);
            for (int i = 0; i < coordSamples6; i += 3)
            {
                float x1 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 0);
                float y1 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 1);
                float x2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 2);
                float y2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 3);
                maxCoord6 = Mathf.Max(maxCoord6, Mathf.Abs(x1), Mathf.Abs(y1), Mathf.Abs(x2), Mathf.Abs(y2));
            }
            bool coordsNorm6 = maxCoord6 <= 32f;
            float scale6 = coordsNorm6 ? 1f : 640f;

            matched = true;
            decodeInfo = $"dec=nms6 b={boxesCount} f=6 sig={(applySigmoid6 ? 1 : 0)} norm={(coordsNorm6 ? 1 : 0)} mc={maxCoord6:0.0}";

            List<Detection> dets6 = new List<Detection>(64);
            float maxScore6 = 0f;
            for (int a = 0; a < boxesCount; a++)
            {
                float score = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 4);
                if (applySigmoid6) score = Sigmoid(score);
                if (score > maxScore6) maxScore6 = score;
                if (score < confidenceThreshold)
                    continue;

                float x1 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 0) / scale6;
                float y1 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 1) / scale6;
                float x2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 2) / scale6;
                float y2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 3) / scale6;

                float cls = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 5);
                int classId = Mathf.Clamp(Mathf.RoundToInt(cls), 0, 9999);
            string label = GetLabel(classId);

                dets6.Add(new Detection(
                    Mathf.Clamp01(x1), Mathf.Clamp01(y1),
                    Mathf.Clamp01(x2), Mathf.Clamp01(y2),
                    score, classId, label
                ));
            }

            _lastMaxScore01 = maxScore6;
            decodeInfo = decodeInfo + $" max={maxScore6:0.000}";
            return dets6;
        }

        bool hasObj = false;
        int classStart;
        int classCount;
        int labelCount = LabelCount;
        if (featuresCount - 5 > 0 && (featuresCount - 5) <= featuresCount - 4)
        {
            if ((featuresCount - 5) == labelCount)
                hasObj = true;
        }

        if (!hasObj && (featuresCount - 4) == labelCount)
            hasObj = false;
        else if (!hasObj && (featuresCount - 5) > 0 && (featuresCount - 5) <= labelCount)
            hasObj = true;

        classStart = hasObj ? 5 : 4;
        classCount = Mathf.Max(1, featuresCount - classStart);

        bool applySigmoid = false;
        float sampleMin = 0f, sampleMax = 0f;
        int sampleN = Mathf.Min(32, boxesCount);
        for (int i = 0; i < sampleN; i += 4)
        {
            float v0 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, classStart);
            float v1 = hasObj ? GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 4) : v0;
            if (i == 0)
            {
                sampleMin = Mathf.Min(v0, v1);
                sampleMax = Mathf.Max(v0, v1);
            }
            else
            {
                sampleMin = Mathf.Min(sampleMin, Mathf.Min(v0, v1));
                sampleMax = Mathf.Max(sampleMax, Mathf.Max(v0, v1));
            }
        }
        if (sampleMin < 0f || sampleMax > 1.05f)
            applySigmoid = true;

        float maxCoord = 0f;
        int coordSamples = Mathf.Min(12, boxesCount);
        for (int i = 0; i < coordSamples; i += 3)
        {
            float cx = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 0);
            float cy = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 1);
            float w = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 2);
            float h = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, i, 3);
            maxCoord = Mathf.Max(maxCoord, Mathf.Abs(cx), Mathf.Abs(cy), Mathf.Abs(w), Mathf.Abs(h));
        }

        bool coordsNormalized = maxCoord <= 32f;
        float coordScale = coordsNormalized ? 1f : 640f;

        matched = true;
        decodeInfo = $"dec=ok b={boxesCount} f={featuresCount} obj={(hasObj ? 1 : 0)} sig={(applySigmoid ? 1 : 0)} norm={(coordsNormalized ? 1 : 0)} mc={maxCoord:0.0}";

        List<Detection> detections = new List<Detection>(64);
        float maxScoreAll = 0f;
        for (int a = 0; a < boxesCount; a++)
        {
            float obj = 1f;
            if (hasObj)
            {
                obj = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 4);
                if (applySigmoid) obj = Sigmoid(obj);
                if (obj < 0.01f)
                    continue;
            }

            float maxScore = 0f;
            int classId = -1;
            int maxClasses = Mathf.Min(classCount, 256);
            for (int c = 0; c < maxClasses; c++)
            {
                float cls = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, classStart + c);
                float clsScore = applySigmoid ? Sigmoid(cls) : EstimateScoreCeiling(cls);
                float score = hasObj ? (obj * clsScore) : clsScore;
                if (score > maxScore)
                {
                    maxScore = score;
                    classId = c;
                }
            }

            if (maxScore > maxScoreAll)
                maxScoreAll = maxScore;

            if (maxScore < confidenceThreshold || classId < 0)
                continue;

            float cx2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 0);
            float cy2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 1);
            float w2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 2);
            float h2 = GetOutputValue(tensor, dims, axisBoxes, axisFeatures, a, 3);

            float x1 = (cx2 - w2 * 0.5f) / coordScale;
            float y1 = (cy2 - h2 * 0.5f) / coordScale;
            float x2 = (cx2 + w2 * 0.5f) / coordScale;
            float y2 = (cy2 + h2 * 0.5f) / coordScale;

            float xMin = Mathf.Min(x1, x2);
            float xMax = Mathf.Max(x1, x2);
            float yMin = Mathf.Min(y1, y2);
            float yMax = Mathf.Max(y1, y2);

            string label = GetLabel(classId);
            detections.Add(new Detection(
                Mathf.Clamp01(xMin), Mathf.Clamp01(yMin),
                Mathf.Clamp01(xMax), Mathf.Clamp01(yMax),
                maxScore, classId, label
            ));

        }

        _lastMaxScore01 = maxScoreAll;
        decodeInfo = decodeInfo + $" max={maxScoreAll:0.000}";
        return detections;
    }

    private static float Sigmoid(float x)
    {
        if (x >= 0f)
        {
            float z = Mathf.Exp(-x);
            return 1f / (1f + z);
        }
        else
        {
            float z = Mathf.Exp(x);
            return z / (1f + z);
        }
    }

    private static float EstimateScoreCeiling(float x)
    {
        if (x >= 0f && x <= 1f)
            return x;

        return Sigmoid(x);
    }

    private static float ComputeMean01(Unity.Collections.NativeArray<byte> rgb24)
    {
        if (!rgb24.IsCreated || rgb24.Length <= 0)
            return 0f;

        int channels = (rgb24.Length % 4 == 0) ? 4 : 3;
        int step = Mathf.Max(channels, (rgb24.Length / 6000) * channels);
        long sum = 0;
        int count = 0;
        for (int i = 0; i + 2 < rgb24.Length; i += step)
        {
            sum += rgb24[i] + rgb24[i + 1] + rgb24[i + 2];
            count += 3;
        }
        if (count <= 0)
            return 0f;

        return (sum / (float)count) / 255f;
    }

    private static float ComputeMean01(Color32[] pixels)
    {
        if (pixels == null || pixels.Length <= 0)
            return 0f;

        int step = Mathf.Max(1, pixels.Length / 6000);
        long sum = 0;
        int count = 0;
        for (int i = 0; i < pixels.Length; i += step)
        {
            var p = pixels[i];
            sum += p.r + p.g + p.b;
            count += 3;
        }
        if (count <= 0)
            return 0f;

        return (sum / (float)count) / 255f;
    }

    private void RotateRgba32InPlace(Unity.Collections.NativeArray<byte> rgba, int width, int height, int degrees)
    {
        int len = rgba.Length;
        if (!rgba.IsCreated || len <= 0 || width <= 0 || height <= 0 || len != width * height * 4)
            return;

        if (degrees != 90 && degrees != 180 && degrees != 270)
            return;

        if (_cpuRotateBuffer == null || _cpuRotateBuffer.Length != len)
            _cpuRotateBuffer = new byte[len];

        if (degrees == 180)
        {
            for (int y = 0; y < height; y++)
            {
                int sy = y * width;
                int dy = (height - 1 - y) * width;
                for (int x = 0; x < width; x++)
                {
                    int si = (sy + x) * 4;
                    int di = (dy + (width - 1 - x)) * 4;
                    _cpuRotateBuffer[di + 0] = rgba[si + 0];
                    _cpuRotateBuffer[di + 1] = rgba[si + 1];
                    _cpuRotateBuffer[di + 2] = rgba[si + 2];
                    _cpuRotateBuffer[di + 3] = rgba[si + 3];
                }
            }
        }
        else if (degrees == 90)
        {
            for (int y = 0; y < height; y++)
            {
                int sy = y * width;
                for (int x = 0; x < width; x++)
                {
                    int si = (sy + x) * 4;
                    int dx = height - 1 - y;
                    int dy = x;
                    int di = (dy * width + dx) * 4;
                    _cpuRotateBuffer[di + 0] = rgba[si + 0];
                    _cpuRotateBuffer[di + 1] = rgba[si + 1];
                    _cpuRotateBuffer[di + 2] = rgba[si + 2];
                    _cpuRotateBuffer[di + 3] = rgba[si + 3];
                }
            }
        }
        else
        {
            for (int y = 0; y < height; y++)
            {
                int sy = y * width;
                for (int x = 0; x < width; x++)
                {
                    int si = (sy + x) * 4;
                    int dx = y;
                    int dy = width - 1 - x;
                    int di = (dy * width + dx) * 4;
                    _cpuRotateBuffer[di + 0] = rgba[si + 0];
                    _cpuRotateBuffer[di + 1] = rgba[si + 1];
                    _cpuRotateBuffer[di + 2] = rgba[si + 2];
                    _cpuRotateBuffer[di + 3] = rgba[si + 3];
                }
            }
        }

        rgba.CopyFrom(_cpuRotateBuffer);
    }

    private static float GetOutputValue(Tensor<float> tensor, int[] dims, int axisBoxes, int axisFeatures, int boxIndex, int featureIndex)
    {
        int rank = dims != null ? dims.Length : 0;
        if (rank <= 0)
            return 0f;

        int[] idx = new int[rank];
        if (axisBoxes >= 0 && axisBoxes < rank) idx[axisBoxes] = boxIndex;
        if (axisFeatures >= 0 && axisFeatures < rank) idx[axisFeatures] = featureIndex;

        int flat = 0;
        for (int i = 0; i < rank; i++)
        {
            int stride = 1;
            for (int j = i + 1; j < rank; j++)
                stride *= dims[j];
            flat += idx[i] * stride;
        }

        return tensor[flat];
    }

    private List<Detection> ApplyNMS(List<Detection> detections)
    {
        if (detections == null || detections.Count == 0)
            return new List<Detection>(0);

        if (useSoftNms)
            return ApplySoftNms(detections);

        List<Detection> result = new List<Detection>(Mathf.Min(detections.Count, 128));
        List<Detection> sorted = new List<Detection>(detections);
        sorted.Sort((a, b) => b.confidence.CompareTo(a.confidence));

        while (sorted.Count > 0)
        {
            Detection best = sorted[0];
            result.Add(best);
            sorted.RemoveAt(0);
            for (int i = sorted.Count - 1; i >= 0; i--)
            {
                Detection candidate = sorted[i];
                if (!IsSameSuppressionClass(best, candidate))
                    continue;

                if (CalculateIoU(best, candidate) > iouThreshold)
                    sorted.RemoveAt(i);
            }
        }
        return result;
    }

    private List<Detection> ApplySoftNms(List<Detection> detections)
    {
        var working = new List<Detection>(detections);
        var result = new List<Detection>(Mathf.Min(working.Count, 96));

        while (working.Count > 0 && result.Count < 96)
        {
            int bestIdx = 0;
            for (int i = 1; i < working.Count; i++)
            {
                if (working[i].confidence > working[bestIdx].confidence)
                    bestIdx = i;
            }

            Detection best = working[bestIdx];
            working.RemoveAt(bestIdx);
            if (best.confidence < confidenceThreshold * 0.5f)
                continue;

            result.Add(best);

            for (int i = working.Count - 1; i >= 0; i--)
            {
                Detection candidate = working[i];
                if (!IsSameSuppressionClass(best, candidate))
                    continue;

                float iou = CalculateIoU(best, candidate);
                if (iou <= 0.001f)
                    continue;

                float decay = Mathf.Exp(-(iou * iou) / Mathf.Max(0.05f, softNmsSigma));
                candidate.confidence *= decay;
                if (candidate.confidence < confidenceThreshold * 0.35f)
                    working.RemoveAt(i);
            }
        }

        return result;
    }

    private static bool IsSameSuppressionClass(Detection a, Detection b)
    {
        if (a.classId >= 0 || b.classId >= 0)
            return a.classId == b.classId;

        return string.Equals(a.label, b.label, StringComparison.Ordinal);
    }

    private float CalculateIoU(Detection a, Detection b)
    {
        float x1 = Mathf.Max(a.x1, b.x1);
        float y1 = Mathf.Max(a.y1, b.y1);
        float x2 = Mathf.Min(a.x2, b.x2);
        float y2 = Mathf.Min(a.y2, b.y2);
        float intersection = Mathf.Max(0, x2 - x1) * Mathf.Max(0, y2 - y1);
        float areaA = Mathf.Max(0f, a.x2 - a.x1) * Mathf.Max(0f, a.y2 - a.y1);
        float areaB = Mathf.Max(0f, b.x2 - b.x1) * Mathf.Max(0f, b.y2 - b.y1);
        float union = areaA + areaB - intersection;
        return union > 0.000001f ? intersection / union : 0f;
    }
}
