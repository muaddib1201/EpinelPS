using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using Newtonsoft.Json;

// Upgrades frozen into champion lineups: panel stats, granted skills and their effect in battle.
internal static class ChampionBuildChecks
{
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
            Near(Panel(0, new() { Gear = [t9 with { Corp = 0 }] }).Attack - bare.Attack, Math.Round(3233 * 1.5, MidpointRounding.AwayFromZero)),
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
        var one = new CupBuild { Gear = [new(3111001, 0, 0, [7000815]), new(3211001, 0, 0, null)] };
        var two = new CupBuild { Gear = [new(3111001, 0, 0, [7000815]), new(3211001, 0, 0, [7000815])] };
        Check(Damage(two) > Damage(one), "the same line on two pieces counts twice");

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
