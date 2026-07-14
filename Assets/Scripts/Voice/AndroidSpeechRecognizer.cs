#if UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Android SpeechRecognizer bridge. Requires RECORD_AUDIO permission.
/// Falls back to RecognizerIntent UI when createSpeechRecognizer fails (common on Android 11+).
/// </summary>
public sealed class AndroidSpeechRecognizer : MonoBehaviour
{
    public event Action<string> PhraseRecognized;
    public event Action<string> RecognitionError;
    public event Action<bool> ListeningStateChanged;

    public bool IsListening => _listening;
    public string LastError { get; private set; } = string.Empty;
    public bool IsRecognitionAvailable { get; private set; }
    public bool UsesIntentFallback => _allowIntentUi;
    /// <summary>Locale code last passed to StartListening (e.g. en-IN / kn-IN).</summary>
    public string LastRequestedLanguageCode { get; private set; } = "en-IN";

    private AndroidJavaObject _recognizer;
    private AndroidJavaObject _context;
    private RecognitionListenerProxy _listener;
    private bool _listening;
    private bool _allowIntentUi;
    private float _nextListenTime;
    private float _nextRecognizerResetTime;
    private bool _unavailableNotified;
    private bool _bridgeConfigured;
    private readonly Queue<Action> _mainThreadQueue = new Queue<Action>(8);

    private static readonly string[] GoogleRecognizerServices =
    {
        "com.google.android.voicesearch.serviceapi.GoogleRecognitionService",
        "com.google.android.apps.googlesearch.audioapi.service.AudioApiService"
    };

    private void Start()
    {
        EnqueueMain(RefreshAvailability);
    }

    private void Update()
    {
        while (_mainThreadQueue.Count > 0)
            _mainThreadQueue.Dequeue()?.Invoke();
    }

    public static bool HasMicrophonePermission()
    {
        return UnityEngine.Android.Permission.HasUserAuthorizedPermission(UnityEngine.Android.Permission.Microphone);
    }

    public static void RequestMicrophonePermission()
    {
        if (!HasMicrophonePermission())
            UnityEngine.Android.Permission.RequestUserPermission(UnityEngine.Android.Permission.Microphone);
    }

    public void RefreshAvailability()
    {
        IsRecognitionAvailable = CheckRecognitionAvailable();
    }

    /// <summary>Called from SpeechIntentBridge via UnitySendMessage.</summary>
    public void OnSpeechIntentResult(string payload)
    {
        EnqueueMain(() =>
        {
            SetListening(false);
            _nextListenTime = Time.unscaledTime + 0.75f;

            if (string.IsNullOrWhiteSpace(payload))
            {
                RaiseError("No speech detected");
                return;
            }

            if (payload.StartsWith("ERROR:", StringComparison.Ordinal))
            {
                RaiseError(payload.Substring(6));
                return;
            }

            LastError = string.Empty;
            PhraseRecognized?.Invoke(payload.Trim());
        });
    }

    private static bool CheckRecognitionAvailable()
    {
        try
        {
            using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
            var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
            using var speechClass = new AndroidJavaClass("android.speech.SpeechRecognizer");

            if (activity != null && speechClass.CallStatic<bool>("isRecognitionAvailable", activity))
                return true;

            var appContext = activity?.Call<AndroidJavaObject>("getApplicationContext");
            if (appContext != null && speechClass.CallStatic<bool>("isRecognitionAvailable", appContext))
                return true;

            using var riClass = new AndroidJavaClass("android.speech.RecognizerIntent");
            using var intent = new AndroidJavaObject("android.content.Intent",
                riClass.GetStatic<string>("ACTION_RECOGNIZE_SPEECH"));
            var pm = activity?.Call<AndroidJavaObject>("getPackageManager");
            var resolve = pm?.Call<AndroidJavaObject>("resolveActivity", intent, 0);
            return resolve != null;
        }
        catch { }

        return false;
    }

    public void StartListening(string languageCode = "en-IN", bool allowIntentUi = false)
    {
        if (_listening || Time.unscaledTime < _nextListenTime)
            return;

        if (!HasMicrophonePermission())
        {
            RequestMicrophonePermission();
            RaiseError("Microphone permission required");
            return;
        }

        _allowIntentUi = allowIntentUi;
        LastRequestedLanguageCode = string.IsNullOrWhiteSpace(languageCode) ? "en-IN" : languageCode.Trim();
        EnqueueMain(() => StartListeningOnMainThread(LastRequestedLanguageCode));
    }

