using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.Models;

public class ClearedTutorialData
{
    public int Id { get; set; }
    public int VersionGroup;
}

/// <summary>
/// Per-user gacha rarity rates in percent. Must add up to 100.
/// </summary>
public class GachaRates
{
    public double Ssr { get; set; }
    public double Sr { get; set; }
    public double R { get; set; }

    /// <summary>
    /// Returns an error message, or null when the rates are usable.
    /// </summary>
    public static string? Validate(double? ssr, double? sr, double? r)
    {
        if (ssr == null && sr == null && r == null) return null;
        if (ssr == null || sr == null || r == null) return "SSR, SR and R rates must all be filled in, or all left empty";
        if (ssr < 0 || sr < 0 || r < 0 || ssr > 100 || sr > 100 || r > 100) return "Each rate must be between 0 and 100";
        if (Math.Abs(ssr.Value + sr.Value + r.Value - 100) > 0.001) return $"Rates must add up to 100 (currently {ssr + sr + r})";
        return null;
    }

    public double For(OriginalRareType rare) => rare switch
    {
        OriginalRareType.SSR => Ssr,
        OriginalRareType.SR => Sr,
        OriginalRareType.R => R,
        _ => 0
    };

    public override string ToString() => $"SSR {Ssr}% / SR {Sr}% / R {R}%";
}
public class User
{
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public RankingPlayerState? Ranking { get; set; }
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public FriendshipState? Friendships { get; set; }
    public Dictionary<int, int> GuildContributionByDay { get; set; } = [];
    public bool ShouldSerializeGuildContributionByDay() => GuildContributionByDay.Count != 0;
    public List<TriggerModelNew> PendingMissionTriggers { get; set; } = [];
    public bool ShouldSerializePendingMissionTriggers() => PendingMissionTriggers.Count != 0;
    public Dictionary<string, string> TowerEntryReceipts { get; set; } = [];
    public bool ShouldSerializeTowerEntryReceipts() => TowerEntryReceipts.Count != 0;
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
    public bool ShopMissionHistoryRepaired { get; set; }
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public ArenaPlayer? Arena { get; set; }
    public List<TriggerModelNew> PendingMailRewardTriggers { get; set; } = [];
    public bool ShouldSerializePendingMailRewardTriggers() => PendingMailRewardTriggers.Count != 0;
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
    public long LastMailRewardTriggerAt { get; set; }
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public ManagedNpcState? ManagedNpc { get; set; }
    // User info
    [Obsolete]
    public string? Username { get; set; }
    [Obsolete]
    public string? Password { get; set; }
    [Obsolete]
    public string? PlayerName { get; set; }
    public ulong ID { get; set; }
    [Obsolete]
    public long RegisterTime { get; set; }
    public int LastNormalStageCleared { get; set; }
    public int LastStoryStageCleared { get; set; }
    public int LastHardStageCleared { get; set; }
    public int LastClearedDifficulty { get; set; }
    [Obsolete]
    public string? Nickname { get; set; }
    public string Description { get; set; } = "";
    public int ProfileIconId { get; set; } = 30100;
    public bool ProfileIconIsPrism { get; set; } = false;
    public int ProfileFrame { get; set; } = 1;
    [Obsolete]
    public bool IsAdmin { get; set; } = false;
    /// <summary>
    /// Custom gacha rarity rates. Null = use the official rates from the game data.
    /// </summary>
    public GachaRates? CustomGachaRates { get; set; }
    public bool IsBanned { get; set; } = false;
    public int TitleId { get; set; } = 1;
    public DateTime BanStart { get; set; }
    public DateTime BanEnd { get; set; }
    public int BanId { get; set; } = 0;
    public DateTime LastReset { get; set; } = DateTime.MinValue;
    public DateTime LastWeeklyReset { get; set; } = DateTime.MinValue;

    // Game data
    public List<string> CompletedScenarios { get; set; } = [];
    public Dictionary<string, FieldInfo> FieldInfo { get; set; } = []; // here for backwards compatibility

    public Dictionary<string, FieldInfoNew> FieldInfoNew { get; set; } = [];
    public Dictionary<int, List<int>> ViewedNoticePopupTableIds { get; set; } = [];
    public Dictionary<string, string> MapJson { get; set; } = [];
    public Dictionary<CurrencyType, long> Currency { get; set; } = new() {
            { CurrencyType.ContentStamina, 2 }
        };
    public List<SynchroSlot> SynchroSlots { get; set; } = [];
    public bool SynchroDeviceUpgraded { get; set; } = false;
    /// <summary>Number of synchro slots opened with "slot open" items (counted towards the free allowance).</summary>
    public int SynchroSlotsFromItems { get; set; } = 0;
    public int SynchroDeviceLevel { get; set; } = 200;
    public Dictionary<int, RecycleRoomResearchProgress> ResearchProgress { get; set; } = [];

