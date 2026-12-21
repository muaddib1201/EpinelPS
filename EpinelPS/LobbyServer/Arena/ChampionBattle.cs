using System.Buffers.Binary;
using System.Security.Cryptography;
using EpinelPS.Data;
using F = EpinelPS.Data.FunctionType;
using T = EpinelPS.Data.TimingTriggerType;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("ArenaRegression")]
[assembly: InternalsVisibleTo("ArenaCalibration")]

namespace EpinelPS.LobbyServer.Arena;

// Local PvP rules v2. Times in the data tables are centiseconds, ratios in basis points.
// Only the two locked squads and the static tables are inputs. No viewer or live account reads.
internal sealed partial class ChampionBattle
{
    const int Gauge = 1_000_000;
    // ArenaFieldResourceTable, ArenaChampion (row 3). Keep old season clocks stable.
    int Limit => champion ? CupReplay.ChampionLimitMs : 60_000;
    // Seasons from this rule set on freeze equipment, cubes, collections, bond and research with each lineup.
    internal const int BuildRules = 3;
    // Keep already seeded cups on their original timing, even for rounds yet to play.
    internal const int TimingRules = 4;
    internal const int ImpactRules = 5;
    internal const int ChampionRules = 6;
    // V6 with the launcher and sniper recovery that 49 client reports and EX-S agree on.
    internal const int MeasuredRules = 7;
    internal static int SeasonRules { get; set; } = MeasuredRules;
    bool champion;
    bool measured;
    bool impacts;

    // EX-S expresses time in sixtieths, including at 30 FPS. Round endpoints
    // rather than every interval so repeated shots never accumulate drift.
    internal static int FrameMs(int frame) => (frame * 1000 + 30) / 60;
    static int Frame(int ms) => (ms * 60 + 500) / 1000;
    int AfterFrames(int count) => FrameMs(Frame(now) + count);

    bool timed;
    readonly List<CupEvent> events = new(1024);
    readonly Fighter[] units = new Fighter[10];
    readonly Team[] teams = [new(), new()];
    uint random;
    int now;

    // Stable insertion order is significant for effects due in the same frame.
    readonly PriorityQueue<Action, (int Ms, int Serial)> pending = new();
    int serial, barrierId;
    void Later(int delay, Action action)
    {
        if (delay > 0 && delay <= Limit - now)
            pending.Enqueue(action, (now + delay, serial++));
    }

    sealed class Team
    {
        public int Alive = 5, Energy, Step, NextBurst, Cycles, ExtraDuration, ChainDeadline;
    }

    sealed class Fighter(int index, CupUnit data, CharacterRecord row, CharacterShotRecord shot)
    {
        public readonly int Index = index, Side = index / 5;
        public readonly CupUnit Data = data;
        public readonly CharacterRecord Row = row;
        public readonly CharacterShotRecord BaseShot = shot;
        public CharacterShotRecord Shot = shot;
        public int Hp = data.Hp, MaxHp = data.Hp, Ammo = Math.Max(1, shot.MaxAmmo), Rpm = Math.Max(60, shot.RateOfFire);
        public int Next, Cooldown, Shots, Stun, BurstCount;
        public int BarrierId, Shield, Cover = data.Hp / 2, BaseCover = data.Hp / 2, MaxCover = data.Hp / 2, CoverDefense, Decoy, DecoyUntil;
        // Full upgrades are known. Older lineups keep the approximations they were seeded with.
        public bool Detailed;
        // Detailed battles only: shots that land while a unit reloads hit its cover.
        public int HiddenFrom, HiddenUntil, HideEvery = 1, HideFor = 1;
        public CupTally Tally = new();
        public int UltimateId = row.UltiSkillId;
        public int ChangeId, ChangedDamage, ChangedRate, ShotsLeft, OldAmmo, ReloadUntil;
        // Detailed battles only: the fire rate and the time a swapped weapon was put away.
        public int OldRpm, SwappedAt;
        // Projectiles that stick to a unit until their owner sets them off: the unit and the share of attack.
        public readonly List<(Fighter Unit,double Ratio)> Stuck = [];
        public CharacterShotRecord? StuckShot;
        public int MarkedUntil, MarkLimit, MarkDamage;
        public CharacterSkillRecord? LockOn, Swap;
        public Fighter? Focus;
        // Last target of the weapon in slot order.
        public Fighter? Aim;
        public Fighter? Redirect;
        public int ChargeMs, Life;
        public readonly List<Fighter> Locked = [];
        public Fighter? Marker;
        public readonly List<Active> Actives = [];
        public readonly List<FunctionRecord> Upgrades = [];
        public readonly Dictionary<T,List<FunctionRecord>> Passives = [];
        public readonly Dictionary<int,int> Counts = [], Uses = [], Modifiers = [];
        public readonly Dictionary<int,Effect> Buffs = [];
        // Damage or healing that repeats every second, by effect group.
        public readonly Dictionary<int,object> Ticking = [];
        public readonly int[] Stats = new int[256];
        public int Stat(F type) => Stats[(int)type];
        public bool Has(F type) => Stat(type) != 0;
        public int Stacks(int group) => Buffs.TryGetValue(group, out var b) ? b.Stacks : 0;
        public int Step => Stat(F.ChangeUseBurstSkill) is > 0 and <= 3 ? Stat(F.ChangeUseBurstSkill) : Data.Burst;
    }

