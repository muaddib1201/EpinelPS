using MemoryPack;

namespace EpinelPS.Data;

// Mecha Patrol Drift (event 83601) tables from static data 154.
// The generated JsonStaticData.cs predates this minigame, so these layouts were
// decoded from StaticData.pack. MemoryPack reads members in declaration order:
// keep every member, including the ones the server does not use.

[MemoryPackable]
public partial class EventMPDManagerRecord_Raw
{
    public int Id;
    public int EventId;
    public int DailyRewardId;
    public int DailyRewardScore;
    public int UnknownValue1;
    public string? EnterScenario;
    public int UnknownValue2;
    public int UnknownValue3;
}

/// <summary>Mission and cutscene condition. Character conditions count plays with that cart.</summary>
public enum EventMPDConditionType
{
    GamePlayCount = 0,
    MprPlayCount = 1,
    MdrPlayCount = 2,
    MmrPlayCount = 3,
    GetCoinCount = 4,
    GetFuelCount = 5,
    PointCount = 6,
}

[MemoryPackable]
public partial class EventMPDMissionRecord_Raw
{
    public int Id;
    public EventMPDConditionType ConditionType;
    public int ConditionValue;
    public int OpenDay;
    public string? NameLocalkey;
    public int Order;
    public int RewardId;
    public int UpgradeCurrencyType;
    public int UpgradeCurrencyValue;
}

[MemoryPackable]
public partial class EventMPDSkillRecord_Raw
{
    public int Id;
    public int SkillType;
    public int EffectValue;
    public int Level;
    public int CostCurrencyType;
    public int CostValue;
    public string? NameLocalkey;
    public string? DescriptionLocalkey;
    public string? NextDescriptionLocalkey;
    public string? IconResource;
    public int OpenDay;
    public int GroupId;
}

[MemoryPackable]
public partial class EventMPDCutsceneRecord_Raw
{
    public int Id;
    public EventMPDConditionType ConditionType;
    public string? NameLocalkey;
    public string? DescriptionLocalkey;
    public string? CutsceneResource;
    public int Order;
}

[MemoryPackable]
public partial class EventMPDCharacterRecord_Raw
{
    public int Id;
    public int CharacterType;
    public string? CartResource;
    public string? ModelResource;
    public string? NameLocalkey;
    public string? DescriptionLocalkey;
    public int Order;
    public int OpenDay;
    public double Stat1;
    public double Stat2;
    public double Stat3;
    public double Stat4;
    public double Stat5;
    public double Stat6;
    public double Stat7;
    public double Stat8;
    public double Stat9;
    public double Stat10;
    public double Stat11;
    public double Stat12;
    public double Stat13;
    public int AbilityType;
    public double AbilityValue1;
    public double AbilityValue2;
    public int AbilityValue3;
    public double AbilityValue4;
}

[MemoryPackable]
public partial class EventMPDConfigRecord_Raw
{
    public string Key = "";
    public double Value;
}
