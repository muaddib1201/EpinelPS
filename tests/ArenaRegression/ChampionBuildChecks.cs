using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using Newtonsoft.Json;

// Upgrades frozen into champion lineups: panel stats, granted skills and their effect in battle.
internal static class ChampionBuildChecks
{
    private const string LegacyFights = "E0E564B3A23D6F5776B0371EB23560CAE5C0ADAFAEFAD243736FB414FA31A78F";

    public static void Run(GameData db)
    {
        int failed = 0;
        void Check(bool ok, string description)
        {
            if (!ok) failed++;
            Console.WriteLine((ok ? "PASS" : "FAIL") + ": CUP builds " + description);
        }
        bool Near(double a, double b) => Math.Abs(a - b) < .5;

        var first = db.CharacterTable.Values.Where(x => x.IsVisible && x.UltiSkillId > 0)
            .DistinctBy(x => x.ResourceId).ToDictionary(x => x.ResourceId);
        var attacker = first[102]; // SSR attacker, MISSILIS
        var basic = db.characterStatTable.Values.First(s => s.Group == attacker.StatEnhanceId && s.Level == 400);
        CombatStats Panel(int grade, CupBuild build) => CombatBuild.Stats(attacker, 400, new(grade, 10, 10, 10), build);

        var bare = Panel(0, new());
        Check(Near(bare.Hp, basic.LevelHp) && Near(bare.Attack, basic.LevelAttack) && Near(bare.Defense, basic.LevelDefence),
            "unupgraded panel equals the level table");
        Check(Near(Panel(3, new()).Attack, basic.LevelAttack * 1.06 + 60) && Near(Panel(3, new()).Hp, basic.LevelHp * 1.06 + 9000),
            "limit breaks add 2% and a flat amount each");
        Check(Near(Panel(10, new()).Attack, (basic.LevelAttack * 1.06 + 60) * 1.14), "cores multiply on top of limit breaks");
        var t9 = new CupGear(3110901, 5, (int)attacker.Corporation, null);
        Check(Near(Panel(0, new() { Gear = [t9] }).Attack - bare.Attack, Math.Round(3233 * 1.8)) &&
            Near(Panel(0, new() { Gear = [t9 with { Corp = 0 }] }).Attack - bare.Attack, 3233 + 1616),
            "gear gains 10% per level and 30% for the same manufacturer");
        Check(Near(Panel(0, new() { Bond = 40 }).Attack - bare.Attack, 2340), "bond adds class values");
        Check(Near(Panel(0, new() { PersonalResearch = 10, ClassResearch = 10, CorporationResearch = 10 }).Hp - bare.Hp, 12000) &&
            Near(Panel(0, new() { CorporationResearch = 10 }).Attack - bare.Attack, 250), "research adds per-level values");
        Check(Near(Panel(0, new() { Cube = 1000301, CubeLevel = 15 }).Attack - bare.Attack, 2780), "cube stats follow its level");
        Check(CombatBuild.CubeSkill(40121, 3) == 4012031 && CombatBuild.CubeSkill(40141, 10) == 40141001 && CombatBuild.CubeSkill(40121, 0) == null,
            "both cube skill numbering styles resolve");
        Check(db.ItemHarmonyCubeTable.Values.All(c => db.ItemHarmonyCubeLevelTable.Values.Where(l => l.LevelEnhanceId == c.LevelEnhanceId)
            .All(l => c.HarmonycubeSkillGroup.Zip(l.SkillLevels).All(x => x.First.SkillGroupId == 0 || x.Second.SkillLevel == 0 ||
                CombatBuild.CubeSkill(x.First.SkillGroupId, x.Second.SkillLevel) != null))), "every cube level has its skill rows");

        var owner = db.CharacterTable.Values.First(c => c.IsVisible && c.NameCode == 5020);
        int[] Slots(int level) => [.. CombatBuild.Effects(owner, new() { Favorite = 200101, FavoriteLevel = level }).Replacements.Keys.Order()];
        Check(Slots(0).SequenceEqual([2]) && Slots(1).SequenceEqual([2, 3]) && Slots(2).SequenceEqual([1, 2, 3]),
            "favorite item phases unlock skills in table order");
        Check(CombatBuild.Effects(attacker, new() { Favorite = 200101, FavoriteLevel = 2 }) is { Replacements.Count: 0, StateEffects.Count: 0 },
            "another character's favorite item gives nothing");

        // Panels and battle power the game client itself reported for the calibration fights of 2026-12-15.
        (int Tid, CupTraining Training, CupBuild Build, int Hp, int Attack, int Defense, int Power)[] measured =
        [
            (321004, new(3, 8, 7, 7), new() { Gear = [new(3130901, 3, 0, null), new(3230901, 3, 0, null), new(3330901, 3, 0, null), new(3430901, 3, 0, null)], Bond = 10, PersonalResearch = 20, ClassResearch = 20, CorporationResearch = 20 }, 2627480, 87045, 15236, 72982),
            (203004, new(3, 7, 7, 7), new() { Cube = 1000303, CubeLevel = 5, Bond = 10, PersonalResearch = 20, ClassResearch = 20, CorporationResearch = 20 }, 2697460, 65343, 17560, 72054),
            (217004, new(3, 7, 7, 7), new() { Gear = [new(3110901, 3, 0, null), new(3210901, 3, 0, null), new(3310901, 3, 0, null), new(3410901, 3, 0, null)], Bond = 10, PersonalResearch = 20, ClassResearch = 20, CorporationResearch = 20 }, 2368034, 104342, 16063, 75857),
            (422004, new(3, 7, 7, 7), new() { Bond = 10, PersonalResearch = 20, ClassResearch = 20, CorporationResearch = 20 }, 2196159, 96700, 14920, 70355),
            (201002, new(1, 7, 7, 7), new() { Favorite = 100102, FavoriteLevel = 3, Bond = 10, PersonalResearch = 20, ClassResearch = 20, CorporationResearch = 20 }, 1750466, 87887, 13646, 64714),
            (321001, new(0, 8, 8, 8), new() { Bond = 1 }, 2257963, 75265, 12641, 63534),
            (203004, new(3, 7, 7, 7), new() { Bond = 1 }, 2641784, 63884, 17150, 67717),
            (217011, new(10, 7, 7, 7), new() { Bond = 1 }, 2465931, 109209, 16712, 79145),
            (422011, new(10, 7, 7, 7), new() { Bond = 40 }, 2525952, 111876, 17113, 81068),
            (201003, new(2, 7, 7, 7), new() { Bond = 20 }, 1647128, 85563, 13013, 58769),
            (321001, new(0, 8, 8, 8), new() { Gear = [new(3130901, 5, 3, null), new(3230901, 5, 3, null), new(3330901, 5, 3, null), new(3430901, 5, 3, null)], Bond = 1 }, 2522383, 84083, 14400, 71291),
            (203001, new(0, 8, 8, 8), new() { Gear = [new(3121001, 3, 0, [7000815, 7000515, 7000705]), new(3221001, 3, 0, [7000815, 7000515, 7000705]), new(3321001, 3, 0, [7000815, 7000515, 7000705]), new(3421001, 3, 0, [7000815, 7000515, 7000705])], Bond = 1 }, 2874480, 69689, 18496, 124242),
            (217001, new(0, 8, 8, 8), new() { Favorite = 201401, FavoriteLevel = 2, Bond = 1 }, 2333967, 100006, 15606, 81517),
            (422001, new(0, 7, 7, 7), new() { Bond = 1 }, 2032167, 90318, 13548, 65073),
            (201001, new(0, 7, 7, 7), new() { Gear = [new(3110901, 1, 0, null), new(3210901, 1, 0, null), new(3310901, 1, 0, null), new(3410901, 1, 0, null)], Bond = 1 }, 1703427, 87755, 13164, 60229),
            (321011, new(10, 1, 1, 1), new() { Gear = [new(3131001, 5, 0, [7000815, 7000515, 7000705]), new(3231001, 5, 0, [7000815, 7000515, 7000705]), new(3331001, 5, 0, [7000815, 7000515, 7000705]), new(3431001, 5, 0, [7000815, 7000515, 7000705])], Bond = 30, PersonalResearch = 60, ClassResearch = 60, CorporationResearch = 60 }, 3277444, 107954, 19338, 137040),
            (203006, new(5, 1, 1, 1), new() { Bond = 30, PersonalResearch = 60, ClassResearch = 60, CorporationResearch = 60 }, 2869236, 69137, 18772, 62448),
            (217011, new(10, 1, 1, 1), new() { Gear = [new(3111001, 5, 0, null), new(3211001, 5, 0, null), new(3311001, 5, 0, null), new(3411001, 5, 0, null)], Favorite = 100102, FavoriteLevel = 15, Bond = 30, PersonalResearch = 60, ClassResearch = 60, CorporationResearch = 60 }, 3260735, 138877, 22187, 95808),
            (422004, new(3, 1, 1, 1), new() { Gear = [new(3110901, 5, 4, null), new(3210901, 5, 4, null), new(3310901, 5, 4, null), new(3410901, 5, 4, null)], Bond = 40, PersonalResearch = 60, ClassResearch = 60, CorporationResearch = 60 }, 2525727, 110218, 17194, 68398),
            (201003, new(2, 1, 1, 1), new() { Favorite = 100101, FavoriteLevel = 5, Bond = 1, PersonalResearch = 60, ClassResearch = 60, CorporationResearch = 60 }, 1745614, 87652, 13792, 54271),
        ];
        int exact = measured.Count(m =>
        {
            var s = CombatBuild.Stats(db.CharacterTable[m.Tid], 400, m.Training, m.Build);
            if ((s.Hp, s.Attack, s.Defense, s.Power) == (m.Hp, m.Attack, m.Defense, m.Power)) return true;
            Console.WriteLine($"  {m.Tid}: {s} instead of {m.Hp}/{m.Attack}/{m.Defense}/{m.Power}");
            return false;
        });
        Check(exact == measured.Length, $"{exact} of {measured.Length} measured panels match the client exactly");

        int[] ids = [80, 111, 12, 101, 271];
        ChampionLineup Line(CupBuild? build, Func<int, CupBuild?>? each = null) => new(0, null, ids.Select((id, i) =>
        {
            var c = first[id];
            return new ChampionSlot(1, i + 1, i + 1, c.Id, 0, 50000, (int)c.UseBurstSkill)
                { Training = new(3, 10, 10, 10), Build = each == null ? build : each(i) };
        }).ToList());
        CupReplay Fight(CupBuild? red, CupBuild? blue) => ChampionBattle.Run([1, 9, 4, 7], 1, 400, Line(red), Line(blue));
        var plain = new CupBuild();
        Check(Fight(null, null).Pack().SequenceEqual(Fight(null, plain).Pack()), "mixed rule sets fall back to the old rules for both sides");
        var armed = new CupBuild { Bond = 30, Gear = [new(3111001, 5, 0, [7000815, 7000515]), new(3211001, 5, 0, [7000815])] };
        var fight = Fight(armed, plain);
        Check(fight.Units[0].Attack > Fight(plain, plain).Units[0].Attack && fight.RedWon && !Fight(plain, armed).RedWon,
            "equipped squads win on either side");
        Check(fight.Pack().SequenceEqual(Fight(armed, plain).Pack()), "detailed battles stay deterministic");
        int Damage(CupBuild b) => Fight(b, plain).Events.First(e => e.Source == 0 && e.Target >= 5 && e.Kind == CupAction.Hit).Amount;
        // Attack rules read off the same fights. These five use assault rifles, a shotgun and a sniper rifle.
        ChampionLineup Squad() => new(0, null, new[] { 321004, 203004, 217004, 422004, 201002 }.Select((tid, i) => new ChampionSlot(1, i + 1, i + 1,
            tid, 0, 50000, (int)db.CharacterTable[tid].UseBurstSkill) { Training = new(3, 7, 7, 7), Build = plain }).ToList());
        var tallies = new ChampionBattle.CupTally[10];
        var duel = ChampionBattle.Run([1, 9, 4, 7], 1, 400, Squad(), Squad(), tallies);
        int FirstTarget(int unit) => duel.Events.First(e => e.Source == unit && e.Target / 5 != unit / 5 && e.Kind is CupAction.Hit or CupAction.Critical).Target;
        Check(FirstTarget(0) == 9 && FirstTarget(5) == 4 && FirstTarget(1) == 5 && FirstTarget(2) == 5,
            "sniper rifles aim at the last position, other weapons at the first");
        var pellets = duel.Events.Where(e => e.Source == 1 && e.Kind is CupAction.Hit or CupAction.Critical).ToArray();
        Check(pellets.Take(10).All(e => e.Ms == pellets[0].Ms) && pellets.GroupBy(e => e.Ms).Any(g => g.DistinctBy(e => e.Kind).Count() == 2),
            "every shotgun pellet lands and crits on its own");
        var shots = duel.Events.Where(e => e.Source == 4 && e.Kind is CupAction.Hit or CupAction.Critical).Select(e => e.Ms).Distinct().Take(3).ToArray();
        Check(shots[1] - shots[0] == 100 && shots[2] - shots[1] == 100, "720 rounds per minute fire every six frames");
        Check(tallies.Any(t => t.CoverHits > 0) && tallies.Sum(t => t.Dealt) >= tallies.Sum(t => t.BodyDamage + t.CoverDamage), "reloading units are shot behind their cover");
        Check(tallies.Take(5).Sum(t => t.Energy) <= 1_000_000 && tallies[0].Energy % 28000 == 0, "burst energy follows the weapon table per hit");

        // The second calibration round: every weapon type, bursts and full bursts. Each squad was fought twice in the client.
        ChampionLineup Second(params (int Tid, int A, int B, int C)[] squad) => new(0, null, squad.Select((s, i) => new ChampionSlot(1, i + 1, i + 1,
            s.Tid, 0, 50000, (int)db.CharacterTable[s.Tid].UseBurstSkill) { Training = new(3, s.A, s.B, s.C), Build = new() { Bond = 10 } }).ToList());
        var own = Second((338004, 8, 8, 8), (319104, 8, 8, 8), (328204, 8, 8, 8), (338104, 8, 8, 7), (583504, 8, 7, 7));
        // Single hits the client reported, each of which depends on several buffs at once.
        (string Name, ChampionLineup Rival, bool Won, double Seconds, int[] Hits)[] second =
        [
            ("shotguns, taunt and stealth", Second((311204, 8, 8, 7), (301504, 8, 7, 7), (343004, 7, 7, 7), (140204, 7, 7, 7), (586004, 7, 7, 7)),
                false, 15.2, [638380, 340369]),
            ("barrier and penetration", Second((360104, 8, 8, 8), (136104, 8, 8, 8), (204304, 8, 8, 8), (320004, 8, 8, 7), (204004, 8, 7, 7)),
                true, 13.6, [567341, 238765, 353609, 374559]),
            ("weapon change and damage to all", Second((343204, 7, 7, 7), (218104, 7, 7, 7), (328104, 7, 7, 7), (352204, 7, 7, 7), (357004, 7, 7, 7)),
                false, 16.8, [386953, 1275737, 345065, 129781]),
        ];
        foreach (var (name, rival, won, seconds, hits) in second)
        {
            var fights = Enumerable.Range(0, 60).Select(i => ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, own, rival)).ToArray();
            double median = fights.Select(f => f.Duration / 1000d).Order().ElementAt(30);
            var seen = fights.SelectMany(f => f.Events).Select(e => e.Amount).ToHashSet();
            foreach (int missing in hits.Where(h => !seen.Contains(h)))
            {
                var before = Enumerable.Range(0, 60).Select(i => ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400,
                    own, rival, null, ChampionBattle.TimingRules)).FirstOrDefault(r => r.Events.Any(e => e.Amount == missing));
                if (before == null) continue;
                var reference = before.Events.First(e => e.Amount == missing);
                Console.WriteLine($"TRACE v4 {reference} caster {before.Units[reference.Source].Tid} victim {before.Units[reference.Target].Tid}");
                foreach (var result in new[]{before,fights[0]})
                    Console.WriteLine("TRACE " + string.Join(" ", result.Events.Where(e => e.Kind is CupAction.Burst or CupAction.FullBurst ||
                        e.Source == reference.Source && e.Target == reference.Target && e.Kind == reference.Kind)
                        .Take(20).Select(e => $"{e.Ms}:{e.Source}:{e.Kind}:{e.Amount}")));
            }
            Check(fights.Count(f => f.RedWon == won) >= 57 && Math.Abs(median - seconds) < 1 && hits.All(seen.Contains),
                $"client fights with {name} are reproduced ({median:0.0} of {seconds:0.0} s{string.Concat(hits.Where(h => !seen.Contains(h)).Select(h => $", no hit of {h}"))})");
        }

        // The third round, all twenty characters new and equipped. Effects that repeat every second, stacks that multiply another
        // effect and volleys that schedule their own next shot decide these fights.
        ChampionSlot Armed(int id, int slot, int grade, bool overload, int cube, int collection, int bond, int item = 0)
        {
            var row = item != 0 ? db.CharacterTable[id] : db.CharacterTable.Values.First(c => c.NameCode == db.CharacterTable[id].NameCode && c.GradeCoreId == 1 + grade);
            int role = row.Class switch { CharacterClassType.Attacker => 1, CharacterClassType.Defender => 2, _ => 3 };
            var build = new CupBuild
            {
                Bond = bond, Cube = cube, CubeLevel = cube > 0 ? 5 : 0, FavoriteLevel = Math.Max(0, collection),
                Gear = Enumerable.Range(1, 4).Select(part => new CupGear(3000001 + part * 100000 + role * 10000 + (overload ? 1000 : 900), 5,
                    (int)row.Corporation, overload ? [7000815, 7000515, 7000705] : null)).ToList(),
                Favorite = item > 0 ? item : collection < 0 ? 0 : db.FavoriteItemTable.Values.First(f => f.NameCode == 0 && f.FavoriteRare == FavoriteItemRare.SR &&
                    f.WeaponType == db.CharacterShots[row.ShotId].WeaponType).Id
            };
            var training = new CupTraining(grade, 7, 7, 7);
            return new(1, slot, slot, row.Id, 0, CombatBuild.Stats(row, 400, training, build).Power, (int)row.UseBurstSkill) { Training = training, Build = build };
        }
        ChampionLineup Third(int[] squad, int[] overloads, int cubed = 0) => new(0, null, squad.Select((id, i) =>
            Armed(id, i + 1, 3, overloads.Contains(i + 1), cubed == i + 1 ? 1000303 : 0, -1, 10)).ToList());
        var player = Third([423201, 141101, 111101, 116201, 111001], [2, 5], 3);
        (string Name, ChampionLineup Rival, double Seconds)[] third =
        [
            ("sustained damage", Third([258101, 201401, 113101, 140101, 317101], [2, 5]), 12.0),
            ("linked stacks", Third([141201, 110201, 313201, 327001, 218201], [1, 4]), 21.3),
            ("volleys", new(0, null, [Armed(112101, 1, 10, false, 0, 15, 10), Armed(209101, 2, 10, false, 0, 15, 10), Armed(586101, 3, 7, false, 0, -1, 30),
                Armed(314201, 4, 10, false, 0, 5, 10), Armed(324001, 5, 10, false, 0, 15, 30)]), 24.2),
        ];
        foreach (var (name, rival, seconds) in third)
        {
            var fights = Enumerable.Range(0, 60).Select(i => ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, player, rival)).ToArray();
            double median = fights.Select(f => f.Duration / 1000d).Order().ElementAt(30);
            // Ten shots, one every fifth of a second. A single fight may lack one: it hit a target that was immune.
            var volley = fights.SelectMany(f => f.Events).Where(e => e.Source == 3 && e.Kind == CupAction.Skill).Select(e => e.Ms).ToHashSet();
            Check(fights.Count(f => f.RedWon) >= 57 && Math.Abs(median - seconds) < 3 && Enumerable.Range(0, 5).All(i => volley.Contains(i * 200)),
                $"client fights with {name} are reproduced ({median:0.0} of {seconds:0.0} s)");
        }

        // The fourth round: one fight for each rule that decides it.
        ChampionLineup Fourth(params (int Tid, int Grade, bool Overload, int Cube, int Item, int Bond)[] squad) => new(0, null, squad.Select((s, i) =>
            Armed(s.Tid, i + 1, s.Grade, s.Overload, s.Cube, s.Item > 0 ? 5 : -1, s.Bond, s.Item)).ToList());
        (string Name, ChampionLineup Own, ChampionLineup Rival, bool Won, double Seconds)[] fourth =
        [
            ("a decoy that only shotguns shoot at", Fourth((111004, 3, false, 0, -1, 10), (451504, 3, true, 0, -1, 10), (112104, 3, false, 1000303, -1, 10), (583303, 2, false, 0, -1, 10), (207104, 3, true, 0, -1, 10)),
                Fourth((207304, 3, false, 0, -1, 10), (328304, 3, true, 0, -1, 10), (201103, 2, false, 0, -1, 10), (319504, 3, false, 0, -1, 10), (204004, 3, true, 0, -1, 10)), true, 10.2),
            ("projectiles that stick and explode", Fourth((580008, 7, false, 0, -1, 30), (319303, 2, false, 0, -1, 10), (129004, 3, false, 1000306, -1, 10), (204304, 3, true, 0, -1, 10), (360104, 3, false, 0, -1, 10)),
                Fourth((339206, 5, false, 0, 100502, 10), (110504, 3, false, 0, -1, 10), (201604, 3, false, 0, -1, 10), (352204, 3, true, 0, -1, 10), (244104, 3, false, 0, -1, 10)), false, 18.1),
            ("shots that strike the neighbors", Fourth((447004, 3, true, 0, -1, 10), (447304, 3, false, 0, -1, 10), (447206, 5, false, 0, 100102, 10), (218004, 3, false, 1000301, -1, 10), (203204, 3, false, 0, -1, 10)),
                Fourth((150006, 5, false, 0, 100202, 10), (581004, 3, false, 0, -1, 10), (338104, 3, false, 0, -1, 10), (306204, 3, true, 0, -1, 10), (580104, 3, false, 0, -1, 10)), true, 10.4),
        ];
        foreach (var (name, mine, rival, won, seconds) in fourth)
        {
            var fights = Enumerable.Range(0, 60).Select(i => ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, mine, rival)).ToArray();
            double median = fights.Select(f => f.Duration / 1000d).Order().ElementAt(30);
            Check(fights.Count(f => f.RedWon == won) >= 54 && Math.Abs(median - seconds) < 2.5,
                $"client fights with {name} are reproduced ({median:0.0} of {seconds:0.0} s)");
        }

        // Nobody may hang or break a battle, whatever weapon or skill the next season brings.
        var everyone = first.Values.Where(c => db.CharacterShots.ContainsKey(c.ShotId)).OrderBy(c => c.Id).ToArray();
        int longest = 0;
        for (int i = 0; i < everyone.Length; i++)
        {
            var five = Enumerable.Range(0, 5).Select(k => (everyone[(i + k * 37) % everyone.Length].Id, 10, 10, 10)).ToArray();
            if (five.DistinctBy(x => x.Id).Count() < 5) continue;
            longest = Math.Max(longest, ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, Second(five), own).Events.Count);
        }
        Check(longest is > 0 and < 100_000, $"all {everyone.Length} characters fight without errors (longest log {longest} events)");

        var one = new CupBuild { Gear = [new(3111001, 0, 0, [7000815]), new(3211001, 0, 0, null)] };
        var two = new CupBuild { Gear = [new(3111001, 0, 0, [7000815]), new(3211001, 0, 0, [7000815])] };
        Check(Damage(two) > Damage(one), "the same line on two pieces counts twice");

        // Finished seasons are recomputed from their seeds whenever somebody opens a replay.
        var legacy = Enumerable.Range(0, 40).SelectMany(i => ChampionBattle.Run([(byte)i, 9, 4, 7], 1 + i % 5, 400,
            Line(null) with { Slots = [.. Line(null).Slots.Select(s => s with { Round = 1 + i % 5 })] },
            Line(null) with { Slots = [.. Line(null).Slots.Select(s => s with { Round = 1 + i % 5, Power = 50000 - i * 100 })] }).Pack()).ToArray();
        string print = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(legacy));
        Check(print == LegacyFights, "older seasons replay exactly as before");

        var slot = JsonConvert.DeserializeObject<ChampionSlot>(JsonConvert.SerializeObject(Line(armed).Slots[0]))!;
        Check(slot.Build is { Bond: 30, Gear.Count: 2 } && slot.Build.Gear[0].Options!.SequenceEqual([7000815, 7000515]), "builds survive saving");
        Check(!JsonConvert.SerializeObject(Line(null).Slots[0]).Contains("Build") &&
            !JsonConvert.SerializeObject(new ChampionSeason()).Contains("Rules"), "older saves keep their format");

        // Every collection and cube must load and fight without errors.
        foreach (var cube in db.ItemHarmonyCubeTable.Keys) Fight(new() { Cube = cube, CubeLevel = 15 }, plain);
        int favorites = 0;
        foreach (var item in db.FavoriteItemTable.Values)
        {
            var user = item.NameCode > 0 ? first.Values.FirstOrDefault(c => c.NameCode == item.NameCode) : null;
            if (item.NameCode > 0 && user == null) continue;
            var line = Line(new() { Favorite = item.Id, FavoriteLevel = item.MaxLevel });
            if (user != null && line.Slots.All(s => s.Tid != user.Id)) line.Slots[0] = line.Slots[0] with { Tid = user.Id, Burst = (int)user.UseBurstSkill };
            if (ChampionBattle.Run([1, 9, 4, 7], 1, 400, line, Line(plain)).Events.Count == 0) throw new Exception("Empty battle for " + item.Id);
            favorites++;
        }
        Check(favorites > 12, $"all cubes and {favorites} collections fight without errors");
        if (failed > 0) throw new Exception($"Champion builds failed: {failed}");
    }
}
