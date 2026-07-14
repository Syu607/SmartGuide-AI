using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

/// <summary>
/// Rule-based intent recognition for English and Kannada navigation phrases.
/// Supports "Take me to Nagasandra" and place-name extraction.
/// </summary>
public static class VoiceIntentRecognizer
{
    private static readonly (VoiceIntentType type, string[] en, string[] kn)[] Rules =
    {
        (VoiceIntentType.NearestHospital, new[] { "hospital", "nearest hospital", "find hospital" }, new[] { "ಆಸ್ಪತ್ರೆ", "ಹಾಸ್ಪಿಟಲ್" }),
        (VoiceIntentType.NearestAtm, new[] { "atm", "cash machine", "nearest atm" }, new[] { "ಎಟಿಎಂ", "ಹಣ ಯಂತ್ರ" }),
        (VoiceIntentType.NearestPharmacy, new[] { "pharmacy", "medical store", "medicine" }, new[] { "ಔಷಧಾಲಯ", "ಮೆಡಿಕಲ್" }),
        (VoiceIntentType.NearestBusStop, new[] { "bus stop", "bus station" }, new[] { "ಬಸ್ ನಿಲ್ದಾಣ", "ಬಸ್ ಸ್ಟಾಪ್" }),
        (VoiceIntentType.NearestRailway, new[] { "railway", "train station", "metro" }, new[] { "ರೈಲು ನಿಲ್ದಾಣ", "ಸ್ಟೇಷನ್" }),
        (VoiceIntentType.GoHome, new[] { "home", "go home", "take me home" }, new[] { "ಮನೆ", "ಮನೆಗೆ", "ನನ್ನ ಮನೆ" }),
        (VoiceIntentType.GoLeft, new[] { "go left", "turn left", "left" }, new[] { "ಎಡಕ್ಕೆ", "ಎಡಕ್ಕೆ ಹೋಗಿ", "ಎಡ" }),
        (VoiceIntentType.GoRight, new[] { "go right", "turn right", "right" }, new[] { "ಬಲಕ್ಕೆ", "ಬಲಕ್ಕೆ ಹೋಗಿ", "ಬಲ" }),
        (VoiceIntentType.Stop, new[] { "stop", "halt", "wait" }, new[] { "ನಿಲ್ಲಿ", "ನಿಲು", "ಆಗಿ" }),
        (VoiceIntentType.Resume, new[] { "resume", "continue", "go" }, new[] { "ಮುಂದುವರಿಸಿ", "ಹೋಗಿ", "ಮುಂದೆ" }),
        (VoiceIntentType.Repeat, new[] { "repeat", "say again", "what" }, new[] { "ಪುನರಾವರ್ತಿಸಿ", "ಮತ್ತೆ ಹೇಳಿ" }),
        (VoiceIntentType.StartNavigation, new[] { "start navigation", "navigate", "start" }, new[] { "ನ್ಯಾವಿಗೇಷನ್ ಪ್ರಾರಂಭಿಸಿ", "ದಾರಿ ತೋರಿಸಿ" })
    };

    private static readonly string[] KnownPlaceNames =
    {
        "nagasandra", "majestic", "mg road", "koramangala", "indiranagar", "whitefield",
        "hebbal", "yeshwanthpur", "rajajinagar", "jayanagar", "malleshwaram", "banashankari",
        "electronic city", "marathahalli", "btm", "silk board", "cubbon park", "vidhana soudha"
    };

    private static readonly string[] DestinationPrefixesEn =
    {
        "take me to ", "navigate to ", "go to ", "directions to ", "route to ", "find ", "nearest "
    };

    private static readonly string[] DestinationPrefixesKn =
    {
        "ತೋರಿಸಿ ", "ಹೋಗಿ ", "ಕರೆದುಕೊಂಡು ಹೋಗಿ ", "ದಾರಿ "
    };

