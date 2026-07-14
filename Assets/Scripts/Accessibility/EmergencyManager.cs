using System;
using UnityEngine;

/// <summary>
/// Emergency SOS stub (volume long-press) and fall detection stub (camera pitch drop).
/// Location sharing hooks via SettingsManager emergency contact.
/// </summary>
public sealed class EmergencyManager : MonoBehaviour
{
    public event Action EmergencyTriggered;

    public bool FallDetected { get; private set; }
    public float LastFallTime { get; private set; }

    private SettingsManager _settings;
    private AudioGuidanceManager _audio;
    private ARManager _ar;
    private GpsLocationProvider _gps;

    private float _volumeUpHeld;
    private float _volumeDownHeld;
    private const float LongPressSeconds = 2.5f;

#if UNITY_ANDROID && !UNITY_EDITOR
    private bool _volumeUpPressed;
    private bool _volumeDownPressed;
    private VolumeKeyListenerProxy _volumeKeyListener;
#endif
    private float _lastPitch;
    private float _pitchDropVelocity;
    private bool _sosTriggered;

    public void Wire(SettingsManager settings, AudioGuidanceManager audio, ARManager ar, GpsLocationProvider gps)
    {
        _settings = settings;
        _audio = audio;
        _ar = ar;
        _gps = gps;
    }

    private void Update()
    {
        PollVolumeLongPress();
        PollFallStub();
    }

    private void PollVolumeLongPress()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        EnsureAndroidVolumeKeyListener();
        AccumulateVolumeHold(_volumeUpPressed, ref _volumeUpHeld);
        AccumulateVolumeHold(_volumeDownPressed, ref _volumeDownHeld);
#else
        // Editor / non-Android: F9 and F10 simulate volume long-press for SOS testing.
        AccumulateVolumeHold(Input.GetKey(KeyCode.F9), ref _volumeUpHeld);
        AccumulateVolumeHold(Input.GetKey(KeyCode.F10), ref _volumeDownHeld);
#endif

        if ((_volumeUpHeld >= LongPressSeconds || _volumeDownHeld >= LongPressSeconds) && !_sosTriggered)
            TriggerSos("Volume long-press");
    }

    private static void AccumulateVolumeHold(bool held, ref float timer)
    {
        if (held)
            timer += Time.unscaledDeltaTime;
        else
            timer = 0f;
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private void EnsureAndroidVolumeKeyListener()
    {
        if (_volumeKeyListener != null)
            return;

        try
        {
            using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            var window = activity.Call<AndroidJavaObject>("getWindow");
            var decorView = window.Call<AndroidJavaObject>("getDecorView");
            _volumeKeyListener = new VolumeKeyListenerProxy(this);
            decorView.Call("setOnKeyListener", _volumeKeyListener);
            decorView.Call("setFocusableInTouchMode", true);
            decorView.Call("requestFocus");
        }
        catch (Exception e)
        {
            Debug.LogWarning($"[Emergency] Volume key listener unavailable: {e.Message}");
        }
    }

    private void SetAndroidVolumePressed(int keyCode, bool pressed)
    {
        const int volumeUp = 24;
        const int volumeDown = 25;

        if (keyCode == volumeUp)
            _volumeUpPressed = pressed;
        else if (keyCode == volumeDown)
            _volumeDownPressed = pressed;
    }

    private sealed class VolumeKeyListenerProxy : AndroidJavaProxy
    {
        private readonly EmergencyManager _owner;

        public VolumeKeyListenerProxy(EmergencyManager owner)
            : base("android.view.View$OnKeyListener") => _owner = owner;

        public bool onKey(AndroidJavaObject view, int keyCode, AndroidJavaObject keyEvent)
        {
            const int actionDown = 0;
            const int actionUp = 1;
            int action = keyEvent.Call<int>("getAction");

            if (action == actionDown)
                _owner.SetAndroidVolumePressed(keyCode, true);
            else if (action == actionUp)
                _owner.SetAndroidVolumePressed(keyCode, false);

            return false;
        }
    }
#endif

    private void PollFallStub()
    {
        if (_ar == null || _ar.ArCamera == null)
            return;

        float pitch = _ar.ArCamera.transform.eulerAngles.x;
        if (pitch > 180f) pitch -= 360f;

        float delta = pitch - _lastPitch;
        _pitchDropVelocity = Mathf.Lerp(_pitchDropVelocity, delta / Mathf.Max(0.001f, Time.unscaledDeltaTime), 0.3f);
        _lastPitch = pitch;

        // Sudden downward pitch > 60 deg/s suggests phone drop.
        if (_pitchDropVelocity < -60f && !FallDetected)
        {
            FallDetected = true;
            LastFallTime = Time.unscaledTime;
            _audio?.Speak("Possible fall detected. Emergency alert stub.", 3f);
            _settings?.ShareLocationStub(_gps?.SmoothedLocation, "fall_detected");
        }
        else if (FallDetected && Time.unscaledTime - LastFallTime > 10f)
        {
            FallDetected = false;
        }
    }

    public void TriggerSos(string reason)
    {
        if (_sosTriggered && Time.unscaledTime - LastFallTime < 30f)
            return;

        _sosTriggered = true;
        LastFallTime = Time.unscaledTime;
        EmergencyTriggered?.Invoke();

        string contact = _settings != null ? _settings.EmergencyContact : string.Empty;
        string msg = string.IsNullOrEmpty(contact)
            ? "Emergency SOS activated. Configure emergency contact in settings."
            : $"Emergency SOS activated. Notifying {contact}.";

        _audio?.Speak(msg, 4f);
        _settings?.ShareLocationStub(_gps?.SmoothedLocation, reason ?? "sos");
        Debug.Log($"[Emergency] SOS: {reason}, contact={contact}");
    }

    public void ResetSos() => _sosTriggered = false;
}
