using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;
using Google.Protobuf.Collections;

namespace EpinelPS.LobbyServer.Soloraid;

public class SoloRaidHelper
{
    /// <summary>
    /// Open a solo raid
    /// </summary>
    public static int OpenSoloRaid(User user, int raidId, int raidLevel, SoloRaidType type = SoloRaidType.Normal)
    {
        lock (JsonDb.SaveLock) return OpenSoloRaidCore(user, raidId, raidLevel, type);
    }

    private static int OpenSoloRaidCore(User user, int raidId, int raidLevel, SoloRaidType type)
    {
        int activeRaid = RequirePlayable(raidId);
        if (raidId == 0) raidId = activeRaid;

        var preset = RequirePreset(raidId, raidLevel, type);
        // Use the same HP source as the leaderboard without modifying shared monster skill data.
        decimal hp = GameData.Instance.GetSoloRaidBossHp(preset);
        if (hp <= 0 || hp > long.MaxValue) throw new SoloRaidPeriodException();

        var raid = GetSoloRaidData(user, raidId, isAdd: true);
        switch (type)
        {
            case SoloRaidType.Normal:
                raid.RaidOpenCount++; // If the raid is a normal raid, increment the raid open count
                break;
            case SoloRaidType.Trial:
                raid.TrialCount++; // If the raid is a trial raid, increment the trial count
                break;
            case SoloRaidType.Practice:
                break;
            default:
                Logging.Warn($"Unknown SoloRaidType: {type}");
                break;
        }

        var level = GetSoloRaidLevelData(raid, raidLevel, type, isOpen: true);
        // Reset the level data
        if (level != null)
        {
            raid.SoloRaidLevels.Remove(level);
        }
        level = new SoloRaidLevelData
        {
            RaidLevel = raidLevel,
            Hp = (long)hp,
            Type = type,
            Status = SoloRaidStatus.Alive,
            IsClear = false,
            IsOpen = true,
        };
        raid.SoloRaidLevels.Add(level);

        user.SoloRaidData[raidId] = raid;
        return type == SoloRaidType.Trial ? raid.TrialCount : raid.RaidOpenCount;
    }

    public static void CloseSoloRaid(User user, int raidId, int raidLevel, SoloRaidType type = SoloRaidType.Normal)
    {
        lock (JsonDb.SaveLock) CloseSoloRaidCore(user, raidId, raidLevel, type);
    }

    private static void CloseSoloRaidCore(User user, int raidId, int raidLevel, SoloRaidType type)
    {
        int activeRaid = RequirePlayable(raidId);
        Logging.WriteLine($"CloseSoloRaid: raidId: {raidId}, raidLevel: {raidLevel}, type: {type}");
        if (raidId == 0) raidId = activeRaid;

        var raid = GetSoloRaidData(user, raidId, isAdd: false);
        // Reset the raid data
        if (type == SoloRaidType.Normal) raid.RaidOpenCount--; // If the raid is a normal raid, decrement the raid open count
        if (raid.RaidOpenCount < 0) raid.RaidOpenCount = 0; // If the raid open count is less than 0, set it to 0
        if (type == SoloRaidType.Trial) raid.TrialCount--;
        if (raid.TrialCount < 0) raid.TrialCount = 0;

        var level = GetSoloRaidLevelData(raid, raidLevel, type, isOpen: true);
        if (level is not null) raid.SoloRaidLevels.Remove(level); // If the level is not null, remove it from the raid data
        if (type == SoloRaidType.Trial && level is not null)
        {
            // If the raid is a trial raid and the level is not null, check if the level is the highest damage level
            // If the current level's damage is higher than the previous level, update the status and remove the old level
            level.Status = SoloRaidStatus.Kill;
            level.IsClear = true;
            level.IsOpen = false;
            var oldLevel = GetSoloRaidLevelData(raid, raidLevel, SoloRaidType.Trial, isOpen: false);
            if (oldLevel is null)
            {
                raid.SoloRaidLevels.Add(level);
            }
            else if (level.TotalDamage > oldLevel.TotalDamage)
            {
                raid.SoloRaidLevels.Remove(oldLevel);
                raid.SoloRaidLevels.Add(level);
            }
        }
        user.SoloRaidData[raidId] = raid;
        JsonDb.Save();
    }

