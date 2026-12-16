using Newtonsoft.Json.Linq;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using EpinelPS.Utils;

/// <summary>
/// The third round is a test, not a fit: no character of the first two rounds takes part, everybody wears equipment,
/// and the forecast is written down before anyone plays.
/// </summary>
internal static class ThirdRound
{
    // Name codes of rounds one and two are looked up from these rows.
    private static readonly int[] Used = [321004, 203004, 217004, 422004, 201002, 338001, 319101, 328201, 338101, 583501,
        311201, 301501, 343001, 140201, 586001, 360101, 136101, 204301, 320001, 204001, 343201, 218101, 328101, 352201, 357001];

    private static readonly Spec T9 = new() { Grade = 3, Skill = 7, Bond = 10, Tier = 9, GearLevel = 5, SameMaker = true };
    private static Spec Overload(params int[] lines) => T9 with { Tier = 10, Lines = lines };

    // Found with "plan3", seed 15. The second full burst falls to the player's side, the only one whose burst energy the client reports.
    internal static readonly int[] OwnIds = [423201, 141101, 111101, 116201, 111001];
    internal static readonly int[][] RivalIds = [[258101, 201401, 113101, 140101, 317101], [141201, 110201, 313201, 327001, 218201], [112101, 209101, 586101, 314201, 324001]];

    // Slots are burst 2, burst 3, burst 1, burst 2, burst 3.
    internal static readonly Spec[] Own = [T9, Overload(7000815, 7000515, 7000705), T9 with { Cube = 1000303, CubeLevel = 5 }, T9,
        Overload(7000815, 7000515, 7000705)];
    internal static readonly (string Name, string Note, Spec[] Specs)[] Rivals =
    [
        ("校准庚", "企业装备与爆裂", [T9, Overload(7000815, 7000515, 7000705), T9, T9, Overload(7000815, 7000515, 7000705)]),
        ("校准辛", "超载词条与爆裂", [Overload(7000815, 7000515, 7000705), T9, T9, Overload(7000815, 7000515, 7000705), T9]),
        ("校准壬", "核心、收藏品与爆裂", [T9 with { Grade = 10, Collection = Collection.SR, CollectionLevel = 15 }, T9 with { Grade = 10, Collection = Collection.SR, CollectionLevel = 15 },
            T9 with { Grade = 7, Bond = 30 }, T9 with { Grade = 10, Collection = Collection.SR, CollectionLevel = 5 }, T9 with { Grade = 10, Bond = 30, Collection = Collection.SR, CollectionLevel = 15 }])
    ];

    private static int ClassDigit(CharacterClassType type) => type switch { CharacterClassType.Attacker => 1, CharacterClassType.Defender => 2, _ => 3 };

    // SR and R units have fewer steps than SSR units.
    internal static CharacterRecord Evolved(CharacterRecord first, int grade) => GameData.Instance.CharacterTable.Values
        .Where(c => c.NameCode == first.NameCode && c.GradeCoreId >= first.GradeCoreId && c.GradeCoreId <= first.GradeCoreId + grade).MaxBy(c => c.GradeCoreId)!;

    internal static ChampionSlot Slot(CharacterRecord first, Spec s, int slot)
    {
        var db = GameData.Instance;
        var row = Evolved(first, s.Grade);
        var weapon = db.CharacterShots[row.ShotId].WeaponType;
        var training = new CupTraining(row.GradeCoreId - first.GradeCoreId, s.Skill, s.Skill, s.Skill);
        var build = new CupBuild
        {
            Bond = s.Bond, Cube = s.Cube, CubeLevel = s.CubeLevel,
            Gear = s.Tier == 0 ? null : Enumerable.Range(1, 4).Select(p => new CupGear(3000000 + p * 100000 + ClassDigit(row.Class) * 10000 + s.Tier * 100 + 1,
                s.GearLevel, s.SameMaker ? (int)row.Corporation : 0, s.Lines)).ToList(),
            Favorite = s.Collection == Collection.None ? 0 : db.FavoriteItemTable.Values.First(f => f.NameCode == 0 && f.WeaponType == weapon &&
                f.FavoriteRare == (s.Collection == Collection.R ? FavoriteItemRare.R : FavoriteItemRare.SR)).Id,
            FavoriteLevel = s.CollectionLevel
        };
        return new ChampionSlot(1, slot, slot, row.Id, 0, CombatBuild.Stats(row, 400, training, build).Power, (int)row.UseBurstSkill) { Training = training, Build = build };
    }

