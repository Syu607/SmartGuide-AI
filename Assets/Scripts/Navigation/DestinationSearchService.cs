using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Destination search for hospitals, ATMs, pharmacies, transit, home, and saved places.
/// </summary>
public sealed class DestinationSearchService : MonoBehaviour
{
    public event Action<SavedPlace> DestinationSelected;
    public event Action<IReadOnlyList<SavedPlace>> DestinationCandidates;

    private SettingsManager _settings;
    private OpenRouteServiceClient _ors;
    private GpsLocationProvider _gps;
    private readonly List<SavedPlace> _savedPlaces = new List<SavedPlace>(16);
    private Coroutine _activeSearch;

    private static readonly Dictionary<string, string[]> EnglishPhrases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["hospital"] = new[] { "hospital", "nearest hospital", "find hospital", "go to hospital" },
        ["atm"] = new[] { "atm", "nearest atm", "cash machine", "find atm" },
        ["pharmacy"] = new[] { "pharmacy", "medical store", "medicine shop" },
        ["bus_stop"] = new[] { "bus stop", "bus station", "nearest bus" },
        ["railway"] = new[] { "railway", "train station", "metro station" },
        ["home"] = new[] { "home", "go home", "take me home" }
    };

    private static readonly Dictionary<string, string[]> KannadaPhrases = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["hospital"] = new[] { "ಆಸ್ಪತ್ರೆ", "ಹಾಸ್ಪಿಟಲ್", "ಆಸ್ಪತ್ರೆಗೆ ಹೋಗಿ" },
        ["atm"] = new[] { "ಎಟಿಎಂ", "ಹಣ ಯಂತ್ರ" },
        ["pharmacy"] = new[] { "ಔಷಧಾಲಯ", "ಮೆಡಿಕಲ್ ಶಾಪ್" },
        ["bus_stop"] = new[] { "ಬಸ್ ನಿಲ್ದಾಣ", "ಬಸ್ ಸ್ಟಾಪ್" },
        ["railway"] = new[] { "ರೈಲು ನಿಲ್ದಾಣ", "ಸ್ಟೇಷನ್" },
        ["home"] = new[] { "ಮನೆ", "ಮನೆಗೆ ಹೋಗಿ", "ನನ್ನ ಮನೆ" }
    };

    public void Wire(SettingsManager settings, OpenRouteServiceClient ors, GpsLocationProvider gps)
    {
        _settings = settings;
        _ors = ors;
        _gps = gps;
        LoadSavedPlaces();
    }

    public void SearchByVoicePhrase(string phrase, VoiceLanguage language)
    {
        string category = ResolveCategoryFromPhrase(phrase, language);
        string query = category ?? phrase;
        Search(query);
    }

    public void Search(string query)
    {
        if (_activeSearch != null)
            StopCoroutine(_activeSearch);

        _activeSearch = StartCoroutine(SearchWhenReady(query));
    }

    private IEnumerator SearchWhenReady(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            query = _settings != null ? _settings.DestinationQuery : "hospital";

        float deadline = Time.unscaledTime + 15f;
        while (_gps != null && _gps.HasFix && _gps.AccuracyMeters > 100f && Time.unscaledTime < deadline)
            yield return new WaitForSecondsRealtime(0.5f);

        if (_gps != null && _gps.HasCellChangedSignificantly())
            _ors?.InvalidateGeocodeForCell(_gps.GeocodeCellKey);

        if (_gps != null && _gps.HasFix && _ors != null)
        {
            bool countryDone = false;
            _ors.DetectCountryFromGps(_gps.SmoothedLocation, code =>
            {
                _ors.SetDetectedCountryCode(code);
                countryDone = true;
            });

            float countryDeadline = Time.unscaledTime + 4f;
            while (!countryDone && Time.unscaledTime < countryDeadline)
                yield return null;
        }

        GeoCoordinate near = _gps != null && _gps.HasFix ? _gps.SmoothedLocation : null;

        foreach (var saved in _savedPlaces)
        {
            if (string.Equals(saved.label, query, StringComparison.OrdinalIgnoreCase))
            {
                DestinationSelected?.Invoke(saved);
                _activeSearch = null;
                yield break;
            }
        }

        if (_ors != null)
        {
            _ors.SearchDestination(query, near, results =>
            {
                HandleSearchResults(query, near, results);
                _activeSearch = null;
            });
        }
        else
        {
            _activeSearch = null;
        }
    }

    private void HandleSearchResults(string query, GeoCoordinate near, IReadOnlyList<SavedPlace> results)
    {
        if (results == null || results.Count == 0)
            return;

        if (near != null && near.latitude != 0 && near.longitude != 0)
        {
            var ranked = new List<SavedPlace>(results);
            ranked.Sort((a, b) =>
                near.DistanceMetersTo(new GeoCoordinate(a.latitude, a.longitude))
                    .CompareTo(near.DistanceMetersTo(new GeoCoordinate(b.latitude, b.longitude))));

            float bestKm = near.DistanceMetersTo(new GeoCoordinate(ranked[0].latitude, ranked[0].longitude)) / 1000f;
            if (bestKm > 50f)
            {
                int take = Mathf.Min(3, ranked.Count);
                var local = ranked.GetRange(0, take);
                DestinationCandidates?.Invoke(local);
                DestinationSelected?.Invoke(local[0]);
                return;
            }

            DestinationSelected?.Invoke(ranked[0]);
            return;
        }

        DestinationSelected?.Invoke(results[0]);
    }

    public void SavePlace(SavedPlace place)
    {
        if (place == null || string.IsNullOrWhiteSpace(place.label))
            return;

        _savedPlaces.RemoveAll(p => string.Equals(p.label, place.label, StringComparison.OrdinalIgnoreCase));
        _savedPlaces.Add(place);
        PersistSavedPlaces();
    }

    public IReadOnlyList<SavedPlace> GetSavedPlaces() => _savedPlaces;

    public static string ResolveCategoryFromPhrase(string phrase, VoiceLanguage language)
    {
        if (string.IsNullOrWhiteSpace(phrase))
            return null;

        var maps = language == VoiceLanguage.Kannada ? KannadaPhrases : EnglishPhrases;
        foreach (var kv in maps)
        {
            foreach (string p in kv.Value)
            {
                if (phrase.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Key;
            }
        }

        foreach (var kv in EnglishPhrases)
        {
            foreach (string p in kv.Value)
            {
                if (phrase.IndexOf(p, StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Key;
            }
        }

        return null;
    }

    private void LoadSavedPlaces()
    {
        _savedPlaces.Clear();
        string json = PlayerPrefs.GetString("ua_ar_nav.saved_places", string.Empty);
        if (string.IsNullOrEmpty(json))
        {
            if (_settings != null && !string.IsNullOrEmpty(_settings.HomeLatitude) && !string.IsNullOrEmpty(_settings.HomeLongitude))
            {
                if (double.TryParse(_settings.HomeLatitude, out double lat) && double.TryParse(_settings.HomeLongitude, out double lon))
                {
                    _savedPlaces.Add(new SavedPlace { id = "home", label = "home", category = "home", latitude = lat, longitude = lon });
                }
            }
            return;
        }

        try
        {
            var wrapper = JsonUtility.FromJson<SavedPlaceListWrapper>(json);
            if (wrapper?.places != null)
                _savedPlaces.AddRange(wrapper.places);
        }
        catch { }
    }

    private void PersistSavedPlaces()
    {
        var wrapper = new SavedPlaceListWrapper { places = _savedPlaces.ToArray() };
        PlayerPrefs.SetString("ua_ar_nav.saved_places", JsonUtility.ToJson(wrapper));
        PlayerPrefs.Save();
    }

    [Serializable] private sealed class SavedPlaceListWrapper { public SavedPlace[] places; }
}
