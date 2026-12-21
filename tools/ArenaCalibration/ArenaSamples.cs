using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using Newtonsoft.Json;

/// <summary>One known fight: ten units in slot order, red first, and how it ended.</summary>
internal sealed record ArenaSample(string Id, string Source, int Games, int Wins, int Ms, SampleUnit[] Units, bool HeldOut = false)
{
    internal static ArenaSample[] Load(string path) => JsonConvert.DeserializeObject<ArenaSample[]>(File.ReadAllText(path))!;

    internal ChampionLineup Side(int side) => new(0, null, Units.Skip(side * 5).Take(5).Select((u, i) =>
    {
        var row = GameData.Instance.CharacterTable[u.Tid];
        return new ChampionSlot(1, i + 1, i + 1, row.Id, 0, 50000, (int)row.UseBurstSkill) { Training = u.Training, Build = u.Build };
    }).ToList());

    internal SampleScore Play(int rules, int runs)
    {
        var (red, blue) = (Side(0), Side(1));
        var all = new (CupReplay Fight, ChampionBattle.CupTally[] Units)[runs];
        Parallel.For(0, runs, i =>
        {
            var tallies = new ChampionBattle.CupTally[10];
            all[i] = (ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, red, blue, tallies, rules), tallies);
        });
        var lengths = all.Select(x => x.Fight.Duration).Order().ToArray();
        double[] Mean(Func<(CupReplay Fight, ChampionBattle.CupTally[] Units), int, double> read) =>
            Enumerable.Range(0, 10).Select(u => all.Average(x => read(x, u))).ToArray();
        return new(this, all.Count(x => x.Fight.RedWon) / (double)runs, lengths[runs / 20], lengths[runs / 2], lengths[runs * 19 / 20],
            Mean((x, u) => x.Units[u].Shots), Mean((x, u) => x.Units[u].Dealt), Mean((x, u) => x.Units[u].BodyDamage), Mean((x, u) => x.Units[u].Energy),
            Mean((x, u) => x.Fight.Events.Count(e => e.Kind == CupAction.Burst && e.Source == u)));
    }
}

/// <summary>What the client reported for one unit. Attacks count pellets and barrels; energy is only reported for the own side.</summary>
internal sealed record SampleUnit(int Tid, CupTraining Training, CupBuild Build, int Attacks, long Dealt, long Taken, int Casts, long Energy, bool Alive)
{
    internal double Shots
    {
        get
        {
            var gun = GameData.Instance.CharacterShots[GameData.Instance.CharacterTable[Tid].ShotId];
            return Attacks / (double)(Math.Max(1, gun.ShotCount) * Math.Max(1, gun.MuzzleCount));
        }
    }
}

internal sealed record SampleScore(ArenaSample Sample, double Win, int P5, int Median, int P95,
    double[] Shots, double[] Dealt, double[] Taken, double[] Energy, double[] Casts)
{
    internal double Seen => Sample.Wins / (double)Sample.Games;
    internal bool Right => Win != .5 && Win > .5 == Seen > .5;
    internal double Brier => (Win - Seen) * (Win - Seen);
    internal bool InBand => P5 <= Sample.Ms && Sample.Ms <= P95;
    internal double LengthError => Off(Median, Sample.Ms, 0);
    // Relative error, capped at 1. The floor keeps units that hardly acted from dominating.
    static double Off(double simulated, double seen, double floor) => Math.Min(1, Math.Abs(Math.Log((simulated + floor) / (seen + floor))));
    double Each(double[] simulated, Func<SampleUnit, double> seen, double floor, int units = 10) =>
        Sample.Units.Take(units).Select((u, i) => Off(simulated[i], seen(u), floor)).Average();
    internal double ShotError => Each(Shots, u => u.Shots, 3);
    internal double DealtError => Each(Dealt, u => u.Dealt, 300_000);
    internal double TakenError => Each(Taken, u => u.Taken, 300_000);
    internal double EnergyError => Each(Energy, u => u.Energy, 30_000, 5);
    internal double CastError => Sample.Units.Select((u, i) => Math.Abs(Casts[i] - u.Casts)).Average();
    /// <summary>A single winner says little. Most of the evidence is in what ten units did.</summary>
    internal double Loss => Brier + LengthError + ShotError + DealtError + TakenError + EnergyError + CastError;
}

