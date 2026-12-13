using System.Buffers.Binary;
using System.Security.Cryptography;
using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Arena;

// Local PvP rules v1. Times in the data tables are centiseconds, ratios in basis points.
// Only the two locked squads and the static tables are inputs. No viewer or live account reads.
internal sealed partial class ChampionBattle
{
    const int Limit = 60_000, Gauge = 1_000_000;
    readonly List<CupEvent> events = new(1024);
    readonly Fighter[] units = new Fighter[10];
    readonly Team[] teams = [new(), new()];
    uint random;
    int now;

    sealed class Team
    {
        public int Alive = 5, Energy, Step = 1, NextBurst, FullUntil;
        public void Charge(int amount) => Energy = Math.Min(Gauge, Energy + amount);
    }

    sealed class Fighter(int index, CupUnit data, CharacterRecord row, CharacterShotRecord shot)
    {
        public readonly int Index = index, Side = index / 5;
        public readonly CupUnit Data = data;
        public readonly CharacterRecord Row = row;
        public readonly CharacterShotRecord Shot = shot;
        public int Hp = data.Hp, Ammo = Math.Max(1, shot.MaxAmmo), Rpm = Math.Max(60, shot.RateOfFire);
        public int Next = Math.Max(150, shot.ChargeTime * 10), Cooldown, Shots, Hits;
        public int Shield, ShieldUntil, Stun, Taunt, Immune, Immortal;
        public int AtkUntil, AtkBonus, DefUntil, DefBonus, ReduceUntil, Reduction;
        public readonly List<FunctionRecord> Passives = [];
        public readonly HashSet<int> UsedSteps = [];
    }

    static Fighter Create(int index, ChampionSlot slot, int level, GameData db)
    {
        var c = db.CharacterTable[slot.Tid];
        var s = db.characterStatTable.Values.First(x => x.Group == c.StatEnhanceId && x.Level == level);
        // Legacy lineups have power but no training snapshot. Estimate the common
        // stat multiplier from that saved power, never from today's character.
        var t = slot.Training ?? new(0, 1, 1, 1);
        double scale = 1 + t.Grade * .02;
        if (slot.Training == null)
        {
            double crit = 1 + c.CriticalRatio / 10000d * (c.CriticalDamage / 10000d - 1);
            double baseline = (crit * s.LevelAttack * 18 + (s.LevelDefence * 100d + s.LevelHp) * .7) * .0134;
            scale = Math.Clamp(slot.Power / Math.Max(1, baseline), .25, 4);
        }
        int Stat(long v) => (int)Math.Clamp(Math.Round(v * scale), 1, int.MaxValue);
        var u = new CupUnit(slot.Tid, slot.Costume, slot.Power, slot.Burst, Stat(s.LevelHp), Stat(s.LevelAttack),
            Stat(s.LevelDefence), t.Skill1, t.Skill2, t.Ultimate);
        var f = new Fighter(index, u, c, db.CharacterShots[c.ShotId]);
        AddPassive(f, c.Skill1Table, c.Skill1Id, t.Skill1);
        AddPassive(f, c.Skill2Table, c.Skill2Id, t.Skill2);
        return f;
    }

