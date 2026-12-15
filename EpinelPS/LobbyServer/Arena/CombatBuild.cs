using System.Globalization;
using System.Runtime.CompilerServices;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;

namespace EpinelPS.LobbyServer.Arena;

internal readonly record struct CombatStats(double Hp, double Attack, double Defense, int Power);

/// <summary>Skills granted by equipment, cube and collection, plus the slots a favorite item replaces.</summary>
internal sealed record CombatEffects(List<int> StateEffects, Dictionary<int, (TableType Table, int Id)> Replacements);

/// <summary>
/// Freezes the upgrades a character brings to a fixed-level battle and turns them into panel stats.
/// Values come from the static tables. The order of operations and rounding in <see cref="Stats"/> reproduce
/// all 60 panel values and the battle power of four client battle reports (see ArenaCalibration).
/// </summary>
internal static class CombatBuild
{
    private static readonly ConditionalWeakTable<GameData, Dictionary<(int Group, int Level), CharacterStatRecord>> Levels = new();

    internal static CharacterStatRecord? LevelStats(CharacterRecord row, int level) =>
        Levels.GetValue(GameData.Instance, db => db.characterStatTable.Values
            .GroupBy(s => (s.Group, s.Level)).ToDictionary(g => g.Key, g => g.First()))
            .GetValueOrDefault((row.StatEnhanceId, level));

    private static double Setting(string key, double fallback) =>
        double.TryParse(GameData.Instance.GameSettings.GetValueOrDefault(key)?.Value, NumberStyles.Float,
            CultureInfo.InvariantCulture, out double n) ? n : fallback;

    /// <summary>Reads one owner's inventory once, so a whole roster can be frozen cheaply.</summary>
    internal sealed class Inventory
    {
        private readonly User owner;
        private readonly ILookup<long, DbItemData> gear;
        private readonly Dictionary<long, NetEquipmentAwakeningOption> options;
        private readonly Dictionary<long, NetUserHarmonyCubeData> cubes = [];

        internal Inventory(User user)
        {
            owner = user;
            gear = user.Items.Where(i => i.Csn > 0 && GameData.Instance.ItemEquipTable.ContainsKey(i.ItemType)).ToLookup(i => i.Csn);
            options = user.EquipmentAwakenings.Where(a => !a.IsNewData).GroupBy(a => a.Isn).ToDictionary(g => g.Key, g => g.First().Option);
            // Arena modes use their own cube assignments, not the campaign ones.
            foreach (var cube in ArenaHarmonyCubeService.Snapshot(user))
                foreach (long csn in cube.CsnList) cubes.TryAdd(csn, cube);
        }

        internal CupBuild Freeze(CharacterModel c)
        {
            var db = GameData.Instance;
            var row = db.CharacterTable[c.Tid];
            var worn = gear[c.Csn].DistinctBy(i => db.ItemEquipTable[i.ItemType].ItemSubType).OrderBy(i => i.ItemType)
                .Select(i =>
                {
                    var o = options.GetValueOrDefault(i.Isn);
                    int[] lines = o == null ? [] : new[] { o.Option1Id, o.Option2Id, o.Option3Id }.Where(id => id > 0).ToArray();
                    return new CupGear(i.ItemType, i.Level, i.Corp, lines.Length == 0 ? null : lines);
                }).ToList();
            var cube = cubes.GetValueOrDefault(c.Csn);
            var favorite = owner.FavoriteItems.FirstOrDefault(f => f.Csn == c.Csn);
            int Research(RecycleType type, string subtype) => owner.ResearchProgress.Where(r =>
                    db.RecycleResearchStats.TryGetValue(r.Key, out var s) && s.RecycleType == type && s.RecycleSubType.ToString() == subtype)
                .Select(r => r.Value.Level).FirstOrDefault();
            return new CupBuild
            {
                Gear = worn.Count == 0 ? null : worn,
                Cube = cube?.Tid ?? 0, CubeLevel = cube?.Lv ?? 0,
                Favorite = favorite?.Tid ?? 0, FavoriteLevel = favorite?.Lv ?? 0,
                Bond = owner.BondInfo.FirstOrDefault(b => b.NameCode == row.NameCode)?.Lv ?? 0,
                PersonalResearch = Research(RecycleType.Personal, nameof(RecycleSubType.Personal)),
                ClassResearch = Research(RecycleType.Class, row.Class.ToString()),
                CorporationResearch = Research(RecycleType.Corporation, row.Corporation.ToString())
            };
        }
    }