    internal static ChampionLineup Line(CharacterRecord[] squad, Spec[] specs) => new(0, null, squad.Select((c, i) => Slot(c, specs[i], i + 1)).ToList());

    internal static string Name(CharacterRecord c) => $"{c.Id} {LocaleNameResolver.Resolve(c.NameLocalkey, "zh") ?? c.NameLocalkey} [{c.UseBurstSkill} {GameData.Instance.CharacterShots[c.ShotId].WeaponType} {c.Class}]";

    internal static Odds Try(ChampionLineup a, ChampionLineup b, int runs)
    {
        var fights = Enumerable.Range(0, runs).Select(i => ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, a, b)).ToArray();
        var time = fights.Select(f => f.Duration / 1000d).Order().ToArray();
        // Share of fights in which a side fills its gauge twice.
        double Twice(int side) => fights.Count(f => f.Events.Count(e => e.Kind == CupAction.FullBurst && e.Source / 5 == side) >= 2) / (double)runs;
        double Left(int side) => fights.Average(f => 5 - f.Events.Count(e => e.Kind == CupAction.Down && e.Target / 5 == side) + f.Events.Count(e => e.Kind == CupAction.Revive && e.Target / 5 == side));
        return new(fights.Count(f => f.RedWon) / (double)runs, time[runs / 20], time[runs / 2], time[runs * 19 / 20], Twice(0), Twice(1),
            fights.Count(f => f.Events.Where(e => e.Kind == CupAction.FullBurst).Select(e => e.Source / 5).Distinct().Count() == 2) / (double)runs, Left(0), Left(1));
    }

    internal static int Plan(int seed)
    {
        var db = GameData.Instance;
        foreach (int group in Enumerable.Range(70001, 12))
            if (db.StateEffects.ContainsKey(group * 100 + 15))
                Console.WriteLine($"line {group * 100 + 15}: " + string.Join(", ", CombatBuild.Functions(group * 100 + 15).Select(f => $"{f.FunctionType} {f.FunctionValue} power {f.FunctionBattlepower}")));
        var used = Used.Select(id => db.CharacterTable[id].NameCode).ToHashSet();
        var pool = db.CharacterTable.Values.Where(c => c.IsVisible && c.UltiSkillId > 0 && c.GradeCoreId == 1 && c.OriginalRare == OriginalRareType.SSR && !used.Contains(c.NameCode))
            .DistinctBy(c => c.NameCode).ToArray();
        Console.WriteLine($"{pool.Length} unused characters: " + string.Join(", ", pool.GroupBy(c => c.UseBurstSkill).Select(g => $"{g.Key} x{g.Count()}")));
        var random = new Random(seed);
        CharacterRecord[] Pick(BurstStep step, int n) => pool.Where(c => c.UseBurstSkill == step).OrderBy(_ => random.Next()).Take(n).ToArray();
        CharacterRecord[] Squad()
        {
            var (one, two, three) = (Pick(BurstStep.Step1, 1), Pick(BurstStep.Step2, 2), Pick(BurstStep.Step3, 2));
            return [two[0], three[0], one[0], two[1], three[1]];
        }
        int Weapons(IEnumerable<CharacterRecord> squad) => squad.Select(c => db.CharacterShots[c.ShotId].WeaponType).Distinct().Count();
        var sample = Enumerable.Range(0, 400).Select(i => (A: Squad(), B: Squad(), K: i % 3)).Where(p => !p.A.Any(p.B.Contains))
            .Select(p => Try(Line(p.A, Own), Line(p.B, Rivals[p.K].Specs), 3)).OrderBy(o => o.Median).ToArray();
        Console.WriteLine($"random squads: median length {sample[sample.Length / 2].Median:0.0} s, longest tenth over {sample[sample.Length * 9 / 10].Median:0.0} s, " +
            $"second full burst on one side in {sample.Count(o => Math.Max(o.OwnBursts, o.RivalBursts) > .5) * 100 / sample.Length}%");
        // Equipped squads kill each other before a second burst, so a long fight has to be bred: one change at a time, keep what lasts.
        // Every squad keeps a complete burst chain; the other two places are free.
        bool Chain(CharacterRecord[] s) => s.Distinct().Count() == 5 && new[] { BurstStep.Step1, BurstStep.Step2, BurstStep.Step3 }.All(b => s.Any(c => c.UseBurstSkill == b));
        // The 60 s limit of the simulation was never measured, so fights have to end well before it.
        double Length(Odds o) => Math.Min(o.OwnBursts, o.RivalBursts) * 30 + Math.Max(o.OwnBursts, o.RivalBursts) * 30 + o.BothBurst * 15 + Math.Min(o.Median, 35)
            - Math.Max(0, o.P95 - 45) * 4 - (o.P95 - o.P5) / 2 - Math.Min(o.Win, 1 - o.Win) * 40;
        (double Score, CharacterRecord[] Own, CharacterRecord[][] Rivals) result = (0, [], []);
        for (int round = 0; round < 10; round++)
        {
            var (a, c) = (Squad(), Squad());
            if (a.Any(c.Contains)) continue;
            double now = Length(Try(Line(a, Own), Line(c, Rivals[2].Specs), 6));
            for (int step = 0; step < 900; step++)
            {
                var (na, nc) = (a.ToArray(), c.ToArray());
                var side = random.Next(2) == 0 ? na : nc;
                if (random.Next(4) == 0) { int x = random.Next(5), y = random.Next(5); (side[x], side[y]) = (side[y], side[x]); }
                else side[random.Next(5)] = pool[random.Next(pool.Length)];
                if (!Chain(na) || !Chain(nc) || na.Any(nc.Contains)) continue;
                double next = Length(Try(Line(na, Own), Line(nc, Rivals[2].Specs), 6));
                if (next >= now) (a, c, now) = (na, nc, next);
            }
            var long3 = Try(Line(a, Own), Line(c, Rivals[2].Specs), 60);
            Console.WriteLine($"  bred {round}: {long3}");
            if (Math.Max(long3.OwnBursts, long3.RivalBursts) < .8 || long3.P95 > 52 || long3.Win is > .1 and < .9 || Weapons(a) < 3) continue;
            var found = new List<(int K, CharacterRecord[] Squad, Odds Odds)>();
            for (int tries = 0; tries < 6000; tries++)
            {
                var squad = Squad();
                int k = tries % 2;
                if (squad.Any(a.Contains) || squad.Any(c.Contains) || Weapons(squad) < 3) continue;
                var rival = Line(squad, Rivals[k].Specs);
                if (Try(Line(a, Own), rival, 2) is not { Median: >= 12 and < 40, BothBurst: 1 }) continue;
                var odds = Try(Line(a, Own), rival, 40);
                // Only clear forecasts can be proven wrong by two fights each.
                if (odds is { Median: >= 12, P95: < 45, BothBurst: > .9, Win: < .04 or > .96 }) found.Add((k, squad, odds));
            }
            Console.WriteLine($"    {found.Count(x => x.Odds.Win > .5)} clear wins and {found.Count(x => x.Odds.Win < .5)} clear losses");
            foreach (var x in found.Where(x => x.K == 0))
            foreach (var y in found.Where(y => y.K == 1 && (y.Odds.Win > .5) != (x.Odds.Win > .5) && !y.Squad.Any(x.Squad.Contains)))
            {
                double score = Length(long3) + x.Odds.Median + y.Odds.Median + 4 * (Weapons(a) + Weapons(c) + Weapons(x.Squad) + Weapons(y.Squad)) + (long3.Win is < .05 or > .95 ? 20 : 0);
                if (score > result.Score) result = (score, a, [x.Squad, y.Squad, c]);
            }
        }
        double bestScore = result.Score;
        (CharacterRecord[] Own, CharacterRecord[][] Rivals)? best = result.Rivals.Length == 0 ? null : (result.Own, result.Rivals);
        if (best is not { } chosen) { Console.WriteLine("no squads found"); return 1; }
        var mine = Line(chosen.Own, Own);
        Console.WriteLine($"score {bestScore:0.00}\nown {mine.Slots.Sum(s => s.Power)}: " + string.Join(", ", chosen.Own.Select(Name)));
        for (int k = 0; k < 3; k++)
        {
            var rival = Line(chosen.Rivals[k], Rivals[k].Specs);
            Console.WriteLine($"{Rivals[k].Name} {rival.Slots.Sum(s => s.Power)}: " + string.Join(", ", chosen.Rivals[k].Select(Name)) + "\n   " + Try(mine, rival, 200));
        }
        return 0;
    }

    // squads: "own ids;rival ids;preset", ids separated by commas.
    internal static int Show(string squads)
    {
        var db = GameData.Instance;
        var part = squads.Split(';');
        CharacterRecord[] Rows(string ids) => ids.Split(',').Select(id => db.CharacterTable[int.Parse(id)]).ToArray();
        var (a, b) = (Line(Rows(part[0]), Own), Line(Rows(part[1]), Rivals[int.Parse(part[2])].Specs));
        Console.WriteLine(Try(a, b, 200));
        var f = ChampionBattle.Run(BitConverter.GetBytes(0), 1, 400, a, b);
        foreach (var e in f.Events) Console.WriteLine($"@{e.Ms / 1000d,7:0.000} {e.Kind,-12} {e.Source}:{f.Units[e.Source].Tid} > {e.Target}:{f.Units[e.Target].Tid} {e.Amount}");
        foreach (var c in Rows(part[0]).Concat(Rows(part[1])))
            foreach (var (table, id) in new[] { (c.Skill1Table, c.Skill1Id + 6), (c.Skill2Table, c.Skill2Id + 6), (TableType.CharacterSkill, c.UltiSkillId + 6) })
            {
                Console.WriteLine($"#{c.Id} {table} {id}");
                IEnumerable<int> list = [];
                if (table == TableType.StateEffect && db.StateEffects.TryGetValue(id, out var s)) list = s.Functions.Select(x => x.Function).Concat(s.UseFunctionIdList).Concat(s.HurtFunctionIdList);
                if (table == TableType.CharacterSkill && db.CharacterSkills.TryGetValue(id, out var k))
                {
                    Console.WriteLine($"#   {k.SkillType} target {k.PreferTarget}/{k.PreferTargetArena} cooldown {k.SkillCooltime} duration {k.DurationValue} values {string.Join("/", k.SkillValueData.Select(v => v.SkillValue))}");
                    list = k.BeforeUseFunctionIdList.Concat(k.BeforeHurtFunctionIdList).Concat(k.AfterUseFunctionIdList).Concat(k.AfterHurtFunctionIdList);
                }
                foreach (int fid in list.Where(x => x > 0).Distinct())
                    if (db.FunctionRecords.TryGetValue(fid, out var x))
                        Console.WriteLine($"#   {fid} {x.FunctionType} {x.FunctionValue} ({x.FunctionStandard}) on {x.FunctionTarget}, when {x.TimingTriggerType} {x.TimingTriggerValue} if {x.StatusTriggerType} {x.StatusTriggerValue}, lasts {x.DurationType} {x.DurationValue}, stacks {x.FullCount} -> {string.Join(",", x.ConnectedFunction)}");
            }
        return 0;
    }

    /// <summary>Reads the squads back from the finished accounts and writes down what the battle rules expect of them.</summary>
    internal static void Forecast(User player, List<User> rivals, string file, int runs = 2000, bool fourth = false)
    {
        var db = GameData.Instance;
        ChampionLineup Saved(User user, int type, int team)
        {
            var inventory = new CombatBuild.Inventory(user);
            return new(0, null, user.UserTeams[type].Teams.Single(t => t.TeamNumber == team).Slots.OrderBy(s => s.Slot).Select(s =>
            {
                var c = user.GetCharacterBySerialNumber(s.Value)!;
                var row = db.CharacterTable[c.Tid];
                var (training, build) = (new CupTraining(c.Grade, c.Skill1Lvl, c.Skill2Lvl, c.UltimateLevel), inventory.Freeze(c));
                return new ChampionSlot(1, s.Slot, c.Csn, c.Tid, 0, CombatBuild.Stats(row, 400, training, build).Power, (int)row.UseBurstSkill) { Training = training, Build = build };
            }).ToList());
        }
        double[] Band(IEnumerable<double> values) { var v = values.Order().ToArray(); return [v[runs / 20], v[runs / 2], v[runs * 19 / 20]]; }
        var fights = new JArray();
        for (int k = 0; k < rivals.Count; k++)
        {
            int team = fourth ? FourthRound.Team(k) + 1 : 1;
            var own = Saved(player, 4, team);
            var enemy = Saved(rivals[k], 3, 1);
            if (enemy.Slots.Any(s => s.Build!.Cube != 0)) throw new InvalidOperationException("The client ignores the opponent's cubes");
            var results = Enumerable.Range(0, runs).AsParallel().AsOrdered().Select(i =>
            {
                var tallies = new ChampionBattle.CupTally[10];
                return (Fight: ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, own, enemy, tallies), Units: tallies);
            }).ToList();
            double Left(CupReplay f, int side) => 5 - f.Events.Count(e => e.Kind == CupAction.Down && e.Target / 5 == side) + f.Events.Count(e => e.Kind == CupAction.Revive && e.Target / 5 == side);
            double Bursts(CupReplay f, int side) => f.Events.Count(e => e.Kind == CupAction.FullBurst && e.Source / 5 == side);
            var entry = new JObject
            {
                ["rival"] = fourth ? FourthRound.Name(k) : Rivals[k].Name, ["team"] = team, ["heldOut"] = fourth && FourthRound.HeldOut(k), ["power"] = new JArray(own.Slots.Sum(s => s.Power), enemy.Slots.Sum(s => s.Power)),
                ["win"] = results.Count(x => x.Fight.RedWon) / (double)runs,
                ["seconds"] = new JArray(Band(results.Select(x => x.Fight.Duration / 1000d))),
                ["ownLeft"] = new JArray(Band(results.Select(x => Left(x.Fight, 0)))), ["rivalLeft"] = new JArray(Band(results.Select(x => Left(x.Fight, 1)))),
                ["ownFullBursts"] = new JArray(Band(results.Select(x => Bursts(x.Fight, 0)))), ["rivalFullBursts"] = new JArray(Band(results.Select(x => Bursts(x.Fight, 1)))),
                ["units"] = new JArray(Enumerable.Range(0, 10).Select(u => new JObject
                {
                    ["side"] = u < 5 ? "own" : "enemy", ["slot"] = u % 5 + 1, ["tid"] = (u < 5 ? own : enemy).Slots[u % 5].Tid,
                    ["panel"] = new JArray(results[0].Fight.Units[u].Hp, results[0].Fight.Units[u].Attack, results[0].Fight.Units[u].Defense, (u < 5 ? own : enemy).Slots[u % 5].Power),
                    ["shots"] = new JArray(Band(results.Select(x => (double)x.Units[u].Shots))), ["dealt"] = new JArray(Band(results.Select(x => (double)x.Units[u].Dealt))),
                    ["bodyDamage"] = new JArray(Band(results.Select(x => (double)x.Units[u].BodyDamage))), ["coverDamage"] = new JArray(Band(results.Select(x => (double)x.Units[u].CoverDamage))),
                    ["energy"] = new JArray(Band(results.Select(x => (double)x.Units[u].Energy)))
                }))
            };
            fights.Add(entry);
            Console.WriteLine($"forecast {k + 1}: win {(double)entry["win"]!:P1}, {string.Join("/", entry["seconds"]!)} s, left {string.Join("/", entry["ownLeft"]!)} : {string.Join("/", entry["rivalLeft"]!)}, " +
                $"full bursts {string.Join("/", entry["ownFullBursts"]!)} : {string.Join("/", entry["rivalFullBursts"]!)}, power {string.Join(" : ", entry["power"]!)}");
        }
        File.WriteAllText(file, new JObject { ["runs"] = runs, ["bands"] = "5%, median, 95%", ["panel"] = "hp, attack, defense, power", ["fights"] = fights }.ToString());
    }
}

internal sealed record Odds(double Win, double P5, double Median, double P95, double OwnBursts, double RivalBursts, double BothBurst, double Left, double RivalLeft);
