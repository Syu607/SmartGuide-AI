using System.Collections.Generic;
using System.IO;
using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARCore;
using UnityEngine.XR.Management;
using Unity.XR.CoreUtils;
using Unity.InferenceEngine;
using UnityEngine.Rendering;

[InitializeOnLoad]
public static class AutoProjectConfigurator
{
    private const string Key = "ua_ar_nav.configured.v1";

    static AutoProjectConfigurator()
    {
        EditorApplication.delayCall += ConfigureOnce;
    }

    private static void ConfigureOnce()
    {
        if (SessionState.GetBool(Key, false))
            return;

        SessionState.SetBool(Key, true);

        EnsureFolders();
        EnsureScenes();
        UpgradeEventSystemsInScenes();
        ConfigureBuildSettings();
        ConfigureAndroidPlayerSettings();
        ConfigureXrPluginManagement();
        TrySyncSolution();
    }

    private static void EnsureFolders()
    {
        EnsureFolder("Assets", "Scenes");
        EnsureFolder("Assets", "Scripts");
        EnsureFolder("Assets", "Models");
        EnsureFolder("Assets", "Materials");
        EnsureFolder("Assets", "Prefabs");
        EnsureFolder("Assets", "Shaders");
        EnsureFolder("Assets", "Resources");
        EnsureFolder("Assets", "StreamingAssets");
        EnsureFolder("Assets", "Plugins");
        EnsureFolder("Assets/Plugins", "Android");
    }

    private static void EnsureScenes()
    {
        EnsureScene("Assets/Scenes/SplashScene.unity");
        EnsureScene("Assets/Scenes/MainMenuScene.unity");
        EnsureScene("Assets/Scenes/ARNavigationScene.unity");
        EnsureScene("Assets/Scenes/SettingsScene.unity");
        EnsureScene("Assets/Scenes/EvaluationScene.unity");
    }

    private static void EnsureScene(string scenePath)
    {
        if (File.Exists(scenePath))
            return;

        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        EnsureEventSystem();

        if (scenePath.EndsWith("ARNavigationScene.unity"))
            BuildArNavigationScene();

        EditorSceneManager.SaveScene(scene, scenePath);
    }

    private static void EnsureEventSystem()
    {
        var existing = UnityEngine.Object.FindObjectOfType<EventSystem>();
        if (existing != null)
        {
            EnsureCompatibleUiInputModule(existing.gameObject);
            return;
        }

        var go = new GameObject("EventSystem");
        go.AddComponent<EventSystem>();
        EnsureCompatibleUiInputModule(go);
    }

    private static void UpgradeEventSystemsInScenes()
    {
        var scenePaths = new[]
        {
            "Assets/Scenes/SplashScene.unity",
            "Assets/Scenes/MainMenuScene.unity",
            "Assets/Scenes/ARNavigationScene.unity",
            "Assets/Scenes/SettingsScene.unity",
            "Assets/Scenes/EvaluationScene.unity",
        };

        foreach (var scenePath in scenePaths)
        {
            if (!File.Exists(scenePath))
                continue;

            var scene = EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            bool changed = false;

            var eventSystems = UnityEngine.Object.FindObjectsOfType<EventSystem>(true);
            foreach (var es in eventSystems)
                changed |= EnsureCompatibleUiInputModule(es.gameObject);

            if (scenePath.EndsWith("ARNavigationScene.unity", StringComparison.Ordinal))
                changed |= EnsureYoloModelReferenceInScene();

            if (changed)
                EditorSceneManager.SaveScene(scene);
        }
    }

    private static bool EnsureCompatibleUiInputModule(GameObject eventSystemGameObject)
    {
        if (eventSystemGameObject == null)
            return false;

        bool changed = false;

        var standalone = eventSystemGameObject.GetComponent<StandaloneInputModule>();
        if (standalone != null)
        {
            UnityEngine.Object.DestroyImmediate(standalone);
            changed = true;
        }

        if (HasInputSystemUiModule(eventSystemGameObject))
            return changed;

        if (TryAddInputSystemUiModule(eventSystemGameObject))
            return true;

        if (eventSystemGameObject.GetComponent<StandaloneInputModule>() == null)
        {
            eventSystemGameObject.AddComponent<StandaloneInputModule>();
            changed = true;
        }

        return changed;
    }

    private static bool HasInputSystemUiModule(GameObject go)
    {
        if (go == null)
            return false;

        var type = GetInputSystemUiInputModuleType();
        if (type == null)
            return false;

        return go.GetComponent(type) != null;
    }