    internal static CombatStats Stats(CharacterRecord row, int level, CupTraining training, CupBuild build)
    {
        var db = GameData.Instance;
        var s = LevelStats(row, level) ?? throw new InvalidDataException($"No level {level} stats for {row.Id}");
        // Saved grade counts limit breaks first, then cores. SSR has three breaks, SR two, R none.
        int grade = Math.Min(training.Grade, row.OriginalRare switch { OriginalRareType.SSR => 3, OriginalRareType.SR => 2, _ => 0 });
        int core = Math.Max(0, training.Grade - grade);
        double hp = s.LevelHp, attack = s.LevelAttack, defense = s.LevelDefence;
        var enhance = db.CharacterStatEnhancements.GetValueOrDefault(row.StatEnhanceId);
        if (enhance != null)
        {
            double ratio = 1 + grade * enhance.GradeRatio / 10000d;
            hp = Floor(hp * ratio) + grade * enhance.GradeHp;
            attack = Floor(attack * ratio) + grade * enhance.GradeAttack;
            defense = Floor(defense * ratio) + grade * enhance.GradeDefence;
        }
        // Despite the "Rate" names these are flat values per bond level.
        if (build.Bond > 0 && db.AttractiveLevelTable.Values.FirstOrDefault(a => a.AttractiveLevel == build.Bond) is { } bond)
        {
            var (h, a, d) = row.Class switch
            {
                CharacterClassType.Attacker => (bond.AttackerHpRate, bond.AttackerAttackRate, bond.AttackerDefenceRate),
                CharacterClassType.Defender => (bond.DefenderHpRate, bond.DefenderAttackRate, bond.DefenderDefenceRate),
                CharacterClassType.Supporter => (bond.SupporterHpRate, bond.SupporterAttackRate, bond.SupporterDefenceRate),
                _ => (0, 0, 0)
            };
            hp += h; attack += a; defense += d;
        }
        void Research(RecycleType type, string subtype, int at)
        {
            if (at <= 0 || db.RecycleResearchStats.Values.FirstOrDefault(r => r.RecycleType == type &&
                    r.RecycleSubType.ToString() == subtype) is not { } r) return;
            hp += (double)r.Hp * at; attack += (double)r.Attack * at; defense += (double)r.Defence * at;
        }
        Research(RecycleType.Personal, nameof(RecycleSubType.Personal), build.PersonalResearch);
        Research(RecycleType.Class, row.Class.ToString(), build.ClassResearch);
        Research(RecycleType.Corporation, row.Corporation.ToString(), build.CorporationResearch);
        if (enhance != null)
        {
            double Core(double value, long bonus) => Math.Round(value * core * bonus / 10000d, MidpointRounding.AwayFromZero);
            hp += Core(hp, enhance.CoreHp);
            attack += Core(attack, enhance.CoreAttack);
            defense += Core(defense, enhance.CoreDefence);
        }

        void Add(StatType type, double value)
        {
            if (type == StatType.Hp) hp += value;
            else if (type == StatType.Atk) attack += value;
            else if (type == StatType.Defence) defense += value;
        }
        double perLevel = Setting("EquipIncreaseStatBonus", .1), sameMaker = Setting("EquipCorporationStatBonus", .3);
        foreach (var g in build.Gear ?? [])
        {
            if (!db.ItemEquipTable.TryGetValue(g.Tid, out var item)) continue;
            // The client adds both bonuses as separately rounded amounts. Its level factor is a float,
            // which decides the halves: three levels of 0.1 are slightly more than 0.3.
            float levels = (float)perLevel * g.Level;
            double maker = g.Corp != 0 && g.Corp == (int)row.Corporation ? sameMaker : 0;
            foreach (var stat in item.Stat)
                Add(stat.StatType, stat.StatValue + Math.Round((double)stat.StatValue * levels) + Math.Round(Math.Round(stat.StatValue * maker, 6)));
        }
        foreach (var stat in CubeLevel(build)?.HarmonycubeStats ?? []) Add(stat.StatType, stat.StatRate);
        foreach (var stat in Favorite(row, build).Level?.FavoriteitemStatData ?? []) Add(stat.StatType, stat.StatValue);

        double crit = 1 + row.CriticalRatio / 10000d * (row.CriticalDamage / 10000d - 1);
        double skills = Setting("SkillBaseToBattlePower", 1.3) + training.Skill1 * Setting("Skill1ToBattlePower", .01) +
            training.Skill2 * Setting("Skill2ToBattlePower", .01) + training.Ultimate * Setting("BurstSkillToBattlePower", .02);
        // Overload lines, cube skills and collection skills carry their own power value.
        skills += Effects(row, build).StateEffects.SelectMany(Functions).Sum(f => f.FunctionBattlepower) / 10000d;
        double power = (crit * attack * Setting("AttackToBattlePower", 18) +
            (defense * Setting("DefenseToBattlePower", 100) + hp) * Setting("HpToBattlePower", .7)) * skills / 100;
        return new(hp, attack, defense, (int)Math.Round(power));
    }