internal static class ArenaScore
{
    static string Summary(SampleScore[] s) => $"winners {s.Count(x => x.Right)}/{s.Length}, Brier {s.Average(x => x.Brier):0.000}, loss {s.Average(x => x.Loss):0.000} " +
        $"(length {s.Average(x => x.LengthError):0.000}, shots {s.Average(x => x.ShotError):0.000}, dealt {s.Average(x => x.DealtError):0.000}, taken {s.Average(x => x.TakenError):0.000}, " +
        $"energy {s.Average(x => x.EnergyError):0.000}, bursts {s.Average(x => x.CastError):0.000}), in band {s.Count(x => x.InBand)}/{s.Length}";

    /// <summary>Every rule set against every sample. With two or more, the last one is also compared with each other one fight by fight.</summary>
    internal static int Run(string path, int runs, int[] rules)
    {
        var samples = ArenaSample.Load(path);
        var table = rules.ToDictionary(r => r, r => samples.Select(s => s.Play(r, runs)).ToArray());
        Console.WriteLine("* held out\nsample         seen  s     | " + string.Join(" | ", rules.Select(r => $"V{r} win  5%-median-95%       loss")));
        for (int i = 0; i < samples.Length; i++)
            Console.WriteLine($"{samples[i].Id,-12}{(samples[i].HeldOut ? "*" : " ")} {table[rules[0]][i].Seen,4:0%} {samples[i].Ms / 1000d,5:0.0} | " + string.Join(" | ", rules.Select(r =>
            {
                var s = table[r][i];
                return $"{s.Win,4:0%} {(s.Right ? "  " : "XX")} {s.P5 / 1000d,5:0.0}-{s.Median / 1000d,5:0.0}-{s.P95 / 1000d,5:0.0}{(s.InBand ? " " : "!")} {s.Loss:0.00}";
            })));
        foreach (int r in rules)
        {
            Console.WriteLine($"V{r} open     {Summary(table[r].Where(x => !x.Sample.HeldOut).ToArray())}");
            Console.WriteLine($"V{r} held out {Summary(table[r].Where(x => x.Sample.HeldOut).ToArray())}");
        }
        foreach (int r in rules.SkipLast(1))
        {
            // The same squads fought twice are one observation.
            var change = samples.Select((s, i) => (Key: string.Join(',', s.Units.Select(u => u.Tid)), Value: table[rules[^1]][i].Loss - table[r][i].Loss))
                .GroupBy(x => x.Key).Select(g => g.Average(x => x.Value)).ToArray();
            double mean = change.Average(), error = Math.Sqrt(change.Sum(x => (x - mean) * (x - mean)) / (change.Length - 1) / change.Length);
            Console.WriteLine($"V{rules[^1]} against V{r}: loss {mean:+0.000;-0.000} +- {error:0.000} over {change.Length} pairings, {change.Count(x => x < -.005)} better, {change.Count(x => x > .005)} worse");
        }
        return 0;
    }

    /// <summary>New seasons may never fit the client worse than the rules they replace.</summary>
    internal static void Check(string path)
    {
        var samples = ArenaSample.Load(path);
        SampleScore[] Play(int rules) => samples.Select(s => s.Play(rules, 100)).ToArray();
        var (before, now) = (Play(ChampionBattle.ChampionRules), Play(ChampionBattle.SeasonRules));
        Console.WriteLine($"CUP client samples V{ChampionBattle.ChampionRules}: {Summary(before)}\nCUP client samples V{ChampionBattle.SeasonRules}: {Summary(now)}");
        if (samples.Length < 49 || now.Average(x => x.Loss) > before.Average(x => x.Loss) || now.Average(x => x.Brier) > before.Average(x => x.Brier) ||
            now.Count(x => x.Right) < Winners)
            throw new Exception("CUP season rules drifted away from the client reports");
        Console.WriteLine($"PASS: CUP V{ChampionBattle.SeasonRules} names {now.Count(x => x.Right)} of {samples.Length} client winners and fits closer than V{ChampionBattle.ChampionRules}");
    }
    // Raise it whenever a rule set does better.
    const int Winners = 46;
}
