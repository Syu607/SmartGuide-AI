using System;
using System.Collections.Generic;
using UnityEngine;

public sealed class AudioGuidanceManager : MonoBehaviour
{
    private struct PendingSpeech
    {
        public string text;
        public float minIntervalSeconds;
        public bool interrupt;
    }

    private SettingsManager _settings;
    private AudioSource _fallbackSource;
    private AudioClip _fallbackClip;
    private float _nextSpeakTime;
    private int _lastInitStatus = -999;
    private int _lastSpeakResult = -999;
    private string _lastError;
    private string _languageCode = "en-US";
    private readonly Queue<PendingSpeech> _pendingQueue = new Queue<PendingSpeech>(8);
    private readonly Queue<Action> _mainThreadQueue = new Queue<Action>(8);
    private readonly Dictionary<string, float> _utteranceLastSpoken = new Dictionary<string, float>(16);
    private float _nextInitRetryTime;
    private int _utteranceCounter;

#if UNITY_ANDROID && !UNITY_EDITOR
    public bool IsReady => _ttsReady && _tts != null;
#else
    public bool IsReady => true;
#endif

    public int LastInitStatus => _lastInitStatus;
    public string LastError => _lastError ?? string.Empty;
    public int LastSpeakResult => _lastSpeakResult;
    public int PendingMessageCount => _pendingQueue.Count;

    public string GetStatusLabel()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_tts == null)
            return "initializing…";
        if (!_ttsReady)
        {
            if (_lastInitStatus == -999)
                return "initializing…";
            return $"unavailable (code {_lastInitStatus})";
        }
        if (!string.IsNullOrEmpty(_lastError))
            return _lastError;
        if (_pendingQueue.Count > 0)
            return $"ready ({_pendingQueue.Count} queued)";
        return "ready";
#else
        return "editor beep mode";
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private AndroidJavaObject _tts;
    private bool _ttsReady;
    private string _lastSpoken;

    private sealed class TtsInitListener : AndroidJavaProxy
    {
        private readonly AudioGuidanceManager _owner;
        public TtsInitListener(AudioGuidanceManager owner) : base("android.speech.tts.TextToSpeech$OnInitListener") => _owner = owner;
        public void onInit(int status) => _owner.OnTtsInit(status);
    }

    private const int QueueAdd = 0;
    private const int QueueFlush = 1;
#endif

    private void Awake()
    {
        _settings = UnityEngine.Object.FindAnyObjectByType<SettingsManager>();
        _fallbackSource = gameObject.AddComponent<AudioSource>();
        _fallbackSource.playOnAwake = false;
        _fallbackSource.loop = false;
        _fallbackSource.spatialBlend = 0f;
        _fallbackSource.volume = 1f;
        _fallbackClip = CreateBeepClip();
        InitializeTtsIfNeeded();
    }

    private void Update()
    {
        while (_mainThreadQueue.Count > 0)
            _mainThreadQueue.Dequeue()?.Invoke();

#if UNITY_ANDROID && !UNITY_EDITOR
        if (Time.unscaledTime >= _nextInitRetryTime && !_ttsReady && _pendingQueue.Count > 0)
            RetryTtsInit();

        if (_ttsReady && _tts != null && _pendingQueue.Count > 0 && Time.unscaledTime >= _nextSpeakTime)
            FlushPendingQueue();
#endif
    }

    private void OnDestroy()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try { _tts?.Call("shutdown"); } catch { }
        _tts = null;
        _ttsReady = false;
#endif
    }

    public void Speak(string text, float minIntervalSeconds = 1.25f)
    {
        SpeakInternal(text, minIntervalSeconds, false);
    }

    public void SpeakInterrupt(string text, float minIntervalSeconds = 0.8f)
    {
        SpeakInternal(text, minIntervalSeconds, true);
    }

    public void StopSpeaking()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        try { _tts?.Call("stop"); } catch { }
#endif
        _pendingQueue.Clear();
        _nextSpeakTime = Time.unscaledTime;
    }

    public void ClearPending() => _pendingQueue.Clear();

    private void SpeakInternal(string text, float minIntervalSeconds, bool interrupt)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (_settings != null && !_settings.AudioEnabled)
            return;

        float dedupWindow = interrupt ? 0f : Mathf.Max(0.8f, minIntervalSeconds);
        if (!interrupt && IsRecentlySpoken(text, dedupWindow))
            return;

#if UNITY_ANDROID && !UNITY_EDITOR
        InitializeTtsIfNeeded();
        if (!_ttsReady || _tts == null)
        {
            if (interrupt)
                _pendingQueue.Clear();
            _pendingQueue.Enqueue(new PendingSpeech { text = text, minIntervalSeconds = minIntervalSeconds, interrupt = interrupt });
            ScheduleInitRetry();
            return;
        }

        if (!interrupt && Time.unscaledTime < _nextSpeakTime)
        {
            _pendingQueue.Enqueue(new PendingSpeech { text = text, minIntervalSeconds = minIntervalSeconds, interrupt = false });
            return;
        }

        SpeakOnDevice(text, minIntervalSeconds, interrupt);
#else
        PlayFallbackBeep(minIntervalSeconds);
        Debug.Log($"[AudioGuidance] {text}");
#endif
    }

    private bool IsRecentlySpoken(string text, float windowSeconds)
    {
        if (windowSeconds <= 0f || string.IsNullOrWhiteSpace(text))
            return false;

        if (_utteranceLastSpoken.TryGetValue(text, out float lastTime) &&
            Time.unscaledTime - lastTime < windowSeconds)
            return true;

        return false;
    }

    private void MarkSpoken(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        _utteranceLastSpoken[text] = Time.unscaledTime;
    }

    public void EnsureInitialized()
    {
        InitializeTtsIfNeeded();
    }

    public void SetLanguage(string languageCode)
    {
        _languageCode = string.IsNullOrWhiteSpace(languageCode) ? "en-US" : languageCode;
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_ttsReady && _tts != null)
            ApplyTtsLanguage(_languageCode);