    public ResetableData ResetableData { get; set; } = new();
    public WeeklyResetableData WeeklyResetableData { get; set; } = new();
    public List<DbItemData> Items { get; set; } = [];
    public List<CharacterModel> Characters { get; set; } = [];
    // Character detail preferences, keyed by the owned character's serial number.
    // Keep explicit false values so disabling a switch also survives a restart.
    public Dictionary<long, bool> CharacterInfoToggles { get; set; } = [];
    public Dictionary<long, bool> CharacterBackgroundToggles { get; set; } = [];
    public Dictionary<long, bool> FavoriteItemWallpaperToggles { get; set; } = [];
    public List<EquipmentAwakeningData> EquipmentAwakenings { get; set; } = [];
    public long[] RepresentationTeamDataNew { get; set; } = [];
    public Dictionary<int, ClearedTutorialData> ClearedTutorialDataNew { get; set; } = [];

    // Outpost buildings data
    public List<NetUserOutpostData> OutpostBuildings { get; set; } = [];

    public NetWallpaperData[] WallpaperList { get; set; } = [];
    public NetWallpaperBackground[] WallpaperBackground { get; set; } = [];
    public NetWallpaperJukeboxFavorite[] WallpaperFavoriteList { get; set; } = [];
    public NetWallpaperPlaylist[] WallpaperPlaylistList { get; set; } = [];
    public NetWallpaperJukebox[] WallpaperJukeboxList { get; set; } = [];
    public List<int> LobbyDecoBackgroundList { get; set; } = [];
    public List<int> LiveWallpaperList { get; set; } = [];
    public List<int> SdLobbyList { get; set; } = [];

    //角色时装
    public List<int> CostumeList { get; set; } = [];

    public List<int> JukeboxThemeList { get; set; } = [];

    //个人面板
    public List<int> StickerList { get; set; } = [];
    public List<int> BackgroundList { get; set; } = [];
    public List<int> IconList { get; set; } = [];
    public List<int> FrameList { get; set; } = [];
    public Dictionary<int, DateTime> FrameAcquiredUtc { get; set; } = [];
    public NetProfileFrameHistoryType FrameHistoryType { get; set; }
    public Dictionary<int, int> RepresentativeFrames { get; set; } = [];
    public List<int> RecentFrameFilters { get; set; } = [];
    public List<int> TitleList { get; set; } = [];
    public Dictionary<long, NetUserMailData> MailDatas { get; set; } = [];       

    public Dictionary<int, NetUserTeamData> UserTeams { get; set; } = [];
    // Null marks an old save whose arena cube equipment has not been copied yet.
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public Dictionary<long, List<long>>? ArenaHarmonyCubeAssignments { get; set; }
    public Dictionary<int, SupportCharacterBattle> SupportCharacterBattles { get; set; } = [];
    public Dictionary<int, bool> MainQuestData { get; set; } = [];
    public Dictionary<int, bool> SubQuestData { get; set; } = [];
    public int InfraCoreExp { get; set; } = 0;
    public int InfraCoreLvl { get; set; } = 1;
    public Dictionary<int, bool> InfraCoreRewardReceived { get; set; } = [];
    public UserPointData userPointData { get; set; } = new();
    public DateTime LastLogin { get; set; } = DateTime.UtcNow;
    public DateTime BattleTime { get; set; } = DateTime.UtcNow;

    public NetOutpostBattleLevel OutpostBattleLevel { get; set; } = new() { Level = 1 };
    
    [Obsolete("This is left for compatibility purpose. Use AddTutorialPullCount(int pullCount) and GetGachaCountForType(GachaPremiumType.GachaTutorial)")]
    public int GachaTutorialPlayCount { get; set; } = 0;
    public Dictionary<int, int> GachaBannerMaxPulls { get; set; } = new();
    public Dictionary<int,int> GachaPityBannerExecuteCount { get; set; } = new();

    public List<int> CompletedTacticAcademyLessons { get; set; } = [];
    public List<int> CompletedSideStoryStages { get; set; } = [];
    public List<int> ViewedSideStoryStages { get; set; } = [];
    public List<int> ClearedOutpostScenarioIds { get; set; } = [];

