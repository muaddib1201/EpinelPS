namespace EpinelPS.Models;

/// <summary>Saved Mecha Patrol Drift progress for one event.</summary>
public class MpdData
{
    public int HighScore { get; set; }
    public int UpgradeCoin { get; set; }
    /// <summary>Skill type to current level. Missing types are level 0.</summary>
    public Dictionary<int, int> SkillLevels { get; set; } = [];
    public int LastPlayedCharacterId { get; set; }

    public int TotalPlayCount { get; set; }
    /// <summary>Character table ID to finished plays with that cart.</summary>
    public Dictionary<int, int> CharacterPlayCounts { get; set; } = [];
    public long TotalCoin { get; set; }
    public long TotalFuel { get; set; }
    public long TotalScore { get; set; }

    public List<int> ReceivedMissionIds { get; set; } = [];
    /// <summary>Unlocked cutscene ID to whether it is still unseen.</summary>
    public Dictionary<int, bool> Cutscenes { get; set; } = [];

    /// <summary>Game day (yyyyMMdd after the server reset hour) of the daily progress below.</summary>
    public int DailyDay { get; set; }
    public int DailyProgress { get; set; }
    public bool DailyRewarded { get; set; }

    /// <summary>Finish has no request ID; the last settled result answers a resend without paying twice.</summary>
    public string? LastFinishSignature { get; set; }
    public string? LastFinishResponse { get; set; }
}