#endif
    }

    private void InitializeTtsIfNeeded()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_tts != null)
            return;

        try
        {
            using (var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer"))
            {
                var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                _tts = new AndroidJavaObject("android.speech.tts.TextToSpeech", activity, new TtsInitListener(this));
                _lastError = string.Empty;
            }
        }
        catch (System.Exception e)
        {
            _tts = null;
            _ttsReady = false;
            _lastError = e.Message;
        }
#endif
    }

    private void ScheduleInitRetry()
    {
        _nextInitRetryTime = Time.unscaledTime + 1.5f;
    }

    private void RetryTtsInit()
    {
#if UNITY_ANDROID && !UNITY_EDITOR
        if (_tts != null)
            return;

        _nextInitRetryTime = Time.unscaledTime + 2f;
        InitializeTtsIfNeeded();
#endif
    }

#if UNITY_ANDROID && !UNITY_EDITOR
    private void OnTtsInit(int status)
    {
        EnqueueMain(() => OnTtsInitOnMainThread(status));
    }

    private void OnTtsInitOnMainThread(int status)
    {
        _lastInitStatus = status;
        _ttsReady = status == 0;
        if (!_ttsReady || _tts == null)
        {
            _lastError = $"TTS init failed (code {status})";
            ScheduleInitRetry();
            return;
        }

        try
        {
            ApplyTtsLanguage(_languageCode);
            _tts.Call<int>("setSpeechRate", 1.05f);
            _tts.Call<int>("setPitch", 1.0f);

            using (var builder = new AndroidJavaObject("android.media.AudioAttributes$Builder"))
            {
                builder.Call<AndroidJavaObject>("setContentType", 1);
                builder.Call<AndroidJavaObject>("setUsage", 12);
                var attrs = builder.Call<AndroidJavaObject>("build");
                _tts.Call("setAudioAttributes", attrs);
            }

            _lastError = string.Empty;
            FlushPendingQueue();
        }
        catch (Exception e)
        {
            _lastError = e.Message;
        }
    }

    private void EnqueueMain(Action action)
    {
        if (action == null)
            return;

        lock (_mainThreadQueue)
            _mainThreadQueue.Enqueue(action);
    }

    private void FlushPendingQueue()
    {
        if (_pendingQueue.Count == 0 || Time.unscaledTime < _nextSpeakTime)
            return;

        var pending = _pendingQueue.Dequeue();
        if (!pending.interrupt && IsRecentlySpoken(pending.text, Mathf.Max(0.8f, pending.minIntervalSeconds)))
            return;

        SpeakOnDevice(pending.text, pending.minIntervalSeconds, pending.interrupt);
    }

    private void SpeakOnDevice(string text, float minIntervalSeconds, bool interrupt)
    {
        _lastSpoken = text;
        MarkSpoken(text);
        _nextSpeakTime = Time.unscaledTime + Mathf.Max(0.25f, minIntervalSeconds);

        try
        {
            if (interrupt)
            {
                try { _tts.Call("stop"); } catch { }
            }

            int queueMode = interrupt ? QueueFlush : QueueAdd;
            string utteranceId = "ua_" + (++_utteranceCounter);
            _lastSpeakResult = TrySpeak(text, queueMode, utteranceId);
            if (_lastSpeakResult < 0)
                throw new InvalidOperationException($"TTS speak returned {_lastSpeakResult}");

            _lastError = string.Empty;
        }
        catch (Exception e)
        {
            _lastError = e.Message;
            _lastSpeakResult = -1;
            PlayFallbackBeep(minIntervalSeconds);
        }
    }

    private int TrySpeak(string text, int queueMode, string utteranceId)
    {
        try
        {
            return _tts.Call<int>("speak", text, queueMode, null, utteranceId);
        }
        catch (Exception)
        {
            return _tts.Call<int>("speak", text, queueMode);
        }
    }

    private void ApplyTtsLanguage(string languageCode)
    {
        if (_tts == null)
            return;

        try
        {
            using (var localeClass = new AndroidJavaClass("java.util.Locale"))
            {
                string[] parts = (languageCode ?? "en-US").Split('-');
                AndroidJavaObject locale = parts.Length >= 2
                    ? new AndroidJavaObject("java.util.Locale", parts[0], parts[1])
                    : localeClass.GetStatic<AndroidJavaObject>("US");
                _tts.Call<int>("setLanguage", locale);
            }
        }
        catch (System.Exception e)
        {
            _lastError = e.Message;
        }
    }
#endif

    private void PlayFallbackBeep(float minIntervalSeconds)
    {
        if (Time.unscaledTime < _nextSpeakTime)
            return;

        _nextSpeakTime = Time.unscaledTime + Mathf.Max(0.25f, minIntervalSeconds);
        if (_fallbackSource != null && _fallbackClip != null)
            _fallbackSource.PlayOneShot(_fallbackClip, 1f);
    }

    private static AudioClip CreateBeepClip()
    {
        const int sampleRate = 44100;
        const float duration = 0.16f;
        int samples = Mathf.CeilToInt(sampleRate * duration);
        var clip = AudioClip.Create("ua_beep", samples, 1, sampleRate, false);
        var data = new float[samples];
        float f = 880f;
        for (int i = 0; i < samples; i++)
        {
            float t = i / (float)sampleRate;
            float env = Mathf.Clamp01(1f - (t / duration));
            data[i] = Mathf.Sin(2f * Mathf.PI * f * t) * 0.18f * env;
        }
        clip.SetData(data, 0);
        return clip;
    }
}