    public static VoiceIntent Recognize(string phrase, string recognitionLocale = null)
    {
        var intent = new VoiceIntent
        {
            rawPhrase = phrase ?? string.Empty,
            language = DetectLanguage(phrase, recognitionLocale)
        };

        if (string.IsNullOrWhiteSpace(phrase))
            return intent;

        string normalized = phrase.Trim().ToLowerInvariant();

        foreach (var rule in Rules)
        {
            if (MatchesAny(normalized, rule.en) || MatchesAny(phrase, rule.kn))
            {
                intent.type = rule.type;
                intent.destinationQuery = IntentToQuery(rule.type);
                intent.confidence01 = 0.9f;
                return intent;
            }
        }

        string extracted = ExtractDestination(phrase, normalized, intent.language);
        if (!string.IsNullOrWhiteSpace(extracted))
        {
            intent.type = VoiceIntentType.CustomDestination;
            intent.destinationQuery = extracted;
            intent.confidence01 = 0.85f;
            return intent;
        }

        if (LooksLikePlaceName(normalized))
        {
            intent.type = VoiceIntentType.CustomDestination;
            intent.destinationQuery = phrase.Trim();
            intent.confidence01 = 0.7f;
            return intent;
        }

        intent.type = VoiceIntentType.CustomDestination;
        intent.destinationQuery = phrase.Trim();
        intent.confidence01 = 0.5f;
        return intent;
    }

    public static VoiceLanguage DetectLanguage(string text, string recognitionLocale = null)
    {
        VoiceLanguage localeHint = LocaleToLanguage(recognitionLocale);

        if (string.IsNullOrEmpty(text))
            return localeHint != VoiceLanguage.Unknown ? localeHint : VoiceLanguage.Unknown;

        int kannada = 0;
        int latin = 0;
        foreach (char c in text)
        {
            if (c >= 0x0C80 && c <= 0x0CFF)
                kannada++;
            else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z'))
                latin++;
        }

        // Kannada script always wins (even if ASR locale was en-IN).
        if (kannada >= 1)
            return VoiceLanguage.Kannada;
        if (latin >= 3)
            return VoiceLanguage.English;

        // Ambiguous / short tokens: trust recognition locale, then majority.
        if (localeHint != VoiceLanguage.Unknown)
            return localeHint;
        return kannada > latin ? VoiceLanguage.Kannada : VoiceLanguage.English;
    }

    public static VoiceLanguage LocaleToLanguage(string locale)
    {
        if (string.IsNullOrWhiteSpace(locale))
            return VoiceLanguage.Unknown;

        string l = locale.Trim().ToLowerInvariant();
        if (l.StartsWith("kn", StringComparison.Ordinal))
            return VoiceLanguage.Kannada;
        if (l.StartsWith("en", StringComparison.Ordinal))
            return VoiceLanguage.English;
        return VoiceLanguage.Unknown;
    }

    public static string ReplyForIntent(VoiceIntent intent, bool success)
    {
        bool kn = intent.language == VoiceLanguage.Kannada;
        return intent.type switch
        {
            VoiceIntentType.Stop => kn ? "ನಿಲ್ಲಲಾಗಿದೆ." : "Stopping navigation guidance.",
            VoiceIntentType.Resume => kn ? "ಮಾರ್ಗದರ್ಶನ ಮುಂದುವರಿಸಲಾಗಿದೆ." : "Resuming guidance.",
            VoiceIntentType.Repeat => kn ? "ಕೇಳಿ." : "Repeating last instruction.",
            VoiceIntentType.GoLeft => kn ? "ಎಡಕ್ಕೆ ಹೋಗಿ." : "Steer left.",
            VoiceIntentType.GoRight => kn ? "ಬಲಕ್ಕೆ ಹೋಗಿ." : "Steer right.",
            VoiceIntentType.NearestHospital => success
                ? (kn ? "ಆಸ್ಪತ್ರೆಗೆ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Searching for nearest hospital.")
                : (kn ? "ಆಸ್ಪತ್ರೆ ಕಂಡುಬಂದಿಲ್ಲ." : "Could not find a hospital."),
            VoiceIntentType.GoHome => success
                ? (kn ? "ಮನೆಗೆ ಮಾರ್ಗ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Searching route home.")
                : (kn ? "ಮನೆ ಸ್ಥಳ ಸಂರಚಿಸಲಾಗಿಲ್ಲ." : "Home location not configured."),
            VoiceIntentType.CustomDestination => success
                ? (kn ? "ಗಮ್ಯಸ್ಥಾನ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Searching destination.")
                : (kn ? "ಗಮ್ಯಸ್ಥಾನ ಕಂಡುಬಂದಿಲ್ಲ." : "Could not find destination."),
            _ => success
                ? (kn ? "ಗಮ್ಯಸ್ಥಾನಕ್ಕೆ ಮಾರ್ಗ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Searching destination route.")
                : (kn ? "ಮಾರ್ಗ ಹುಡುಕಲು ಸಾಧ್ಯವಾಗಲಿಲ್ಲ." : "Could not find a route.")
        };
    }

