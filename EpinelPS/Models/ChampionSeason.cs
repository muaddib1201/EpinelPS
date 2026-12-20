namespace EpinelPS.Models;

// Persist snapshots rather than pointers into mutable character/team collections.
public sealed class ChampionSeason
{
    public DateTime StartUtc { get; set; }
    public DateTime EndUtc { get; set; }
    // Nominal 10:00 UTC+8. Null preserves the old proportional schedule for existing cups.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public DateTime? CalendarAnchorUtc { get; set; }
    // Optional per-season early cutoff. The league start and all later stages keep their original times.
    public DateTime? LeagueLockedUtc { get; set; }
    // Keyed by the original schedule hour, without moving the season or any later deadline.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public Dictionary<int, DateTime>? EarlyStartsUtc { get; set; }
    // Frozen NPC profiles shared by qualifying groups and spectator pages.
    public List<ChampionSeed>? ExhibitionPlayers { get; set; }
    public int Level { get; set; }
    // 0: lineups carry level, limit break and skills only. 3: frozen builds. 4: arena timing and targeting. 5: separate launch, impact and burst effects.
    // Fixed when the season is created, so both sides of every match use the same rules.
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
    public int Rules { get; set; }
    public int TeamCount { get; set; }
    public List<ChampionSeed> Players { get; set; } = [];
    public List<ChampionMatch> Matches { get; set; } = [];
    public List<ChampionCheer> Cheers { get; set; } = [];
    public bool Settled { get; set; }
}

public sealed class ChampionSeed
{
    public long Id { get; set; }
    public int Seed { get; set; }
    public int Group { get; set; }
    public long Points { get; set; }
    public bool Npc { get; set; }
    public int LastFinish { get; set; }
    public byte[] Profile { get; set; } = [];
    public List<ChampionLineup> Lineups { get; set; } = [];
}

public sealed record ChampionLineup(int Stage, DateTime? SavedUtc, List<ChampionSlot> Slots);
public sealed record ChampionSlot(int Round, int Slot, long Csn, int Tid, int Costume, int Power, int Burst)
{
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public CupTraining? Training { get; init; }
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public CupBuild? Build { get; init; }
}
public sealed record CupTraining(int Grade, int Skill1, int Skill2, int Ultimate);
// Raw upgrade levels rather than computed stats. Zero and missing entries are omitted from the save.
[Newtonsoft.Json.JsonObject(ItemNullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
public sealed record CupBuild
{
    public List<CupGear>? Gear { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int Cube { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int CubeLevel { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int Favorite { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int FavoriteLevel { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int Bond { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int PersonalResearch { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int ClassResearch { get; init; }
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)] public int CorporationResearch { get; init; }
}
[Newtonsoft.Json.JsonObject(ItemNullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
public sealed record CupGear(int Tid, int Level, int Corp, int[]? Options);
public sealed class ChampionMatch
{
    public byte[] Id { get; set; } = [];
    public int Size { get; set; } // 0 = round robin
    public int Index { get; set; }
    public long Red { get; set; }
    public long Blue { get; set; }
    public long Winner { get; set; }
    public List<ChampionRound> Rounds { get; set; } = [];
}
public sealed record ChampionRound(int Round, int RedPower, int BluePower, long Winner)
{
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public byte[]? Recording { get; init; }
}
public sealed record ChampionCheer(long User, byte[] Match, long Pick, bool Claimed = false);
public sealed record ChampionFinish(long Id, int Place, int Condition, byte[] Profile);
public sealed record ChampionResult(DateTime StartUtc, DateTime CompletedUtc, List<ChampionFinish> Standings);