    internal static int GetTodayNormalPlayCount(User user)
    {
        var now = DateTimeOffset.UtcNow;
        var season = SoloRaidSeasonSource.Current(now);
        if (!IsPlayable(season, 0, now)) return 0;

        lock (JsonDb.SaveLock)
        {
            // Badge polling must not perform the daily reset or create a raid record.
            if (!user.SoloRaidData.TryGetValue(season!.RaidId, out var raid) || raid.LastDateDay < user.GetDateDay())
                return 0;
            return raid.RaidOpenCount;
        }
    }

    /// <summary>
    /// Gets the user solo raid info
    /// </summary>
    public static NetUserSoloRaidInfo GetUserSoloRaidInfo(User user)
    {
        lock (JsonDb.SaveLock) return GetUserSoloRaidInfoCore(user);
    }

    private static NetUserSoloRaidInfo GetUserSoloRaidInfoCore(User user)
    {
        var season = SoloRaidSeasonSource.Current();
        if (season is null || !season.IsValid) throw new SoloRaidPeriodException();
        int SoloRaidManagerTid = season.RaidId;
        NetUserSoloRaidInfo info = new()
        {
            SoloRaidManagerTid = SoloRaidManagerTid,
            LastClearLevel = 0, // set the last clear level
            RaidOpenCount = 0, // set the raid open count
            Period = season.ToNet(),
        };

        var raidData = GetSoloRaidData(user, SoloRaidManagerTid);
        if (raidData is null) return info;
        info.RaidOpenCount = raidData.RaidOpenCount;

        int lastClearLevel = GetLastClearLevelId(user, SoloRaidManagerTid);
        info.LastClearLevel = lastClearLevel;

        var openLevelData = raidData.SoloRaidLevels.Where(r => r.IsOpen).OrderBy(x => x.RaidLevel).FirstOrDefault();
        if (openLevelData is not null) info.LastOpenRaid = new NetSoloRaid { Level = openLevelData.RaidLevel, Type = openLevelData.Type };

        info.TrialCount = raidData.TrialCount;
        if (BestCompletedTrial(user, SoloRaidManagerTid) is { } best)
            info.TrialDamage = SeasonTotal(best.TotalDamage, NormalClearHp(SoloRaidManagerTid));

        return info;
    }

    public static void SetDamage(User user, ref ResSetSoloRaidDamage response, ReqSetSoloRaidDamage req)
    {
        RequirePlayable();
        (int rewardId, int FirstRewardId, var levelData) =
            SetDamage(user, req.RaidLevel, req.Damage, req.AntiCheatBattleData.WaveId, req.AntiCheatBattleData.Characters);

        if (rewardId > 0) response.Reward = RewardUtils.RegisterRewardsForUser(user, rewardId);
        if (FirstRewardId > 0) response.FirstClearReward = RewardUtils.RegisterRewardsForUser(user, FirstRewardId);

        response.Info = new NetNormalSoloRaid
        {
            Level = req.RaidLevel,
            Hp = levelData.Hp - levelData.TotalDamage,
        };

        response.RaidJoinCount = levelData.RaidJoinCount;
        response.Status = levelData.Status;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        response.JoinData = GetJoinData(levelData);
    }

    public static void SetDamagePractice(User user, ref ResSetSoloRaidPracticeDamage response, ReqSetSoloRaidPracticeDamage req)
    {
        RequirePlayable();
        (_, _, var levelData) =
            SetDamage(user, req.RaidLevel, req.Damage, req.AntiCheatBattleData.WaveId, req.AntiCheatBattleData.Characters, SoloRaidType.Practice);

        response.Info = new NetPracticeSoloRaid
        {
            Level = req.RaidLevel,
            Hp = levelData.Hp - levelData.TotalDamage,
        };

        response.RaidJoinCount = levelData.RaidJoinCount;
        response.Status = levelData.Status;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        response.JoinData = GetJoinData(levelData);
    }