    private static bool TryAddInputSystemUiModule(GameObject go)
    {
        if (go == null)
            return false;

        var type = GetInputSystemUiInputModuleType();
        if (type == null)
            return false;

        if (go.GetComponent(type) != null)
            return true;

        go.AddComponent(type);
        return true;
    }

    private static Type GetInputSystemUiInputModuleType()
    {
        return Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
    }

    private static void BuildArNavigationScene()
    {
        if (UnityEngine.Object.FindObjectOfType<ARSession>() == null)
            new GameObject("AR Session").AddComponent<ARSession>();

        var origin = UnityEngine.Object.FindObjectOfType<XROrigin>();
        if (origin == null)
            origin = new GameObject("XR Origin").AddComponent<XROrigin>();

        if (origin.Camera == null)
        {
            var camGo = new GameObject("AR Camera");
            camGo.transform.SetParent(origin.transform, false);
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = Color.black;
            origin.Camera = cam;
        }

        var camObj = origin.Camera.gameObject;
        if (camObj.GetComponent<ARCameraManager>() == null) camObj.AddComponent<ARCameraManager>();
        if (camObj.GetComponent<ARCameraBackground>() == null) camObj.AddComponent<ARCameraBackground>();

        if (origin.GetComponent<ARRaycastManager>() == null) origin.gameObject.AddComponent<ARRaycastManager>();

        var plane = origin.GetComponent<ARPlaneManager>() ?? origin.gameObject.AddComponent<ARPlaneManager>();
        plane.enabled = false;

        var occ = origin.GetComponent<AROcclusionManager>() ?? origin.gameObject.AddComponent<AROcclusionManager>();
        TrySetEnumProperty(occ, "requestedEnvironmentDepthMode", "Fastest");
        TrySetEnumProperty(occ, "requestedEnvironmentDepthConfidenceMode", "Fastest");

        _ = EnsureYoloModelReferenceInScene();
    }

    private static bool EnsureYoloModelReferenceInScene()
    {
        var modelAsset = FindYoloModelAsset();
        if (modelAsset == null)
            return false;

        var existing = UnityEngine.Object.FindObjectOfType<DetectionManager>(true);
        if (existing != null && existing.yoloModel == modelAsset)
        {
            bool changed = false;
            if (existing.enabled)
            {
                existing.enabled = false;
                changed = true;
            }
            return changed;
        }

        var go = new GameObject("YOLO_ModelReference");
        go.SetActive(false);
        var dm = go.AddComponent<DetectionManager>();
        dm.enabled = false;
        dm.yoloModel = modelAsset;
        EditorUtility.SetDirty(dm);
        return true;
    }

    private static ModelAsset FindYoloModelAsset()
    {
        string[] guids = AssetDatabase.FindAssets("yolov8n t:ModelAsset");
        if (guids == null || guids.Length == 0)
            return null;

        string path = AssetDatabase.GUIDToAssetPath(guids[0]);
        if (string.IsNullOrEmpty(path))
            return null;

        return AssetDatabase.LoadAssetAtPath<ModelAsset>(path);
    }

    private static void TrySetEnumProperty(object target, string propertyName, string enumValueName)
    {
        if (target == null || string.IsNullOrEmpty(propertyName) || string.IsNullOrEmpty(enumValueName))
            return;

        Type t = target.GetType();
        PropertyInfo p = t.GetProperty(propertyName, BindingFlags.Instance | BindingFlags.Public);
        if (p == null || !p.CanWrite)
            return;

        Type enumType = p.PropertyType;
        if (!enumType.IsEnum)
            return;

        try
        {
            object value = Enum.Parse(enumType, enumValueName);
            p.SetValue(target, value);
        }
        catch
        {
        }
    }

    private static void ConfigureBuildSettings()
    {
        var scenes = new List<EditorBuildSettingsScene>
        {
            new EditorBuildSettingsScene("Assets/Scenes/SplashScene.unity", true),
            new EditorBuildSettingsScene("Assets/Scenes/MainMenuScene.unity", true),
            new EditorBuildSettingsScene("Assets/Scenes/ARNavigationScene.unity", true),
            new EditorBuildSettingsScene("Assets/Scenes/SettingsScene.unity", true),
            new EditorBuildSettingsScene("Assets/Scenes/EvaluationScene.unity", true),
        };
        EditorBuildSettings.scenes = scenes.ToArray();
    }