    public void StopListening()
    {
        EnqueueMain(() =>
        {
            try { _recognizer?.Call("stopListening"); } catch { }
            SetListening(false);
        });
    }

    private void StartListeningOnMainThread(string languageCode)
    {
        try
        {
            EnsureIntentBridge();
            RefreshAvailability();
            if (!IsRecognitionAvailable)
            {
                if (!_unavailableNotified)
                {
                    _unavailableNotified = true;
                    RaiseError("Install Google app or enable speech services. You can type your destination instead.");
                }
                return;
            }

            if (_allowIntentUi && !EnsureRecognizer())
            {
                if (TryStartIntentFallback(languageCode))
                    return;

                RaiseError("Speech recognizer unavailable on this device");
                return;
            }

            if (!EnsureRecognizer())
            {
                RaiseError("Speech recognizer unavailable — tap mic to retry");
                return;
            }

            using var riClass = new AndroidJavaClass("android.speech.RecognizerIntent");
            using var intent = new AndroidJavaObject("android.content.Intent",
                riClass.GetStatic<string>("ACTION_RECOGNIZE_SPEECH"));
            intent.Call<AndroidJavaObject>("putExtra",
                riClass.GetStatic<string>("EXTRA_LANGUAGE_MODEL"),
                riClass.GetStatic<string>("LANGUAGE_MODEL_FREE_FORM"));
            intent.Call<AndroidJavaObject>("putExtra", riClass.GetStatic<string>("EXTRA_LANGUAGE"), languageCode);
            intent.Call<AndroidJavaObject>("putExtra", riClass.GetStatic<string>("EXTRA_PARTIAL_RESULTS"), false);
            intent.Call<AndroidJavaObject>("putExtra", riClass.GetStatic<string>("EXTRA_MAX_RESULTS"), 3);
            intent.Call<AndroidJavaObject>("putExtra", riClass.GetStatic<string>("EXTRA_PROMPT"), "Say your destination");

            if (GetSdkInt() >= 31)
            {
                try
                {
                    using var pm = _context.Call<AndroidJavaObject>("getPackageManager");
                    using var services = pm.Call<AndroidJavaObject>("queryIntentServices", intent, 0x00020000); // MATCH_ALL
                    if (services != null && services.Call<int>("size") > 0)
                    {
                        var first = services.Call<AndroidJavaObject>("get", 0);
                        var si = first.Call<AndroidJavaObject>("serviceInfo");
                        var pkg = si.Get<string>("packageName");
                        var cls = si.Get<string>("name");
                        using var component = new AndroidJavaObject("android.content.ComponentName", pkg, cls);
                        intent.Call<AndroidJavaObject>("putExtra", "android.speech.extra.RECOGNITION_SERVICE", component);
                    }
                }
                catch { }
            }

            _recognizer.Call("startListening", intent);
            SetListening(true);
            LastError = string.Empty;
        }
        catch (Exception e)
        {
            ScheduleRecognizerReset();
            if (_allowIntentUi && TryStartIntentFallback(languageCode))
                return;

            RaiseError(SanitizeJavaError(e.Message));
        }
    }