    public static string ProgressMessage(string stage, VoiceLanguage language)
    {
        bool kn = language == VoiceLanguage.Kannada;
        return stage switch
        {
            "searching" => kn ? "ಗಮ್ಯಸ್ಥಾನ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Searching destination.",
            "routing" => kn ? "ಮಾರ್ಗ ಹುಡುಕುತ್ತಿದ್ದೇನೆ." : "Finding walking route.",
            "route_found" => kn ? "ಮಾರ್ಗ ಸಿಕ್ಕಿದೆ. ನ್ಯಾವಿಗೇಷನ್ ಪ್ರಾರಂಭವಾಗಿದೆ." : "Route found. Navigation started.",
            "gps_wait" => kn ? "ಜಿಪಿಎಸ್ ಸ್ಥಳಕ್ಕಾಗಿ ಕಾಯುತ್ತಿದ್ದೇನೆ." : "Waiting for GPS location.",
            "arrived" => kn ? "ನೀವು ಗಮ್ಯಸ್ಥಾನಕ್ಕೆ ಬಂದಿದ್ದೀರಿ." : "You have arrived at your destination.",
            _ => kn ? "ಮಾರ್ಗದರ್ಶನ ಮುಂದುವರಿಯುತ್ತಿದೆ." : "Guidance continuing."
        };
    }

    private static string ExtractDestination(string phrase, string normalized, VoiceLanguage language)
    {
        var prefixes = language == VoiceLanguage.Kannada
            ? DestinationPrefixesKn
            : DestinationPrefixesEn;

        foreach (string prefix in prefixes)
        {
            int idx = normalized.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                continue;

            string dest = phrase.Substring(idx + prefix.Length).Trim();
            dest = TrimTrailingPunctuation(dest);
            if (!string.IsNullOrWhiteSpace(dest))
                return dest;
        }

        foreach (string prefix in DestinationPrefixesEn)
        {
            int idx = normalized.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                continue;
            string dest = phrase.Substring(idx + prefix.Length).Trim();
            dest = TrimTrailingPunctuation(dest);
            if (!string.IsNullOrWhiteSpace(dest))
                return dest;
        }

        return null;
    }

    private static bool LooksLikePlaceName(string normalized)
    {
        foreach (string place in KnownPlaceNames)
        {
            if (normalized.IndexOf(place, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }

        return Regex.IsMatch(normalized, @"\b(station|metro|stop|nagar|road|layout|circle|cross)\b", RegexOptions.IgnoreCase);
    }

    private static string TrimTrailingPunctuation(string text)
    {
        if (string.IsNullOrEmpty(text))
            return text;
        return text.Trim().TrimEnd('.', ',', '!', '?', ';');
    }

    private static bool MatchesAny(string text, string[] patterns)
    {
        foreach (string p in patterns)
        {
            if (text.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
        }
        return false;
    }

    private static string IntentToQuery(VoiceIntentType type) => type switch
    {
        VoiceIntentType.NearestHospital => "hospital",
        VoiceIntentType.NearestAtm => "atm",
        VoiceIntentType.NearestPharmacy => "pharmacy",
        VoiceIntentType.NearestBusStop => "bus stop",
        VoiceIntentType.NearestRailway => "railway station",
        VoiceIntentType.GoHome => "home",
        _ => string.Empty
    };
}