    public static CupReplay Run(byte[] id, int round, int level, ChampionLineup red, ChampionLineup blue)
    {
        uint seed = BinaryPrimitives.ReadUInt32LittleEndian(SHA256.HashData([.. id, (byte)round, 1]));
        var sim = new ChampionBattle { random = seed };
        int i = 0;
        foreach (var team in new[] { red, blue })
        foreach (var s in team.Slots.Where(x => x.Round == round).OrderBy(x => x.Slot))
            sim.units[i] = Create(i++, s, level, GameData.Instance);
        if (i != 10) throw new InvalidDataException("Incomplete champion lineup");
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
        foreach (var u in units) Trigger(u, TimingTriggerType.OnStart);
        int pulse = 0;
        while (teams[0].Alive > 0 && teams[1].Alive > 0 && now < Limit)
        {
            int next = pulse;
            foreach (var u in units)
                if (u.Hp > 0) next = Math.Min(next, Math.Max(u.Next, u.Stun));
            now = Math.Min(next, Limit);
            // Rotate initiative for actions at the same instant, independent of requester.
            int first = Roll(2);
            for (int i = 0; i < 10; i++)
            {
                var u = units[(i / 2) + ((i + first) % 2) * 5];
                if (u.Hp <= 0) continue;
                if (u.Shield > 0 && now >= u.ShieldUntil)
                {
                    u.Shield = 0;
                    Log(CupAction.ShieldEnd, u, u);
                }
                if (u.Next <= now && u.Stun <= now && teams[1-u.Side].Alive > 0) Fire(u);
            }
            if (now == pulse)
            {
                pulse += 100;
                for (int i = 0; i < 2 && teams[0].Alive > 0 && teams[1].Alive > 0; i++)
                    TryBurst((first + i) % 2);
            }
        }
        double Ratio(int side) => units.Where(f => f.Side == side).Sum(f => (double)f.Hp / f.Data.Hp);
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

    Fighter? Target(Fighter u, PreferTargetType preference)
    {
        int start = (1 - u.Side) * 5;
        Fighter? best = null;
        for (int i = 0; i < 5; i++)
        {
            var v = units[start + (preference == PreferTargetType.ReverseSlotOrder ? 4 - i : i)];
            if (v.Hp <= 0) continue;
            if (v.Taunt > now) return v;
            if (best == null || (preference switch
            {
                PreferTargetType.LowHP => v.Hp < best.Hp,
                PreferTargetType.HighHP => v.Hp > best.Hp,
                PreferTargetType.HighAttack => v.Data.Attack > best.Data.Attack,
                PreferTargetType.LowDefence => v.Data.Defense < best.Data.Defense,
                _ => false
            })) best = v;
        }
        return best;
    }

    void Fire(Fighter u)
    {
        var s = u.Shot;
        var v = Target(u, s.PreferTargetArena)!;
        bool crit = Roll(10000) < u.Row.CriticalRatio;
        double factor = s.Damage / 10000d;
        if (s.ChargeTime > 0) factor *= Math.Max(1, s.FullChargeDamage / 10000d);
        if (crit) factor *= u.Row.CriticalDamage / 10000d;
        var kind = crit ? CupAction.Critical : CupAction.Hit;
        Hit(u, v, factor, kind);
        if (s.WeaponType == WeaponType.RL)
            for (int i = v.Side*5; i < v.Side*5+5; i++)
                if (Math.Abs(i-v.Index) == 1 && units[i].Hp > 0) Hit(u, units[i], factor * .5, kind);
        int pellets = Math.Max(s.ShotCount, 1);
        if (teams[u.Side].FullUntil <= now)
            teams[u.Side].Charge(s.BurstEnergyPershot * pellets);
        if (teams[v.Side].FullUntil <= now)
            teams[v.Side].Charge(s.TargetBurstEnergyPershot * pellets);
        u.Shots++;
        Trigger(u, TimingTriggerType.OnUseAmmo);
        if (s.ChargeTime > 0) Trigger(u, TimingTriggerType.OnFullChargeShot);
        if (--u.Ammo == 0)
        {
            Trigger(u, TimingTriggerType.OnLastAmmoUse);
            int reload = Math.Max(100, s.ReloadTime * 10);
            u.Next = now + reload + s.ChargeTime * 10;
            u.Ammo = Math.Max(1, s.MaxAmmo);
            u.Rpm = Math.Max(60, s.RateOfFire);
            Log(CupAction.Reload, u, u, reload);
        }
        else
        {
            u.Rpm = Math.Clamp(u.Rpm + s.RateOfFireChangePershot, 60, Math.Max(u.Rpm, s.EndRateOfFire));
            u.Next = now + Math.Max(Math.Max(14, 60000 / u.Rpm), s.ChargeTime * 10);
        }
    }

    void Hit(Fighter u, Fighter v, double multiplier, CupAction kind)
    {
        if (v.Hp <= 0 || multiplier <= 0 || now < v.Immune) return;
        double attack = u.Data.Attack * (now < u.AtkUntil ? 1 + u.AtkBonus / 10000d : 1);
        double defense = v.Data.Defense * (now < v.DefUntil ? 1 + v.DefBonus / 10000d : 1);
        if (now < teams[u.Side].FullUntil) multiplier *= 1.5;
        if (now < v.ReduceUntil) multiplier *= 1 - v.Reduction / 10000d;
        int damage = (int)Math.Clamp((attack - defense) * multiplier, 1, int.MaxValue);
        if (v.Shield > 0 && now < v.ShieldUntil)
        {
            int absorb = Math.Min(v.Shield, damage);
            v.Shield -= absorb; damage -= absorb;
            Log(CupAction.Absorb, u, v, absorb);
        }
        damage = Math.Min(damage, v.Hp - (now < v.Immortal ? 1 : 0));
        if (damage == 0) return;
        v.Hp -= damage;
        Log(kind, u, v, damage);
        if (v.Hp == 0)
        {
            teams[v.Side].Alive--;
            Log(CupAction.Down, u, v);
        }
        else if (kind != CupAction.Skill)
        {
            v.Hits++;
            Trigger(v, TimingTriggerType.OnHurtCount);
        }
    }
}
