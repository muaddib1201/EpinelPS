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
    static V? AtLevel<V>(Dictionary<int,V> table, int id, int level) where V : class =>
        id <= 0 ? null : table.GetValueOrDefault(id + Math.Clamp(level, 1, 10) - 1) ?? table.GetValueOrDefault(id);

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object,HashSet<int>> connected = new();
    static bool IsConnected(int id) => connected.GetValue(GameData.Instance.FunctionRecords, _ =>
        GameData.Instance.FunctionRecords.Values.SelectMany(x => x.ConnectedFunction).Where(x => x != 0).ToHashSet()).Contains(id);

    // A state effect is a container, not a FunctionId. Its functions already carry their level.
    static void LoadSkill(Fighter u, int slot, TableType table, int id, int level)
    {
        var db = GameData.Instance;
        if (table == TableType.CharacterSkill)
        {
            if (AtLevel(db.CharacterSkills, id, level) is { } ability)
                u.Actives.Add(new(slot, ability));
            return;
        }
        if (table != TableType.StateEffect || AtLevel(db.StateEffects, id, level) is not { } state) return;
        foreach (int key in state.Functions.Select(x => x.Function).Concat(state.UseFunctionIdList)
                     .Concat(state.HurtFunctionIdList).Where(x => x > 0).Distinct())
        {
            if (!db.FunctionRecords.TryGetValue(key, out var f)) continue;
            // No trigger of its own and named by another effect: it waits for that effect.
            if (u.Detailed && f.TimingTriggerType == T.None && IsConnected(f.Id)) continue;
            var trigger = f.TimingTriggerType == T.None ? T.OnStart : f.TimingTriggerType;
            if (!u.Passives.TryGetValue(trigger, out var list)) u.Passives.Add(trigger, list = []);
            list.Add(f);
        }
    }

    // Equipment lines, cubes and collections. Constant bonuses are added per source because two pieces
    // can carry the same line; anything conditional goes through the ordinary trigger system.
    static void LoadUpgrade(Fighter u, int id)
    {
        foreach (var f in CombatBuild.Functions(id))
        {
            bool constant = f.TimingTriggerType is T.OnStart or T.None && f.StatusTriggerType == S.None &&
                f.StatusTrigger2Type == S.None && f.DurationType == DurationType.Battles && f.DelayValue == 0 &&
                f.FunctionTarget is FunctionTarget.Self or FunctionTarget.UserCover && (int)f.FunctionType < u.Stats.Length;
            if (constant) u.Upgrades.Add(f);
            else
            {
                var trigger = f.TimingTriggerType == T.None ? T.OnStart : f.TimingTriggerType;
                if (!u.Passives.TryGetValue(trigger, out var list)) u.Passives.Add(trigger, list = []);
                list.Add(f);
            }
        }
    }

    void Repeat(Fighter u, FunctionRecord f) => Later(Math.Max(50, f.TimingTriggerValue * 10), () =>
    {
        if (u.Hp > 0 && u.Stun <= now)
        {
            if (u.LockOn != null && f.StatusTriggerType == S.IsCharging && f.ConnectedFunction.Length != 0 &&
                f.TimingTriggerValue == u.LockOn.SkillValueData[2].SkillValue && u.ReloadUntil <= now)
                LockTarget(u,u.LockOn);
            Apply(u, f, u);
        }
        Repeat(u, f);
    });

    void TeamTrigger(int side, T trigger, Fighter? target = null, int key = 0)
    {
        for (int i = 5 * side; i < 5 * side + 5; i++)
            Trigger(units[i], trigger, target, key);
    }

    void Trigger(Fighter u, T trigger, Fighter? target = null, int key = 0, int count = 1)
    {
        if ((u.Hp == 0 && trigger != T.OnDead) || !u.Passives.TryGetValue(trigger, out var list)) return;
        foreach (var f in list)
        {
            int value = f.TimingTriggerValue + u.Modifiers.GetValueOrDefault(f.GroupId);
            int times = 1;
            switch (trigger)
            {
                case T.OnEnterBurstStep: case T.OnFunctionOn: case T.OnFunctionOff:
                case T.OnFullCount: case T.OnSkillUse: case T.OnBurstSkillStep:
                    if (value != key) continue;
                    break;
                case T.OnHurtRatio: case T.OnShotRatio: case T.OnKillRatio: case T.OnFullChargeHit:
                case T.OnLastAmmoUse: case T.OnEndFullBurst:
                    if (value is > 0 and < 10000 && Roll(10000) >= value) continue;
                    break;
                case T.OnHitNum: case T.OnHurtCount: case T.OnUseAmmo: case T.OnUseTeamAmmo:
                case T.OnCriticalHitNum: case T.OnPelletHitNum: case T.OnFullChargeNum:
                case T.OnFullChargeHitNum: case T.OnFullChargeShotNum: case T.OnBurstSkillUseNum:
                    int n = u.Counts.GetValueOrDefault(f.Id) + count;
                    times = n / Math.Max(1, value);
                    u.Counts[f.Id] = n % Math.Max(1, value);
                    break;
                case T.OnTeamHpRatioUnder: case T.OnHpRatioUnder:
                    if (target == null || key <= value || HpRatio(target) > value) continue;
                    break;
                case T.OnTeamHpRatioUp: case T.OnHpRatioUp:
                    if (target == null || key >= value || HpRatio(target) < value) continue;
                    break;
            }
            for (int i = 0; i < times; i++) Apply(u, f, target);
        }
    }

    static int HpRatio(Fighter v) => (int)(10000L * v.Hp / v.MaxHp);
    bool HasStep(Fighter u, int step, bool excludeSelf) =>
        units.Any(x => x.Side == u.Side && x.Hp > 0 && (!excludeSelf || u != x) &&
            (x.Data.Burst == step || x.Data.Burst == (int)BurstStep.AllStep));

    bool Condition(Fighter u, Fighter v, S kind, FunctionStandardType standard, long value, Fighter? target)
    {
        if (kind == S.None) return true;
        var x = standard == FunctionStandardType.User ? u :
            u.Detailed && standard == FunctionStandardType.TriggerTarget ? target ?? v : v;
        int id = (int)value;
        int Squad() => units.Count(y => y.Side == u.Side && y.Hp > 0 && y.Row.Squad == u.Row.Squad);
        int Alive() => teams[x.Side].Alive;
        return kind switch
        {
            S.IsFunctionOn => x.Stacks(id) > 0,
            S.IsFunctionOff => x.Stacks(id) == 0,
            S.IsFullCount => x.Buffs.TryGetValue(id, out var b) && b.Stacks >= b.Cap,
            S.IsFunctionBuffCheck => x.Buffs.Values.Any(b => (int)b.Row.FunctionType == id && b.Row.Buff == BuffType.Buff),
            S.IsFunctionDebuffCheck => x.Buffs.Values.Any(b => (int)b.Row.FunctionType == id && b.Row.Buff == BuffType.DeBuff),
            S.IsAlive => x.Hp > 0,
            S.IsHpRatioUnder => HpRatio(x) <= id,
            S.IsHpRatioUp => HpRatio(x) >= id,
            S.IsAmmoCount => x.Ammo == id,
            S.IsAmmoCountUnder => x.Ammo <= id,
            S.IsAmmoCountUp => x.Ammo >= id,
            S.IsAmmoRatioUnder => 10000L*x.Ammo <= (long)id*Magazine(x),
            S.IsAmmoRatioUp => 10000L*x.Ammo >= (long)id*Magazine(x),
            S.IsSameSqaudUp => Squad() >= id,
            S.IsSameSqaudUnder => Squad() <= id,
            S.IsSameSqaudCount => Squad() == id,
            S.IsSameSqaud => x.Row.Squad == u.Row.Squad,
            S.IsShooterCount => Alive() == id,
            S.IsShooterUnder => Alive() <= id,
            S.IsShooterUp => Alive() >= id,
            S.IsCheckMonster => teams[1-u.Side].Alive == id,
            S.IsCheckMonsterUnder => teams[1-u.Side].Alive <= id,
            S.IsCheckTeamDeadNumUp => 5-Alive() >= id,
            S.IsCheckTeamDeadNumUnder => 5-Alive() <= id,
            S.IsCheckEnemyNikke => u.Detailed || x.Side != u.Side,
            S.IsBurstStepState => teams[u.Side].Step == id,
            S.IsBurstSkillStep or S.IsBurstStepCheck => x.Step == id,
            S.IsCheckTeamBurstNextStep => HasStep(u, id, false),
            S.IsNotCheckTeamBurstNextStep => !HasStep(u, id, false),
            S.IsCheckTeamBurstNextStepExSelf => HasStep(u, id, true),
            S.IsNotCheckTeamBurstNextStepExSelf => !HasStep(u, id, true),
            S.IsBurstMember => x.BurstCount > 0,
            S.IsNotBurstMember => x.BurstCount == 0,
            S.IsWeaponType => (int)x.Shot.WeaponType == id,
            S.IsSearchElementId => x.Row.ElementId.Contains(id),
            S.IsClassType => (int)x.Row.Class == id,
            S.IsStun => x.Stun > now,
            S.IsHaveBarrier => x.Shield > 0,
            S.IsNotHaveBarrier => x.Shield == 0,
            S.IsHaveDecoy => x.Decoy > 0,
            S.IsHaveCover => x.Cover > 0,
            S.IsNotHaveCover => x.Cover == 0,
            S.IsCaster => x == u,
            S.IsCheckPosition => x.Index % 5 + 1 == id,
            S.IsCharging => x.Shot.ChargeTime > 0 && x.ReloadUntil <= now && x.Next > now,
            S.IsFullCharge => x.Shot.ChargeTime > 0 && x.Next <= now,
            S.IsCheckTarget => !u.Detailed && id == 2 && x.Side != u.Side,
            S.IsCheckNotTarget => u.Detailed || id == 2 && x.Side == u.Side,
            S.IsDefUnder => Defense(x) <= id,
            S.IsFunctionTypeOffCheck => (uint)id < (uint)x.Stats.Length && !x.Has((F)id),
            S.IsCheckMonsterExcludeNoneType => teams[1-u.Side].Alive == id,
            S.IsCheckCharacter or S.IsCharacter => x.Row.NameCode == id || x.Row.ResourceId == id,
            _ => false
        };
    }

    bool Allowed(Fighter u, Fighter v, FunctionRecord f, Fighter? target)
    {
        var x = u.Detailed && f.StatusTrigger2Standard is FunctionStandardType.FunctionTarget ? v : u;
        int stacks = x.Stacks((int)f.StatusTriggerValue);
        return Condition(u,v,f.StatusTriggerType,f.StatusTriggerStandard,f.StatusTriggerValue,target) &&
            f.StatusTrigger2Type switch
            {
                S.IsCheckFunctionOverlap => stacks == f.StatusTrigger2Value,
                S.IsCheckFunctionOverlapUnder => stacks <= f.StatusTrigger2Value,
                S.IsCheckFunctionOverlapUp => stacks >= f.StatusTrigger2Value,
                _ => Condition(u,v,f.StatusTrigger2Type,f.StatusTrigger2Standard,f.StatusTrigger2Value,target)
            };
    }

    // Effects that last only while their condition holds ("while at full stacks", "while below 60% health").
    readonly List<(Fighter Holder, Effect Effect, Fighter? Target)> kept = [];
    void Keep(Fighter u, Fighter v, FunctionRecord f, Fighter? target)
    {
        if (u.Detailed && f.KeepingType == FunctionKeepingType.Off && f.DurationType == DurationType.Battles &&
            f.StatusTriggerType != S.None && v.Buffs.TryGetValue(Group(f), out var b) && b.Row == f)
            kept.Add((v,b,target));
    }

    void Lapse()
    {
        for (int i = kept.Count-1; i >= 0; i--)
        {
            if (i >= kept.Count) continue;
            var (v,b,target) = kept[i];
            bool current = v.Buffs.TryGetValue(Group(b.Row), out var now) && now == b;
            if (current && Allowed(b.Source,v,b.Row,target)) continue;
            kept.RemoveAt(i);
            if (current) Remove(v,Group(b.Row),b);
        }
    }

    // Chains can point back to the same skill (e.g. on-healed and counterattack).
    // Block only current re-entrancy, not later independent hits in the same frame.
    readonly HashSet<(int Unit,int Function)> resolving = [];
    void ApplyId(Fighter u, int id, Fighter? target)
    {
        if (id != 0 && GameData.Instance.FunctionRecords.TryGetValue(id, out var f)) Apply(u, f, target);
    }

    void Apply(Fighter u, FunctionRecord f, Fighter? target, bool delayed = false)
    {
        // Waiting is not re-entrancy: a volley schedules its next shot while the current one resolves.
        if (u.Detailed && f.DelayType == DurationType.TimeSec && f.DelayValue > 0 && !delayed)
        {
            Later(f.DelayValue * 10, () => { if (u.Hp > 0) Apply(u, f, target, true); });
            return;
        }
        if (resolving.Count >= 32 || !resolving.Add((u.Index, f.Id))) return;
        try
        {
            if (f.DelayType == DurationType.TimeSec && f.DelayValue > 0 && !delayed)
            {
                Later(f.DelayValue * 10, () => { if (u.Hp > 0) Apply(u, f, target, true); });
                return;
            }
            bool applied = false;
            void One(Fighter v)
            {
                if (v.Hp == 0 && f.FunctionType != F.Resurrection && f.TimingTriggerType != T.OnDead) return;
                if (!Allowed(u,v,f,target)) return;
                if (v.Side != u.Side && f.Buff == BuffType.DeBuff && v.Has(F.DebuffImmune)) return;
                if (f.LimitValue > 0 && u.Uses.GetValueOrDefault(f.Id) >= f.LimitValue) return;
                applied = true;
                Execute(u, f, v);
                Keep(u, v, f, target);
            }
            if (f.FunctionType == F.Resurrection)
            {
                var dead = units.Where(x => x.Side == u.Side && x.Hp == 0).OrderByDescending(Attack).FirstOrDefault();
                if (dead != null) One(dead);
            }
            else if (f.FunctionTarget is FunctionTarget.AllCharacter or FunctionTarget.AllMonster or FunctionTarget.AllCharacterCover)
            {
                int start = (f.FunctionTarget == FunctionTarget.AllMonster ? 1-u.Side : u.Side) * 5;
                for (int i = start; i < start+5; i++) One(units[i]);
            }
            else if (f.FunctionTarget is FunctionTarget.Target or FunctionTarget.TargetCover)
            {
                if (u.LockOn != null && f.StatusTriggerType == S.IsFunctionOn && target == u && u.Locked.Count > 0)
                {
                    foreach (var locked in u.Locked) One(locked);
                }
                else if ((target ?? Target(u)) is { } t) One(t);
            }
            else One(u);

            if (!applied) return;
            if (f.LimitValue > 0) u.Uses[f.Id] = u.Uses.GetValueOrDefault(f.Id) + 1;
            var children = f.ConnectedFunction;
            if (f.FunctionType == F.CycleUse)
            {
                var options = children.Where(id => id != 0).ToArray();
                int cycle = u.Uses.GetValueOrDefault(f.Id);
                if (options.Length > 0) ApplyId(u, options[cycle % options.Length], target);
                u.Uses[f.Id] = cycle + 1;
            }
            else foreach (int id in children) ApplyId(u, id, target);
        }
        finally { resolving.Remove((u.Index, f.Id)); }
    }
}
