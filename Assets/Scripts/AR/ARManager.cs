using UnityEngine;
using UnityEngine.XR.ARFoundation;
using Unity.XR.CoreUtils;
using System;
using System.Reflection;
using System.Collections;
using UnityEngine.XR.Management;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

public sealed class ARManager : MonoBehaviour
{
    public ARSession Session { get; private set; }
    public XROrigin Origin { get; private set; }
    public Camera ArCamera { get; private set; }
    public ARCameraManager CameraManager { get; private set; }
    public AROcclusionManager OcclusionManager { get; private set; }
    public ARRaycastManager RaycastManager { get; private set; }
    public ARPlaneManager PlaneManager { get; private set; }

    private Coroutine _xrRoutine;

    private void OnEnable()
    {
        EnsureArRig();
        if (_xrRoutine == null)
            _xrRoutine = StartCoroutine(EnsureXrRunning());
    }

    private void OnDisable()
    {
        if (_xrRoutine != null)
        {
            StopCoroutine(_xrRoutine);
            _xrRoutine = null;
        }

        var generalSettings = XRGeneralSettings.Instance;
        if (generalSettings != null && generalSettings.Manager != null)
            generalSettings.Manager.StopSubsystems();
    }

    private void EnsureArRig()
    {
        Session = UnityEngine.Object.FindAnyObjectByType<ARSession>();
        if (Session == null)
            Session = new GameObject("AR Session").AddComponent<ARSession>();

        Origin = UnityEngine.Object.FindAnyObjectByType<XROrigin>();
        if (Origin == null)
            Origin = new GameObject("XR Origin").AddComponent<XROrigin>();

        if (Origin.Camera == null)
        {
            var camGo = new GameObject("AR Camera");
            camGo.transform.SetParent(Origin.transform, false);
            ArCamera = camGo.AddComponent<Camera>();
            ArCamera.clearFlags = CameraClearFlags.SolidColor;
            ArCamera.backgroundColor = Color.black;
            ArCamera.nearClipPlane = 0.1f;
            ArCamera.farClipPlane = 20f;
            Origin.Camera = ArCamera;
        }
        else
        {
            ArCamera = Origin.Camera;
        }

        if (ArCamera != null)
        {
            ArCamera.enabled = true;
            ArCamera.clearFlags = CameraClearFlags.SolidColor;
            ArCamera.backgroundColor = Color.black;
            ArCamera.depth = 10f;

            var arBackground = ArCamera.GetComponent<ARCameraBackground>();
            if (arBackground != null)
                arBackground.enabled = true;

            try
            {
                if (!ArCamera.CompareTag("MainCamera"))
                    ArCamera.tag = "MainCamera";
            }
            catch
            {
            }

            DisableStrayCameras();
        }

        CameraManager = ArCamera.GetComponent<ARCameraManager>();
        if (CameraManager == null)
            CameraManager = ArCamera.gameObject.AddComponent<ARCameraManager>();

        if (ArCamera.GetComponent<ARCameraBackground>() == null)
            ArCamera.gameObject.AddComponent<ARCameraBackground>();

        OcclusionManager = Origin.GetComponent<AROcclusionManager>();
        if (OcclusionManager == null)
            OcclusionManager = Origin.gameObject.AddComponent<AROcclusionManager>();
        TrySetEnumProperty(OcclusionManager, "requestedEnvironmentDepthMode", "Fastest");
        TrySetEnumProperty(OcclusionManager, "requestedEnvironmentDepthConfidenceMode", "Fastest");

        RaycastManager = Origin.GetComponent<ARRaycastManager>();
        if (RaycastManager == null)
            RaycastManager = Origin.gameObject.AddComponent<ARRaycastManager>();

        PlaneManager = Origin.GetComponent<ARPlaneManager>();
        if (PlaneManager == null)
            PlaneManager = Origin.gameObject.AddComponent<ARPlaneManager>();

        // Keep plane tracking enabled for hybrid wall perception even without a visual prefab.
        PlaneManager.enabled = true;
    }

    private void DisableStrayCameras()
    {
        if (ArCamera == null)
            return;

        var cameras = UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsInactive.Include);
        for (int i = 0; i < cameras.Length; i++)
        {
            var c = cameras[i];
            if (c == null || c == ArCamera)
                continue;

            if (!c.enabled || !c.gameObject.activeInHierarchy)
                continue;

            bool isMain = false;
            try { isMain = c.CompareTag("MainCamera"); } catch { }

            bool isOnOriginRig = Origin != null &&
                (c.transform == Origin.transform || c.transform.IsChildOf(Origin.transform));
            if ((isOnOriginRig && c != ArCamera) || isMain)
            {
                c.enabled = false;
                continue;
            }

            if (c.depth >= ArCamera.depth)
                c.depth = ArCamera.depth - 1f;
        }
    }

    private IEnumerator EnsureXrRunning()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (!Permission.HasUserAuthorizedPermission(Permission.Camera))
        {
            Permission.RequestUserPermission(Permission.Camera);
            float permDeadline = Time.realtimeSinceStartup + 15f;
            while (Time.realtimeSinceStartup < permDeadline &&
                   !Permission.HasUserAuthorizedPermission(Permission.Camera))
                yield return null;
        }
#endif

        var generalSettings = XRGeneralSettings.Instance;
        if (generalSettings == null || generalSettings.Manager == null)
        {
            _xrRoutine = null;
            yield break;
        }

        if (CameraManager != null)
        {
            CameraManager.enabled = true;
            TrySetEnumProperty(CameraManager, "requestedFacingDirection", "World");
            TrySetEnumProperty(CameraManager, "requestedFocusMode", "Auto");
        }

        if (!generalSettings.Manager.isInitializationComplete)
            yield return generalSettings.Manager.InitializeLoader();

        if (generalSettings.Manager.activeLoader != null)
            generalSettings.Manager.StartSubsystems();

        if (Session != null)
            Session.enabled = true;

        yield return ARSession.CheckAvailability();
        if (ARSession.state == ARSessionState.NeedsInstall)
            yield return ARSession.Install();

        float trackDeadline = Time.unscaledTime + 12f;
        while (Time.unscaledTime < trackDeadline &&
               ARSession.state != ARSessionState.SessionTracking &&
               ARSession.state != ARSessionState.Unsupported)
            yield return null;

        if (ArCamera != null)
        {
            ArCamera.enabled = true;
            var arBackground = ArCamera.GetComponent<ARCameraBackground>();
            if (arBackground != null)
                arBackground.enabled = true;
            DisableStrayCameras();
        }

        _xrRoutine = null;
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
}
