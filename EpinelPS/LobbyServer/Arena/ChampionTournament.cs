using System.Security.Cryptography;
using System.Text;
using System.Buffers.Binary;
using EpinelPS.Data;
using EpinelPS.Database;
using CupStage = NetChampionArenaTeamSetStage;
using PhaseType = ChampionArenaScheduleType;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    // Hours within a 14-day season. Scale the first partial season to the existing reset.
    private static readonly (int Hour, PhaseType Type)[] Phases =
    [
        (0, PhaseType.TeamSet), (72, PhaseType.LeagueWait), (78, PhaseType.LeagueBattle),
        (96, PhaseType.LeagueResult), (120, PhaseType.TeamSet8), (168, PhaseType.BattleWait8),
        (174, PhaseType.Betting8), (192, PhaseType.Battle8), (193, PhaseType.Battle8Result),
        (216, PhaseType.Betting4), (240, PhaseType.Battle4), (241, PhaseType.Battle4Result),
        (264, PhaseType.TeamSet2), (288, PhaseType.BattleWait2), (294, PhaseType.Betting2),
        (312, PhaseType.Battle2), (313, PhaseType.Battle2Result)
    ];

    private static DateTime At(ChampionSeason cup, int hour)
    {
        var scheduled = cup.StartUtc.AddTicks((cup.EndUtc - cup.StartUtc).Ticks * hour / 336);
        DateTime? early = hour == 72 ? cup.LeagueLockedUtc : cup.EarlyStartsUtc?.GetValueOrDefault(hour);
        return early is { } start && start >= cup.StartUtc && start < scheduled ? start : scheduled;
    }
    private static (PhaseType Type, DateTime Start, DateTime End, int Index) Phase(ChampionSeason cup, DateTime utc)
    {
        int i = Math.Max(0, Array.FindLastIndex(Phases, p => At(cup, p.Hour) <= utc));
        return (Phases[i].Type, At(cup, Phases[i].Hour), i + 1 < Phases.Length ? At(cup, Phases[i+1].Hour) : cup.EndUtc, i);
    }

    private static CupStage? EditingStage(PhaseType type) => type switch
    {
        PhaseType.TeamSet => CupStage.League, PhaseType.TeamSet8 => CupStage.Tournament8,
        PhaseType.TeamSet2 => CupStage.Tournament2, _ => null
    };
    private static bool CanEdit(ChampionSeason cup, ChampionSeed p, CupStage stage) =>
        stage != CupStage.Tournament2 || cup.Matches.Any(m => m.Size == 2 && (m.Blue == p.Id || m.Red == p.Id));
    private static int CheerSize(PhaseType type) => type switch
    {
        PhaseType.Betting8 => 8, PhaseType.Betting4 => 4, PhaseType.Betting2 => 2, _ => 0
    };

    private static void Pair(ChampionSeason cup, int size, long red, long blue)
    {
        int i = cup.Matches.Count(m => m.Size == size) + 1;
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"cup/{cup.StartUtc.Ticks}/{size}/{i}/{red}/{blue}")));
        cup.Matches.Add(new() { Size = size, Index = i, Red = red, Blue = blue, Id = bytes[..16] });
    }

    // Local best-of-five approximation. Each team's power, burst coverage and a stable
    // match-specific variation decide its round, never the bettor, request order or account type.
    private static int EffectivePower(ChampionLineup lineup, int round, byte[] id, byte side)
    {
        var squad = lineup.Slots.Where(c => c.Round == round).ToList();
        int covered = new[] { BurstStep.Step1, BurstStep.Step2, BurstStep.Step3 }
            .Count(step => squad.Any(c => c.Burst == (int)step));
        byte[] seed = [.. id, (byte)round, side];
        int variation = (int)(BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData(seed)) % 1201);
        return checked((int)(squad.Sum(c => (long)c.Power) * (9400 + variation) * (85 + covered * 5) / 1000000));
    }

    private static CupStage StageFor(ChampionMatch m) => m.Size switch
    {
        0 => CupStage.League, 2 => CupStage.Tournament2, _ => CupStage.Tournament8
    };

    // Reorder intact squads once, using only the opponent's previous locked roster.
    // Never inspect current edits, the match seed or the simulated outcome.
    private static void PrepareNpcTeams(ChampionSeason cup, int size, int hour, DateTime utc)
    {
        if (utc < At(cup, hour)) return;
        var previous = size == 8 ? CupStage.League : CupStage.Tournament8;
        foreach (var match in cup.Matches.Where(m => m.Size == size && m.Winner == 0))
        foreach (var id in new[] { match.Red, match.Blue })
        {
            var p = Seed(cup, id);
            var stage = (int)StageFor(match);
            if (!p.Npc || p.Lineups.Any(l => l.Stage >= stage)) continue;
            var opponent = Seed(cup, id == match.Red ? match.Blue : match.Red);
            var targets = Lineup(opponent, previous).Slots.GroupBy(s => s.Round)
                .Select(g => (Round: g.Key, Power: g.Sum(s => (long)s.Power)))
                .OrderByDescending(t => t.Power);
            var own = Lineup(p, previous).Slots.GroupBy(s => s.Round)
                .OrderBy(g => g.Sum(s => (long)s.Power)).ToList();
            var slots = new List<ChampionSlot>();
            foreach (var target in targets)
            {
                var pick = own.FirstOrDefault(g => g.Sum(s => (long)s.Power) >= target.Power) ?? own[0];
                slots.AddRange(pick.Select(s => s with { Round = target.Round }));
                own.Remove(pick);
            }
            p.Lineups.Add(new(stage, At(cup, hour), slots.OrderBy(s => s.Round).ThenBy(s => s.Slot).ToList()));
        }
    }

    private static void Play(ChampionSeason cup, ChampionMatch match)
    {
        if (match.Winner != 0) return;
        var stage = StageFor(match);
        var a = Lineup(Seed(cup, match.Red), stage);
        var b = Lineup(Seed(cup, match.Blue), stage);
        int wins = 0, needed = cup.TeamCount / 2 + 1;
        for (int r = 1; r <= cup.TeamCount; r++)
        {
            int red = EffectivePower(a, r, match.Id, 0), blue = EffectivePower(b, r, match.Id, 1);
            bool won = red > blue || (red == blue && match.Id[r] % 2 == 0);
            if (won) wins++;
            match.Rounds.Add(new(r, red, blue, won ? match.Red : match.Blue));
            if (wins == needed || r - wins == needed) break;
        }
        match.Winner = wins == needed ? match.Red : match.Blue;
    }

    private static int LeagueWins(ChampionSeason c, long id) => c.Matches.Count(m => m.Size == 0 && m.Winner == id);
    private static IEnumerable<ChampionSeed> LeagueOrder(ChampionSeason c, int group) =>
        c.Players.Where(p => p.Group == group).OrderByDescending(p => LeagueWins(c, p.Id))
            .ThenByDescending(p => c.Matches.Where(m => m.Size == 0 && (m.Red == p.Id || m.Blue == p.Id))
                .Sum(m => m.Rounds.Sum(r => r.Winner == p.Id ? 1 : -1))).ThenBy(p => p.Seed);

    private static IEnumerable<ArenaChampionTotalRankRecord> Milestones(ArenaWorld world, long id)
    {
        var data = GameData.Instance;
        return data.ChampionRanks.Values.Where(r => r.ConditionValue > 0 && (int)r.ConditionType > 0 &&
            data.RewardDataRecords.TryGetValue(r.RewardId, out var reward) && reward.Rewards.Any(x => x.RewardType != RewardType.None) &&
            world.ChampionResults.Count(s => s.Standings.Any(p => p.Id == id && p.Condition >= (int)r.ConditionType)) >= r.ConditionValue);
    }

    private static void PlayLeague(ChampionSeason c)
    {
        if (c.Matches.Count == 0)
            foreach (var p in c.Players)
                foreach (var q in c.Players.Where(q => q.Group == p.Group && q.Seed > p.Seed))
                    Pair(c, 0, p.Id, q.Id);
        foreach (var m in c.Matches.Where(m => m.Size == 0)) Play(c, m);
    }

    private static void AdvanceChampionship(ArenaWorld world, DateTime utc)
    {
        if (world.Championship is not { Settled: false } c || utc < At(c, 78)) return;
        PlayLeague(c);
        if (utc < At(c, 96)) return;
        if (!c.Matches.Any(m => m.Size == 8))
        {
            var a = LeagueOrder(c, 1).ToArray();
            var b = LeagueOrder(c, 2).ToArray();
            foreach (int i in new[] { 0, 2, 3, 1 }) Pair(c, 8, a[i].Id, b[3-i].Id);
        }
        foreach (var (size, hour) in new[] { (8, 192), (4, 240), (2, 312) })
        {
            if (size == 8) PrepareNpcTeams(c, size, 120, utc);
            if (size == 2) PrepareNpcTeams(c, size, 264, utc);
            if (utc < At(c, hour)) return;
            var matches = c.Matches.Where(m => m.Size == size).OrderBy(m => m.Index).ToArray();
            foreach (var m in matches) Play(c, m);
            if (size > 2 && !c.Matches.Any(m => m.Size == size / 2))
                for (int i = 0; i < matches.Length; i += 2) Pair(c, size / 2, matches[i].Winner, matches[i+1].Winner);
        }
        var final = c.Matches.Single(m => m.Size == 2);
        int Finish(long id) => final.Winner == id ? 8 :
            c.Matches.Any(m => m.Size == 2 && (m.Red == id || m.Blue == id)) ? 7 :
            c.Matches.Any(m => m.Size == 4 && (m.Red == id || m.Blue == id)) ? 6 : 5;
        var rankings = c.Players.OrderByDescending(p => Finish(p.Id)).ThenByDescending(p => LeagueWins(c, p.Id))
            .ThenBy(p => p.Seed).Select((p,i) => new ChampionFinish(p.Id, i+1, Finish(p.Id), p.Profile)).ToList();
        world.ChampionResults.Add(new(c.StartUtc, At(c,312), rankings));
        c.Settled = true;
        foreach (var rank in rankings)
        {
            var owner = JsonDb.GetUser((ulong)rank.Id);
            if (owner == null || owner.ManagedNpc != null) continue;
            foreach (var reward in Milestones(world, rank.Id))
            {
                if (!owner.Arena!.ChampionMilestones.Add(reward.Id)) continue;
                RankMail(owner, reward.RewardId, "冠军竞技场 · 赛季成就", rank.Place, At(c,312));
            }
        }
    }
}