    private bool TryStartIntentFallback(string languageCode)
    {
        try
        {
            EnsureIntentBridge();
            using var bridge = new AndroidJavaClass("com.DefaultCompany.UncertaintyAwareARNavigation.SpeechIntentBridge");
            bool launched = bridge.CallStatic<bool>("launchIntent", languageCode, "Say your destination");
            if (!launched)
                return false;

            SetListening(true);
            LastError = string.Empty;
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void EnsureIntentBridge()
    {
        if (_bridgeConfigured)
            return;

        try
        {
            using var bridge = new AndroidJavaClass("com.DefaultCompany.UncertaintyAwareARNavigation.SpeechIntentBridge");
            bridge.CallStatic("setCallback", gameObject.name, "OnSpeechIntentResult");
            _bridgeConfigured = true;
        }
        catch { }
    }

    private bool EnsureRecognizer()
    {
        if (_recognizer != null)
            return true;

        if (Time.unscaledTime < _nextRecognizerResetTime)
            return false;

        using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
        var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
        if (activity == null)
            return false;

        _context = activity.Call<AndroidJavaObject>("getApplicationContext") ?? activity;
        using var speechClass = new AndroidJavaClass("android.speech.SpeechRecognizer");

        if (!speechClass.CallStatic<bool>("isRecognitionAvailable", _context))
            return false;

        _listener = new RecognitionListenerProxy(this);
        _recognizer = speechClass.CallStatic<AndroidJavaObject>("createSpeechRecognizer", _context);

        if (_recognizer == null)
            _recognizer = speechClass.CallStatic<AndroidJavaObject>("createSpeechRecognizer", activity);

        if (_recognizer == null)
            _recognizer = TryCreateWithGoogleService(speechClass, _context);

        if (_recognizer == null)
            _recognizer = TryCreateWithGoogleService(speechClass, activity);

        if (_recognizer == null)
            _recognizer = TryCreateFromIntentServices(speechClass, _context, activity);

        if (_recognizer == null)
            return false;

        _recognizer.Call("setRecognitionListener", _listener);
        return true;
    }

    private static AndroidJavaObject TryCreateWithGoogleService(AndroidJavaClass speechClass, AndroidJavaObject context)
    {
        const string googlePkg = "com.google.android.googlequicksearchbox";
        for (int i = 0; i < GoogleRecognizerServices.Length; i++)
        {
            try
            {
                using var component = new AndroidJavaObject("android.content.ComponentName", googlePkg, GoogleRecognizerServices[i]);
                var recognizer = speechClass.CallStatic<AndroidJavaObject>("createSpeechRecognizer", context, component);
                if (recognizer != null)
                    return recognizer;
            }
            catch { }
        }

        return null;
    }

    private static AndroidJavaObject TryCreateFromIntentServices(AndroidJavaClass speechClass, AndroidJavaObject context, AndroidJavaObject activity)
    {
        try
        {
            using var riClass = new AndroidJavaClass("android.speech.RecognizerIntent");
            using var intent = new AndroidJavaObject("android.content.Intent",
                riClass.GetStatic<string>("ACTION_RECOGNIZE_SPEECH"));
            using var pm = context.Call<AndroidJavaObject>("getPackageManager");
            using var services = pm.Call<AndroidJavaObject>("queryIntentServices", intent, 0x00020000);
            if (services == null)
                return null;

            int count = services.Call<int>("size");
            for (int i = 0; i < count; i++)
            {
                try
                {
                    var resolve = services.Call<AndroidJavaObject>("get", i);
                    var si = resolve.Call<AndroidJavaObject>("serviceInfo");
                    var pkg = si.Get<string>("packageName");
                    var cls = si.Get<string>("name");
                    using var component = new AndroidJavaObject("android.content.ComponentName", pkg, cls);
                    var recognizer = speechClass.CallStatic<AndroidJavaObject>("createSpeechRecognizer", context, component);
                    if (recognizer != null)
                        return recognizer;

                    recognizer = speechClass.CallStatic<AndroidJavaObject>("createSpeechRecognizer", activity, component);
                    if (recognizer != null)
                        return recognizer;
                }
                catch { }
            }
        }
        catch { }

        return null;
    }

    private void ScheduleRecognizerReset()
    {
        _nextRecognizerResetTime = Time.unscaledTime + 2.5f;
        ResetRecognizer();
    }

    private void ResetRecognizer()
    {
        try { _recognizer?.Call("destroy"); } catch { }
        _recognizer = null;
        _listener = null;
        SetListening(false);
    }

    private void OnDestroy() => ResetRecognizer();

    private void EnqueueMain(Action action)
    {
        if (action == null)
            return;

        lock (_mainThreadQueue)
            _mainThreadQueue.Enqueue(action);
    }

    private void SetListening(bool listening)
    {
        if (_listening == listening)
            return;

        _listening = listening;
        ListeningStateChanged?.Invoke(listening);
    }

    internal void OnResults(string text)
    {
        EnqueueMain(() =>
        {
            SetListening(false);
            _nextListenTime = Time.unscaledTime + 0.5f;
            LastError = string.Empty;
            if (!string.IsNullOrWhiteSpace(text))
                PhraseRecognized?.Invoke(text);
            else
                RaiseError("No speech detected");
        });
    }

    internal void OnError(string error, int errorCode = -1)
    {
        EnqueueMain(() =>
        {
            SetListening(false);
            _nextListenTime = Time.unscaledTime + 1.0f;

            if (errorCode == 9)
            {
                RequestMicrophonePermission();
                RaiseError("Insufficient permissions — allow microphone");
                return;
            }

            if (errorCode == 5 || errorCode == 7 || errorCode == 8)
                ScheduleRecognizerReset();

            RaiseError(error);
        });
    }

    private void RaiseError(string error)
    {
        LastError = SanitizeJavaError(error);
        RecognitionError?.Invoke(LastError);
    }

    private static string SanitizeJavaError(string error)
    {
        if (string.IsNullOrWhiteSpace(error))
            return string.Empty;

        if (error.IndexOf("NoSuchMethodError", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("java.lang.", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Speech recognizer unavailable — install Google app or type destination";

        return error;
    }

    private static int GetSdkInt()
    {
        try
        {
            using var version = new AndroidJavaClass("android.os.Build$VERSION");
            return version.GetStatic<int>("SDK_INT");
        }
        catch
        {
            return 0;
        }
    }

    private static string MapErrorCode(int error) => error switch
    {
        1 => "Network error — check internet connection",
        2 => "Audio error — microphone may be in use",
        3 => "Speech server busy — try again",
        4 => "No speech heard — try again",
        5 => "Speech client error — retrying",
        6 => "No speech match — try again",
        7 => "No recognizer match — retrying",
        8 => "Recognizer busy — retrying",
        9 => "Insufficient permissions — allow microphone",
        _ => $"Speech error {error}"
    };

    private sealed class RecognitionListenerProxy : AndroidJavaProxy
    {
        private readonly AndroidSpeechRecognizer _owner;

        public RecognitionListenerProxy(AndroidSpeechRecognizer owner)
            : base("android.speech.RecognitionListener") => _owner = owner;

        public void onResults(AndroidJavaObject results)
        {
            try
            {
                var matches = results.Call<AndroidJavaObject>("getStringArrayList", "results_recognition");
                if (matches != null)
                {
                    int size = matches.Call<int>("size");
                    if (size > 0)
                    {
                        string text = matches.Call<string>("get", 0);
                        _owner.OnResults(text);
                        return;
                    }
                }
            }
            catch { }
            _owner.OnError("No results");
        }

        public void onError(int error) => _owner.OnError(MapErrorCode(error), error);
        public void onReadyForSpeech(AndroidJavaObject @params) { }
        public void onBeginningOfSpeech() { }
        public void onRmsChanged(float rmsdB) { }
        public void onBufferReceived(byte[] buffer) { }
        public void onEndOfSpeech() { }
        public void onPartialResults(AndroidJavaObject partialResults) { }
        public void onEvent(int eventType, AndroidJavaObject @params) { }
    }
}
#else
using System;
using UnityEngine;

public sealed class AndroidSpeechRecognizer : MonoBehaviour
{
    public event Action<string> PhraseRecognized;
    public event Action<string> RecognitionError;
    public event Action<bool> ListeningStateChanged;

    public bool IsListening { get; private set; }
    public string LastError { get; private set; } = string.Empty;
    public bool IsRecognitionAvailable => true;
    public bool UsesIntentFallback => false;
    public string LastRequestedLanguageCode { get; private set; } = "en-IN";

    public static bool HasMicrophonePermission() => true;

    public static void RequestMicrophonePermission() { }

    public void RefreshAvailability() { }

    public void OnSpeechIntentResult(string payload) { }

    public void StartListening(string languageCode = "en-IN", bool allowIntentUi = false)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            LastError = "Invalid language code";
            RecognitionError?.Invoke(LastError);
            return;
        }

        LastRequestedLanguageCode = languageCode.Trim();
        IsListening = true;
        ListeningStateChanged?.Invoke(true);
        LastError = string.Empty;
        Debug.Log($"[Voice] Simulated listen ({languageCode}, intentUi={allowIntentUi})");
    }

    public void StopListening()
    {
        IsListening = false;
        ListeningStateChanged?.Invoke(false);
    }

    public void SimulatePhrase(string phrase) => PhraseRecognized?.Invoke(phrase);

    public void SimulateError(string error)
    {
        LastError = error;
        RecognitionError?.Invoke(error);
    }
}
#endif