    public List<int> Memorial { get; set; } = [];
    public List<int> JukeboxBgm { get; set; } = [];
    public List<int> ClaimedJukeboxRewardTriggers { get; set; } = [];
    public bool AliceOverloadedEquipment { get; set; }
    public int BestSimulationRoomChapterId { get; set; }
    public int AliceBestSrCollectionLevel { get; set; } = -1;
    public List<NetUserFavoriteItemData> FavoriteItems { get; set; } = [];

    public List<NetUserFavoriteItemQuestData> FavoriteItemQuests { get; set; } = [];
    public Dictionary<CorporationTowerType, int> TowerProgress { get; set; } = [];    

    public JukeBoxSetting LobbyMusic { get; set; } = new() { Location = NetJukeboxLocation.Lobby, TableId = 2, Type = NetJukeboxBgmType.JukeboxTableId };
    public JukeBoxSetting CommanderMusic { get; set; } = new() { Location = NetJukeboxLocation.CommanderRoom, TableId = 5, Type = NetJukeboxBgmType.JukeboxTableId };
    public OutpostBuffs OutpostBuffs { get; set; } = new();
    public Dictionary<int, UnlockData> ContentsOpenUnlocked { get; set; } = [];

    public List<NetStageClearInfo> StageClearHistorys { get; set; } = [];

    public List<BadgeModel> Badges { get; set; } = [];