    sealed class Active(int slot, CharacterSkillRecord skill)
    {
        public readonly int Slot = slot;
        public readonly CharacterSkillRecord Skill = skill;
        public int Ready = skill.SkillCooltime * 10;
    }

    // Pre-recording lineups froze CP only. The old formula uses the weighted
    // sum skill1 + skill2 + 2*ultimate. Only the extrema identify all three.
    // Do not consult the current owner's upgrades or guess between tied grades.
    internal static CupTraining? RecoverTraining(CharacterRecord row, CharacterStatRecord stats, int power)
    {
        CupTraining? found = null;
        float crit = 1 + row.CriticalRatio / 10000f * (row.CriticalDamage / 10000f - 1);
        for (int grade = 0; grade <= 10; grade++)
        {
            float core = 1 + grade * .02f;
            float health = stats.LevelDefence * core * 100 + stats.LevelHp * core;
            float baseValue = crit * (stats.LevelAttack * core) * 18 + health * .7f;
            for (int weight=4; weight<=40; weight++)
            {
                // Conservative tolerance for the original float additions and rounding.
                if (Math.Abs(baseValue * (1.3f + weight*.01f) / 100 - power) > .56f) continue;
                if (found != null || weight is not (4 or 40)) return null;
                int skill = weight/4;
                found = new(grade,skill,skill,skill);
            }
        }
        return found;
    }

    static Fighter CreateDetailed(int index, ChampionSlot slot, int level, GameData db, double correction)
    {
        var c = db.CharacterTable[slot.Tid];
        var t = slot.Training!;
        var panel = CombatBuild.Stats(c, level, t, slot.Build!);
        int Stat(double v) => (int)Math.Clamp(Math.Round(v * correction), 1, int.MaxValue);
        var f = new Fighter(index, new(slot.Tid, slot.Costume, slot.Power, slot.Burst, Stat(panel.Hp), Stat(panel.Attack),
            Stat(panel.Defense), t.Skill1, t.Skill2, t.Ultimate), c, db.CharacterShots[c.ShotId]) { Detailed = true };
        if (CombatBuild.Cover(level) is { } cover)
        {
            f.Cover = f.BaseCover = f.MaxCover = (int)Math.Clamp(cover.LevelHp, 1, int.MaxValue);
            f.CoverDefense = cover.LevelDefence;
        }
        var effects = CombatBuild.Effects(c, slot.Build!);
        var first = effects.Replacements.GetValueOrDefault(1, (c.Skill1Table, c.Skill1Id));
        var second = effects.Replacements.GetValueOrDefault(2, (c.Skill2Table, c.Skill2Id));
        f.UltimateId = effects.Replacements.GetValueOrDefault(3, (TableType.CharacterSkill, c.UltiSkillId)).Item2;
        LoadSkill(f, 1, first.Item1, first.Item2, t.Skill1);
        LoadSkill(f, 2, second.Item1, second.Item2, t.Skill2);
        foreach (int id in effects.StateEffects) LoadUpgrade(f, id);
        return f;
    }

