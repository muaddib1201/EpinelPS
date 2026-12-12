using System.Globalization;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;

namespace EpinelPS.LobbyServer.Event.Minigame.Mpd;

/// <summary>Mecha Patrol Drift: title data, run settlement, missions, skills, cutscenes and union ranking.</summary>
internal static class MpdService
{
    // Currency type used by EventMPDSkillTable costs and EventMPDMissionTable coin rewards.
    internal const int UpgradeCoinCurrencyType = 4;

    private static GameData Tables => GameData.Instance;

    /// <summary>Requests carry no event ID; the static data holds a single manager.</summary>
    internal static EventMPDManagerRecord_Raw Manager() =>
        Tables.EventMPDManagerTable.Values.OrderByDescending(m => m.EventId).FirstOrDefault()
        ?? throw new BadHttpRequestException("Mecha Patrol Drift data is missing", 400);

    /// <summary>Reads or mutates one player's state under the save lock. Mutations roll back if saving fails.</summary>
    internal static T Execute<T>(User user, Func<MpdData, EventMPDManagerRecord_Raw, T> action, bool save)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            if (!ReferenceEquals(JsonDb.GetUser(user.ID), user)) throw new BadHttpRequestException("Stale session", 409);
            var manager = Manager();
            user.MpdDatas.TryGetValue(manager.EventId, out var state);
            state ??= new();
            if (!save) return action(state, manager);
            return MissionProgressDelivery.Apply(user, () =>
            {
                user.MpdDatas[manager.EventId] = state;
                return action(state, manager);
            });
        }
    }

    internal static int GameDay(DateTime nowUtc) => int.Parse(
        nowUtc.AddHours(-JsonDb.Instance.ResetHourUtcTime).ToString("yyyyMMdd", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static (int Progress, bool Rewarded) Daily(MpdData state, EventMPDManagerRecord_Raw manager, DateTime nowUtc) =>
        state.DailyDay == GameDay(nowUtc)
            ? (Math.Min(state.DailyProgress, manager.DailyRewardScore), state.DailyRewarded)
            : (0, false);

    private static bool IsOpen(EventMPDManagerRecord_Raw manager, int openDay, DateTime nowUtc) =>
        nowUtc >= EventHelper.GetEventStart(manager.EventId, nowUtc).AddDays(openDay);

    private static readonly Dictionary<EventMPDConditionType, (string Code, int FallbackId)> CharacterConditions = new()
    {
        [EventMPDConditionType.MdrPlayCount] = ("MDR", 1),
        [EventMPDConditionType.MmrPlayCount] = ("MMR", 2),
        [EventMPDConditionType.MprPlayCount] = ("MPR", 3),
    };

    /// <summary>Cart that a character play-count condition refers to.</summary>
    internal static int CharacterFor(EventMPDConditionType condition)
    {
        var (code, fallback) = CharacterConditions[condition];
        return Tables.EventMPDCharacterTable.Values
            .FirstOrDefault(c => c.NameLocalkey?.Contains($"_character_{code}_", StringComparison.Ordinal) == true)?.Id ?? fallback;
    }

    internal static EventMPDConditionType? ConditionFor(int characterId) =>
        CharacterConditions.Keys.Cast<EventMPDConditionType?>().FirstOrDefault(c => CharacterFor(c!.Value) == characterId);

    internal static long Progress(MpdData state, EventMPDConditionType condition) => condition switch
    {
        EventMPDConditionType.GamePlayCount => state.TotalPlayCount,
        EventMPDConditionType.GetCoinCount => state.TotalCoin,
        EventMPDConditionType.GetFuelCount => state.TotalFuel,
        EventMPDConditionType.PointCount => state.TotalScore,
        _ when CharacterConditions.ContainsKey(condition) => state.CharacterPlayCounts.GetValueOrDefault(CharacterFor(condition)),
        _ => 0,
    };

    private static IEnumerable<EventMPDMissionRecord_Raw> Missions() => Tables.EventMPDMissionTable.Values.OrderBy(m => m.Order).ThenBy(m => m.Id);

    private static bool CanClaim(MpdData state, EventMPDManagerRecord_Raw manager, EventMPDMissionRecord_Raw mission, DateTime nowUtc) =>
        !state.ReceivedMissionIds.Contains(mission.Id) && IsOpen(manager, mission.OpenDay, nowUtc) &&
        Progress(state, mission.ConditionType) >= mission.ConditionValue;

    private static IEnumerable<NetMpdMissionData> MissionData(MpdData state) => Missions().Select(m => new NetMpdMissionData
    {
        MissionId = m.Id,
        Progress = (int)Math.Min(Progress(state, m.ConditionType), m.ConditionValue),
        IsReceived = state.ReceivedMissionIds.Contains(m.Id),
    });

    private static IEnumerable<int> SkillTypes() => Tables.EventMPDSkillTable.Values.Select(s => s.SkillType).Distinct().Order();

    private static void FillSkillLevels(MpdData state, Google.Protobuf.Collections.MapField<int, int> target)
    {
        foreach (int type in SkillTypes()) target[type] = state.SkillLevels.GetValueOrDefault(type);
    }

    private static int DefaultCharacterId() =>
        Tables.EventMPDCharacterTable.Values.OrderBy(c => c.OpenDay).ThenBy(c => c.Order).FirstOrDefault()?.Id ?? 1;

    /// <summary>Guild members ranked by their best score in this event.</summary>
    internal static List<(User Member, int Score, int Rank)> GuildRanking(User user, EventMPDManagerRecord_Raw manager)
    {
        int guildId = user.Guild.guildId ?? 0;
        if (guildId <= 0) return [];
        var scored = JsonDb.Instance.Users
            .Where(u => u.Guild.guildId == guildId)
            .Select(u => (Member: u, Score: u.MpdDatas.TryGetValue(manager.EventId, out var s) ? s.HighScore : 0))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score).ThenBy(x => x.Member.ID)
            .ToList();
        return scored.Select((x, i) => (x.Member, x.Score, i + 1)).ToList();
    }

    internal static ResEnterMpdTitle Enter(User user, MpdData state, EventMPDManagerRecord_Raw manager, DateTime nowUtc)
    {
        var (progress, rewarded) = Daily(state, manager, nowUtc);
        var mine = GuildRanking(user, manager).FirstOrDefault(r => r.Member.ID == user.ID);
        ResEnterMpdTitle response = new()
        {
            IsDailyRewarded = rewarded,
            DailyRewardProgress = progress,
            UpgradeCoin = state.UpgradeCoin,
            IsInGuild = (user.Guild.guildId ?? 0) > 0,
            UserRank = mine.Rank,
            UserScore = state.HighScore,
            LastPlayedCharacterId = state.LastPlayedCharacterId > 0 ? state.LastPlayedCharacterId : DefaultCharacterId(),
        };
        FillSkillLevels(state, response.SkillLevels);
        response.MissionDataList.AddRange(MissionData(state));
        response.CutsceneDataList.AddRange(state.Cutscenes.OrderBy(c => c.Key)
            .Select(c => new NetMpdCutsceneData { CutsceneId = c.Key, IsNew = c.Value }));
        return response;
    }

    internal static ResGetMpdRedDotData RedDot(MpdData state, EventMPDManagerRecord_Raw manager, DateTime nowUtc) => new()
    {
        IsDailyRewarded = Daily(state, manager, nowUtc).Rewarded,
        MissionRewardExists = Missions().Any(m => CanClaim(state, manager, m, nowUtc)),
    };

    internal static MpdGrade Grade(int score)
    {
        double Min(string key, double fallback) => Tables.EventMPDConfigTable.TryGetValue(key, out var row) ? row.Value : fallback;
        if (score >= Min("s_grade_min", 20000)) return MpdGrade.S;
        if (score >= Min("a_grade_min", 15000)) return MpdGrade.A;
        if (score >= Min("b_grade_min", 10000)) return MpdGrade.B;
        return MpdGrade.C;
    }

    private static int ResultCutscene(MpdData state, int characterId, bool unlockNext)
    {
        var condition = ConditionFor(characterId);
        var scenes = Tables.EventMPDCutsceneTable.Values
            .Where(c => c.ConditionType == condition && c.Id > 0)
            .OrderBy(c => c.Order).ThenBy(c => c.Id).ToList();
        if (unlockNext)
        {
            int next = scenes.FindIndex(c => !state.Cutscenes.ContainsKey(c.Id));
            if (next >= 0 && state.CharacterPlayCounts[characterId] > next)
            {
                int id = scenes[next].Id;
                state.Cutscenes[id] = true;
                return id;
            }
        }

        // GameOver always looks up a scene, even on repeats. Reuse this cart's last
        // unlocked scene without changing the player's read/unread flags.
        return scenes.LastOrDefault(c => state.Cutscenes.ContainsKey(c.Id))?.Id
            ?? throw new BadHttpRequestException("No result scene for this Mecha Patrol Drift cart", 400);
    }

    internal static ResFinishMpd Finish(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqFinishMpd req, DateTime nowUtc)
    {
        Require(Tables.EventMPDCharacterTable.TryGetValue(req.CharacterId, out var character), "Unknown Mecha Patrol Drift cart");
        Require(IsOpen(manager, character!.OpenDay, nowUtc), "Mecha Patrol Drift cart is still locked");
        Require(req.Score >= 0 && req.CoinCount >= 0 && req.FuelCount >= 0 && req.DistanceCount >= 0 && req.PlayDuration >= 0 && req.FeverCount >= 0,
            "Invalid Mecha Patrol Drift result");

        // A resend of the result that was just settled gets the same answer and pays nothing.
        string signature = GameDay(nowUtc).ToString(CultureInfo.InvariantCulture) + ":" + req.ToByteString().ToBase64();
        if (signature == state.LastFinishSignature && state.LastFinishResponse != null)
        {
            var cached = ResFinishMpd.Parser.ParseFrom(ByteString.FromBase64(state.LastFinishResponse));
            // Old saves can have a successful settlement with no scene. Never settle it again.
            if (cached.CutsceneId == 0)
            {
                cached.CutsceneId = ResultCutscene(state, req.CharacterId, unlockNext: false);
                state.LastFinishResponse = cached.ToByteString().ToBase64();
            }
            return cached;
        }

        state.TotalPlayCount++;
        state.CharacterPlayCounts[req.CharacterId] = state.CharacterPlayCounts.GetValueOrDefault(req.CharacterId) + 1;
        state.TotalCoin += req.CoinCount;
        state.TotalFuel += req.FuelCount;
        state.TotalScore += req.Score;
        state.LastPlayedCharacterId = req.CharacterId;
        state.HighScore = Math.Max(state.HighScore, req.Score);

        ResFinishMpd response = new() { Grade = Grade(req.Score) };

        int today = GameDay(nowUtc);
        if (state.DailyDay != today)
        {
            state.DailyDay = today;
            state.DailyProgress = 0;
            state.DailyRewarded = false;
        }
        state.DailyProgress = (int)Math.Min((long)state.DailyProgress + req.Score, manager.DailyRewardScore);
        if (!state.DailyRewarded && state.DailyProgress >= manager.DailyRewardScore)
        {
            state.DailyRewarded = true;
            if (manager.DailyRewardId > 0)
                response.DailyReward = RewardUtils.RegisterRewardsForUser(user, manager.DailyRewardId);
        }
        response.IsDailyRewarded = state.DailyRewarded;
        response.DailyRewardProgress = state.DailyProgress;

        response.CutsceneId = ResultCutscene(state, req.CharacterId, unlockNext: true);

        state.LastFinishSignature = signature;
        state.LastFinishResponse = response.ToByteString().ToBase64();
        return response;
    }

    internal static ResObtainMpdMissionReward ObtainMissionReward(User user, MpdData state, EventMPDManagerRecord_Raw manager, IEnumerable<int> missionIds, DateTime nowUtc)
    {
        var requested = missionIds.Distinct().ToList();
        Require(requested.All(Tables.EventMPDMissionTable.ContainsKey), "Unknown Mecha Patrol Drift mission");
        // An empty list claims everything that is ready.
        var claim = (requested.Count == 0 ? Missions() : requested.Select(id => Tables.EventMPDMissionTable[id]))
            .Where(m => CanClaim(state, manager, m, nowUtc)).ToList();

        var rewardIds = new List<int>();
        foreach (var mission in claim)
        {
            state.ReceivedMissionIds.Add(mission.Id);
            if (mission.RewardId > 0) rewardIds.Add(mission.RewardId);
            if (mission.UpgradeCurrencyType == UpgradeCoinCurrencyType) state.UpgradeCoin += mission.UpgradeCurrencyValue;
        }
        Require(rewardIds.All(Tables.RewardDataRecords.ContainsKey), "Mecha Patrol Drift reward data is missing");

        ResObtainMpdMissionReward response = new()
        {
            Reward = rewardIds.Count > 0 ? RewardUtils.RegisterRewardsForUserDou(user, rewardIds) : new NetRewardData(),
            AfterUpgradeCoin = state.UpgradeCoin,
        };
        response.MissionDataList.AddRange(MissionData(state));
        return response;
    }

    internal static ResUpgradeMpdSkill UpgradeSkill(MpdData state, EventMPDManagerRecord_Raw manager, int skillType, DateTime nowUtc)
    {
        Require(SkillTypes().Contains(skillType), "Unknown Mecha Patrol Drift skill");
        int level = state.SkillLevels.GetValueOrDefault(skillType);
        var next = Tables.EventMPDSkillTable.Values.FirstOrDefault(s => s.SkillType == skillType && s.Level == level + 1);
        Require(next != null, "Mecha Patrol Drift skill is already at its highest level");
        Require(IsOpen(manager, next!.OpenDay, nowUtc), "Mecha Patrol Drift skill level is still locked");
        Require(next.CostCurrencyType == UpgradeCoinCurrencyType && state.UpgradeCoin >= next.CostValue, "Not enough Mecha Patrol Drift upgrade coins");

        state.UpgradeCoin -= next.CostValue;
        state.SkillLevels[skillType] = level + 1;
        ResUpgradeMpdSkill response = new() { AfterUpgradeCoin = state.UpgradeCoin };
        FillSkillLevels(state, response.AfterSkillLevels);
        return response;
    }

    internal static ResResetMpdSkill ResetSkills(MpdData state)
    {
        foreach (var (type, level) in state.SkillLevels.ToList())
        {
            state.UpgradeCoin += Tables.EventMPDSkillTable.Values
                .Where(s => s.SkillType == type && s.Level >= 1 && s.Level <= level && s.CostCurrencyType == UpgradeCoinCurrencyType)
                .Sum(s => s.CostValue);
        }
        state.SkillLevels.Clear();
        ResResetMpdSkill response = new() { AfterUpgradeCoin = state.UpgradeCoin };
        FillSkillLevels(state, response.AfterSkillLevels);
        return response;
    }

    internal static ResGetMpdUnionRanking UnionRanking(User user, EventMPDManagerRecord_Raw manager)
    {
        ResGetMpdUnionRanking response = new()
        {
            UserRankingData = new NetMpdRankingData { User = LobbyHandler.CreateWholeUserDataFromDbUser(user) },
        };
        foreach (var (member, score, rank) in GuildRanking(user, manager))
        {
            var row = new NetMpdRankingData { Rank = rank, Score = score, User = LobbyHandler.CreateWholeUserDataFromDbUser(member) };
            response.RankingDataList.Add(row);
            if (member.ID == user.ID) response.UserRankingData = row;
        }
        return response;
    }

    internal static void SetCutscenesSeen(MpdData state, IEnumerable<int> cutsceneIds)
    {
        foreach (int id in cutsceneIds)
            if (state.Cutscenes.ContainsKey(id)) state.Cutscenes[id] = false;
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new BadHttpRequestException(message, 400);
    }
}
