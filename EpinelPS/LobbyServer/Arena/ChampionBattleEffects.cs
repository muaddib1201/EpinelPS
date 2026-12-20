using EpinelPS.Data;
using F = EpinelPS.Data.FunctionType;
using T = EpinelPS.Data.TimingTriggerType;
using S = EpinelPS.Data.StatusTriggerType;
using K = EpinelPS.Data.CharacterSkillType;
using P = EpinelPS.Data.PreferTargetType;
using W = EpinelPS.Data.WeaponType;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ChampionBattle
{
    sealed class Effect(Fighter source, FunctionRecord row, int stacks, int amount)
    {
        public readonly Fighter Source = source;
        public readonly FunctionRecord Row = row;
        public readonly int Cap = StackCap(row);
        public readonly int Stacks = stacks;
        public readonly int Amount = amount;
        public int Remaining = row.DurationValue;
    }

    static int StackCap(FunctionRecord f) => f.FullCount is > 1 and <= 1000 ? f.FullCount : 1;
    // Above that the number names another effect whose stacks multiply this one.
    static int? Linked(Fighter u, Fighter v, FunctionRecord f) =>
        !u.Detailed || f.FullCount <= 1000 ? null : u.Stacks(f.FullCount) is > 0 and var own ? own : v.Stacks(f.FullCount);

    // Damage with a duration lands every second, scales with its stacks and counts as sustained damage.
    static bool Sustained(Fighter u, FunctionRecord f) => u.Detailed && (f.FunctionType switch
    {
        F.Damage or F.DefIgnoreDamage or F.DurationDamage => true,
        F.HealCharacter => f.DurationType == DurationType.TimeSecBattles,
        _ => false
    }) && (f.DurationType == DurationType.TimeSecBattles ||
        f.DurationType is DurationType.TimeSec or DurationType.TimeSecVer2 or DurationType.TimeSecVer3 && f.DurationValue >= 100);

    void Sustain(Fighter u, Fighter v, FunctionRecord f, int value, int stacks)
    {
        int id = Group(f);
        bool running = v.Buffs.ContainsKey(id) && v.Ticking.ContainsKey(id);
        Buff(u,v,f,value,f.FullCount > 1000 ? stacks : null);
        if (running || !v.Buffs.ContainsKey(id)) return;
        object chain = v.Ticking[id] = new();
        void Tick()
        {
            if (v.Hp == 0 || v.Ticking.GetValueOrDefault(id) != chain) return;
            if (!v.Buffs.TryGetValue(id, out var b)) { v.Ticking.Remove(id); return; }
            Later(1000,Tick);
            if (b.Row.FunctionType == F.HealCharacter)
                Heal(b.Source,v,Percent(b.Row.FunctionStandard == FunctionStandardType.User ? b.Source.MaxHp : v.MaxHp,(int)b.Row.FunctionValue));
            else
                Hit(b.Source,v,b.Row.FunctionValue/10000d*b.Stacks*(1+b.Source.Stat(F.DurationDamageRatio)/10000d),CupAction.Skill,
                    b.Row.FunctionType == F.DefIgnoreDamage,bonus:SkillCritical(b.Source),lasting:true);
        }
        Later(1000,Tick);
    }

    static int Group(FunctionRecord f) => f.GroupId == 0 ? f.Id : f.GroupId;
    static int Percent(int basis, int value) => (int)Math.Clamp((long)basis * value / 10000, -100000000, 100000000);
    static int Attack(Fighter u) => Math.Max(1, u.Data.Attack + u.Stat(F.StatAtk) +
        Percent(u.MaxHp,u.Stat(F.AtkChangeMaxHpRate)) + Percent(u.Data.Attack, u.Stat(F.AtkChangHpRate) * (10000-HpRatio(u))/100));
    static int Defense(Fighter u) => Math.Max(0, u.Data.Defense + u.Stat(F.StatDef) +
        Percent(u.Data.Defense, u.Stat(F.DefChangHpRate) * (10000-HpRatio(u))/100));

    void MaxHealth(Fighter u, int change, bool heal)
    {
        int old = u.MaxHp;
        u.MaxHp = Math.Clamp(old + change, 1, 200000000);
        Log(CupAction.MaxHp, u, u, u.MaxHp);
        u.Hp = Math.Min(u.Hp, u.MaxHp);
        if (heal && u.Hp > 0 && u.MaxHp > old)
        {
            u.Hp += u.MaxHp - old;
            Log(CupAction.Heal, u, u, u.MaxHp - old);
        }
    }

    // The table's cover target. Before detailed lineups such effects were applied to the character.
    static bool OnCover(Fighter v, FunctionRecord f) => v.Detailed && f.FunctionType is F.StatHp or F.StatHpHeal &&
        f.FunctionTarget is FunctionTarget.UserCover or FunctionTarget.TargetCover or FunctionTarget.AllCharacterCover;

    static void CoverHealth(Fighter v, int change, bool heal)
    {
        v.MaxCover = Math.Clamp(v.MaxCover + change, 1, 200000000);
        v.Cover = Math.Min(v.Cover, v.MaxCover);
        // A destroyed cover does not come back because its maximum rose.
        if (heal && change > 0 && v.Cover > 0) v.Cover = Math.Min(v.MaxCover, v.Cover + change);
    }

    static int Amount(Fighter source, Fighter v, FunctionRecord f, int value)
    {
        var basis = f.FunctionStandard == FunctionStandardType.User ? source : v;
        return f.FunctionType switch
        {
            F.StatAtk => Percent(basis.Data.Attack, value),
            F.StatDef => Percent(basis.Data.Defense, value),
            F.StatHp or F.StatHpHeal => Percent(OnCover(v, f) ? v.BaseCover : basis.Data.Hp, value),
            F.StatAmmo when f.FunctionValueType == FunctionValueType.Percent => Percent(v.Shot.MaxAmmo, value),
            F.StatChargeDamage when v.Detailed && f.FunctionValueType == FunctionValueType.Percent =>
                Percent(v.Shot.FullChargeDamage, value),
            F.FixStatChargeTime => value + 100000,
            _ => value == 0 ? 1 : value
        };
    }

    void ApplyUpgrade(Fighter u, FunctionRecord f)
    {
        int amount = Amount(u, u, f, (int)Math.Clamp(f.FunctionValue, int.MinValue, int.MaxValue));
        if (OnCover(u, f)) { CoverHealth(u, amount, true); return; }
        u.Stats[(int)f.FunctionType] += amount;
        if (f.FunctionType is F.StatHp or F.StatHpHeal) MaxHealth(u, amount, true);
        // The battle starts with a full, already enlarged magazine.
        if (f.FunctionType is F.StatAmmoLoad or F.StatAmmo) u.Ammo = Magazine(u);
    }

    void Remove(Fighter u, int group, Effect? expected = null)
    {
        if (!u.Buffs.TryGetValue(group, out var b) || (expected != null && b != expected)) return;
        u.Buffs.Remove(group);
        u.Stats[(int)b.Row.FunctionType] -= b.Amount;
        if (OnCover(u, b.Row)) CoverHealth(u,-b.Amount,false);
        else if (b.Row.FunctionType is F.StatHp or F.StatHpHeal) MaxHealth(u,-b.Amount,false);
        if (b.Row.FunctionType == F.Stun && !u.Has(F.Stun)) u.Stun = 0;
        Trigger(u, T.OnFunctionOff, b.Source, group);
    }

    void ExpireAfter(Fighter u, DurationType type)
    {
        List<Effect>? ended = null;
        foreach (var b in u.Buffs.Values)
            if (b.Row.DurationType == type && --b.Remaining <= 0) (ended ??= []).Add(b);
        if (ended != null) foreach (var b in ended) Remove(u, Group(b.Row), b);
    }

    void Buff(Fighter source, Fighter v, FunctionRecord f, int value, int? setStacks = null)
    {
        int id = Group(f);
        v.Buffs.TryGetValue(id, out var old);
        int? linked = Linked(source,v,f);
        int cap = linked ?? StackCap(f);
        if (linked != null) setStacks = cap;
        int stacks = Math.Min(cap, setStacks ?? ((old?.Stacks ?? 0) + 1));
        if (stacks <= 0) { Remove(v, id); return; }
        int amount = Amount(source, v, f, value);
        int total = (int)Math.Clamp((long)amount * stacks, -100000000, 100000000);
        var buff = new Effect(source, f, stacks, total);
        if (old != null) v.Stats[(int)old.Row.FunctionType] -= old.Amount;
        v.Buffs[id] = buff;
        v.Stats[(int)f.FunctionType] += total;
        if (OnCover(v, f)) CoverHealth(v, total-(old?.Amount ?? 0), f.FunctionType == F.StatHpHeal);
        else if (f.FunctionType is F.StatHp or F.StatHpHeal)
            MaxHealth(v, total-(old?.Amount ?? 0), f.FunctionType == F.StatHpHeal);
        int duration = f.DurationType switch
        {
            DurationType.TimeSec or DurationType.TimeSecBattles or DurationType.TimeSecVer2 or DurationType.TimeSecVer3 =>
                Math.Clamp(f.DurationValue * 10, 1, Limit),
            _ => Limit
        };
        if (Sustained(source,f))
            duration = f.DurationType == DurationType.TimeSecBattles ? Limit : duration + 1;   // the last second still counts
        if (duration < Limit) Later(duration, () => Remove(v, id, buff));
        if (f.FunctionType == F.StatChargeTime) AccelerateCharge(v);
        if (timed && f.FunctionType == F.Taunt && source.Side != v.Side)
            v.Redirect = source; // latest application wins, even when a group is refreshed
        if (f.FunctionType == F.Stun) v.Stun = Math.Max(v.Stun, now + duration);
        CupAction? log = f.FunctionType switch
        {
            F.ImmuneDamage or F.ImmuneDamageMainHP => CupAction.Immune,
            F.Immortal => CupAction.Immortal, F.Hide => CupAction.Stealth,
            F.StatAtk => CupAction.AttackUp, F.StatDef => CupAction.DefenseUp,
            F.Stun => CupAction.Stun, F.Taunt or F.Attention => CupAction.Taunt,
            F.DamageShare => CupAction.Link, F.DamageReduction => CupAction.Reduction,
            _ => null
        };
        if (log.HasValue && (old == null || old.Stacks != stacks)) Log(log.Value, source, v, Math.Min(duration,Limit-now));
        if (old == null) Trigger(v, T.OnFunctionOn, source, id);
        if (stacks == cap && (old?.Stacks ?? 0) < cap) Trigger(v, T.OnFullCount, source, id);
    }

    void Execute(Fighter u, FunctionRecord f, Fighter v)
    {
        int value = (int)Math.Clamp(f.FunctionValue, int.MinValue, int.MaxValue);
        int linked = Linked(u,v,f) ?? 1;
        if (linked == 0) return;
        if (Sustained(u,f))
        {
            if ((f.FunctionType == F.HealCharacter) == (v.Side == u.Side)) Sustain(u,v,f,value,linked);
            return;
        }
        switch (f.FunctionType)
        {
            case F.UseCharacterSkillId:
                if (!GameData.Instance.CharacterSkills.TryGetValue(value, out var skill)) break;
                // A skill that a burst skill calls up follows it, so a full burst has begun by then.
                if (u.Detailed && bursting) Later(1, () => { if (u.Hp > 0) Cast(u, skill, v); });
                else Cast(u, skill, v);
                // Jackal's ten-hit debuff earns one charge on application.
                // The two stat changes are a single trigger, not two hits.
                if (impacts && u.Row.ResourceId == 111 && f.TimingTriggerType == T.OnHurtCount &&
                    f.TimingTriggerValue == 10 && teams[1-u.Side].Alive > 0)
                {
                    u.Tally.JackalProcs++;
                    Charge(u,1);
                }
                break;
            case F.RemoveFunctionGroup: Remove(v, value); break;
            case F.FunctionOverlapChange:
                if (v.Buffs.TryGetValue(value, out var selected))
                {
                    Buff(selected.Source,v,selected.Row,(int)selected.Row.FunctionValue,selected.Stacks+f.FullCount);
                    break;
                }
                foreach (var b in v.Buffs.Values.Where(x => x.Cap > 1 && x.Row.Buff == BuffType.Buff).ToArray())
                    if (b.Stacks < b.Cap && value is >= -100 and <= 100)
                        Buff(b.Source, v, b.Row, (int)b.Row.FunctionValue, b.Stacks + value);
                break;
            case F.TargetGroupid:
                foreach (int key in f.ConnectedFunction)
                    if (GameData.Instance.FunctionRecords.TryGetValue(key,out var mod) && mod.FunctionType == F.TimingTriggerValueChange)
                    {
                        int delta = (int)mod.FunctionValue;
                        v.Modifiers[value] = v.Modifiers.GetValueOrDefault(value) + delta;
                        if (mod.DurationValue > 0) Later(mod.DurationValue*10, () => v.Modifiers[value] -= delta);
                    }
                break;
            case F.HealCharacter:
                int basis = f.FunctionStandard == FunctionStandardType.User ? u.MaxHp : v.MaxHp;
                int gain = Percent(basis,value);
                if (f.DurationType == DurationType.TimeSec && f.DurationValue >= 100)
                    for (int t = 1000; t <= Math.Min(Limit,f.DurationValue*10); t+=1000)
                        Later(t, () => Heal(u, v, gain));
                else Heal(u,v,gain);
                break;
            case F.ChangeCurrentHpValue:
                if (value >= 0) Heal(u,v,Percent(v.MaxHp,value));
                else
                {
                    int before = HpRatio(v), cost = Math.Min(v.Hp-1,Percent(v.MaxHp,-value));
                    if (cost <= 0) break;
                    v.Hp -= cost;
                    Log(CupAction.HpCost,u,v,cost);
                    LowHealth(v,before);
                }
                break;
            case F.Resurrection:
                if (v.Hp != 0) break;
                v.Hp = Math.Clamp(Percent(v.MaxHp,value),1,v.MaxHp);
                v.Life++;
                v.ChargeMs = 0;
                v.Next = now + 250;
                v.Stun = 0;
                teams[v.Side].Alive++;
                Log(CupAction.Revive, u, v, v.Hp);
                Trigger(v,T.OnResurrection);
                break;
            case F.HealCover: case F.CoverResurrection:
                if (v.Cover > 0 || f.FunctionType == F.CoverResurrection)
                    v.Cover = Math.Clamp(v.Cover+Percent(v.MaxCover,value),0,v.MaxCover);
                break;
            case F.ProjectileExplosionDamage when u.Detailed: Buff(u,v,f,value); break;
            case F.StickyProjectileExplosion when u.Detailed:
                if (v.StuckShot is { } thrown) Explode(v,thrown);
                break;
            case F.Damage or F.DefIgnoreDamage when coverStruck == v && v.Side != u.Side:
                if (v.Cover > 0)
                    HitCover(u,v,Math.Max(1,Attack(u)-v.CoverDefense)*value/10000d*linked*
                        (1+SkillCritical(u)+(teams[u.Side].Step == 4 ? .5+u.Stat(F.FullBurstDamage)/10000d : 0)));
                break;
            case F.Damage: case F.DefIgnoreDamage: case F.ProjectileExplosionDamage: case F.ProjectileDamage:
                if (v.Side != u.Side)
                {
                    bool counter = f.TimingTriggerType is T.OnHurtCount or T.OnHurtRatio;
                    Hit(u,v,value / 10000d * linked, counter ? CupAction.Counter : CupAction.Skill, f.FunctionType == F.DefIgnoreDamage,
                        bonus: SkillCritical(u), lasting: impacts && counter || f.FunctionTarget != FunctionTarget.Target || f.TimingTriggerType == T.None);
                    Charge(u,1);
                }
                break;
            case F.DurationDamage:
                for (int t=1000;t<=Math.Min(Limit,f.DurationValue*10);t+=1000)
                    Later(t, () => Hit(u,v,value/10000d * (1+u.Stat(F.DurationDamageRatio)/10000d),CupAction.Skill,lasting:true));
                break;
            case F.BurstGaugeCharge: case F.GainUltiGauge:
                if (teams[v.Side].Step == 0)
                {
                    var team = teams[v.Side];
                    int held = team.Energy;
                    team.Energy = Math.Clamp(team.Energy + Percent(Gauge,value), 0, Gauge);
                    v.Tally.Energy += team.Energy - held;
                    Log(CupAction.Gauge,u,v,team.Energy / 100);
                    if (impacts && team.Energy == Gauge) TryBurst(v.Side);
                }
                break;
            case F.ChangeCoolTimeAll: case F.ChangeCoolTimeUlti: case F.ChangeCoolTimeSkill1: case F.ChangeCoolTimeSkill2:
                if (f.FunctionType is F.ChangeCoolTimeUlti or F.ChangeCoolTimeAll)
                    v.Cooldown = Math.Max(now,v.Cooldown+value*10);
                foreach (var a in v.Actives)
                    if (f.FunctionType == F.ChangeCoolTimeAll ||
                        f.FunctionType == (a.Slot == 1 ? F.ChangeCoolTimeSkill1 : F.ChangeCoolTimeSkill2))
                        a.Ready = Math.Max(now,a.Ready + value*10);
                break;
            case F.IncBurstDuration: teams[v.Side].ExtraDuration += value * 10; break;
            case F.GainAmmo: case F.AddTeamAmmo: case F.AllAmmo:
                int max = Magazine(v);
                int n = f.FunctionValueType == FunctionValueType.Percent ? Percent(max,value) : value;
                v.Ammo = f.FunctionType == F.AllAmmo ? max : Math.Clamp(v.Ammo+n,0,max);
                break;
            case F.BuffRemove: case F.DebuffRemove:
                foreach (var b in v.Buffs.Values.Where(x => x.Row.Buff == (f.FunctionType == F.BuffRemove ? BuffType.Buff : BuffType.DeBuff)
                    && (int)x.Row.BuffRemove == 1).Take(value > 0 ? value : int.MaxValue).ToArray())
                {
                    Remove(v, Group(b.Row), b);
                    Log(CupAction.Cleanse, u, v);
                }
                break;
            case F.Stun when v.Has(F.ImmuneStun): break;
            case F.CycleUse: case F.TimingTriggerValueChange: case F.DamageShareInstant: break;
            default:
                if ((int)f.FunctionType < v.Stats.Length) Buff(u,v,f,value);
                break;
        }
    }
}
