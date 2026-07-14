using System;
using System.Collections.Generic;
using UnityEngine;

public enum VoiceLanguage
{
    English = 0,
    Kannada = 1,
    Unknown = 2
}

public enum VoiceIntentType
{
    None = 0,
    NearestHospital = 1,
    NearestAtm = 2,
    NearestPharmacy = 3,
    NearestBusStop = 4,
    NearestRailway = 5,
    GoHome = 6,
    GoLeft = 7,
    GoRight = 8,
    Stop = 9,
    Resume = 10,
    Repeat = 11,
    StartNavigation = 12,
    CustomDestination = 13
}

[Serializable]
public sealed class VoiceIntent
{
    public VoiceIntentType type = VoiceIntentType.None;
    public VoiceLanguage language = VoiceLanguage.English;
    public string rawPhrase = string.Empty;
    public string destinationQuery = string.Empty;
    public float confidence01 = 1f;
}