    private static void ConfigureAndroidPlayerSettings()
    {
        PlayerSettings.companyName = "DefaultCompany";
        PlayerSettings.productName = "UncertaintyAwareARNavigation";
        PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android, "com.DefaultCompany.UncertaintyAwareARNavigation");

        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel25;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Android, ScriptingImplementation.IL2CPP);

        PlayerSettings.stripEngineCode = true;
        PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Android, ManagedStrippingLevel.Low);

        PlayerSettings.Android.forceInternetPermission = true;
        PlayerSettings.Android.forceSDCardPermission = false;

        PlayerSettings.defaultInterfaceOrientation = UIOrientation.AutoRotation;
        PlayerSettings.allowedAutorotateToPortrait = true;
        PlayerSettings.allowedAutorotateToPortraitUpsideDown = false;
        PlayerSettings.allowedAutorotateToLandscapeLeft = true;
        PlayerSettings.allowedAutorotateToLandscapeRight = true;

        ConfigureAndroidGraphicsApi();
        TrySetActiveInputHandlingSingle();
    }

    private static void ConfigureAndroidGraphicsApi()
    {
        try
        {
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
        }
        catch
        {
        }
    }

    private static void TrySetActiveInputHandlingSingle()
    {
        try
        {
            var t = typeof(PlayerSettings);
            var p = t.GetProperty("activeInputHandler", BindingFlags.Public | BindingFlags.Static);
            if (p == null || !p.CanWrite)
                return;

            var enumType = p.PropertyType;
            if (!enumType.IsEnum)
                return;

            string[] names = Enum.GetNames(enumType);
            string selected = null;
            for (int i = 0; i < names.Length; i++)
            {
                string n = names[i];
                if (n == "Both")
                    continue;
                if (n.IndexOf("InputSystem", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    selected = n;
                    break;
                }
            }

            if (string.IsNullOrEmpty(selected))
                selected = "InputManager";

            var value = Enum.Parse(enumType, selected);
            p.SetValue(null, value);
        }
        catch
        {
        }
    }

    private static void ConfigureXrPluginManagement()
    {
        var buildTargetGroup = BuildTargetGroup.Android;
        XRGeneralSettings generalSettings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(buildTargetGroup);
        if (generalSettings == null)
        {
            var createMethod = typeof(XRGeneralSettingsPerBuildTarget).GetMethod("CreateDefaultSettings", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (createMethod != null)
                createMethod.Invoke(null, new object[] { buildTargetGroup });
            generalSettings = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(buildTargetGroup);
        }

        if (generalSettings == null)
            return;

        XRManagerSettings managerSettings = generalSettings.AssignedSettings;
        if (managerSettings == null)
        {
            managerSettings = ScriptableObject.CreateInstance<XRManagerSettings>();
            generalSettings.AssignedSettings = managerSettings;
            AssetDatabase.AddObjectToAsset(managerSettings, AssetDatabase.GetAssetPath(generalSettings));
            AssetDatabase.SaveAssets();
        }

        if (managerSettings == null)
            return;

        if (!HasLoader<ARCoreLoader>(managerSettings))
        {
            XRPackageMetadataStore.AssignLoader(managerSettings, typeof(ARCoreLoader).FullName, buildTargetGroup);
            EditorUtility.SetDirty(managerSettings);
            AssetDatabase.SaveAssets();
        }
    }

    private static bool HasLoader<T>(XRManagerSettings managerSettings) where T : XRLoader
    {
        if (managerSettings == null || managerSettings.activeLoaders == null)
            return false;

        for (int i = 0; i < managerSettings.activeLoaders.Count; i++)
        {
            if (managerSettings.activeLoaders[i] is T)
                return true;
        }
        return false;
    }

    private static void EnsureFolder(string parent, string name)
    {
        string path = Path.Combine(parent, name).Replace('\\', '/');
        if (AssetDatabase.IsValidFolder(path))
            return;

        AssetDatabase.CreateFolder(parent, name);
    }

    private static void TrySyncSolution()
    {
        try
        {
            var syncVsType = System.Type.GetType("UnityEditor.SyncVS, UnityEditor");
            var syncMethod = syncVsType?.GetMethod("SyncSolution", BindingFlags.Public | BindingFlags.Static);
            if (syncMethod != null)
            {
                syncMethod.Invoke(null, null);
                return;
            }

            var codeEditorType = System.Type.GetType("Unity.CodeEditor.CodeEditor, Unity.CodeEditor");
            var currentProp = codeEditorType?.GetProperty("CurrentEditor", BindingFlags.Public | BindingFlags.Static);
            var editor = currentProp?.GetValue(null);
            var syncAllMethod = editor?.GetType().GetMethod("SyncAll", BindingFlags.Public | BindingFlags.Instance);
            syncAllMethod?.Invoke(editor, null);
        }
        catch
        {
        }
    }
}
