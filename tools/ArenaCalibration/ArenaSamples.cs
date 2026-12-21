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
        double Mean(Func<ChampionBattle.CupTally, double> read, int unit) => all.Average(x => read(x.Units[unit]));
        return new(this, all.Count(x => x.Fight.RedWon) / (double)runs, lengths[runs / 20], lengths[runs / 2], lengths[runs * 19 / 20],
            Enumerable.Range(0, 10).Select(u => Mean(t => t.Dealt, u)).ToArray(), Enumerable.Range(0, 10).Select(u => Mean(t => t.Energy, u)).ToArray());
    }
}

internal sealed record SampleUnit(int Tid, CupTraining Training, CupBuild Build, int Attacks, long Dealt, long Taken, long Energy, bool Alive);

internal sealed record SampleScore(ArenaSample Sample, double Win, int P5, int Median, int P95, double[] Dealt, double[] Energy)
{
    internal double Seen => Sample.Wins / (double)Sample.Games;
    internal bool Right => Win != .5 && Win > .5 == Seen > .5;
    internal double Brier => (Win - Seen) * (Win - Seen);
    internal double LengthError => Median / (double)Sample.Ms - 1;
    internal bool InBand => P5 <= Sample.Ms && Sample.Ms <= P95;
    // Damage of a whole side is steadier than that of one unit.
    internal double SideError(int side) => Dealt.Skip(side * 5).Take(5).Sum() / Math.Max(1, Sample.Units.Skip(side * 5).Take(5).Sum(u => u.Dealt)) - 1;
}

internal static class ArenaScore
{
    internal static int Run(string path, int runs, int[] rules)
    {
        var samples = ArenaSample.Load(path);
        var table = rules.ToDictionary(r => r, r => samples.Select(s => s.Play(r, runs)).ToArray());
        Console.WriteLine("sample         seen  s     | " + string.Join(" | ", rules.Select(r => $"V{r} win  5%-median-95%      ")));
        for (int i = 0; i < samples.Length; i++)
            Console.WriteLine($"{samples[i].Id,-12}{(samples[i].HeldOut ? "*" : " ")} {table[rules[0]][i].Seen,4:0%} {samples[i].Ms / 1000d,5:0.0} | " + string.Join(" | ", rules.Select(r =>
            {
                var s = table[r][i];
                return $"{s.Win,4:0%} {(s.Right ? "  " : "XX")} {s.P5 / 1000d,5:0.0}-{s.Median / 1000d,5:0.0}-{s.P95 / 1000d,5:0.0}{(s.InBand ? " " : "!")} ";
            })));
        double Middle(IEnumerable<double> values) { var v = values.Order().ToArray(); return (v[(v.Length - 1) / 2] + v[v.Length / 2]) / 2; }
        foreach (int r in rules)
        {
            var s = table[r];
            Console.WriteLine($"V{r}: winners {s.Count(x => x.Right)}/{s.Length}, Brier {s.Average(x => x.Brier):0.000}, length off by {Middle(s.Select(x => Math.Abs(x.LengthError))):0%} " +
                $"(bias {Middle(s.Select(x => x.LengthError)):+0%;-0%}), in band {s.Count(x => x.InBand)}/{s.Length}, side damage off by {Middle(s.SelectMany(x => new[] { Math.Abs(x.SideError(0)), Math.Abs(x.SideError(1)) })):0%}");
        }
        return 0;
    }
}