    static Fighter Create(int index, ChampionSlot slot, int level, GameData db, double correction)
    {
        var c = db.CharacterTable[slot.Tid];
        var s = db.characterStatTable.Values.First(x => x.Group == c.StatEnhanceId && x.Level == level);
        // Legacy lineups have power but no training snapshot. Estimate the common
        // stat multiplier from that saved power, never from today's character.
        var training = slot.Training ?? RecoverTraining(c,s,slot.Power);
        var t = training ?? new(0, 1, 1, 1);
        double scale = 1 + t.Grade * .02;
        if (training == null)
        {
            double crit = 1 + c.CriticalRatio / 10000d * (c.CriticalDamage / 10000d - 1);
            double baseline = (crit * s.LevelAttack * 18 + (s.LevelDefence * 100d + s.LevelHp) * .7) * .0134;
            scale = Math.Clamp(slot.Power / Math.Max(1, baseline), .25, 4);
        }
        scale *= correction;
        int Stat(long v) => (int)Math.Clamp(Math.Round(v * scale), 1, int.MaxValue);
        var u = new CupUnit(slot.Tid, slot.Costume, slot.Power, slot.Burst, Stat(s.LevelHp), Stat(s.LevelAttack),
            Stat(s.LevelDefence), t.Skill1, t.Skill2, t.Ultimate);
        var f = new Fighter(index, u, c, db.CharacterShots[c.ShotId]);
        LoadSkill(f, 1, c.Skill1Table, c.Skill1Id, t.Skill1);
        LoadSkill(f, 2, c.Skill2Table, c.Skill2Id, t.Skill2);
        return f;
    }

    /// <summary>What one unit did, in the terms of the client's battle report.</summary>
    internal sealed class CupTally
    {
        public int Shots, Hits, Crits, BodyHits, CoverHits, MissedRockets, RocketContacts, JackalProcs;
        public long Dealt, BodyDamage, CoverDamage, Energy, StarGauge;
    }

    public static CupReplay Run(byte[] id, int round, int level, ChampionLineup red, ChampionLineup blue) =>
        Run(id, round, level, red, blue, null, SeasonRules);

