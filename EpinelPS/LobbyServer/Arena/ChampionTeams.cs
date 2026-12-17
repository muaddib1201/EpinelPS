using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using CupStage = NetChampionArenaTeamSetStage;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    private long Viewer => (long)user.ID;
    private ChampionSeason Cup => World.Championship ?? throw new BadHttpRequestException("No active championship.", 409);
    private static ChampionSeed Seed(ChampionSeason cup, long id) =>
        cup.Players.FirstOrDefault(p => p.Id == id) ?? throw new BadHttpRequestException("Unknown entrant.", 404);
    private static ChampionLineup Lineup(ChampionSeed seed, CupStage stage) =>
        seed.Lineups.Last(l => l.Stage <= (int)stage);

    private ChampionSeason? SeedChampionship(DateTime start, DateTime end, DateTime? calendarAnchor = null)
    {
        var rule = GameData.Instance.ChampionRules.Values.FirstOrDefault();
        var cup = new ChampionSeason { StartUtc = start, EndUtc = end, CalendarAnchorUtc = calendarAnchor,
            Rules = ChampionBattle.SeasonRules,
            Level = rule?.CharacterLv is > 0 and <= 1000 ? rule.CharacterLv : 400,
            TeamCount = rule?.TeamCount == 3 ? 3 : 5 };
        var entrants = Participants(true).Where(u => u.Arena!.SpecialJoinedUtc <= start && Points(u) > 0)
            .OrderByDescending(Points).ThenBy(u => u.Arena!.SpecialRank).ThenBy(u => u.ID).Take(8);
        foreach (var u in entrants)
        {
            var lineup = AutoLineup(u, cup);
            if (lineup == null)
            {
                Logging.Warn("[ChampionArena] A qualifier cannot field five complete teams. Keeping the tournament closed.");
                return null;
            }
            int seed = cup.Players.Count + 1;
            var profile = LobbyHandler.CreateWholeUserDataFromDbUser(u);
            profile.TeamCombat = lineup.Slots.Sum(c => c.Power);
            var previous = World.ChampionResults.LastOrDefault()?.Standings.Find(r => r.Id == (long)u.ID);
            cup.Players.Add(new ChampionSeed { Id = (long)u.ID, Seed = seed, Group = seed is 1 or 4 or 5 or 8 ? 1 : 2,
                Npc = u.ManagedNpc != null, Points = Points(u), LastFinish = previous?.Condition ?? 0,
                Profile = profile.ToByteArray(), Lineups = [lineup] });
            if (cup.Players.Count == 8)
            {
                cup.ExhibitionPlayers = ExhibitionPool(cup);
                if (!AddNpcGroups(cup))
                {
                    Logging.Warn("[ChampionArena] Not enough distinct NPC squads for the 64-player field.");
                    return null;
                }
                return cup;
            }
        }
        return null;
    }

    // inventory is null for seasons that started before upgrades were part of a lineup.
    private static ChampionSlot Snapshot(User owner, CharacterModel c, int level, int round, int slot, CombatBuild.Inventory? inventory)
    {
        var row = GameData.Instance.CharacterTable[c.Tid];
        var training = new CupTraining(c.Grade, c.Skill1Lvl, c.Skill2Lvl, c.UltimateLevel);
        var build = inventory?.Freeze(c);
        int power = build == null ? FormulaUtils.CalculateCP(owner, c.Csn, level)
            : CombatBuild.LevelStats(row, level) == null ? 0 : CombatBuild.Stats(row, level, training, build).Power;
        return new(round, slot, c.Csn, c.Tid, c.CostumeId, power, (int)row.UseBurstSkill) { Training = training, Build = build };
    }

    private static CombatBuild.Inventory? Upgrades(User owner, ChampionSeason cup) =>
        cup.Rules >= ChampionBattle.BuildRules ? new(owner) : null;

    private static ChampionLineup? AutoLineup(User owner, ChampionSeason cup)
    {
        var upgrades = Upgrades(owner, cup);
        var pool = owner.Characters.Where(c => GameData.Instance.CharacterTable.ContainsKey(c.Tid))
            .Select(c => Snapshot(owner, c, cup.Level, 0, 0, upgrades)).Where(c => c.Power > 0)
            .OrderByDescending(c => c.Power).ThenBy(c => c.Csn)
            .DistinctBy(c => GameData.Instance.CharacterTable[c.Tid].NameCode).ToList();
        if (pool.Count < 5 * cup.TeamCount) return null;
        var squads = Enumerable.Range(0, cup.TeamCount).Select(_ => new List<ChampionSlot>()).ToList();
        // Distribute burst stages first; balance the remaining slots by accumulated combat.
        foreach (var step in new[] { BurstStep.Step1, BurstStep.Step2, BurstStep.Step3 })
            foreach (var team in squads.OrderBy(t => t.Sum(c => c.Power)))
            {
                var c = pool.Find(x => x.Burst == (int)step);
                if (c == null) break;
                team.Add(c);
                pool.Remove(c);
            }
        while (squads.Any(t => t.Count < 5))
        {
            var team = squads.Where(t => t.Count < 5).MinBy(t => t.Sum(c => c.Power))!;
            team.Add(pool[0]);
            pool.RemoveAt(0);
        }
        return new(0, null, squads.SelectMany((team, r) => team.Select((c, s) => c with { Round = r + 1, Slot = s + 1 })).ToList());
    }

    internal static void IncludeChampionTeam(User owner, Google.Protobuf.Collections.RepeatedField<NetUserTeamData> teams)
    {
        lock (JsonDb.SaveLock)
        {
            var player = JsonDb.Instance.Arena?.Championship?.Players.Find(p => p.Id == (long)owner.ID);
            if (player == null) return;
            var data = new NetUserTeamData { Type = (int)TeamType.ChampionArena, LastContentsTeamNumber = 1 };
            foreach (var round in player.Lineups.Last().Slots.GroupBy(s => s.Round))
                data.Teams.Add(new NetTeamData { TeamNumber = round.Key,
                    Slots = { round.Select(s => new NetTeamSlot { Slot = s.Slot, Value = s.Csn }) } });
            var old = teams.FirstOrDefault(t => t.Type == data.Type);
            if (old != null) teams.Remove(old);
            teams.Add(data);
        }
    }

    internal ResSetChampionArenaTeam SetChampionTeams(ReqSetChampionArenaTeam req)
    {
        var player = Cup.Players.Find(p => p.Id == Viewer);
        var stage = EditingStage(Phase(Cup, now).Type);
        if (player == null || !stage.HasValue || !CanEdit(Cup, player, stage.Value))
            throw new BadHttpRequestException("Roster editing closed.", 403);
        if (req.Type != (int)TeamType.ChampionArena || req.Teams.Count != Cup.TeamCount ||
            !req.Teams.Select(t => t.TeamNumber).Order().SequenceEqual(Enumerable.Range(1, Cup.TeamCount)))
            throw new BadHttpRequestException("Invalid championship team numbers.", 400);
        var names = new HashSet<int>();
        var upgrades = Upgrades(user, Cup);
        var roster = new List<ChampionSlot>();
        foreach (var team in req.Teams.OrderBy(t => t.TeamNumber))
        {
            if (!team.Slots.Select(s => s.Slot).Order().SequenceEqual(Enumerable.Range(1, 5)))
                throw new BadHttpRequestException("Five ordered slots required.", 400);
            foreach (var slot in team.Slots.OrderBy(s => s.Slot))
            {
                var c = user.GetCharacterBySerialNumber(slot.Value);
                if (slot.ValueType != 0 || c == null || !GameData.Instance.CharacterTable.TryGetValue(c.Tid, out var row)
                    || !names.Add(row.NameCode)) throw new BadHttpRequestException("Use distinct owned characters.", 400);
                roster.Add(Snapshot(user, c, Cup.Level, team.TeamNumber, slot.Slot, upgrades));
            }
        }
        player.Lineups.RemoveAll(t => t.Stage == (int)stage.Value);
        player.Lineups.Add(new((int)stage.Value, now, roster));
        return new() { Type = req.Type, Teams = { req.Teams }, MostLatestTeamSetSaveInfo = SaveInfo(player) };
    }

    private static NetChampionArenaTeamSetSaveInfo? SaveInfo(ChampionSeed? seed) =>
        seed?.Lineups.LastOrDefault(t => t.SavedUtc.HasValue) is { } t
            ? new() { Stage = (CupStage)t.Stage, SavedAt = Timestamp.FromDateTime(t.SavedUtc!.Value) } : null;

    private static NetChampionArenaUser ChampionUser(ChampionSeed seed, CupStage stage)
    {
        var profile = NetWholeUserData.Parser.ParseFrom(seed.Profile);
        profile.TeamCombat = Lineup(seed, stage).Slots.Sum(s => s.Power);
        return new() { User = profile, LastSeasonRankCondition = (NetChampionArenaUser.Types.ChampionArenaSeasonRankCondition)seed.LastFinish };
    }

    internal ResGetChampionArenaProfile ChampionProfile(ReqGetChampionArenaProfile req)
    {
        if (!System.Enum.IsDefined(req.Stage)) throw new BadHttpRequestException("Unknown roster stage.",400);
        var id = req.Usn == 0 ? Viewer : req.Usn;
        var player = Cup.Players.Find(p => p.Id == id) ?? Cup.ExhibitionPlayers?.Find(p => p.Id == id)
            ?? throw new BadHttpRequestException("Unknown championship profile.", 404);
        var result = new ResGetChampionArenaProfile { UserWithLastSeasonRankCondition = ChampionUser(player, req.Stage) };
        foreach (var team in Lineup(player, req.Stage).Slots.GroupBy(c => c.Round))
            result.Teams.Add(new NetChampionArenaTeamData { Round = team.Key,
                Slots = { team.Select(c => new NetChampionArenaTeamSlot { Tid = c.Tid, Lv = Cup.Level,
                    Slot = c.Slot, CostumeId = c.Costume, Combat = c.Power }) } });
        return result;
    }
}