    public static void SetDamageTrial(User user, ref ResSetSoloRaidTrialDamage response, ReqSetSoloRaidTrialDamage req)
    {
        RequirePlayable();
        var battle = req.AntiCheatBattleData;
        (_, _, var levelData) = SetDamage(user, req.RaidLevel, req.Damage, battle?.WaveId ?? 0,
            battle?.Characters ?? [], SoloRaidType.Trial, req.Team, req.BattleResult);

        response.Info = new NetTrialSoloRaid
        {
            Level = req.RaidLevel,
            Damage = levelData.TotalDamage,
        };

        response.RaidJoinCount = levelData.RaidJoinCount;
        response.Status = levelData.Status;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        response.JoinData = GetJoinData(levelData);
    }

    public static void GetLevelInfo(User user, ref ResGetLevelSoloRaid response, int raidLevel)
    {
        response.PeriodResult = GetPeriodResult();
        if (response.PeriodResult != SoloRaidPeriodResult.Success) return;
        int raidId = GetRaidId();

        response.PeriodResult = SoloRaidPeriodResult.Success;
        var raidData = GetSoloRaidData(user, raidId, isAdd: false);
        var levelData = GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Normal, true);
        if (levelData is null) return;

        response.Raid = new NetNormalSoloRaid
        {
            Level = raidLevel,
            Hp = levelData.Hp - levelData.TotalDamage,
        };
        response.RaidJoinCount = levelData.RaidJoinCount;
        response.JoinData = GetJoinData(levelData);
    }

    public static void GetLevelPracticeInfo(User user, ref ResGetLevelPracticeSoloRaid response, int raidLevel)
    {
        response.PeriodResult = GetPeriodResult();
        if (response.PeriodResult != SoloRaidPeriodResult.Success) return;
        int raidId = GetRaidId();

        response.PeriodResult = SoloRaidPeriodResult.Success;
        var raidData = GetSoloRaidData(user, raidId, isAdd: false);
        var levelData = GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Practice, true);
        if (levelData is null) return;

        response.Raid = new NetPracticeSoloRaid
        {
            Level = raidLevel,
            Hp = levelData.Hp - levelData.TotalDamage,
        };
        response.RaidJoinCount = levelData.RaidJoinCount;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        response.JoinData = GetJoinData(levelData);
    }

    public static void GetLevelTrialInfo(User user, ref ResGetLevelTrialSoloRaid response, int raidLevel)
    {
        response.PeriodResult = GetPeriodResult();
        if (response.PeriodResult != SoloRaidPeriodResult.Success) return;
        int raidId = GetRaidId();

        response.PeriodResult = SoloRaidPeriodResult.Success;
        var raidData = GetSoloRaidData(user, raidId, isAdd: false);
        var levelData = GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Trial, true);
        if (levelData is null) return;

        response.Raid = new NetTrialSoloRaid
        {
            Level = raidLevel,
            Damage = levelData.TotalDamage,
        };
        response.RaidJoinCount = levelData.RaidJoinCount;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        response.JoinData = GetJoinData(levelData);
    }

    public static void GetSoloRaidLog(User user, ref ResGetSoloRaidLogs response, int raidId, int raidLevel)
    {
        // ResGetSoloRaidLogs Fields:
        //  RepeatedField<NetSoloRaidLog> Logs
        //  SoloRaidBanResult BanResult
        //  RepeatedField<NetSoloRaidLog> PracticeLogs
        // NetSoloRaidLog Fields:
        //  long Damage
        //  RepeatedField<NetSoloRaidTeamCharacter> Team
        //  bool Kill
        // NetSoloRaidTeamCharacter Fields:
        //  int Slot
        //  int Tid
        //  int Lv
        //  int Combat
        //  int CostumeId

        if (raidId == 0) raidId = GetRaidId();
        var raidData = GetSoloRaidData(user, raidId);
        var levelData = GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Normal);
        if (levelData is not null && levelData.Logs.Count > 0)
        {
            response.Logs.AddRange(levelData.Logs.Select(x => x.ToNet()));
        }
        levelData = GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Normal, true);
        if (levelData is not null && levelData.Logs.Count > 0)
        {
            response.Logs.AddRange(levelData.Logs.Select(x => x.ToNet()));
        }

        var practiceLevelData = GetSoloRaidLevelData(raidData, raidLevel, type: SoloRaidType.Practice);
        if (practiceLevelData is not null && practiceLevelData.Logs.Count > 0)
        {
            response.PracticeLogs.AddRange(practiceLevelData.Logs.Select(x => x.ToNet()));
        }
        practiceLevelData = GetSoloRaidLevelData(raidData, raidLevel, type: SoloRaidType.Practice, true);
        if (practiceLevelData is not null && practiceLevelData.Logs.Count > 0)
        {
            response.PracticeLogs.AddRange(practiceLevelData.Logs.Select(x => x.ToNet()));
        }
    }

    public static void GetSoloRaidRanking(User user, ref ResGetSoloRaidRanking response)
    {
        // The battle mutations below share this lock so a query sees a complete result.
        lock (JsonDb.SaveLock)
        {
            int raidId = GetRaidId();
            var ranked = JsonDb.Instance.Users.Where(u => !u.IsBanned)
                .Select(u => (User: u, Damage: BestCompletedTrial(u, raidId)?.TotalDamage ?? 0))
                .Where(r => r.Damage > 0)
                .OrderByDescending(r => r.Damage).ThenBy(r => r.User.ID).ToList();

            long normalHp = ranked.Count == 0 ? 0 : NormalClearHp(raidId);
            response.Rankings.Clear();
            for (int i = 0; i < ranked.Count; i++)
            {
                var entry = ranked[i];
                response.Rankings.Add(new NetSoloRaidRankingData
                {
                    Ranking = i + 1,
                    Damage = SeasonTotal(entry.Damage, normalHp),
                    User = RankingProfile(entry.User),
                });
            }
            response.TotalUserCount = ranked.Count;
            response.BanResult = user.IsBanned ? SoloRaidBanResult.Banned : SoloRaidBanResult.Success;
            response.User = response.Rankings.FirstOrDefault(r => r.User.Usn == (long)user.ID)?.Clone()
                ?? new NetSoloRaidRankingData { User = RankingProfile(user) };
        }
    }

    private static NetWholeUserData RankingProfile(User user)
    {
        using var db = GameContext.CreateNew();
        return RankingProfile(user, db.Users.Find(user.ID)?.Nickname ?? "Player");
    }

    internal static NetWholeUserData RankingProfile(User user, string nickname)
    {
        // Reading a leaderboard must not refresh guild activity.
        string guildName = user.Guild.guildId is { } guildId && JsonDb.Instance.Guilds.TryGetValue(guildId, out var guild)
            ? guild.Data.Name : "";
        return new NetWholeUserData
        {
            Usn = (long)user.ID,
            Nickname = nickname,
            Lv = user.userPointData.UserLevel,
            Frame = user.ProfileFrame,
            Icon = user.ProfileIconId,
            IconPrism = user.ProfileIconIsPrism,
            UserTitleId = user.TitleId,
            UserTitleDisplayData = new(),
            GuildName = guildName,
            LastActionAt = user.ManagedNpc?.LastActionUtc.Ticks ?? DateTimeOffset.UtcNow.Ticks,
            Server = 1001,
        };
    }

    private static SoloRaidLevelData? BestCompletedTrial(User user, int raidId)
    {
        // GetSoloRaidData resets daily attempts; reading a leaderboard or its squads must not.
        if (!user.SoloRaidData.TryGetValue(raidId, out var raid)) return null;
        return raid.SoloRaidLevels.Where(r => r.RaidLevel == 8 && r.Type == SoloRaidType.Trial &&
            r.IsClear && !r.IsOpen && r.TotalDamage > 0).MaxBy(r => r.TotalDamage);
    }

    // The overview and ranking carry a season total. Their challenge readouts deduct the normal-stage HP.
    internal static long SeasonTotal(long challengeDamage, long normalHp) =>
        challengeDamage > long.MaxValue - normalHp ? long.MaxValue : challengeDamage + normalHp;

    private static long NormalClearHp(int raidId)
    {
        var data = GameData.Instance;
        if (!data.SoloRaidManagerTable.TryGetValue(raidId, out var manager))
            throw new InvalidDataException($"Missing Solo Raid manager {raidId} for the season score.");
        var stages = data.SoloRaidPresetTable.Values
            .Where(p => p.PresetGroupId == manager.MonsterPreset && p.DifficultyType == DifficultyType.Common)
            .OrderBy(p => p.WaveOrder).ToArray();
        if (stages.Length != 7)
            throw new InvalidDataException($"Solo Raid {raidId} has {stages.Length} normal stages instead of seven.");

        decimal total = 0;
        for (int i = 0; i < stages.Length; i++)
        {
            decimal hp = data.GetSoloRaidBossHp(stages[i]);
            if (stages[i].WaveOrder != i + 1 || hp <= 0)
                throw new InvalidDataException($"Missing normal boss HP for Solo Raid {raidId}, stage {i + 1}.");
            total += hp;
        }
        if (total > long.MaxValue)
            throw new InvalidDataException($"Normal boss HP for Solo Raid {raidId} exceeds the season score field.");
        return (long)total;
    }

    internal static ResGetSoloRaidRankerSquad GetRankerSquad(User viewer, long targetUsn, int raidId)
    {
        lock (JsonDb.SaveLock)
        {
            if (viewer.IsBanned) return new() { BanResult = SoloRaidBanResult.Banned };

            ResGetSoloRaidRankerSquad response = new();
            if (targetUsn <= 0 || JsonDb.GetUser((ulong)targetUsn) is not { IsBanned: false } target)
                return response;

            if (raidId == 0) raidId = CurrentRaidId() ?? 0;
            if (raidId > 0 && BestCompletedTrial(target, raidId) is { } best)
                response.Logs.AddRange(best.Logs.Select(log => log.ToNet()));
            return response;
        }
    }

    public static void FastBattle(User user, ref ResFastBattleSoloRaid response, int raidId, int raidLevel, int clearCount)
    {
        lock (JsonDb.SaveLock) FastBattleCore(user, ref response, raidId, raidLevel, clearCount);
    }

    private static void FastBattleCore(User user, ref ResFastBattleSoloRaid response, int raidId, int raidLevel, int clearCount)
    {
        int activeRaid = RequirePlayable(raidId);
        if (raidId == 0) raidId = activeRaid;
        var preset = RequirePreset(raidId, raidLevel, SoloRaidType.Normal);
        var raidData = GetSoloRaidData(user, raidId);
        int limit = int.TryParse(GameData.Instance.GameSettings.GetValueOrDefault("SoloRaidEnterCount")?.Value, out int count)
            ? count : 3;
        if (raidData is null || clearCount <= 0 || clearCount > limit - raidData.RaidOpenCount ||
            GetSoloRaidLevelData(raidData, raidLevel, SoloRaidType.Normal) is not { IsClear: true })
            throw new SoloRaidPeriodException();
        raidData.RaidOpenCount += clearCount;
        response.PeriodResult = SoloRaidPeriodResult.Success;
        NetRewardData reward = new();
        for (int i = 0; i < clearCount; i++)
            reward.MergeFrom(RewardUtils.RegisterRewardsForUser(user, preset.RewardId));
        response.Reward = reward;
        response.RaidOpenCount = raidData.RaidOpenCount;

        JsonDb.Save();
    }


    public static (int rewardId, int FirstRewardId, SoloRaidLevelData levelData)
        SetDamage(User user, int raidLevel, long damage, int waveId,
            RepeatedField<NetAntiCheatCharacter> characters, SoloRaidType type = SoloRaidType.Normal,
            int team = 0, int battleResult = 0)
    {
        lock (JsonDb.SaveLock) return SetDamageCore(user, raidLevel, damage, waveId, characters, type, team, battleResult);
    }

    private static (int rewardId, int FirstRewardId, SoloRaidLevelData levelData)
        SetDamageCore(User user, int raidLevel, long damage, int waveId,
            RepeatedField<NetAntiCheatCharacter> characters, SoloRaidType type, int team, int battleResult)
    {
        int raidId = RequirePlayable();
        int rewardId = 0;
        int FirstRewardId = 0;
        // Damage packets carry no raid ID. Never create a fresh season's run from a late old packet.
        if (!user.SoloRaidData.TryGetValue(raidId, out var savedRaid)) throw new SoloRaidPeriodException();
        var levelData = GetSoloRaidLevelData(savedRaid, raidLevel, type, isOpen: true);
        if (levelData is null) throw new SoloRaidPeriodException();
        var preset = RequirePreset(raidId, raidLevel, type);
        if (waveId != 0 && waveId != preset.Wave) throw new SoloRaidPeriodException();
        if (type == SoloRaidType.Trial)
        {
            // Retry and maintenance report partial damage before a replacement battle.
            // Acknowledge them with the current progress, without consuming a squad.
            if (battleResult is 4 or 6) return (0, 0, levelData);
            if (team is < 1 or > 5 || characters.Count == 0 || damage < 0 ||
                characters.Any(c => c.CharacterSpec == null || c.Csn <= 0))
                throw new SoloRaidPeriodException();

            // Check inside the save lock. Character IDs also protect runs saved before
            // team numbers were persisted, and prevent reusing a squad in another slot.
            if (levelData.Logs.Any(log => log.TeamNumber == team ||
                log.Team.Any(used => characters.Any(c => c.Csn == used.Csn))))
                return (0, 0, levelData);
        }
        var raidData = GetSoloRaidData(user, raidId, isAdd: false)!;
        var oldLevel = GetSoloRaidLevelData(raidData, raidLevel, type, isOpen: false);

        raidData.SoloRaidLevels.Remove(levelData);

        levelData.TotalDamage += damage;
        levelData.RaidJoinCount++;

        if (type == SoloRaidType.Trial || raidLevel == 8)
        {
            if (levelData.RaidJoinCount == 5)
            {
                levelData.Status = SoloRaidStatus.Kill;
                levelData.IsClear = true;
                levelData.IsOpen = false;
            }
            else
            {
                levelData.Status = SoloRaidStatus.Alive;
            }
        }
        else if (levelData.TotalDamage >= levelData.Hp)
        {
            levelData.TotalDamage = levelData.Hp;
            levelData.Status = SoloRaidStatus.Kill;
            if (type == SoloRaidType.Normal)
            {
                rewardId = preset.RewardId;
                FirstRewardId = oldLevel is null ? preset.FirstClearRewardId : 0;
            }

            levelData.IsClear = true;
            levelData.IsOpen = false;
        }
        else
        {
            levelData.Status = SoloRaidStatus.Alive;
        }

        SoloRaidLogData logData = new()
        {
            TeamNumber = type == SoloRaidType.Trial ? team : 0,
            Damage = damage,
            Kill = levelData.Status == SoloRaidStatus.Kill,
        };

        foreach (var item in characters)
        {
            int costumeId = user.Characters.FirstOrDefault(c => c.Tid == item.Tid)?.CostumeId ?? 0;
            logData.Team.Add(new TeamCharacterData
            {
                Slot = item.Slot,
                Tid = item.Tid,
                Csn = item.Csn,
                Lv = item.CharacterSpec.Level,
                Combat = (int)item.CharacterSpec.Combat,
                CostumeId = costumeId,
            });
        }

        levelData.Logs.Add(logData);

        // Finishing five teams must retain the best result and its original squads.
        // Still return this run's levelData so the settlement shows the actual run damage.
        bool keepTrialBest = type == SoloRaidType.Trial && !levelData.IsOpen &&
            oldLevel is not null && oldLevel.TotalDamage >= levelData.TotalDamage;
        if (!levelData.IsOpen && oldLevel is not null && !keepTrialBest)
        {
            raidData.SoloRaidLevels.Remove(oldLevel);
        }
        // If the level is not open and join count is 5, do not add to levels
        if (!keepTrialBest && !(levelData.RaidJoinCount == 5 && levelData.IsOpen))
        {
            raidData.SoloRaidLevels.Add(levelData);
        }
        user.SoloRaidData[raidId] = raidData;

        return (rewardId, FirstRewardId, levelData);
    }

    public static NetSoloRaidJoinData GetJoinData(SoloRaidLevelData? levelData)
    {
        var joinData = new NetSoloRaidJoinData();
        if (levelData is null || levelData.Logs.Count <= 0) return joinData;
        foreach (var item in levelData.Logs)
        {
            joinData.CsnList.AddRange(item.Team.Select(l => l.Csn));
        }

        return joinData;
    }

    /// <summary>
    /// Gets the solo raid data for the user
    /// </summary>
    public static SoloRaidInfo? GetSoloRaidData(User user, int raidId, bool isAdd = false)
    {
        // Get the solo raid data for the raidId, if not found, isAdd is true, create a new one
        if (!user.SoloRaidData.TryGetValue(raidId, out var raidData))
        {
            raidData = new() { RaidId = raidId, LastDateDay = user.GetDateDay() };
            if (isAdd) user.SoloRaidData.TryAdd(raidId, raidData);
            return isAdd ? raidData : null;
        }

        ResetOpenCount(user, ref raidData);
        return raidData;
    }

    /// <summary>
    /// Gets the last clear level id 
    /// </summary>
    public static int GetLastClearLevelId(User user, int raidId)
    {
        var raidData = GetSoloRaidData(user, raidId, isAdd: false);
        if (raidData is null || !raidData.SoloRaidLevels.Where(r => r.IsClear && r.Type == SoloRaidType.Normal).Any()) return 0;
        return raidData.SoloRaidLevels.Where(r => r.IsClear && r.Type == SoloRaidType.Normal).Max(r => r.RaidLevel);
    }

    public static SoloRaidLevelData? GetSoloRaidLevelData(SoloRaidInfo raidData, int raidLevel, SoloRaidType type, bool isOpen = false)
    {
        return raidData.SoloRaidLevels.FirstOrDefault(r => r.RaidLevel == raidLevel && r.Type == type && r.IsOpen == isOpen);
    }

    public static void ResetOpenCount(User user, ref SoloRaidInfo? raidData)
    {
        if (raidData is null) return;
        int newDateDay = user.GetDateDay();
        if (newDateDay <= raidData.LastDateDay) return;
        Logging.WriteLine($"Reset OpenCount: LastDateDay: {raidData.LastDateDay}, NewDateDay: {newDateDay}, Old: {raidData.RaidOpenCount}, New: 0 ", LogType.Warning);
        raidData.LastDateDay = newDateDay;
        raidData.RaidOpenCount = 0;
        raidData.TrialCount = 0;
    }

    /// <summary>
    /// Gets the solo raid period data
    /// </summary>
    /// <returns></returns>
    public static NetSoloRaidPeriodData GetSoloRaidPeriod()
    {
        var season = SoloRaidSeasonSource.Current();
        if (season is null || !season.IsValid) throw new SoloRaidPeriodException();
        return season.ToNet();
    }

    public static SoloRaidPeriodResult GetPeriodResult(int raidId = 0, DateTimeOffset? utcNow = null)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        return IsPlayable(SoloRaidSeasonSource.Current(now), raidId, now)
            ? SoloRaidPeriodResult.Success : SoloRaidPeriodResult.Failure;
    }

    private static bool IsPlayable(SoloRaidSeasonConfig? season, int raidId, DateTimeOffset now)
    {
        return season is not null && season.IsValid &&
               (raidId == 0 || raidId == season.RaidId) &&
               SoloRaidSeasonSource.IsAvailable(season.RaidId) && now >= season.StartAt && now < season.EndAt;
    }

    private static int RequirePlayable(int raidId = 0)
    {
        var now = DateTimeOffset.UtcNow;
        var season = SoloRaidSeasonSource.Current(now);
        if (!IsPlayable(season, raidId, now)) throw new SoloRaidPeriodException();
        return season!.RaidId;
    }

    private static SoloRaidPresetRecord RequirePreset(int raidId, int level, SoloRaidType type)
    {
        var data = GameData.Instance;
        if (!data.SoloRaidManagerTable.TryGetValue(raidId, out var manager)) throw new SoloRaidPeriodException();
        var preset = data.SoloRaidPresetTable.Values.FirstOrDefault(p =>
            p.PresetGroupId == manager.MonsterPreset && p.WaveOrder == level);
        if (preset is null || (type == SoloRaidType.Normal && preset.DifficultyType != DifficultyType.Common) ||
            (type == SoloRaidType.Trial && preset.DifficultyType != DifficultyType.Trial))
            throw new SoloRaidPeriodException();
        return preset;
    }

    private static int? CurrentRaidId()
    {
        var season = SoloRaidSeasonSource.Current();
        if (season is null || !season.IsValid || !GameData.Instance.SoloRaidManagerTable.ContainsKey(season.RaidId))
            return null;
        return season.RaidId;
    }

    public static int GetRaidId() => CurrentRaidId() ?? throw new SoloRaidPeriodException();
}
