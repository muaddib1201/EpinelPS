using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ChampionBattle
{
    static T? AtLevel<T>(Dictionary<int,T> table, int id, int level) where T : class =>
        id <= 0 ? null : table.GetValueOrDefault(id + Math.Clamp(level, 1, 10) - 1) ?? table.GetValueOrDefault(id);

    static void AddPassive(Fighter f, TableType table, int id, int level)
    {
        if (table == TableType.StateEffect && AtLevel(GameData.Instance.FunctionRecords, id, level) is { } effect)
            f.Passives.Add(effect);
    }

    void Trigger(Fighter u, TimingTriggerType trigger)
    {
        if (u.Hp <= 0) return;
        foreach (var f in u.Passives)
        {
            if (f.TimingTriggerType != trigger) continue;
            int count = trigger == TimingTriggerType.OnHurtCount ? u.Hits : u.Shots;
            if (trigger is TimingTriggerType.OnHurtCount or TimingTriggerType.OnUseAmmo &&
                count % Math.Max(1, f.TimingTriggerValue) != 0) continue;
            Apply(u, f);
        }
    }

    void TryBurst(int side)
    {
        Team team = teams[side];
        if (team.Energy < Gauge || team.NextBurst > now || team.FullUntil > now) return;
        for (int i = side*5; i < side*5+5; i++)
        {
            Fighter u = units[i];
            if (u.Hp == 0 || u.Stun > now || u.Cooldown > now) continue;
            bool all = u.Data.Burst == (int)BurstStep.AllStep;
            if (!all && u.Data.Burst != team.Step) continue;
            int step = team.Step;
            var skill = AtLevel(GameData.Instance.CharacterSkills, u.Row.UltiSkillId, u.Data.Ultimate);
            Log(CupAction.Burst, u, u, step);
            // Multi-step units can cover different steps on their first chain.
            int delay = all && step < 3 && u.UsedSteps.Add(step) ? 0 : (skill?.SkillCooltime ?? 4000) * 10;
            u.Cooldown = now + Math.Max(0, delay);
            team.NextBurst = now + Math.Max(100, u.Row.BurstApplyDelay * 10);
            if (skill != null) Cast(u, skill);
            Trigger(u, TimingTriggerType.OnUseBurstSkill);
            team.Step = (int)u.Row.ChangeBurstStep is >= 1 and <= 4 ? (int)u.Row.ChangeBurstStep : step + 1;
            if (team.Step == 4)
            {
                team.Energy = 0;
                team.Step = 1;
                int length = Math.Clamp(u.Row.BurstDuration * 10, 100, Limit);
                team.FullUntil = now + length;
                Log(CupAction.FullBurst, u, u, length);
            }
            return;
        }
    }

    void Cast(Fighter u, CharacterSkillRecord skill)
    {
        int Value(int i) => (int)Math.Clamp(skill.SkillValueData.ElementAtOrDefault(i)?.SkillValue ?? 0, 0, 10000000);
        void Effects(int[] ids)
        {
            foreach (int id in ids)
                if (id != 0 && GameData.Instance.FunctionRecords.TryGetValue(id, out var effect)) Apply(u, effect);
        }
        Effects(skill.BeforeUseFunctionIdList);
        var target = Target(u, skill.PreferTargetArena == PreferTargetType.None ? skill.PreferTarget : skill.PreferTargetArena);
        if (target != null)
        {
            double ratio = Value(0) / 10000d;
            switch (skill.SkillType)
            {
                case CharacterSkillType.InstantAll:
                case CharacterSkillType.InstantAllParts:
                case CharacterSkillType.InstantCircle:
                case CharacterSkillType.InstantArea:
                    foreach (var v in units)
                        if (v.Side != u.Side) Hit(u, v, ratio, CupAction.Skill);
                    break;
                case CharacterSkillType.InstantNumber:
                    Hit(u, target, ratio, CupAction.Skill);
                    int left = Math.Min(Value(1), 5) - 1;
                    foreach (var v in units)
                        if (v != target && v.Side != u.Side && v.Hp > 0 && left-- > 0) Hit(u, v, ratio, CupAction.Skill);
                    break;
                case CharacterSkillType.InstantSequentialAttack:
                case CharacterSkillType.TargetingSequentialAttack:
                    for (int i = 0; i < Math.Clamp(Value(1), 1, 20); i++)
                        if (Target(u, skill.PreferTargetArena) is { } v) Hit(u, v, ratio, CupAction.Skill);
                    break;
                case CharacterSkillType.LaserBeam:
                case CharacterSkillType.TargetShot:
                case CharacterSkillType.AimingPenetration:
                case CharacterSkillType.AimingExplosion:
                    Hit(u, target, ratio, CupAction.Skill);
                    break;
                case CharacterSkillType.InstallBarrier:
                    foreach (var ally in units)
                        if (ally.Side == u.Side && ally.Hp > 0)
                        {
                            ally.Shield = (int)Math.Clamp((long)u.Data.Hp * Value(1) / 10000, 0, int.MaxValue);
                            ally.ShieldUntil = now + Math.Clamp(skill.DurationValue * 10, 100, Limit);
                            Log(CupAction.Shield, u, ally, ally.Shield);
                        }
                    break;
            }
        }
        Effects(skill.AfterUseFunctionIdList);
    }

    // Conditional scripts that are not modelled must never fire as unconditional effects.
    void Apply(Fighter u, FunctionRecord f)
    {
        if (f.StatusTriggerType != StatusTriggerType.None || f.StatusTrigger2Type != StatusTriggerType.None ||
            f.DelayValue > 0 || f.FunctionType == FunctionType.None) return;
        int value = (int)Math.Clamp(f.FunctionValue, -1000000, 1000000);
        int duration = f.DurationValue > 0 ? Math.Clamp(f.DurationValue * 10, 1, Limit) : Limit;
        int until = now + duration;
        if (f.FunctionType == FunctionType.Resurrection)
        {
            var dead = units.FirstOrDefault(v => v.Side == u.Side && v.Hp == 0);
            if (dead == null) return;
            dead.Hp = (int)Math.Clamp((long)dead.Data.Hp * value / 10000, 1, dead.Data.Hp);
            dead.Next = now + 250;
            teams[u.Side].Alive++;
            Log(CupAction.Revive, u, dead, dead.Hp);
            return;
        }
        Fighter? target = f.FunctionTarget == FunctionTarget.Target ? Target(u, u.Shot.PreferTargetArena) : null;
        foreach (var v in units)
        {
            if (v.Hp == 0 || !(f.FunctionTarget switch
            {
                FunctionTarget.Self => v == u,
                FunctionTarget.AllCharacter => v.Side == u.Side,
                FunctionTarget.AllMonster => v.Side != u.Side,
                FunctionTarget.Target => v == target,
                _ => false
            })) continue;
            switch (f.FunctionType)
            {
                case FunctionType.HealCharacter:
                case FunctionType.StatHpHeal:
                case FunctionType.FinalStatHpHeal:
                    int basis = f.FunctionStandard == FunctionStandardType.User ? u.Data.Hp : v.Data.Hp;
                    int gain = (int)Math.Clamp((long)basis * value / 10000, 0, v.Data.Hp - v.Hp);
                    v.Hp += gain;
                    if (gain > 0) Log(CupAction.Heal, u, v, gain);
                    break;
                case FunctionType.Damage when v.Side != u.Side:
                    Hit(u, v, value / 10000d, CupAction.Skill);
                    break;
                case FunctionType.StatAtk:
                    v.AtkBonus = Math.Clamp(value,-9000,50000); v.AtkUntil = until;
                    Log(CupAction.AttackUp, u, v, duration); break;
                case FunctionType.StatDef:
                    v.DefBonus = Math.Clamp(value,-9000,50000); v.DefUntil = until;
                    Log(CupAction.DefenseUp, u, v, duration); break;
                case FunctionType.DamageReduction:
                    v.Reduction = Math.Clamp(Math.Abs(value),0,9500); v.ReduceUntil = until;
                    Log(CupAction.Reduction, u, v, duration); break;
                case FunctionType.Stun:
                    v.Stun = until; Log(CupAction.Stun, u, v, duration); break;
                case FunctionType.Taunt:
                    u.Taunt = until; Log(CupAction.Taunt, u, u, duration); return;
                case FunctionType.ImmuneDamage:
                case FunctionType.ImmuneDamageMainHP:
                    v.Immune = until; Log(CupAction.Immune, u, v, duration); break;
                case FunctionType.Immortal:
                    v.Immortal = until; Log(CupAction.Immortal, u, v, duration); break;
            }
        }
    }
}
