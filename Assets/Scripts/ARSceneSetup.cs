using UnityEngine;
using UnityEngine.XR.ARFoundation;
using UnityEngine.UI;
using Unity.InferenceEngine;

#if UNITY_EDITOR
using UnityEditor;
#endif

/// <summary>
/// Automatically sets up the AR scene, UI Canvas, and Detector wiring at runtime.
/// Improved version with better model handling and Sentis 2.x support.
/// </summary>
public class ARSceneSetup : MonoBehaviour
{
    [Header("Sentis Configuration")]
    [Tooltip("The YOLOv8 model asset imported by Sentis (type ModelAsset). If null, will try to find 'yolov8n' in the project.")]
    public ModelAsset modelAsset;
    [Tooltip("Backend for Sentis inference. GPUCompute is usually best for AR.")]
    public BackendType backendType = BackendType.GPUCompute;
    
    [Header("Detection Settings")]
    [Range(0f, 1f)] public float confidenceThreshold = 0.10f;
    [Range(1, 10)] public int inferenceInterval = 5;

    private void Start()
    {
        // 1. Validation and Auto-Assignment
        if (modelAsset == null)
        {
            Debug.LogWarning("[ARSceneSetup] Model Asset not assigned in Inspector. Attempting auto-load...");
            modelAsset = FindModelAsset();
        }

        if (modelAsset == null)
        {
            Debug.LogError("[ARSceneSetup] Critical: No YOLO model found! Please assign yolov8n.onnx/sentis in the Inspector.");
            return;
        }

        // 2. Find AR Camera Manager
        var arCameraManager = UnityEngine.Object.FindAnyObjectByType<ARCameraManager>();
        if (arCameraManager == null)
        {
            Debug.LogError("[ARSceneSetup] Could not find ARCameraManager! Ensure XR Origin is correctly setup.");
            return;
        }

        // 3. Setup UI Overlay Canvas
        SetupUI(out BoundingBoxRenderer boxRenderer);

        // 4. Setup YOLODetector
        GameObject detectorObj = new GameObject("YOLODetector");
        YOLODetector detector = detectorObj.AddComponent<YOLODetector>();
        
        detector.arCameraManager = arCameraManager;
        detector.modelAsset = modelAsset;
        detector.backendType = backendType;
        detector.confidenceThreshold = confidenceThreshold;
        detector.boxRenderer = boxRenderer;
        detector.inferenceInterval = inferenceInterval;

        Debug.Log("[ARSceneSetup] AR YOLO Detection system initialized successfully.");
    }

    private ModelAsset FindModelAsset()
    {
#if UNITY_EDITOR
        string[] guids = AssetDatabase.FindAssets("yolov8n t:ModelAsset");
        if (guids.Length > 0)
        {
            string path = AssetDatabase.GUIDToAssetPath(guids[0]);
            return AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
        }
#endif
        return null;
    }

    private void SetupUI(out BoundingBoxRenderer renderer)
    {
        GameObject canvasObj = new GameObject("DetectionCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = canvasObj.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        
        CanvasScaler scaler = canvasObj.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1080, 1920);

        GameObject panelObj = new GameObject("DetectionPanel", typeof(RectTransform));
        panelObj.transform.SetParent(canvasObj.transform, false);
        RectTransform panelRT = panelObj.GetComponent<RectTransform>();
        panelRT.anchorMin = Vector2.zero;
        panelRT.anchorMax = Vector2.one;
        panelRT.sizeDelta = Vector2.zero;

        renderer = canvasObj.AddComponent<BoundingBoxRenderer>();
        renderer.detectionPanel = panelRT;
    }
}
