using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;

/// <summary>
/// 33 rivals against three squads of the player, 180 different characters. Everything is forecast before anyone plays.
/// Two thirds of the fights may be used to find mistakes; the fights marked as held out only judge the result.
/// </summary>
internal static class FourthRound
{
    private static readonly Spec T9 = new() { Grade = 3, Skill = 7, Bond = 10, Tier = 9, GearLevel = 5, SameMaker = true };
    private static readonly Spec Overloaded = T9 with { Tier = 10, Lines = [7000815, 7000515, 7000705] };
    private static readonly Spec Core = T9 with { Grade = 7, Bond = 30 };
    private static readonly Spec Collected = T9 with { Grade = 5, Collection = Collection.SR, CollectionLevel = 5 };

    internal static readonly Spec[][] Own =
    [
        [T9, Overloaded, T9 with { Cube = 1000303, CubeLevel = 5 }, T9, Overloaded],
        [Overloaded, T9, Collected, T9 with { Cube = 1000301, CubeLevel = 5 }, T9],
        [Core, T9, T9 with { Cube = 1000306, CubeLevel = 5 }, Overloaded, T9]
    ];
    // The client ignores a rival's cubes, so rivals have none.
    internal static readonly Spec[][] Rival =
    [
        [T9, Overloaded, T9, T9, Overloaded],
        [Collected, T9, T9, Overloaded, T9],
        [T9, Overloaded, Core, T9, T9]
    ];

    internal const int Teams = 3, PerTeam = 11;
    internal static int Team(int rival) => rival / PerTeam;
    // Upgrades worth about as much power as those of the squad they meet.
    internal static Spec[] Specs(int rival) => Rival[Team(rival) == 0 ? 0 : 1 + rival % 2];
    internal static bool HeldOut(int rival) => rival % 3 == 2;
    internal static string Name(int rival) => $"{"一二三"[Team(rival)]}队{rival + 1:00}";

    // Found with "plan4", seed 2.
    internal static readonly int[][] OwnIds = [[111001, 451501, 112101, 583301, 207101], [447001, 447301, 447201, 218001, 203201], [580001, 319301, 129001, 204301, 360101]];
    internal static readonly int[][] RivalIds =
        [[129101, 140501, 582001, 433001, 218301],
        [422101, 141201, 433101, 585001, 586101],
        [582201, 139101, 209201, 324101, 202201],
        [585201, 581101, 321001, 320001, 218201],
        [320301, 451101, 423201, 426101, 119201],
        [401901, 235101, 235401, 423401, 583101],
        [207001, 115001, 311201, 581201, 150101],
        [235001, 209001, 583401, 314101, 357001],
        [140101, 583601, 585101, 584101, 110201],
        [207301, 328301, 201101, 319501, 204001],
        [140401, 331001, 320101, 235501, 235201],
        [140201, 331201, 422301, 203401, 331401],
        [319101, 203001, 422601, 258101, 110101],
        [583501, 203301, 422501, 162001, 301701],
        [423001, 253201, 426001, 209501, 314001],
        [110301, 327201, 422001, 447101, 327001],
        [150001, 581001, 338101, 306201, 580101],
        [319001, 231301, 343101, 150201, 232101],
        [217001, 324001, 258201, 320201, 314301],
        [209101, 314201, 113101, 108001, 328401],
        [101801, 232201, 328201, 338201, 343201],
        [116001, 253001, 360001, 258301, 301501],
        [207501, 331601, 116201, 211301, 228001],
        [583201, 586001, 587101, 108201, 301201],
        [339201, 110501, 201601, 352201, 244101],
        [159001, 319401, 145001, 451301, 422201],
        [584001, 324201, 239001, 116101, 327101],
        [145101, 235301, 201001, 141101, 207401],
        [451401, 140001, 218101, 423301, 584201],
        [207201, 587201, 343001, 422401, 426201],
        [587001, 202001, 112001, 423101, 328101],
        [338001, 306101, 355101, 140301, 209401],
        [355001, 331101, 317101, 321201, 352101]];

