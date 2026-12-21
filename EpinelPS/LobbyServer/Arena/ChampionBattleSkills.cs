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
    void EnterStep(int side, int step)
    {
        teams[side].Step = step;
        TeamTrigger(side, T.OnEnterBurstStep, key:step);
    }

    // A burst skill is being cast: the next stage, and with it a full burst, has not begun yet.
    bool bursting;

    // Synergy arena guide 4.3. Start the ten seconds at the previous cast,
    // not at gauge fill. A later cast supersedes the previous deadline.
    void EndStalledChain(Team team, Fighter caster, int deadline)
    {
        if (team.ChainDeadline != deadline || team.Step is 0 or 4) return;
        team.ChainDeadline = team.Energy = team.ExtraDuration = team.NextBurst = 0;
        EnterStep(caster.Side, 0);
        for (int i = caster.Side * 5; i < caster.Side * 5 + 5; i++) units[i].BurstCount = 0;
        Log(CupAction.Gauge, caster, caster, 0);
    }

    void TryBurst(int side)
    {
        Team team = teams[side];
        if (team.NextBurst > now || team.Step == 4) return;
        if (team.Step == 0)
        {
            if (team.Energy < Gauge) return;
            EnterStep(side,1);
            if (impacts)
            {
                // RapiLove measures 24 display frames from full gauge to I
                // on both sides, then 32 per stage. Preserve EX-S timing for V5.
                team.NextBurst = AfterFrames(champion ? 24 : 26);
                Later(team.NextBurst-now, () => TryBurst(side));
                return;
            }
        }
        int step = team.Step;
        for (int i = side * 5; i < side * 5 + 5; i++)
        {
            var u = units[i];
            if (u.Hp <= 0 || u.Stun > now || u.Cooldown > now) continue;
            if (u.Step != step && u.Step != (int)BurstStep.AllStep) continue;
            var skill = AtLevel(GameData.Instance.CharacterSkills,u.UltimateId,u.Data.Ultimate);
            if (skill == null) continue;
            // Set cooldown before applying the skill. Red Hood's two resets are
            // separate, single-use ChangeCoolTimeUlti functions, not an exemption.
            u.BurstCount++;
            u.Cooldown = now + Math.Max(100,skill.SkillCooltime * 10);
            // The delay is in seconds: four client fights reached the second and third stage one and two seconds later.
            team.NextBurst = impacts ? AfterFrames(32) : now + (u.Detailed ? u.Row.BurstApplyDelay * 1000 : Math.Max(100,u.Row.BurstApplyDelay * 10));
            if (u.Detailed) Later(team.NextBurst - now,() => TryBurst(side));
            Log(CupAction.Burst,u,u,step);
            Trigger(u,T.OnUseBurstSkill);
            Trigger(u,T.OnBurstSkillUseNum);
            TeamTrigger(side,T.OnBurstSkillStep,u,step);
            int castAt = now;
            void ApplyBurst(Fighter[]? locked)
            {
                // Resolve stage III before awarding the full burst modifier.
                // This also keeps delayed stage changes from affecting their own cast.
                if (!impacts || u.Hp > 0)
                {
                    bursting = true;
                    Cast(u,skill,burst:true,locked:locked);
                    bursting = false;
                }
                int next = u.Has(F.ChangeChangeBurstStep) ? u.Stat(F.ChangeChangeBurstStep) : (int)u.Row.ChangeBurstStep;
                if (u.Has(F.RepeatUseBurstStep)) next = step;
                if (next is < 1 or > 4) next = step+1;
                EnterStep(side,next);
                if (timed && next != 4)
                {
                    int deadline = team.ChainDeadline = castAt + 10_000;
                    Later(deadline-now, () => EndStalledChain(team, u, deadline));
                }
                if (next == 4)
                {
                    team.ChainDeadline = 0;
                    team.Cycles++;
                    team.Energy = 0;
                    int length = Math.Clamp(u.Row.BurstDuration*10 + team.ExtraDuration,100,Limit);
                    team.ExtraDuration = 0;
                    Log(CupAction.FullBurst,u,u,length);
                    Later(length, () =>
                    {
                        EnterStep(side,0);
                        TeamTrigger(side,T.OnEndFullBurst);
                        for (int j=5*side; j<5*side+5; j++) units[j].BurstCount = 0;
                    });
                }
            }
            if (impacts)
            {
                team.ChainDeadline = 0;
                var locked = SkillTargets(u,skill,null);
                Later(AfterFrames(6)-now, () => ApplyBurst(locked));
            }
            else ApplyBurst(null);
            return;
        }
    }

    Fighter[] Select(Fighter u, CharacterSkillRecord skill, Fighter? focus, int count)
    {
        bool allies = skill.SkillType is K.SetBuff or K.InstallBarrier or K.HealCharge;
        var p = skill.PreferTargetArena != P.None ? skill.PreferTargetArena : skill.PreferTarget;
        var condition = skill.PreferTargetConditionArena != PreferTargetconditionType.None ?
            skill.PreferTargetConditionArena : skill.PreferTargetCondition;
        bool Allowed(Fighter x) => condition switch
        {
            PreferTargetconditionType.ExcludeSelf => x != u,
            PreferTargetconditionType.DestroyCover => x.Cover == 0,
            PreferTargetconditionType.OnlyAR => x.Shot.WeaponType == W.AR,
            PreferTargetconditionType.OnlyRL => x.Shot.WeaponType == W.RL,
            PreferTargetconditionType.OnlySR => x.Shot.WeaponType == W.SR,
            PreferTargetconditionType.OnlySG => x.Shot.WeaponType == W.SG,
            PreferTargetconditionType.OnlyMG => x.Shot.WeaponType == W.MG,
            PreferTargetconditionType.OnlySMG => x.Shot.WeaponType == W.SMG,
            _ => true
        };
        var candidates = units.Where(x => (x.Side == u.Side) == allies && x.Hp > 0 && Allowed(x));
        if (p is P.NearAim or P.None && !allies) focus = focus?.Side != u.Side && focus?.Hp > 0 ? focus : Target(u);
        int Priority(Fighter x) => p switch
        {
            P.Attacker or P.AttackerRandom => x.Row.Class == CharacterClassType.Attacker ? 0 : 1,
            P.Defender or P.DefenderRandom => x.Row.Class == CharacterClassType.Defender ? 0 : 1,
            P.Supporter or P.SupporterRandom => x.Row.Class == CharacterClassType.Supporter ? 0 : 1,
            P.HighAttackFirstSelf or P.LowAttackFirstSelf or P.HighHPFirstSelf or P.LowHPFirstSelf
                or P.HighDefenceFirstSelf or P.LowDefenceFirstSelf => x == u ? 0 : 1,
            P.HighAttackLastSelf or P.LowAttackLastSelf or P.HighHPLastSelf or P.LowHPLastSelf
                or P.HighDefenceLastSelf or P.LowDefenceLastSelf => x == u ? 1 : 0,
            P.NearAim or P.None => x == focus ? 0 : 1,
            P.NearbyAllyLastSelf => x == u ? 10 : Math.Abs(x.Index-u.Index),
            _ => 0
        };
        int Value(Fighter x) => p switch
        {
            P.HighAttack or P.HighAttackFirstSelf or P.HighAttackLastSelf => -Attack(x),
            P.LowAttack or P.LowAttackFirstSelf or P.LowAttackLastSelf => Attack(x),
            P.HighDefence or P.HighDefenceFirstSelf or P.HighDefenceLastSelf => -Defense(x),
            P.LowDefence or P.LowDefenceFirstSelf or P.LowDefenceLastSelf => Defense(x),
            P.LowHP or P.LowHPFirstSelf or P.LowHPLastSelf => x.Hp,
            P.HighHP or P.HighHPFirstSelf or P.HighHPLastSelf => -x.Hp,
            P.HighHPRatio => -HpRatio(x), P.LowHPRatio => HpRatio(x),
            P.HighMaxHP => -x.MaxHp, P.LowMaxHP => x.MaxHp,
            P.Random or P.AttackerRandom or P.DefenderRandom or P.SupporterRandom => Roll(1000000),
            P.Back or P.ReverseSlotOrder => -x.Index,
            P.NearbyAllyTarget or P.NearbyEnemyTarget => Math.Abs(x.Index%5-u.Index%5),
            _ => x.Index
        };
        return candidates.OrderBy(Priority).ThenBy(Value).Take(Math.Clamp(count,1,5)).ToArray();
    }

    // Skills reach units behind their cover and can be critical hits, and so can the damage effects of passives.
    double SkillCritical(Fighter u) => u.Detailed && Roll(10000) < u.Row.CriticalRatio + u.Stat(F.StatCritical)
        ? Math.Max(0,(u.Row.CriticalDamage + u.Stat(F.StatCriticalDamage))/10000d - 1) : 0;

    Fighter[] SkillTargets(Fighter u, CharacterSkillRecord skill, Fighter? focus)
    {
        int V(int i) => (int)Math.Clamp(skill.SkillValueData.ElementAtOrDefault(i)?.SkillValue ?? 0,0,int.MaxValue);
        var type = skill.SkillType;
        int count = type switch
        {
            K.InstantCircle when u.Detailed => V(1),
            K.InstantAll or K.InstantAllParts or K.InstantCircle or K.InstantCircleSeparate or K.InstantArea => 5,
            K.SetBuff or K.InstantNumber => V(1),
            K.InstallBarrier => V(2),
            _ => 1
        };
        var targets = Select(u, skill, focus,count);
        var main = targets.FirstOrDefault();
        // An area skill reaches its target and the units next to it.
        if (u.Detailed && type == K.InstantArea && main != null)
            targets = targets.Where(x => Math.Abs(x.Index-main.Index) <= 1).ToArray();
        return targets;
    }

    void Cast(Fighter u, CharacterSkillRecord skill, Fighter? focus = null, bool burst = false, Fighter[]? locked = null)
    {
        int V(int i) => (int)Math.Clamp(skill.SkillValueData.ElementAtOrDefault(i)?.SkillValue ?? 0,0,int.MaxValue);
        void Effects(int[] ids, Fighter? target)
        {
            foreach (var id in ids) ApplyId(u,id,target);
        }
        Trigger(u,T.OnSkillUse,focus,skill.Id/100);
        var type = skill.SkillType;
        if (type == K.TargetingSequentialAttack)
        {
            // This skill installs the targeting system. Fire only on charge release.
            u.LockOn = skill;
            return;
        }
        var targets = locked ?? SkillTargets(u,skill,focus);
        var main = targets.FirstOrDefault();
        if (locked != null && main is { Hp: 0 } && targets.Length == 1) return;
        Effects(skill.BeforeUseFunctionIdList,main);
        // Skills that last for the battle carry no length of their own.
        int length = u.Detailed && skill.DurationType == DurationType.Battles ? Limit : Math.Clamp(skill.DurationValue * 10, 1, Limit);
        bool shared = skill.BeforeUseFunctionIdList.Concat(skill.BeforeHurtFunctionIdList).Any(id =>
            GameData.Instance.FunctionRecords.GetValueOrDefault(id)?.FunctionType == F.DamageShareInstant);
        double ratio = V(0)/10000d;
        if (u.Detailed && shared) ratio *= 1+u.Stat(F.ShareDamageIncrease)/10000d;
        if (burst && type == K.InstantNumber && V(1) == 1) ratio *= 1+u.Stat(F.SingleBurstDamage)/10000d;
        if (burst && type is K.InstantAll or K.InstantAllParts) ratio *= 1+u.Stat(F.InstantAllBurstDamage)/10000d;
        bool ignore = u.Has(F.DefIgnoreSkillDamageInstant);
        void Strike(Fighter v, double multiplier)
        {
            if (v.Hp == 0 || u.Hp == 0) return;
            Effects(skill.BeforeHurtFunctionIdList,v);
            if (v.Side != u.Side)
            {
                Hit(u,v,multiplier,CupAction.Skill,ignore,bonus:SkillCritical(u),lasting:true,
                    areaBurst: burst && type is K.InstantAll or K.InstantAllParts);
                Charge(u,1);
            }
            Effects(skill.AfterHurtFunctionIdList,v);
        }
        switch (type)
        {
            case K.SetBuff:
                foreach (var v in targets) Strike(v,0);
                break;
            case K.InstantAll: case K.InstantAllParts: case K.InstantNumber: case K.InstantArea:
            case K.InstantCircle: case K.InstantCircleSeparate: case K.AimingExplosion: case K.TargetShot:
            case K.AimingPenetration: case K.InstantLine: case K.MultiTarget:
                if (shared) targets = units.Where(v => v.Side != u.Side && v.Hp > 0).ToArray();
                foreach (var v in targets) Strike(v,shared ? ratio/targets.Length : ratio);
                break;
            case K.InstantSequentialAttack:
                int strikes = V(1) + u.Stacks(V(4));
                void Sequence()
                {
                    if (Select(u,skill,focus,1).FirstOrDefault() is { } v)
                        Strike(v,ratio*(1+u.Stat(F.InstantSequentialAttackDamageRatio)/10000d));
                }
                Sequence();
                for (int i=1; i<Math.Clamp(strikes,1,30); i++) Later(i*Math.Clamp(V(2)*10,10,1000),Sequence);
                break;
            case K.InstallBarrier:
                // Shared barrier rows use a single pool. Personal shields have one pool per recipient.
                // Detailed: one target means the caster alone, as the client's barrier totals show.
                bool partyBarrier = V(2) == 1 && V(3) == 100 &&
                    (!u.Detailed || impacts && u.Row.ResourceId is 80 or 270);
                int sharedId = ++barrierId;
                if (u.Detailed && V(2) == 1) targets = [u];
                if (partyBarrier) targets = units.Where(x=>x.Side==u.Side && x.Hp>0).ToArray();
                foreach (var v in targets)
                {
                    v.Shield = Math.Max(1,Percent(u.MaxHp,V(1)));
                    int pool = v.BarrierId = partyBarrier ? sharedId : ++barrierId;
                    Log(CupAction.Shield,u,v,v.Shield);
                    Trigger(v,T.OnInstallBarrier,u);
                    Later(length,() =>
                    {
                        if (v.Shield > 0 && v.BarrierId == pool)
                        {
                            v.Shield = 0;
                            Log(CupAction.ShieldEnd,u,v);
                        }
                    });
                }
                break;
            case K.ChangeWeapon: case K.AutoFireWeapon: case K.LaunchWeapon: case K.LaserBeam:
                if (type == K.LaserBeam && main != null) Strike(main,ratio);
                int shotId = type == K.AutoFireWeapon ? V(1) : V(2);
                if (GameData.Instance.CharacterShots.TryGetValue(shotId,out var shot))
                {
                    if (u.Shot == u.BaseShot)
                    {
                        u.OldAmmo = u.Ammo;
                        u.OldRpm = u.Rpm;
                        u.SwappedAt = now;
                    }
                    u.Shot = shot;
                    u.ChangedDamage = type == K.LaserBeam ? V(1) : V(0);
                    u.ChangedRate = type switch { K.LaserBeam => V(3), K.AutoFireWeapon => shot.RateOfFire, _ => V(1) };
                    u.Rpm = Math.Max(60,u.ChangedRate);
                    u.ReloadUntil = 0;
                    u.Ammo = Magazine(u);
                    u.Swap = u.Detailed ? skill : null;
                    u.Focus = null;
                    u.ShotsLeft = skill.DurationType == DurationType.Shots ? skill.DurationValue : 0;
                    int serial = ++u.ChangeId;
                    Log(CupAction.WeaponChange,u,u,shotId);
                    u.Next = now+Interval(u,false);
                    if (u.ShotsLeft == 0) Later(length,()=>RestoreWeapon(u,serial));
                }
                break;
            case K.InstallDecoy:
                u.Decoy = Percent(u.MaxHp,V(0));
                int expires = u.DecoyUntil = now+length;
                Log(CupAction.Decoy,u,u,u.Decoy);
                Later(length,()=>{ if(u.DecoyUntil==expires) u.Decoy=0; });
                break;
            case K.Stigma:
                if (main == null) break;
                main.Marker = u;
                main.MarkLimit = Percent(Attack(u),V(0));
                main.MarkDamage = 0;
                int end = main.MarkedUntil = now+length;
                Later(length,()=>{if (main.MarkedUntil==end) Detonate(main);});
                break;
            case K.ExplosiveCircuit:
                Later(length,()=>{ if (Target(u) is { } x) Strike(x,ratio); });
                break;
            case K.HealCharge:
                foreach (var v in targets) Heal(u,v,Percent(u.MaxHp,V(0)));
                break;
            case K.HitMonsterGetBuff:
                ApplyId(u,V(0),main);
                ApplyId(u,V(1),main);
                break;
            case K.TargetHitCountGetBuff:
                ApplyId(u,V(0),main);
                break;
            case K.InstantAllProjectile:
                // No independently targetable destructible projectiles in this arena model.
                break;
        }
        Effects(skill.AfterUseFunctionIdList,main);
    }

    void LockTarget(Fighter u, CharacterSkillRecord skill)
    {
        if (u.Locked.Count >= skill.SkillValueData[3].SkillValue + u.Stat(F.ChangeMaxTargetingCount)) return;
        var target = units.FirstOrDefault(v => v.Side != u.Side && v.Hp > 0 && !u.Locked.Contains(v));
        if (target == null) return;
        u.Locked.Add(target);
        foreach (int id in skill.BeforeHurtFunctionIdList) ApplyId(u,id,target);
    }

    void ReleaseLocks(Fighter u, CharacterSkillRecord skill)
    {
        int group = (int)skill.SkillValueData[1].SkillValue;
        int shots = u.Stacks(group);
        var enemies = u.Locked.Where(x=>x.Hp>0).ToArray();
        var ratio = skill.SkillValueData[0].SkillValue / 10000d * (1 + u.Stat(F.InstantSequentialAttackDamageRatio)/10000d);
        int spacing = Math.Clamp((int)skill.SkillValueData[2].SkillValue*10,10,1000);
        for (int i=0; i<shots && enemies.Length>0; i++)
        {
            var victim = enemies[i%enemies.Length];
            void Shoot()
            {
                if (u.Hp == 0 || victim.Hp == 0) return;
                Hit(u,victim,ratio,CupAction.Skill,bonus:SkillCritical(u),lasting:true);
                Charge(u,1);
            }
            if (i == 0) Shoot();
            else Later(i*spacing,Shoot);
        }
        foreach (var v in u.Locked)
        foreach (var id in skill.BeforeHurtFunctionIdList)
            if (GameData.Instance.FunctionRecords.TryGetValue(id,out var f)) Remove(v,Group(f));
        u.Locked.Clear();
        Remove(u,group);
    }

    void Detonate(Fighter v)
    {
        if (v.Marker is not { } u) return;
        v.Marker = null;
        int damage = v.MarkDamage/Math.Max(1,teams[v.Side].Alive);
        foreach (var x in units)
            if (x.Side == v.Side && x.Hp > 0) Lose(u,x,damage,CupAction.Skill,1);
    }

    void RestoreWeapon(Fighter u, int serial)
    {
        if (u.ChangeId != serial) return;
        u.Shot = u.BaseShot;
        u.Swap = null;
        u.Ammo = Math.Max(1,u.OldAmmo);
        u.ChangedDamage = u.ChangedRate = u.ShotsLeft = u.ReloadUntil = 0;
        u.Rpm = Math.Max(60,u.Shot.RateOfFire);
        // A weapon put away for less than its reset time is still spinning.
        if (u.Detailed) u.Rpm = now - u.SwappedAt <= u.Shot.RateOfFireResetTime * 10 ? u.OldRpm : StartRate(u);
        u.Next = now + Interval(u,false);
        Log(CupAction.WeaponReturn,u,u);
        Trigger(u,T.OnReturnDefaultWeapon);
    }
}
