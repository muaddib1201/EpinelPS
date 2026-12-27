using EpinelPS.Database;
using EpinelPS.Models.Admin;
using PhaseType = ChampionArenaScheduleType;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    private static ChampionStep Describe(ChampionSeason cup, int hour, PhaseType type)
    {
        var (round, label, action, effect) = type switch
        {
            PhaseType.TeamSet => ("小组循环赛", "队伍编成", "", ""),
            PhaseType.LeagueWait => ("小组循环赛", "战斗等待", "锁定小组阵容", "结束小组赛编队，保留选手最后保存的阵容。"),
            PhaseType.LeagueBattle => ("小组循环赛", "战斗中", "触发小组赛", "按已锁定的阵容计算16 组共 96 场比赛，生成胜负和比分。"),
            PhaseType.LeagueResult => ("小组循环赛", "结果公布", "公布小组赛结果", "按小组排名交叉配对，生成 32 场 64 强赛对阵。"),
            PhaseType.Betting64 => ("64 强赛", "应援中", "开放 64 强应援", "每人本轮可支持一位选手。沿用小组赛锁定的阵容。"),
            PhaseType.Battle64 => ("64 强赛", "战斗中", "触发 64 强赛", "截止应援，计算 32 场比赛，胜者进入 32 强。"),
            PhaseType.Battle64Result => ("64 强赛", "结果公布", "公布 64 强赛结果", "展示本轮战绩和晋级选手。"),
            PhaseType.Betting32 => ("32 强赛", "应援中", "开放 32 强应援", "每人本轮可支持一位选手。沿用小组赛锁定的阵容。"),
            PhaseType.Battle32 => ("32 强赛", "战斗中", "触发 32 强赛", "截止应援，计算 16 场比赛，胜者进入 16 强。"),
            PhaseType.Battle32Result => ("32 强赛", "结果公布", "公布 32 强赛结果", "展示本轮战绩和晋级选手。"),
            PhaseType.Betting16 => ("16 强赛", "应援中", "开放 16 强应援", "每人本轮可支持一位选手。沿用小组赛锁定的阵容。"),
            PhaseType.Battle16 => ("16 强赛", "战斗中", "触发 16 强赛", "截止应援，计算 8 场比赛，胜者进入 8 强。"),
            PhaseType.Battle16Result => ("16 强赛", "结果公布", "公布 16 强赛结果", "展示本轮战绩和晋级选手。"),
            PhaseType.TeamSet8 => ("八强赛", "队伍编成", "开放八强编队", "仅晋级八强的选手可调整阵容，保留小组赛阵容记录。"),
            PhaseType.BattleWait8 => ("八强赛", "战斗等待", "锁定八强阵容", "结束八强编队，四强赛沿用此阵容。"),
            PhaseType.Betting8 => ("八强赛", "应援中", "开放八强应援", "允许玩家选择本轮支持的选手。"),
            PhaseType.Battle8 => ("八强赛", "战斗中", "触发八强赛", "截止应援，计算 4 场比赛并生成四强对阵。"),
            PhaseType.Battle8Result => ("八强赛", "结果公布", "公布八强赛结果", "进入八强赛结果展示阶段，保留已生成的比分。"),
            PhaseType.Betting4 => ("四强赛", "应援中", "开放四强应援", "允许玩家为四强选手应援。"),
            PhaseType.Battle4 => ("四强赛", "战斗中", "触发四强赛", "截止应援，计算 2 场半决赛并确定决赛选手。"),
            PhaseType.Battle4Result => ("四强赛", "结果公布", "公布四强赛结果", "进入四强赛结果展示阶段，保留已生成的比分。"),
            PhaseType.TeamSet2 => ("决赛", "队伍编成", "开放决赛编队", "仅两位决赛选手可以调整阵容。"),
            PhaseType.BattleWait2 => ("决赛", "战斗等待", "锁定决赛阵容", "结束决赛编队，锁定两位选手的阵容。"),
            PhaseType.Betting2 => ("决赛", "应援中", "开放决赛应援", "允许玩家选择支持的决赛选手。"),
            PhaseType.Battle2 => ("决赛", "战斗中", "触发决赛并结算", "截止应援，决出冠军，写入最终排名并发放符合条件的赛季成就邮件。"),
            PhaseType.Battle2Result => ("决赛", "结果公布", "公布决赛结果", "展示本届最终排名，等待正常换季。不会重复发奖。"),
            _ => throw new ArgumentOutOfRangeException(nameof(type))
        };
        return new(round, label, action, effect, At(cup, hour),
            hour == 72 ? cup.LeagueLockedUtc.HasValue : cup.EarlyStartsUtc?.ContainsKey(hour) == true);
    }

    // A scheduled battle may already be due even if nobody has opened the game.
    // Let the admin process it separately, so the next click cannot skip its results.
    private static int? AdminTarget(ChampionSeason cup, DateTime utc, int current)
    {
        if (utc < cup.StartUtc || utc >= cup.EndUtc) return null;
        if (!cup.Settled && ((utc >= At(cup, 78) && !cup.Matches.Any(m => m.Size == 0 && m.Winner != 0)) ||
            (utc >= At(cup, 96) && !cup.Matches.Any(m => m.Size == 64)) ||
            KnockoutRounds.Any(r => utc >= At(cup, r.Hour) &&
                cup.Matches.Count(m => m.Size == r.Size && m.Winner != 0) != r.Size / 2))) return current;
        return current + 1 < Phases.Length ? current + 1 : null;
    }

    internal static ChampionArenaPage? ChampionDashboard(DateTime utc)
    {
        lock (JsonDb.SaveLock)
        {
            var world = JsonDb.Instance.Arena;
            if (world?.Championship is not { } cup) return null;
            if (utc < world.LastUtc) utc = world.LastUtc;
            int current = Phase(cup, utc).Index;
            var standings = world.ChampionResults.LastOrDefault(r => r.StartUtc == cup.StartUtc)?.Standings;
            var entrants = cup.Players.Select(p => p.Group).Distinct().Order().SelectMany(group => LeagueOrder(cup, group))
                .Select(p => new ChampionEntrant(p.Id, NetWholeUserData.Parser.ParseFrom(p.Profile).Nickname, p.Npc,
                    p.Group, LeagueWins(cup, p.Id),
                    cup.Matches.Count(m => m.Size == 0 && (m.Red == p.Id || m.Blue == p.Id) && m.Winner != 0 && m.Winner != p.Id),
                    standings?.Find(r => r.Id == p.Id)?.Place)).ToArray();
            int Cheers(ChampionMatch m, long id) => cup.Cheers.Count(b => b.Pick == id && b.Match.SequenceEqual(m.Id));
            var scores = cup.Matches.Select(m => new ChampionScore(m.Size, m.Index, m.Red, m.Blue, m.Winner,
                m.Rounds.Count(r => r.Winner == m.Red), m.Rounds.Count(r => r.Winner == m.Blue),
                Cheers(m, m.Red), Cheers(m, m.Blue), m.Rounds.ToArray(), Convert.ToHexString(m.Id))).ToArray();
            return new(cup.StartUtc, ResultsEnd(cup), utc, current, AdminTarget(cup, utc, current),
                Phases.Select(p => Describe(cup, p.Hour, p.Type)).ToArray(), entrants, scores, cup.TeamCount);
        }
    }

    internal static int ChampionPhaseCount => Phases.Length;

    internal static bool StepChampionship(DateTime utc, long seasonTicks, int current, int target)
    {
        lock (JsonDb.SaveLock)
        {
            var world = JsonDb.Instance.Arena;
            if (world?.Championship is not { } cup || cup.StartUtc.Ticks != seasonTicks) return false;
            if (utc < world.LastUtc) utc = world.LastUtc;
            if (Phase(cup, utc).Index != current || AdminTarget(cup, utc, current) != target) return false;

            return ArenaTransaction(() =>
            {
                if (target != current)
                {
                    int hour = Phases[target].Hour;
                    if (hour == 72) cup.LeagueLockedUtc = utc;
                    else (cup.EarlyStartsUtc ??= [])[hour] = utc;
                }
                AdvanceChampionship(world, utc);
                return true;
            });
        }
    }
}
