using EpinelPS.Database;
using EpinelPS.Data;
using EpinelPS.Utils;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using CupStage = NetChampionArenaTeamSetStage;
using PhaseType = ChampionArenaScheduleType;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    internal static ResGetChampionArena ReadChampion(User owner, DateTime utc)
    {
        lock (owner)
        lock (JsonDb.SaveLock)
        {
            var world = JsonDb.Instance.Arena;
            if (world == null || JsonDb.GetUser(owner.ID) != owner || owner.IsBanned)
                return ChampionArenaAvailability.Entry();
            if (world.LastUtc > utc) utc = world.LastUtc;
            var service = new ArenaService(owner, utc, null);
            if (world.Championship is { } c)
            {
                // The first read across the reward deadline must still flush unclaimed cheers.
                if (c.ExhibitionPlayers != null && utc < ResultsEnd(c) && !SwitchLegacy(c, utc) &&
                    (utc < c.EndUtc || world.LastUtc >= c.EndUtc) &&
                    Phase(c, world.LastUtc).Index == Phase(c, utc).Index)
                    return service.ChampionEntry();
            }
            else if (utc >= FirstCalendarCup && (utc < Window(utc).Start || utc >= Window(utc).End))
                return Intermission(utc);
            else if (JsonDb.Instance.Users.Count(p => p.Arena?.SpecialJoinedUtc != null && Points(p) > 0) < 8 ||
                JsonDb.Instance.Users.Count(p => !p.IsBanned && p.ManagedNpc is { Enabled: true }) < 56)
                return ChampionArenaAvailability.Entry();
            return service.Execute(service.ChampionEntry);
        }
    }

    internal ResGetChampionArena ChampionEntry()
    {
        var end = SeasonStart(World.Season + 1);
        if (now < FirstCalendarCup && World.Championship == null && end - now >= TimeSpan.FromDays(1))
            World.Championship = SeedChampionship(now, end);
        if (World.Championship == null)
            return now >= FirstCalendarCup && (now < Window(now).Start || now >= Window(now).End)
                ? Intermission(now) : ChampionArenaAvailability.Entry();
        Cup.ExhibitionPlayers ??= ExhibitionPool(Cup);
        var p = Cup.Players.Find(p => p.Id == Viewer);
        var phase = Phase(Cup, now);
        var stage = EditingStage(phase.Type);
        var size = CheerSize(phase.Type);
        var badge = new NetChampionArenaBadgeData
        {
            Schedule = Calendar(phase.Type, phase.Start, phase.End),
            NextSchedule = phase.Index + 1 < Phases.Length
                ? Calendar(Phases[phase.Index+1].Type, phase.End,
                    phase.Index+2 < Phases.Length ? At(Cup, Phases[phase.Index+2].Hour) : ResultsEnd(Cup))
                : Cup.CalendarAnchorUtc is { } anchor ? new CupWindow(anchor).Next.Schedule
                : Cup.EndUtc >= FirstCalendarCup ? Window(Cup.EndUtc).Schedule
                : Calendar(PhaseType.Season, Cup.EndUtc, Cup.EndUtc.AddDays(14)),
            CurrentOrLastSeasonStartAt = Timestamp.FromDateTime(Cup.StartUtc),
            CanTeamSet = p != null && stage.HasValue && CanEdit(Cup, p, stage.Value),
            TeamSetStage = phase.Type >= PhaseType.TeamSet2 ? CupStage.Tournament2 :
                phase.Type >= PhaseType.TeamSet8 ? CupStage.Tournament8 : CupStage.League,
            MostLatestTeamSetSaveInfo = SaveInfo(p),
            HasUncheckedBetting = PendingCheer() != null,
            HasBetCurrentRound = size != 0 && Cup.Matches.Any(m => m.Size == size && MyCheer(m) != null),
            ChampionArenaContentsState = ChampionArenaContentsState.Success
        };
        var result = new ResGetChampionArena { Group = p?.Group ?? 0, Schedule = badge.Schedule.Clone(), BadgeData = badge,
            ChampionArenaContentsState = ChampionArenaContentsState.Success };
        if (user.Arena != null) result.AlreadyRewardIds.AddRange(user.Arena.ChampionMilestones.Order());
        return result;
    }

    private static NetChampionArenaSchedule Calendar(PhaseType type, DateTime from, DateTime until) =>
        new() { ScheduleType = type, Schedules = { new NetSchedule { OnlyOnce = new NetOnlyOnceSchedule
            { StartAt = from.Ticks, EndAt = until.Ticks } } } };

    private int ViewGroup(int requested) =>
        requested > 0 ? requested : Cup.Players.Find(p => p.Id == Viewer)?.Group ?? 1;

    private NetChampionArenaGroupUserData GroupPlayer(ChampionSeed player) => new()
    {
        UserWithLastSeasonRankCondition = ChampionUser(player, CupStage.League),
        Characters = { Lineup(player, CupStage.League).Slots.GroupBy(s => s.Round).Select(t =>
        {
            var lead = t.MaxBy(s => s.Power)!;
            return new NetRoundRepresentativeCharacter { Round = lead.Round, CharacterTableId = lead.Tid,
                Level = Cup.Level, Combat = t.Sum(s => s.Power), CostumeTableId = lead.Costume };
        }) }
    };
    internal ResGetChampionArenaGroupList Groups(int group)
    {
        int resolved = ViewGroup(group);
        var members = resolved <= 16 ? Cup.Players.Where(p => p.Group == resolved) : ExhibitionGroup(resolved);
        var list = new ResGetChampionArenaGroupList { GroupUsers = { members.Select(GroupPlayer) } };
        Logging.WriteLine($"[ChampionArena] group requested={group} resolved={resolved} members={list.GroupUsers.Count} " +
            $"phase={Phase(Cup, now).Type} representatives={list.GroupUsers.Sum(u => u.Characters.Count)}");
        return list;
    }
    internal ResGetChampionArenaGroupResultList GroupResult(int group)
    {
        int resolved = ViewGroup(group);
        var league = resolved <= 16 ? Cup : ExhibitionResults(resolved);
        return new()
        {
            User = { LeagueOrder(league, resolved).Select((p,i) => new NetChampionArenaGroupRanker
            {
                Rank = i+1, GroupUser = GroupPlayer(p), WinCount = LeagueWins(league,p.Id),
                LoseCount = league.Matches.Count(m => m.Size == 0 && m.Winner != 0 && m.Winner != p.Id && (m.Red == p.Id || m.Blue == p.Id))
            }) }
        };
    }

    private static ChampionArenaBattleType MatchType(int size) => size switch
    {
        64 => ChampionArenaBattleType.Battle64, 32 => ChampionArenaBattleType.Battle32,
        16 => ChampionArenaBattleType.Battle16, 8 => ChampionArenaBattleType.Battle8,
        4 => ChampionArenaBattleType.Battle4, 2 => ChampionArenaBattleType.Battle2,
        _ => throw new ArgumentOutOfRangeException(nameof(size))
    };
    // Eight sections, each with four first-round matches, two second-round matches and one decider.
    private static int Section(ChampionMatch m) => m.Size >= 16 ? 1 + (m.Index - 1) / (m.Size / 16) : 1;
    private NetChampionArenaMatch MatchView(ChampionMatch m) => new()
    {
        Type = MatchType(m.Size), MatchId = ByteString.CopyFrom(m.Id), RedUser = ChampionUser(Seed(Cup,m.Red), StageFor(m)),
        BlueUser = ChampionUser(Seed(Cup,m.Blue), StageFor(m)), WinnerUsn = m.Winner, IsMatch = m.Winner != 0,
        TournamentGroupId = Section(m), MatchGroupId = m.Size >= 16 ? 1 + (m.Index - 1) % (m.Size / 16) : m.Index
    };

    internal ResChampionArenaMatchList Knockout(int group)
    {
        var own = Cup.Matches.FirstOrDefault(m => m.Size == 64 && (m.Red == Viewer || m.Blue == Viewer));
        int home = own == null ? 1 : Section(own);
        int section = group is >= 1 and <= 8 ? group : home;
        var target = CheerTarget(home);
        Logging.WriteLine($"[ChampionArena] bracket section={section} cheerRound={target?.Size} cheerMatch={target?.Index}");
        return new()
        {
            TournamentGroup = section,
            Matches = { Cup.Matches.Where(m => m.Size >= 16 && Section(m) == section).Select(MatchView) },
            BettingHistory = CheerInfo(target), NonReceivedBettingHistory = PendingCheer(),
            BettingMatchGroup = target == null ? home : Section(target)
        };
    }
    internal ResChampionArenaFinalList Finals() => new()
    {
        Matches = { Cup.Matches.Where(m => m.Size is 8 or 4 or 2).Select(MatchView) },
        BettingHistory = CheerInfo(CheerTarget(null)), NonReceivedBettingHistory = PendingCheer()
    };
    internal ResChampionArenaLastMatch LastChampionMatch()
    {
        var match = Cup.Matches.LastOrDefault(m => m.Size > 0 && m.Winner != 0 && (m.Red == Viewer || m.Blue == Viewer));
        return new() { MatchId = match == null ? ByteString.Empty : ByteString.CopyFrom(match.Id) };
    }

    internal ResTopRankChampionArena ChampionRanking()
    {
        var result = new ResTopRankChampionArena();
        if (World.ChampionResults.LastOrDefault() is not { } last) return result;
        foreach (var r in last.Standings)
        {
            var total = GameData.Instance.ChampionRanks.Values.Where(t => (int)t.ConditionType == r.Condition)
                .OrderBy(t => t.Priority).FirstOrDefault(t =>
                    World.ChampionResults.Count(s => s.Standings.Any(p => p.Id == r.Id && p.Condition >= r.Condition)) >= t.ConditionValue);
            var row = new NetChampionArenaData { Rank = r.Place, User = NetWholeUserData.Parser.ParseFrom(r.Profile),
                TotalRankId = total?.Id ?? 0, CreatedAt = last.CompletedUtc.Ticks };
            result.Rankers.Add(row);
            if (r.Id == Viewer) result.UserRank = row;
        }
        return result;
    }

    private IEnumerable<NetChampionArenaReplay> Results(ChampionMatch m) => m.Rounds.Select(r =>
        ChampionReplayTrial.Attach(user, m, new NetChampionArenaReplay { Round = r.Round, RedUsn = m.Red, BlueUsn = m.Blue, WinnerUsn = r.Winner,
            LoserUsn = r.Winner == m.Red ? m.Blue : m.Red }));
    internal ResGetChampionArenaReplay RoundResults(ByteString matchId) => new() { Replays = { Results(FindMatch(matchId)) } };
    internal ResGetChampionArenaGroupReplay LeagueResults() => new()
    {
        Matches = { Cup.Matches.Where(m => m.Size == 0 && m.Winner != 0 && (m.Red == Viewer || m.Blue == Viewer))
            .Select(m => new NetChampionArenaGroupData { IsWin = m.Winner == Viewer,
                Enemy = ChampionUser(Seed(Cup, m.Red == Viewer ? m.Blue : m.Red), StageFor(m)), Replays = { Results(m) } }) }
    };
}