    public List<NetUserAttractiveData> BondInfo { get; set; } = [];
    [Obsolete]
    public List<TriggerModel> Triggers { get; set; } = [];
    public int LastTriggerId { get; set; } = 1;
    [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
    public int TriggerSyncClockVersion { get; set; }
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public TriggerClockSyncReceipt? TriggerSyncClockReceipt { get; set; }
    public List<CounselMissionReceipt> CounselMissionReceipts { get; set; } = [];
    public bool ShouldSerializeCounselMissionReceipts() => CounselMissionReceipts.Count != 0;
    public List<int> CompletedAchievements { get; set; } = [];
    public List<NetMessage> MessengerData { get; set; } = [];
    // Manual admin repairs only.  Keeping the original message makes a repair reversible.
    public List<MessengerRepairAuditEntry> MessengerRepairHistory { get; set; } = [];
    public ulong LastMessageId { get; set; } = 1;
    public List<NetPickedMessage> PickedMessages { get; set; } = [];
    public long LastBadgeSeq { get; set; } = 1;
    public Dictionary<int, LostSectorData> LostSectorData { get; set; } = [];

    // Event data
    public Dictionary<int, EventData> EventInfo { get; set; } = [];
    public Dictionary<int, LoginEventData> LoginEventInfo { get; set; } = [];
    public Dictionary<int, EventMissionData> EventMissionInfo { get; set; } = []; // key: eventId
    public Dictionary<int, EventShopBuyCountData> EventShopBuyCountInfo { get; set; } = []; // key: eventId
    public Dictionary<int, EventBoxGachaData> EventBoxGachaInfo { get; set; } = []; // key: eventId
    public List<InAppShopBuyRecord> InAppShopBuyRecords { get; set; } = [];

    // Archive unlock state. These are persisted in db.json with the rest of the user.
    public List<int> UnlockedArchiveRecordIds { get; set; } = [];
    public List<int> UnlockedArchiveEventQuestIds { get; set; } = [];

    public Dictionary<int, NormalShopState> NormalShopStates { get; set; } = []; // key: shop category    
    public List<NetPlaySodaEachGameInfo> ArcadePlaySodaInfoList { get; set; } = [];
    public NetArcadeMvgData ArcadeInTheMirrorData { get; set; } = new();

    public Dictionary<int, PassData> UserPassInfo = []; // user pass data, key is PassId

    public List<int> LobbyPrivateBannerIds = [];

    public Dictionary<int, GachaPaybackData> GachaPaybackData {get;set;} = new();
    public List<int> GachaDailyFreePulls { get; set; } = new();
    public Dictionary<int, int> GachaSelectupChoices { get; set; } = [];

    public bool DailyDiscountUsed { get; set; } = false;

    // solo raid data
    public Dictionary<int, SoloRaidInfo> SoloRaidData = []; // key: raidId
    public Dictionary<int, SoloRaidMuseumStageData> SoloRaidMuseumData { get; set; } = []; // key: stageId


    //OutpostConditionTable
    public List<int> OutpostConditionList { get; set; } = [];

    // Outpost dispatch
    public int DispatchLv { get; set; } = 1;
    public int DispatchCollectionLv { get; set; } = 0;
    public int DispatchFavoriteLv { get; set; } = 0;
    public int DispatchResetCount { get; set; } = 0;
    public List<int> DispatchClearList { get; set; } = [];
    public List<NetSelectableDispatchData> SelectableDispatchData { get; set; } = [];
    public Dictionary<int, List<long>> DispatchTeams { get; set; } = [];
    public bool ShouldSerializeDispatchTeams() => DispatchTeams.Count != 0;
    public List<int> DispatchCarryClaims { get; set; } = [];
    public bool ShouldSerializeDispatchCarryClaims() => DispatchCarryClaims.Count != 0;
    public int ActiveDispatch(int csn) => DispatchTeams.FirstOrDefault(pair => pair.Value.Contains(csn)).Key;
    public DispatchData UserDispatchData { get; set; } = new();

    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public GuildData Guild { get; set; } = new();

    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public InterceptionProgress? Interception { get; set; }

    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public List<SavedShootingRangeBattle> ShootingRangeBattles { get; set; } = [];
    public bool ShouldSerializeShootingRangeBattles() => ShootingRangeBattles.Count != 0;

    //解放
    public Dictionary<int, NetLiberateData> LiberateDatas { get; set; } = [];
    public List<int> OpenLiberateTypeIdList { get; set; } = [];
    public int CurCharacterIdId { get; set; } = 0;

    // Minigame data
    public Dictionary<int, TextAdventurePlusData> TextAdventurePlusDatas { get; set; } = [];
    public bool ShouldSerializeTextAdventurePlusDatas() => TextAdventurePlusDatas.Count != 0;
    // Mecha Patrol Drift progress by event ID
    public Dictionary<int, MpdData> MpdDatas { get; set; } = [];
    public bool ShouldSerializeMpdDatas() => MpdDatas.Count != 0;
    [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
    public UserBirthday? Birthday { get; set; }
    public Dictionary<int,MiniGameScenarios> MiniGameScenarios { get;set;  } = new();
    public Dictionary<int, MiniGameAzxData> MiniGameAzxInfo { get; set; } = [];
    public Dictionary<int, MiniGameStoryChoice> MiniGameStoryChoice { get; set; } = [];
    public ArcadeBBQData BBQInfoData { get; set; } = new();
    public List<NetPlaySodaEachGameInfo> PlaySodaInfoData { get; set; } = [];

    public Dictionary<int, TtsDatas> TTSGameData { get; set; } = new();
    public Dictionary<int, StellarBladeDatas> StellarBladeDatas { get; set; } = new();
    public Dictionary<int, TowerDefenseData> TowerDefenseDatas { get; set; } = new();
    public ArcadeDessertRushData DessertRushData { get; set; } = new();
    public ArcadeSortOutData SortOutData { get; set; } = new();
    public ArcadePirateCafeData PirateCafeData { get; set; } = new();
    public Dictionary<int, ArcadeBtgData> BtgData { get; set; } = new();
    public DragonDungeonRunData DDRDatas { get; set; } = new();
    public Dictionary<int, RebuildEdenData> RebuildEdenDatas { get; set; } = new();
    public Dictionary<int, Nksv2Data> Nksv2Datas { get; set; } = new();
    public Dictionary<int, BubbleMarchData> BubbleMarchDatas { get; set; } = new();
    public Dictionary<int, IsLandBreakerData> IsLandBreakerDatas { get; set; } = new();

    // Jukebox
    public List<NetJukeboxPlaylist> PlayLists { get; set; } = [];
    public NetJukeboxFavorite FavoriteSongs { get; set; } = new();

    // Character Wishlist
    public List<CharacterWishlistData> CharacterWishlist { get; set; } = [];

    // Profile Cards
    public List<int> ProfileCardsData { get; set; } = [];
    public ProfileCardDecorationLayout ProfileCardDecoration { get; set; } = new();
    
    public TriggerModelNew AddTrigger(Trigger type, int value, int conditionId = 0, bool logToConsole = true)
    {
        if (RewardMutationScope.TryCapture(this, type, value, conditionId, out var captured)) return captured;
        using var ctx = GameContext.CreateNew();
        TriggerModelNew t = new()
        {
            Type = type,
            ConditionId = conditionId,
            CreatedAt = DateTime.UtcNow.AddHours(9).Ticks,
            Value = value
        };

        var gameUser = ctx.Users.Find(ID) ?? throw new InvalidDataException("user not found in Users table");
        gameUser.Triggers.Add(t);
        ctx.SaveChanges();

        // Messenger creation must evaluate the exact trigger that was just
        // persisted. Passing only the trigger type can miss conditions whose
        // ConditionId/Value are specific to this event.
        MessengerMessageCreator.OnTriggerAdded(this, t, logToConsole);

        return t;
    }

    public BadgeModel AddBadge(BadgeContents type, string location)
    {
        // generate unique badge SEQ

        var badge = new BadgeModel()
        {
            BadgeContent = type,
            Location = location,
            BadgeGuid = Guid.NewGuid().ToString(),
            Seq = LastBadgeSeq++
        };

        Badges.Add(badge);

        return badge;
    }


    public void AddUnique<T>(List<T> list, T item)
    {
        if (!list.Contains(item))
        {
            list.Add(item);
        }
    }

    public int[] GetOwnedCostumeIds()
    {
        lock (JsonDb.SaveLock)
            return CostumeList.Where(id => GameData.Instance.CharacterCostumeTable.ContainsKey(id)).Distinct().ToArray();
    }

    public bool OwnsCostume(int id)
    {
        lock (JsonDb.SaveLock) return CostumeList.Contains(id);
    }

    public void GrantCostume(int id)
    {
        lock (JsonDb.SaveLock) AddUnique(CostumeList, id);
    }

    public void SetQuest(int tId, bool ReceivedReward)
    {
        if (!MainQuestData.TryAdd(tId, ReceivedReward))
        {
            MainQuestData[tId] = ReceivedReward;
            return;
        }
    }

    public void SetSubQuest(int tId, bool ReceivedReward)
    {
        if (!SubQuestData.TryAdd(tId, ReceivedReward))
        {
            SubQuestData[tId] = ReceivedReward;
            return;
        }
    }

    public int GenerateUniqueItemId()
    {
        var num = Rng.RandomId();

        while (Items.Any(x => x.Isn == num))
        {
            num = Rng.RandomId();
        }

        return num;
    }
    public int GenerateUniqueCharacterId()
    {
        var num = Rng.RandomId();

        while (Characters.Any(x => x.Csn == num))
        {
            num = Rng.RandomId();
        }

        return num;
    }
    public bool IsStageCompleted(int Id)
    {
        foreach (var item in FieldInfoNew)
        {
            if (item.Value.CompletedStages.Contains(Id))
            {
                return true;
            }
        }

        return false;
    }

    public long GetCurrencyVal(CurrencyType type)
    {
        lock (this)
        {
            if (Currency.TryGetValue(type, out long value)) return value;
            Currency.Add(type, 0);
            return 0;
        }
    }
    public void AddCurrency(CurrencyType type, long val)
    {
        lock (this)
        {
            if (!Currency.TryAdd(type, val)) Currency[type] += val;
        }
    }
    public bool SubtractCurrency(CurrencyType type, long val)
    {
        lock (this) return SubtractCurrencyLocked(type, val);
    }

    private bool SubtractCurrencyLocked(CurrencyType type, long val)
    {
        if (type == CurrencyType.FreeCash)
        {
            if (Currency.ContainsKey(type))
            {
                if (Currency[type] < val)
                {
                    long diff = val - Currency[type];
                    if (Currency.ContainsKey(CurrencyType.ChargeCash))
                    {
                        if (Currency[CurrencyType.ChargeCash] > diff)
                        {
                            Currency[type] = 0;
                            Currency[CurrencyType.ChargeCash] -= diff;
                            return true;
                        }
                        else
                        {
                            return false;
                        }
                    }
                }
            }
        }
        if (Currency.ContainsKey(type)) Currency[type] -= val;
        else return false;

        if (Currency[type] < 0)
        {
            Currency[type] += val;
            return false;
        }
        return true;
    }
    public bool CanSubtractCurrency(CurrencyType type, long val)
    {
        if (Currency.ContainsKey(type))
        {
            if (Currency[type] >= val) return true;
            else return false;
        }
        else
        {
            if (val == 0) return true;
            else return false;
        }
    }

    public bool HasCharacter(int c)
    {
        // Step 1: Get the 'NameCode' of the input character with Tid 'c'
        if (GameData.Instance.CharacterTable.TryGetValue(c, out var inputCharacterRecord))
        {
            int targetNameCode = inputCharacterRecord.NameCode;
            // Step 2: Find all character IDs in 'characterTable' that have the same 'NameCode'
            var matchingCharacterIds = GameData.Instance.CharacterTable.Where(kvp => kvp.Value.NameCode == targetNameCode).Select(kvp => kvp.Key).ToHashSet();

            // Step 3: Check if any of your owned characters have a 'Tid' in the set of matching IDs
            return Characters.Any(ownedCharacter => matchingCharacterIds.Contains(ownedCharacter.Tid));

        }
        else
        {   // The character with Tid 'c' does not exist in 'characterTable'
            return false;
        }
    }

    public CharacterModel? GetCharacter(int c)
    {
        // Step 1: Get the 'NameCode' of the input character with Tid 'c'
        if (GameData.Instance.CharacterTable.TryGetValue(c, out var inputCharacterRecord))
        {
            int targetNameCode = inputCharacterRecord.NameCode;
            // Step 2: Find all character IDs in 'characterTable' that have the same 'NameCode'
            var matchingCharacterIds = GameData.Instance.CharacterTable.Where(kvp => kvp.Value.NameCode == targetNameCode).Select(kvp => kvp.Key).ToHashSet();

            // Step 3: Check if any of your owned characters have a 'Tid' in the set of matching IDs
            return Characters.Where(ownedCharacter => matchingCharacterIds.Contains(ownedCharacter.Tid)).FirstOrDefault();

        }
        else
        {   // The character with Tid 'c' does not exist in 'characterTable'
            return null;
        }
    }

    public CharacterModel? GetCharacterBySerialNumber(long value)
    {
        if (value == 0) return null;
        return Characters.Where(x => x.Csn == value).FirstOrDefault();
    }

    internal bool GetSynchro(long csn)
    {
        return SynchroSlots.Where(x => x.CharacterSerialNumber == csn).Any();
    }
    internal int GetCharacterLevel(int csn)
    {
        var c = GetCharacterBySerialNumber(csn) ?? throw new Exception("failed to lookup character");
        return GetCharacterLevel(csn, c.Level);
    }
    internal int GetCharacterLevel(int csn, int characterLevel)
    {
        foreach (var item in SynchroSlots)
        {
            if (item.CharacterSerialNumber == csn)
            {
                return GetSynchroLevel();
            }
        }
        return characterLevel;
    }
    internal int GetSynchroLevel()
    {
        if (SynchroDeviceUpgraded)
            return SynchroDeviceLevel;
        var highestLevelCharacters = Characters.OrderByDescending(x => x.Level).Take(5).ToList();


        if (highestLevelCharacters.Count > 0)
        {
            return highestLevelCharacters.Last().Level;
        }
        else
        {
            return 1;
        }
    }

    internal int GetMaxAttractiveLevel(int nameCode)
    {
        int maxStars = 0;
        foreach (var c in Characters)
        {
            if (GameData.Instance.CharacterTable.TryGetValue(c.Tid, out var cr) && cr.NameCode == nameCode)
            {
                int stars = Math.Min(c.Grade, 3);
                if (stars > maxStars) maxStars = stars;
            }
        }
        int cap = 10 + Math.Min(maxStars, 2) * 10;
        foreach (var kvp in GameData.Instance.CharacterTable.Values)
        {
            if (kvp.NameCode == nameCode && (kvp.Corporation == CorporationType.PILGRIM || kvp.CorporationSubType == CorporationSubType.OVERSPEC) && maxStars >= 3)
            {
                cap = 40;
                break;
            }
        }
        return cap;
    }

    /// <summary>
    /// Removes the specified amount of items by their ID. Returns the amount of items removed.
    /// </summary>
    /// <param name="isn"></param>
    /// <param name="count"></param>
    /// <returns></returns>
    public int RemoveItemBySerialNumber(long isn, int count)
    {
        int removed = 0;
        foreach (var item in Items.ToList())
        {
            if (count == 0)
                break;

            if (item.Isn == isn)
            {
                removed++;
                item.Count -= count;

                if (item.Count < 0)
                {
                    item.Count = 0;
                }
            }
        }

        return removed;
    }

    public NetMessage CreateMessage(MessengerDialogRecord r, int state = 0)
    {
        var msg = new NetMessage()
        {
            ConversationId = r.ConversationId,
            CreatedAt = DateTime.UtcNow.Ticks,
            MessageId = r.Id,
            Seq = (long)LastMessageId++,
            State = state
        };
        MessengerData.Add(msg);
        return msg;
    }

    public NetMessage CreateMessage(string conversationId, string messageId, int state = 0)
    {
        var msg = new NetMessage()
        {
            ConversationId = conversationId,
            CreatedAt = DateTime.UtcNow.Ticks,
            MessageId = messageId,
            Seq = (long)LastMessageId++,
            State = state
        };
        MessengerData.Add(msg);
        return msg;
    }

    private bool ShouldResetUser()
    {
        var nowLocal = RewardMutationScope.UtcNow;

        // Compute the last reset threshold (most recent 2 PM before or at nowLocal)
        DateTime todayResetTime = new(
            nowLocal.Year,
            nowLocal.Month,
            nowLocal.Day,
            JsonDb.Instance.ResetHourUtcTime, 0, 0
        );

        if (nowLocal < todayResetTime)
        {
            todayResetTime = todayResetTime.AddDays(-1);
        }

        // If user's last reset was before the last scheduled 2 PM, they need reset
        return LastReset < todayResetTime;
    }

    private bool ShouldResetWeekly()
    {
        // Same boundary as the client's weekly missions (start of the game's Tuesday).
        return LastWeeklyReset < WeeklyReset.Start(RewardMutationScope.UtcNow);
    }

    /*public void ResetDataIfNeeded()
    {
        if (!ShouldResetUser()) return;

        Logging.WriteLine("Resetting user...", LogType.Warning);

        LastReset = RewardMutationScope.UtcNow;
        ResetableData = new();
        JsonDb.Save();
    }*/

    public void ResetDataIfNeeded()
    {
        lock (this) ResetDataIfNeededLocked();
    }

    internal static int? GetDailyCounselLimit(InfraCoreGradeRecord? grade) =>
        grade?.FunctionList?.ElementAtOrDefault(2) is { } bonus ? 3 + bonus.Function : null;

    // The selected room survives a reset even if the player quit without clearing.
    // Only a settled chapter (including a simple-mode skip) proves a clear.
    internal SimulationRoomChapterRecord? BestRewardedSimulationChapter()
    {
        var receipts = ResetableData.SimRoomData.ReceivedRewardChapters;
        if (BestSimulationRoomChapterId == 0 && receipts.Count == 0) return null;
        return GameData.Instance.SimulationRoomChapterTable.Values
            .Where(c => c.DifficultyId is >= 1 and <= 5 &&
                (c.Id == BestSimulationRoomChapterId ||
                 receipts.Any(r => r.Difficulty == c.DifficultyId && r.Chapter == c.Chapter)))
            .MaxBy(c => (c.DifficultyId, c.Chapter));
    }

    private void ResetDataIfNeededLocked()
    {
        bool needsSave = false;
        if (InfraCoreExp > 0)
        {
            int correctLvl = GameData.Instance.GetInfraCoreLev(InfraCoreExp);
            if (InfraCoreLvl < correctLvl)
            {
                InfraCoreLvl = correctLvl;
                needsSave = true;
            }
        }

        var infracore = GameData.Instance.GetInfracoreGrade(InfraCoreLvl);


        bool weekly = ShouldResetWeekly(), daily = ShouldResetUser();
        if ((weekly || daily) && BestRewardedSimulationChapter() is { } best)
            BestSimulationRoomChapterId = best.Id;

        // Check weekly reset
        if (weekly)
        {
            Logging.WriteLine("Resetting weekly user data...", LogType.Warning);

            LastWeeklyReset = RewardMutationScope.UtcNow;
            WeeklyResetableData = new();
            var currentSeasonData = ResetableData.SimRoomData.CurrentSeasonData;
            currentSeasonData.LatestOption = new();
            ResetableData = new()
            {
                SimRoomData = new()
                {
                    // Retain old LegacyBuffs data and currentSeason data
                    CurrentDifficulty = ResetableData.SimRoomData.CurrentDifficulty,
                    CurrentChapter = ResetableData.SimRoomData.CurrentChapter,
                    CurrentSeasonData = currentSeasonData,
                }
            };

            // Weekly stamina reset: base 2 + InfraCore bonus (FL[4] = StaminaMaxCount)
            if (infracore != null)
                Currency[CurrencyType.ContentStamina] = 2 + infracore.FunctionList[4].Function;

            needsSave = true;
        }

        // Check daily reset
        if (daily)
        {
            Logging.WriteLine("Resetting daily user data...", LogType.Warning);

            LastReset = RewardMutationScope.UtcNow;
            ResetableData = new()
            {
                SimRoomData = new()
                {
                    LegacyBuffs = ResetableData.SimRoomData.LegacyBuffs, // Retain old LegacyBuffs data
                    CurrentDifficulty = ResetableData.SimRoomData.CurrentDifficulty,
                    CurrentChapter = ResetableData.SimRoomData.CurrentChapter,
                    CurrentSeasonData = ResetableData.SimRoomData.CurrentSeasonData,
                }
            };

            DispatchResetCount = 0;
            ResetableData.DispatchCount = GetDispatchCount() + infracore.FunctionList[1].Function;
            ResetableData.DailyCounselCount[1] = GetDailyCounselLimit(infracore) ?? 3;
            GachaDailyFreePulls.Clear();
            DailyDiscountUsed = false;

            needsSave = true;
        }


        if (needsSave)
        {
            JsonDb.Save();
        }
    }
    public int GetDateDay()
    {
        // +4 每天4点重新计算 yyyyMMdd
        DateTime dateTime = DateTime.UtcNow.AddHours(4);
        return dateTime.Year * 10000 + dateTime.Month * 100 + dateTime.Day;
    }

    public int GetDispatchCount()
    {
        return EpinelPS.LobbyServer.Outpost.Dispatch.DispatchHelper.GetBaseDispatchCount(this);
    }
    public static int GenerateMsn()
    {
        long timestamp = DateTime.UtcNow.Ticks;
        int seed = (int)(timestamp & 0x7FFFFFFF) ^ (int)(timestamp >> 32);
        var random = new Random(seed);
        return random.Next(100000000, 1000000000);
    }

    /// <summary>
    /// Returns the list of characters from the user's wishlist.
    /// </summary>
    /// <param name="bannerId">Optional banner ID. This will generally always be 1</param>
    /// <returns></returns>
    public List<CharacterRecord> GetWishlistCharacters(int bannerId = 1)
    {
        return CharacterWishlist.Where(character => character.BannerId == bannerId).Select(character => GameData.Instance.CharacterTable[character.CharacterId]).ToList();
    }

    /// <summary>
    /// Used to add to the pull count. Can be used for stats, trigerring wishlist unlock, etc.
    /// </summary>
    /// <param name="bannerID"></param>
    /// <param name="pullCount"></param>
    public void AddGachaPullCount(int bannerID, int pullCount)
    {
        var premiumbanner = GameData.Instance.gachaTypes.Where(gt => gt.Value.Type == GachaPremiumType.GachaPremium).Select(gt => gt.Key).First();

        if (bannerID == premiumbanner)
        {
            AddTrigger(Trigger.GachaPremium, pullCount);
        }

        if (GachaBannerMaxPulls.ContainsKey(bannerID))
            GachaBannerMaxPulls[bannerID] = GachaBannerMaxPulls[bannerID] + pullCount;
        else
            GachaBannerMaxPulls.Add(bannerID, pullCount);
    }

    public void AddTutorialPullCount(int pullCount)
    {
        var bannerID = GameData.Instance.gachaTypes.Where(gt => gt.Value.Type == GachaPremiumType.GachaTutorial).Select(gt => gt.Key).First();
        AddGachaPullCount(bannerID, pullCount);
    }

    /// <summary>
    /// Adds pulls to the standard banner counter. Same as using  AddGachaPullCount(1, int pullCount)
    /// </summary>
    /// <param name="pullCount"></param>
    public void AddPremiumPullCount(int pullCount)
    {
        var bannerID = GameData.Instance.gachaTypes.Where(gt => gt.Value.Type == GachaPremiumType.GachaPremium).Select(gt => gt.Key).First();
        AddGachaPullCount(bannerID, pullCount);
    }

    public int GetGachaCountForType(GachaPremiumType gachaType)
    {
        var bannerIDs = GameData.Instance.gachaTypes.Where(gt => gt.Value.Type == gachaType).Select(gt => gt.Key).ToList();

        return GachaBannerMaxPulls.Where(p => bannerIDs.Contains(p.Key)).Sum(p => p.Value);
    }

    public int GetGachaTotalCount()
    {
        return GachaBannerMaxPulls.Sum(p => p.Value);
    }

    /// <summary>
    /// Adds to the pity counter for the specified banner.
    /// </summary>
    /// <param name="pityBannerID">Default to 101. Bonus Recruit</param>
    /// <param name="pullCount">Should always be one but just in case, this is customizable</param>
    public void AddPityExecuteCount(int pityBannerID = 101, int pullCount = 1)
    {
        var pityBanner = GameData.Instance.GachaPityRecords[pityBannerID];

        if (GachaPityBannerExecuteCount.ContainsKey(pityBannerID))
        {
            GachaPityBannerExecuteCount[pityBannerID] = GachaPityBannerExecuteCount[pityBannerID] + pullCount;
        }
        else
        {
            GachaPityBannerExecuteCount.Add(pityBannerID, pullCount);
        }
    }
}

public class MessengerRepairAuditEntry
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    public string Action { get; set; } = "";
    public string Note { get; set; } = "";
    public NetMessage Message { get; set; } = new();
}