    internal static CupReplay Run(byte[] id, int round, int level, ChampionLineup red, ChampionLineup blue, CupTally[]? tallies, int rules = MeasuredRules)
    {
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData([.. id, (byte)round, 1]));
        var sim = new ChampionBattle { random = seed };
        var squads = new[] { red, blue }.Select(t => t.Slots.Where(s => s.Round == round).OrderBy(s => s.Slot).ToArray()).ToArray();
        if (squads.Any(s => s.Length != 5)) throw new InvalidDataException("Incomplete champion lineup");
        var db = GameData.Instance;
        // Never mix rule sets inside one battle.
        bool detailed = squads.All(t => t.All(s => s.Build != null && s.Training != null));
        sim.champion = detailed && rules >= ChampionRules;
        sim.measured = detailed && rules >= MeasuredRules;
        sim.timed = detailed && rules >= TimingRules;
        sim.impacts = detailed && rules >= ImpactRules;
        var powers = squads.Select(t => t.Sum(s => (long)s.Power)).ToArray();
        int group = int.TryParse(db.GameSettings.GetValueOrDefault("ArenaStageStatIncreaseGroupId")?.Value, out var idGroup)
            ? idGroup : 0;
        for (int side = 0; side < 2; side++)
        {
            int diff = (int)Math.Min(0, (powers[side] - powers[1-side])*10000 / Math.Max(1,powers[1-side]));
            // Champion keeps the snapshot stats without the regular Arena CP handicap.
            var penalty = sim.champion ? null : db.StageStatIncreases.Values.FirstOrDefault(s => s.GroupId == group &&
                s.BattlePowerRatioMin <= diff && diff <= s.BattlePowerRatioMax);
            double correction = 1 + (penalty?.StatIncrease ?? 0) / 10000d;
            for (int j = 0; j < 5; j++)
            {
                int i = side * 5 + j;
                sim.units[i] = detailed ? CreateDetailed(i, squads[side][j], level, db, correction)
                    : Create(i, squads[side][j], level, db, correction);
            }
        }
        if (tallies != null) for (int i = 0; i < 10; i++) tallies[i] = sim.units[i].Tally;
        return sim.Fight(round, level, seed);
    }

    int Roll(int n)
    {
        random = unchecked(random * 1664525u + 1013904223u);
        return (int)(((ulong)random * (uint)n) >> 32);
    }
    void Log(CupAction kind, Fighter from, Fighter to, int value = 0) =>
        events.Add(new(now, kind, from.Index, to.Index, value));

    CupReplay Fight(int round, int level, uint seed)
    {
        foreach (var u in units)
            foreach (var f in u.Upgrades) ApplyUpgrade(u, f);
        // Weapons are aimed before the first effects, decoys included, appear.
        foreach (var u in units) if (u.Detailed) Target(u);
        foreach (var u in units) Trigger(u, T.OnStart);
        foreach (var u in units)
        {
            Trigger(u, T.OnSpawnEnemy);
            // Full health already satisfies "above x% health".
            if (u.Detailed && u.Passives.TryGetValue(T.OnHpRatioUp, out var healthy))
                foreach (var effect in healthy) Apply(u, effect, u);
            // "When a stage target appears" means a boss. The client never fires it in the arena.
            if (!u.Detailed) Trigger(u, T.OnSpawnTarget);
            if (u.Detailed) u.Rpm = StartRate(u);
            u.Next = u.Detailed && u.Shot.ChargeTime == 0 ? u.Shot.SpotFirstDelay * 10 : Math.Max(150, Interval(u, true));
            // Shots run a tenth of a second ahead of cooldowns and of the reported battle time.
            if (champion && u.Detailed && u.Shot.ChargeTime == 0 && u.Shot.WeaponType is WeaponType.AR or WeaponType.SMG)
                u.Next = 0;
            else if (FrameCharge(u)) u.Next = FrameMs(Frame(u.ChargeMs));
            else if (u.Detailed) u.Next -= 100;
            if (u.Passives.TryGetValue(T.OnCheckTime, out var timers))
                foreach (var effect in timers) Repeat(u, effect);
        }
        int pulse = 0;
        while (teams[0].Alive > 0 && teams[1].Alive > 0 && now < Limit)
        {
            int next = pulse;
            if (pending.TryPeek(out _, out var when)) next = Math.Min(next, when.Ms);
            foreach (var u in units)
                if (u.Hp > 0) next = Math.Min(next, Math.Max(u.Next, u.Stun));
            now = Math.Clamp(next, now, Limit);
            while (pending.TryPeek(out _, out var at) && at.Ms <= now) pending.Dequeue()();
            Lapse();
            if (teams[0].Alive == 0 || teams[1].Alive == 0) break;
            int first = Roll(2);
            for (int i = 0; i < 10; i++)
            {
                var u = units[(i / 2) + ((i + first) % 2) * 5];
                if (u.Hp <= 0 || u.Stun > now || teams[1-u.Side].Alive == 0) continue;
                if (now == pulse)
                    foreach (var active in u.Actives)
                        if (active.Ready <= now && u.Hp > 0)
                        {
                            active.Ready = now + Math.Max(100, active.Skill.SkillCooltime * 10);
                            Log(CupAction.ActiveSkill, u, u, active.Slot);
                            Cast(u, active.Skill);
                        }
                if (u.Hp > 0 && u.Next <= now && teams[1-u.Side].Alive > 0)
                {
                    Fire(u);
                    if (u.Detailed && teams[u.Side].Energy == Gauge && teams[u.Side].Step == 0) TryBurst(u.Side);
                }
            }
            Lapse();
            if (now == pulse)
            {
                pulse += 50;
                for (int i = 0; i < 2 && teams[0].Alive > 0 && teams[1].Alive > 0; i++)
                    TryBurst((first + i) % 2);
            }
        }
        double Ratio(int side) => units.Where(f => f.Side == side).Sum(f => (double)f.Hp / f.MaxHp);
        bool wiped = teams[0].Alive == 0 || teams[1].Alive == 0;
        int result = teams[0].Alive.CompareTo(teams[1].Alive);
        string reason = wiped ? "elimination" : "survivors";
        if (result == 0)
        {
            result = Ratio(0).CompareTo(Ratio(1));
            reason = result == 0 ? "tiebreak" : "health";
            if (result == 0) result = Roll(2) == 0 ? -1 : 1;
        }
        return new(round, level, seed, now, result > 0, reason, units.Select(f => f.Data).ToArray(), events);
    }

}