    internal static int Plan(int seed)
    {
        var db = GameData.Instance;
        var pool = db.CharacterTable.Values.Where(c => c.IsVisible && c.UltiSkillId > 0 && c.GradeCoreId is 1 or 101 && db.CharacterShots.ContainsKey(c.ShotId))
            .DistinctBy(c => c.NameCode).OrderBy(c => c.Id).ToArray();
        int group = int.Parse(db.GameSettings["ArenaStageStatIncreaseGroupId"].Value);
        Console.WriteLine("penalty steps: " + string.Join(", ", db.StageStatIncreases.Values.Where(s => s.GroupId == group && s.StatIncrease != 0).OrderByDescending(s => s.BattlePowerRatioMax).Select(s => $"{s.BattlePowerRatioMin}..{s.BattlePowerRatioMax}: {s.StatIncrease}").Take(2)));
        foreach (var (who, sets) in new[] { ("own", Own), ("rival", Rival) })
            for (int k = 0; k < 3; k++)
                Console.WriteLine($"{who} {k + 1}: mean power {sets[k].Average(x => pool.Where(c => c.OriginalRare == OriginalRareType.SSR).Average(c => (double)ThirdRound.Slot(c, x, 1).Power)) * 5:0}");
        Console.WriteLine($"{pool.Length} characters: " + string.Join(", ", pool.GroupBy(c => (c.UseBurstSkill, c.OriginalRare)).Select(g => $"{g.Key} x{g.Count()}")));
        var random = new Random(seed);
        const int squads = Teams + Teams * PerTeam;
        // One of each stage everywhere, the rest of the places with whoever is left.
        var deal = new List<CharacterRecord>[squads];
        var left = pool.OrderBy(_ => random.Next()).ToList();
        for (int i = 0; i < squads; i++)
        {
            deal[i] = [];
            foreach (var step in new[] { BurstStep.Step1, BurstStep.Step2, BurstStep.Step3 })
            {
                var c = left.First(x => x.UseBurstSkill == step);
                deal[i].Add(c); left.Remove(c);
            }
        }
        // The spare characters are mostly stage one, so two attackers or supporters of stages two and three first.
        left = [.. left.OrderBy(c => c.UseBurstSkill == BurstStep.Step1 ? 1 : 0).ThenBy(_ => random.Next())];
        for (int i = 0; i < squads; i++)
            for (int k = 0; k < 2; k++) { deal[i].Add(left[0]); left.RemoveAt(0); }
        for (int i = 0; i < squads; i++) deal[i] = [.. deal[i].OrderBy(_ => random.Next())];

        bool Chain(List<CharacterRecord> s) => new[] { BurstStep.Step1, BurstStep.Step2, BurstStep.Step3 }.All(b => s.Any(c => c.UseBurstSkill == b));
        // A weaker squad gets a penalty in the arena, so the totals stay close together.
        double Gap(int rival)
        {
            double mine = ThirdRound.Line([.. deal[Team(rival)]], Own[Team(rival)]).Slots.Sum(s => (long)s.Power);
            return 100 * Math.Abs(ThirdRound.Line([.. deal[Teams + rival]], Specs(rival)).Slots.Sum(s => (long)s.Power) / mine - 1);
        }
        Odds Judge(int rival, int runs) => ThirdRound.Try(ThirdRound.Line([.. deal[Team(rival)]], Own[Team(rival)]),
            ThirdRound.Line([.. deal[Teams + rival]], Specs(rival)), runs);
        // Forecasts must be falsifiable: a held-out fight needs a clear winner, and nothing may last as long as the unmeasured limit.
        double Fault(int rival, Odds o) => Math.Max(0, o.P95 - 48) + Math.Max(0, 9 - o.Median) * 2 + Math.Max(0, 1 - o.BothBurst) * 4 + Math.Max(0, Gap(rival) - 3.5) * 2 +
            (HeldOut(rival) ? 12 : 3) * Math.Max(0, Math.Min(o.Win, 1 - o.Win) - .05);
        int count = Teams * PerTeam;
        double Total(Odds[] all) => all.Select((o, i) => Fault(i, o)).Sum() +
            3 * Enumerable.Range(0, Teams).Sum(t => Math.Abs(all.Where((_, i) => Team(i) == t).Sum(o => o.Win) - PerTeam / 2d)) +
            3 * Math.Abs(all.Where((_, i) => HeldOut(i)).Sum(o => o.Win) - 5.5);
        var odds = Enumerable.Range(0, count).AsParallel().AsOrdered().Select(i => Judge(i, 8)).ToArray();
        double now = Total(odds);
        Console.WriteLine($"dealt at random: fault {now:0.0}, wins {odds.Sum(o => o.Win):0.0}, median length {odds.Select(o => o.Median).Order().ElementAt(count / 2):0.0} s");
        for (int step = 0; step < 4000; step++)
        {
            // Exchange two characters between rivals, or with the bench; the player's squads change early only.
            int a = random.Next(step < 400 ? 0 : Teams, squads), b = random.Next(step < 400 ? 0 : Teams, squads + 4), x = random.Next(5), y = random.Next(5);
            if (a == b) { (deal[a][x], deal[a][y]) = (deal[a][y], deal[a][x]); }
            else if (b < squads) (deal[a][x], deal[b][y]) = (deal[b][y], deal[a][x]);
            else { y = random.Next(left.Count); (deal[a][x], left[y]) = (left[y], deal[a][x]); }
            void Undo()
            {
                if (a == b) (deal[a][x], deal[a][y]) = (deal[a][y], deal[a][x]);
                else if (b < squads) (deal[a][x], deal[b][y]) = (deal[b][y], deal[a][x]);
                else (deal[a][x], left[y]) = (left[y], deal[a][x]);
            }
            if (!Chain(deal[a]) || b < squads && !Chain(deal[b])) { Undo(); continue; }
            var touched = Enumerable.Range(0, count).Where(i => a == Teams + i || b == Teams + i || a == Team(i) || b == Team(i)).ToArray();
            var next = odds.ToArray();
            foreach (var (i, o) in touched.AsParallel().Select(i => (i, Judge(i, 8))).ToArray()) next[i] = o;
            double value = Total(next);
            if (value <= now) (odds, now) = (next, value); else Undo();
            if (step % 500 == 499) Console.WriteLine($"  {step + 1}: fault {now:0.0}");
        }
        odds = Enumerable.Range(0, count).AsParallel().AsOrdered().Select(i => Judge(i, 200)).ToArray();
        for (int i = 0; i < count; i++)
        {
            long mine = ThirdRound.Line([.. deal[Team(i)]], Own[Team(i)]).Slots.Sum(s => (long)s.Power), theirs = ThirdRound.Line([.. deal[Teams + i]], Specs(i)).Slots.Sum(s => (long)s.Power);
            Console.WriteLine($"{i + 1:00}{(HeldOut(i) ? "*" : " ")} win {odds[i].Win:P0}, {odds[i].P5:0.0}-{odds[i].Median:0.0}-{odds[i].P95:0.0} s, power {(theirs - mine) * 100d / mine:+0.0;-0.0}%, {string.Join(" ", deal[Teams + i].Select(c => db.CharacterShots[c.ShotId].WeaponType))}");
        }
        Console.WriteLine($"fault {Total(odds):0.0}, {deal.SelectMany(d => d).DistinctBy(c => c.NameCode).Count()} characters");
        string Ids(IEnumerable<List<CharacterRecord>> list) => string.Join(", ", list.Select(s => $"[{string.Join(", ", s.Select(c => c.Id))}]"));
        Console.WriteLine("    internal static readonly int[][] OwnIds = [" + Ids(deal.Take(Teams)) + "];");
        Console.WriteLine("    internal static readonly int[][] RivalIds = [" + Ids(deal.Skip(Teams)) + "];");
        return 0;
    }
}
