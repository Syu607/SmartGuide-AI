package com.DefaultCompany.UncertaintyAwareARNavigation;

import android.app.Activity;
import android.content.Intent;
import android.speech.RecognizerIntent;
import android.speech.SpeechRecognizer;
import com.unity3d.player.UnityPlayer;
import java.util.ArrayList;

/** Intent-based speech fallback when SpeechRecognizer.createSpeechRecognizer fails. */
public class SpeechIntentBridge {
    public static final int REQUEST_CODE = 7731;
    private static String callbackGameObject = "AppManager";
    private static String callbackMethod = "OnSpeechIntentResult";

    public static void setCallback(String gameObject, String method) {
        if (gameObject != null && gameObject.length() > 0)
            callbackGameObject = gameObject;
        if (method != null && method.length() > 0)
            callbackMethod = method;
    }

    public static boolean launchIntent(String languageCode, String prompt) {
        Activity activity = UnityPlayer.currentActivity;
        if (activity == null)
            return false;

        if (!SpeechRecognizer.isRecognitionAvailable(activity))
            return false;

        Intent intent = new Intent(RecognizerIntent.ACTION_RECOGNIZE_SPEECH);
        intent.putExtra(RecognizerIntent.EXTRA_LANGUAGE_MODEL, RecognizerIntent.LANGUAGE_MODEL_FREE_FORM);
        intent.putExtra(RecognizerIntent.EXTRA_LANGUAGE, languageCode != null ? languageCode : "en-IN");
        intent.putExtra(RecognizerIntent.EXTRA_PROMPT, prompt != null ? prompt : "Say your destination");
        intent.putExtra(RecognizerIntent.EXTRA_MAX_RESULTS, 3);

        try {
            activity.startActivityForResult(intent, REQUEST_CODE);
            return true;
        } catch (Exception e) {
            return false;
        }
    }

    public static boolean handleActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode != REQUEST_CODE)
            return false;

        if (resultCode != Activity.RESULT_OK || data == null) {
            UnityPlayer.UnitySendMessage(callbackGameObject, callbackMethod, "ERROR:No speech detected");
            return true;
        }

        ArrayList<String> matches = data.getStringArrayListExtra(RecognizerIntent.EXTRA_RESULTS);
        if (matches != null && matches.size() > 0) {
            UnityPlayer.UnitySendMessage(callbackGameObject, callbackMethod, matches.get(0));
        } else {
            UnityPlayer.UnitySendMessage(callbackGameObject, callbackMethod, "ERROR:No speech detected");
        }
        return true;
    }
}