    private static double Floor(double value) => Math.Floor(value + 1e-6);

    internal static IEnumerable<FunctionRecord> Functions(int stateEffect)
    {
        var db = GameData.Instance;
        var state = db.StateEffects[stateEffect];
        foreach (int id in state.Functions.Select(f => f.Function).Concat(state.UseFunctionIdList)
                     .Concat(state.HurtFunctionIdList).Where(f => f > 0).Distinct())
            if (db.FunctionRecords.TryGetValue(id, out var f)) yield return f;
    }

    private static ItemHarmonyCubeLevelRecord? CubeLevel(CupBuild build) =>
        build.Cube > 0 && GameData.Instance.ItemHarmonyCubeTable.TryGetValue(build.Cube, out var cube)
            ? GameData.Instance.ItemHarmonyCubeLevelTable.Values.FirstOrDefault(l => l.LevelEnhanceId == cube.LevelEnhanceId && l.Level == build.CubeLevel)
            : null;

    private static (FavoriteItemRecord? Item, FavoriteItemLevelRecord? Level) Favorite(CharacterRecord row, CupBuild build)
    {
        var db = GameData.Instance;
        if (build.Favorite <= 0 || !db.FavoriteItemTable.TryGetValue(build.Favorite, out var item)) return default;
        // A collection fits a weapon type; a favorite item fits one character.
        bool fits = item.NameCode > 0 ? item.NameCode == row.NameCode
            : db.CharacterShots.TryGetValue(row.ShotId, out var shot) && shot.WeaponType == item.WeaponType;
        if (!fits) return default;
        return (item, db.FavoriteItemLevelTable.Values.FirstOrDefault(l => l.LevelEnhanceId == item.LevelEnhanceId && l.Level == build.FavoriteLevel));
    }

    internal static CombatEffects Effects(CharacterRecord row, CupBuild build)
    {
        var db = GameData.Instance;
        // Two pieces may roll the same line, so duplicates are kept on purpose.
        var effects = (build.Gear ?? []).SelectMany(g => g.Options ?? []).Where(db.StateEffects.ContainsKey).ToList();
        var replacements = new Dictionary<int, (TableType, int)>();

        if (CubeLevel(build) is { } level)
        {
            var groups = db.ItemHarmonyCubeTable[build.Cube].HarmonycubeSkillGroup;
            for (int i = 0; i < Math.Min(groups.Count, level.SkillLevels.Count); i++)
                if (CubeSkill(groups[i].SkillGroupId, level.SkillLevels[i].SkillLevel) is int id) effects.Add(id);
        }
        var (item, upgrade) = Favorite(row, build);
        if (item != null && upgrade != null)
        {
            for (int i = 0; i < Math.Min(item.CollectionSkillGroupData.Count, upgrade.CollectionSkillLevelData.Count); i++)
            {
                int id = item.CollectionSkillGroupData[i].CollectionSkillId * 100 + upgrade.CollectionSkillLevelData[i].CollectionSkillLevel;
                if (item.CollectionSkillGroupData[i].CollectionSkillId > 0 && db.StateEffects.ContainsKey(id)) effects.Add(id);
            }
            // Each favorite-item phase upgrades the next listed skill.
            foreach (var skill in item.FavoriteitemSkillGroupData.Take(upgrade.Grade))
                if (skill.FavoriteSkillId > 0) replacements[skill.SkillChangeSlot] = (skill.SkillTable, skill.FavoriteSkillId);
        }
        return new(effects, replacements);
    }

    // Group 40071 means cube 4007, skill 1. Rows are 4007 + level (two digits) + skill, where one cube pads the skill too.
    internal static int? CubeSkill(int group, int level)
    {
        if (group <= 0 || level <= 0) return null;
        int cube = group / 10, skill = group % 10;
        int id = (cube * 100 + level) * 10 + skill;
        if (GameData.Instance.StateEffects.ContainsKey(id)) return id;
        id = (cube * 100 + level) * 100 + skill;
        return GameData.Instance.StateEffects.ContainsKey(id) ? id : null;
    }

    internal static CoverStatEnhanceRecord? Cover(int level) =>
        GameData.Instance.CoverStatEnhancements.Values.FirstOrDefault(c => c.Lv == level);
}
