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
    static int Magazine(Fighter u) => Math.Clamp(u.Shot.MaxAmmo + u.Stat(F.StatAmmo) +
        (u.Detailed ? Percent(u.Shot.MaxAmmo, u.Stat(F.StatAmmoLoad)) : 0), 1, 9999);

    // Machine guns spin up. Two client fights put the 262nd hit at 10.3 s and the 283rd at 11.0 s, which fits a
    // magazine that starts one step above the table rate.
    static int StartRate(Fighter u) => Math.Max(60,u.Shot.RateOfFire) +
        (u.Detailed && u.Shot.WeaponType == W.MG ? u.Shot.RateOfFireChangePershot : 0);

    // Synergy arena guide 4.4: for a one-second charge, group equal modifiers
    // before rounding to whole percent. The guide displays 60 Hz frames in pairs.
    internal static int SavedChargeFrames(IEnumerable<int> speedBasisPoints)
    {
        int speed = speedBasisPoints.GroupBy(x => x).Sum(g => (int)Math.Round(g.Sum() / 100d, MidpointRounding.AwayFromZero));
        int frames = (Math.Clamp(speed, 0, 100) * 6 + 5) / 10;
        return frames + (frames & 1);
    }

    static int ChargeDuration(Fighter u)
    {
        int delta = u.Stat(F.StatChargeTime);
        if (delta <= -10000) return 0;
        if (delta >= 0) return 1000 + delta / 10;
        var permanent = u.Upgrades.Where(f => f.FunctionType == F.StatChargeTime).Select(f => -(int)f.FunctionValue);
        var temporary = u.Buffs.Values.Where(b => b.Row.FunctionType == F.StatChargeTime)
            .SelectMany(b => Enumerable.Repeat(-b.Amount / b.Stacks, b.Stacks));
        return 1000 - SavedChargeFrames(permanent.Concat(temporary)) * 1000 / 60;
    }

    void AccelerateCharge(Fighter u)
    {
        if (!timed || u.ChargeMs == 0 || u.Next <= now || u.ReloadUntil != 0) return;
        int duration = ChargeDuration(u);
        if (duration >= u.ChargeMs) return;
        // Only remove time still outstanding, keeping the progress already made.
        u.Next = Math.Max(now, u.Next - (u.ChargeMs - duration));
        u.ChargeMs = duration;
    }

    // The short recovery belongs to the base launcher, never to a transformed weapon.
    static bool FastLauncher(Fighter u) => u.Swap == null && u.Row.ResourceId is 17 or 18 &&
        u.Shot.WeaponType == W.RL && u.Shot.FireType == FireType.HomingProjectile;

    bool FrameCharge(Fighter u) => impacts && u.Shot.ChargeTime == 100 &&
        (u.Shot.RateOfFire == 60 || champion && FastLauncher(u)) && !u.Has(F.FixStatChargeTime) &&
        (u.Shot.WeaponType == W.SR || u.Shot.WeaponType == W.RL && u.Shot.FireType == FireType.HomingProjectile);

    // Standard homing rockets have a 14-frame flight plus two frames
    // in slots 1-3. Direct, curved and sticky projectiles use other models.
    int Travel(Fighter u)
    {
        if (!impacts || u.Shot.WeaponType != W.RL || u.Shot.FireType != FireType.HomingProjectile ||
            u.Shot.SpotProjectileSpeed != 100) return 0;
        int slot = u.Index % 5 + 1;
        if (!champion) return slot <= 3 ? 16 : 14;
        // RapiLove uses 1-based formation coordinates and 60 display frames/s.
        if (FastLauncher(u)) return slot <= 2 ? 14 : 12;
        if (slot <= 2) return 16;
        return u.Side == 1 && slot == 5 ? 12 : 14;
    }

    int Interval(Fighter u, bool first)
    {
        u.ChargeMs = 0;
        int rate = u.ChangedRate > 0 ? u.ChangedRate : u.Rpm;
        if (first && !u.Detailed && u.Shot.WeaponType == W.MG) rate = Math.Max(rate, 600);
        rate += Percent(rate, u.Stat(F.StatRateOfFire));
        int interval = 60000 / Math.Clamp(rate, 60, 4200);
        if (u.Shot.ChargeTime > 0)
        {
            int charge = u.Shot.ChargeTime;
            if (u.Has(F.FixStatChargeTime))
            {
                int fixedCharge = u.Stat(F.FixStatChargeTime)-100000;
                charge = fixedCharge < 0 ? -fixedCharge : u.LockOn != null ? charge+fixedCharge : fixedCharge;
            }
            if (timed && charge == 100 && !u.Has(F.FixStatChargeTime) && u.Shot.WeaponType is W.SR or W.RL)
            {
                u.ChargeMs = ChargeDuration(u);
                if (FrameCharge(u))
                {
                    // One RapiLove sample suggested 16 frames. EX-S shows a shot every 74 and the client reports side with it.
                    int recovery = champion && FastLauncher(u) ? u.Row.ResourceId == 17 ? 4 : 2 : champion && !measured ? 16 : 14;
                    return AfterFrames(Frame(u.ChargeMs) + recovery) - now;
                }
                return u.ChargeMs + u.Shot.SpotFirstDelay * 10 + 1000 / 60;
            }
            charge += Percent(charge, u.Stat(F.StatChargeTime));
            // Detailed: raising the weapon takes as long as before any other shot, then one frame to fire.
            interval = Math.Max(50, charge * 10) + (u.Detailed ? u.Shot.SpotFirstDelay * 10 + 1000 / 60 : first ? 200 : 100);
        }
        // The client counts whole frames and fires on the next one: 720 rounds per minute come out as one shot
        // every six frames, 1440 as every four and 4200 as every two.
        else if (u.Detailed)
            interval = ((3600 + Math.Clamp(rate, 60, 4200) - 1) / Math.Clamp(rate, 60, 4200) + 1) * 1000 / 60;
        if (impacts && u.Shot.ChargeTime == 0)
            return AfterFrames((3600 + Math.Clamp(rate,60,4200) - 1) / Math.Clamp(rate,60,4200) + 1) - now;
        return interval;
    }

    // Arena: energy is awarded on contact to the attacker. No generic 2x
    // defender credit. A counter/extra hit has its own energy award.
    void Charge(Fighter u, int hits, CharacterShotRecord? fired = null)
    {
        var t = teams[u.Side];
        if (t.Step != 0 || hits <= 0) return;
        int baseGain = (u.Detailed ? fired ?? u.Shot : u.BaseShot).BurstEnergyPershot * hits;
        int gain = baseGain;
        if (t.Cycles == 0)
        {
            int speed = u.Stat(F.FirstBurstGaugeSpeedUp);
            // Star Anis's portion is based on her own weapon, independent
            // of the recipient's weapon and the Quantum cube. A fixed gauge
            // injection never runs through this per-contact calculation.
            if (impacts && speed != 0)
                foreach (var bonus in u.Buffs.Values)
                    if (bonus.Row.FunctionType == F.FirstBurstGaugeSpeedUp &&
                        bonus.Source.Row.ResourceId == 17 && bonus.Row.FunctionTarget == FunctionTarget.AllCharacter)
                    {
                        speed -= bonus.Amount;
                        int extra = Percent(bonus.Source.BaseShot.BurstEnergyPershot,bonus.Amount) * hits;
                        u.Tally.StarGauge += extra;
                        gain += extra;
                    }
            gain += Percent(baseGain,speed);
        }
        int before = t.Energy;
        t.Energy = Math.Clamp(t.Energy + gain,0,Gauge);
        u.Tally.Energy += t.Energy - before;
        if (impacts && t.Energy == Gauge)
        {
            Log(CupAction.Gauge,u,u,10000);
            TryBurst(u.Side);
        }
    }

    Fighter? Target(Fighter u)
    {
        bool reverse = u.Shot.WeaponType switch
        {
            W.RL => false, W.SR => u.Side == 0, W.SG => u.Side == 1 || u.Shots == 0,
            _ => u.Shots == 0
        };
        // The weapon table names its arena order; units without one work from the front.
        if (u.Detailed) reverse = u.Shot.PreferTargetArena == P.ReverseSlotOrder;
        // Synergy 2.3: both sides use lineup order, irrespective of the mirrored display.
        if (timed) reverse = u.Shot.WeaponType == W.SR;
        if (timed && u.Redirect is { Hp: > 0 } forced && u.Has(F.Taunt))
            return u.Aim = forced;
        if (!timed && u.Has(F.Taunt))
            foreach (var effect in u.Buffs.Values)
                if (effect.Row.FunctionType == F.Taunt && effect.Source.Hp > 0 && effect.Source.Side != u.Side)
                    return effect.Source;
        // A weapon that a skill swapped in aims by that skill's rule and stays on its target until it falls.
        // Skills that aim near the current target have no order of their own.
        if (u.Swap is { } swap && (swap.PreferTargetArena != P.None ? swap.PreferTargetArena : swap.PreferTarget) is not (P.None or P.NearAim))
            return u.Focus is { Hp: > 0 } ? u.Focus : u.Focus = Select(u,swap,units[(1-u.Side)*5],1).FirstOrDefault();
        Fighter? best = null, hidden = null;
        for (int i = 0; i < 5; i++)
        {
            var x = units[(1-u.Side)*5 + (reverse ? 4-i : i)];
            if (x.Hp == 0) continue;
            if (x.Decoy > 0 && !u.Detailed || x.Has(F.Attention))
            {
                if (timed) u.Aim = u.Redirect = x;
                return x;
            }
            // Weapons pass over a unit while its decoy stands. Only one that was in their sights when the decoy
            // appeared stays there, and the decoy takes the shots. Shotguns never pass over it: the pellets that
            // two client fights did not report are exactly those that a decoy would have taken.
            if (x.Has(F.Hide) || u.Detailed && x.Decoy > 0 && x != u.Aim && u.Shot.WeaponType != W.SG) hidden ??= x;
            else best ??= x;
        }
        // Expiration alone does not turn the weapon back to the first slot.
        if (timed && u.Redirect is { Hp: > 0 } previous && !previous.Has(F.Hide))
            return u.Aim = previous;
        u.Redirect = null;
        return u.Aim = best ?? hidden;
    }

    bool Hidden(Fighter v) => v.HiddenFrom <= now && v.HiddenUntil > now && (now - v.HiddenFrom) % v.HideEvery < v.HideFor;

    // While effects of a shot that struck a cover resolve: the unit behind it.
    Fighter? coverStruck;

    void Fire(Fighter u)
    {
        u.ChargeMs = 0;
        u.Next = now + 100;
        if (u.ReloadUntil > 0)
        {
            u.ReloadUntil = 0;
            u.Ammo = Magazine(u);
            Trigger(u,T.OnEndReload);
            // Charging starts only now, with whatever speeds it up by this time.
            if (u.Detailed && u.Shot.ChargeTime > 0)
            {
                u.Next = now + Interval(u,false);
                if (FrameCharge(u)) u.Next = AfterFrames(Frame(u.ChargeMs));
                return;
            }
        }
        if (Target(u) is not { } v) return;
        var s = u.Shot;
        bool charged = s.ChargeTime > 0;
        if (charged)
        {
            Trigger(u,T.OnFullCharge,v);
            Trigger(u,T.OnFullChargeNum,v);
            if (u.LockOn != null) ReleaseLocks(u,u.LockOn);
            Trigger(u,T.OnFullChargeShot,v);
            Trigger(u,T.OnFullChargeShotNum,v);
        }
        u.Shots++;
        u.Tally.Shots++;
        int weapon = u.ChangeId;
        bool sticky = u.Detailed && s.FireType == FireType.StickyProjectileDirect;
        if (!u.Detailed || !u.Has(F.Uncoverable)) u.Ammo = Math.Max(0,u.Ammo-1);
        int pellets = Math.Clamp(s.ShotCount + u.Stat(F.StatShotCount),1,30);
        // Twin guns list the damage and the burst energy of one barrel and fire both for one round.
        int barrels = u.Detailed ? Math.Max(1,s.MuzzleCount) : 1;
        double ratio = (u.ChangedDamage > 0 ? u.ChangedDamage : s.Damage)/10000d;
        if (charged)
        {
            int excess = Math.Max(0,-10000-u.Stat(F.StatChargeTime));
            ratio *= Math.Max(1,(s.FullChargeDamage + u.Stat(F.StatChargeDamage) +
                Percent(excess,u.Stat(F.ChargeTimeChangetoDamage))) / 10000d);
        }
        bool Critical() => Roll(10000) < u.Row.CriticalRatio + u.Stat(F.StatCritical) + u.Stat(F.NormalStatCritical);
        double critical = Math.Max(1,(u.Row.CriticalDamage + u.Stat(F.StatCriticalDamage))/10000d);
        bool crit = !u.Detailed && Critical();
        if (crit) ratio *= critical;
        bool pierce = s.Penetration > 0 || u.Has(F.StatPenetration);
        // The number is how far a shot goes on: with 50 every one also reached the cover behind a standing target,
        // with 10 none did. Nothing in between has been measured.
        bool deep = u.Detailed && s.Penetration + u.Stat(F.StatPenetration) >= 50;
        int radius = 0;
        if (sticky) ratio *= 1+u.Stat(F.StickyProjectileCollisionDamage)/10000d;
        else if (s.WeaponType == W.RL)
        {
            int range = s.SpotExplosionRange + Percent(s.SpotExplosionRange,u.Stat(F.StatExplosion)) + u.Stat(F.StatSpotRadius);
            radius = range >= 750 ? 2 : range >= 400 ? 1 : 0;
        }
        // A shot with a width strikes the neighbors too: with one on each side the energy of five client fights comes
        // out right. The doubled width of the full burst reached four targets, so two on each side are assumed there.
        else if (u.Detailed && s.FireType == FireType.InstantBox) radius = s.BoxWidth / 1000;
        int travel = Travel(u);
        bool last = u.Ammo == 0;
        int targetLife = v.Life;
        void Fired()
        {
            Trigger(u,T.OnUseAmmo,v);
            TeamTrigger(u.Side,T.OnUseTeamAmmo,v);
            Trigger(u,T.OnShotRatio,v);
        }
        void Impact()
        {
            if (travel > 0 && (v.Hp == 0 || v.Life != targetLife))
            {
                u.Tally.MissedRockets++;
                return;
            }
            int contacts = 0;
            List<(Fighter Unit,bool Cover)> touched = [];
            for (int offset = -radius; offset <= radius; offset++)
            {
                int i = v.Index + offset;
                if (i < 0 || i >= 10 || units[i].Side != v.Side || units[i].Hp <= 0 || u.Hp == 0) continue;
                var x = units[i];
                contacts += pellets;
                if (u.Detailed)
                {
                    // An explosion reaches the cover and the barrier as well as the unit, standing or not.
                    bool blast = s.WeaponType == W.RL && !sticky;
                    if (blast && x.Shield > 0) contacts++;
                    if (impacts && blast && x.Decoy > 0) contacts++;
                    if (x.Cover > 0 && (blast || deep || pierce && Hidden(x))) contacts++;
                    bool down = x.Cover > 0 && Hidden(x);
                    if (x.Cover > 0 && (blast || deep || down)) touched.Add((x,true));
                    if (blast || pierce || !down) touched.Add((x,false));
                    // Every pellet rolls its own critical hit. Critical and range bonuses add up.
                    double range = s.WeaponType == W.SG ? .3 : 0;
                    for (int p = 0; p < pellets * barrels && x.Hp > 0 && u.Hp > 0; p++)
                    {
                        bool critPellet = Critical();
                        crit |= critPellet;
                        Hit(u,x,ratio/pellets,critPellet ? CupAction.Critical : CupAction.Hit,u.Has(F.ChangeNormalDefIgnoreDamage),
                            1,range+(critPellet ? critical-1 : 0),blast || pierce,blast:blast,deep:deep);
                    }
                    continue;
                }
                if ((radius > 0 || pierce) && x.Cover > 0)
                {
                    contacts++;
                    x.Cover = Math.Max(0,x.Cover-(int)Math.Clamp(Math.Max(1,Attack(u)-x.CoverDefense)*ratio,1,int.MaxValue));
                    if (x.Cover == 0) Log(CupAction.CoverBreak,u,x);
                    Trigger(x,T.OnCoverHurtRatio,u);
                }
                Hit(u,x,ratio,crit ? CupAction.Critical : CupAction.Hit,u.Has(F.ChangeNormalDefIgnoreDamage),pellets);
            }
            if (travel > 0) u.Tally.RocketContacts += contacts * barrels;
            Charge(u,contacts * barrels,s);
            if (u.Hp == 0) return;
            if (sticky)
            {
                u.StuckShot = s;
                u.Stuck.Add((v,(u.ChangedDamage > 0 ? u.ChangedDamage : s.Damage)/10000d));
                if (u.Buffs.Values.Any(b => b.Row.FunctionType == F.StickyProjectileInstantExplosion)) Explode(u,s);
            }
            if (travel == 0) Fired();
            Trigger(u,T.OnHitNum,v,count:pellets * barrels);
            if (crit) Trigger(u,T.OnCriticalHitNum,v);
            if (s.WeaponType == W.SG) Trigger(u,T.OnPelletHitNum,v,count:pellets * barrels);
            if (charged && u.Detailed)
            {
                // Everything the shot touched answers on its own, covers included: two launchers dealt more than
                // one answer per shot, or one per unit, could explain, and covers took hits of that size.
                foreach (var (x,onCover) in touched)
                {
                    coverStruck = onCover ? x : null;
                    Trigger(u,T.OnFullChargeHit,x);
                    Trigger(u,T.OnFullChargeHitNum,x);
                }
                coverStruck = null;
            }
            else if (charged)
            {
                Trigger(u,T.OnFullChargeHit,v);
                Trigger(u,T.OnFullChargeHitNum,v);
            }
            if (travel == 0 ? u.Ammo == 0 : last)
            {
                Trigger(u,T.OnLastShotHit,v);
                if (travel == 0) Trigger(u,T.OnLastAmmoUse,v);
            }
        }
        if (travel > 0)
        {
            // The target is locked at launch. Only a hit can charge the
            // gauge, whereas a miss still consumes ammunition and reloads.
            Later(AfterFrames(travel)-now,Impact);
            Fired();
            if (last) Trigger(u,T.OnLastAmmoUse,v);
        }
        else Impact();
        if (u.Hp == 0) return;
        ExpireAfter(u,DurationType.Shots);
        // This shot brought another weapon up. It has shots of its own.
        if (u.Detailed && u.ChangeId != weapon && u.Swap != null) return;
        if (u.ShotsLeft > 0 && --u.ShotsLeft == 0) RestoreWeapon(u,u.ChangeId);
        if (u.Ammo == 0)
        {
            int reload = Math.Max(50,u.Shot.ReloadTime*10 + Percent(u.Shot.ReloadTime*10,u.Stat(F.StatReloadTime)));
            u.ReloadUntil = now+reload;
            if (u.Detailed)
            {
                // Ducking down and standing up again are part of every reload. A unit stays exposed until it is down.
                // Shotguns that load a third of the magazine at a time duck three times and come up briefly in between.
                int magazine = Magazine(u), rounds = Math.Max(1,(int)Math.Round(magazine * u.Shot.ReloadBullet / 10000d));
                int cycles = Math.Max(1,(magazine + rounds - 1) / rounds);
                u.HideEvery = reload + u.Shot.SpotLastDelay*10 + 1000 / 60;
                u.HideFor = cycles == 1 ? u.HideEvery : reload;
                u.ReloadUntil = now + cycles * u.HideEvery + u.Shot.SpotFirstDelay*10;
                u.HiddenFrom = now + u.Shot.SpotLastDelay*10;
                if (FrameCharge(u) && u.Row.ResourceId == 111 && reload == 670)
                    u.ReloadUntil = AfterFrames(142); // EX-S Jackal: 446f to 648f includes 60f charge.
                u.HiddenUntil = u.ReloadUntil;
            }
            u.Next = u.ReloadUntil + (charged && !u.Detailed ? Interval(u,false) : 0);
            u.Rpm = StartRate(u);
            Log(CupAction.Reload,u,u,reload);
        }
        else
        {
            int maxRate = s.EndRateOfFire + Percent(s.EndRateOfFire,u.Stat(F.StatEndRateOfFire));
            u.Rpm = Math.Clamp(u.Rpm + s.RateOfFireChangePershot + u.Stat(F.StatRateOfFirePerShot),60,Math.Max(u.Rpm,maxRate));
            u.Next = now + Interval(u,false);
        }
    }

    // Sets off every projectile the unit has stuck to somebody. Like a launcher's blast it reaches covers as well.
    void Explode(Fighter u, CharacterShotRecord s)
    {
        var stuck = u.Stuck.ToArray();
        u.Stuck.Clear();
        int range = s.SpotExplosionRange + Percent(s.SpotExplosionRange,u.Stat(F.StatExplosion));
        int radius = range >= 750 ? 2 : range >= 400 ? 1 : 0;
        foreach (var (v,ratio) in stuck)
            foreach (var x in units)
                if (x.Side == v.Side && x.Hp > 0 && Math.Abs(x.Index-v.Index) <= radius)
                    Hit(u,x,ratio*(1+u.Stat(F.ProjectileExplosionDamage)/10000d),CupAction.Skill,bonus:SkillCritical(u),through:true,blast:true);
    }

    void Heal(Fighter u, Fighter v, int amount)
    {
        if (v.Hp == 0 || v.Hp == v.MaxHp || amount <= 0) return;
        int before = HpRatio(v);
        amount = Math.Clamp(amount+Percent(amount,v.Stat(F.HealVariation)+u.Stat(F.GivingHealVariation)),0,v.MaxHp-v.Hp);
        if (amount == 0) return;
        v.Hp += amount;
        Log(CupAction.Heal,u,v,amount);
        Trigger(v,T.OnHealedBy,u);
        Trigger(v,T.OnHpRatioUp,v,before);
        TeamTrigger(v.Side,T.OnTeamHpRatioUp,v,before);
    }

    void LowHealth(Fighter v, int before)
    {
        Trigger(v,T.OnHpRatioUnder,v,before);
        TeamTrigger(v.Side,T.OnTeamHpRatioUnder,v,before);
    }

    void HitCover(Fighter u, Fighter v, double damage)
    {
        int amount = (int)Math.Clamp(Math.Round(damage,MidpointRounding.AwayFromZero),1,100000000);
        u.Tally.Dealt += amount;
        v.Tally.CoverHits++;
        v.Tally.CoverDamage += Math.Min(amount,v.Cover);
        v.Cover = Math.Max(0,v.Cover-amount);
        if (v.Cover == 0) Log(CupAction.CoverBreak,u,v);
        Trigger(v,T.OnCoverHurtRatio,u);
    }

    // lasting: reaches the unit itself even while it is down behind its cover. blast: hits both, always.
    // deep: passes through the unit into its cover.
    // bonus: critical and range bonuses, which add to the full burst bonus instead of multiplying with it.
    void Hit(Fighter u, Fighter v, double ratio, CupAction kind, bool ignore = false, int hits = 1, double bonus = 0, bool through = false, bool lasting = false, bool blast = false, bool deep = false, bool areaBurst = false, bool shieldContact = false)
    {
        if (u.Detailed && v.Hp > 0 && ratio > 0 && !(impacts && kind == CupAction.Counter))
        {
            bool shot = kind is CupAction.Hit or CupAction.Critical;
            // The barrier pass of a blast reuses the same pellet and critical roll.
            if (shot && !(champion && shieldContact))
            {
                u.Tally.Hits++;
                if (kind == CupAction.Critical) u.Tally.Crits++;
            }
            if ((blast || deep || Hidden(v)) && v.Cover > 0 && !lasting)
            {
                double full = teams[u.Side].Step == 4 ? .5 + u.Stat(F.FullBurstDamage)/10000d : 0;
                double scale = 1 + bonus + full;
                if (shot) scale *= 1+u.Stat(F.NormalDamageRatioChange)/10000d;
                HitCover(u,v,Math.Max(1,Attack(u)-v.CoverDefense)*ratio*scale);
                if (!through) return;
            }
        }
        if (v.Hp == 0 || ratio <= 0 || v.Has(F.ImmuneDamage) || !champion && v.Has(F.ImmuneDamageMainHP)) return;
        bool normal = kind is CupAction.Hit or CupAction.Critical;
        int atk = Attack(u);
        // A barrier has no defense of its own and swallows the whole hit that breaks it.
        bool bypass = impacts && (kind == CupAction.Counter || areaBurst);
        bool barrier = u.Detailed && v.Shield > 0 && !bypass;
        if (barrier && blast)
        {
            Hit(u,v,ratio,kind,ignore,hits,bonus,lasting:true,shieldContact:true);
            // A break passive may change the target before the body contact.
            if (champion && (v.Hp == 0 || v.Has(F.ImmuneDamage))) return;
            barrier = false;
        }
        bool absorbs = v.Shield > 0 && (!u.Detailed || barrier);
        double damage = Math.Max(1, atk - (ignore || barrier ? 0 : Defense(v))) * ratio;
        // Finished seasons are replayed from their seeds, so the older expression stays bit for bit.
        bool burst = teams[u.Side].Step == 4;
        if (u.Detailed) damage *= 1 + bonus + (burst ? .5 + u.Stat(F.FullBurstDamage)/10000d : 0);
        else if (burst) damage *= 1.5 + u.Stat(F.FullBurstDamage)/10000d;
        if (normal && (u.Has(F.StatPenetration) || u.Shot.Penetration > 0))
            damage *= 1+u.Stat(F.PenetrationDamage)/10000d;
        if (normal && u.Detailed && u.Shot.WeaponType == W.RL && u.Shot.FireType != FireType.StickyProjectileDirect) damage *= 1+u.Stat(F.ProjectileExplosionDamage)/10000d;
        if (ignore) damage *= 1+u.Stat(F.DefIgnoreDamageRatio)/10000d;
        if (normal) damage *= 1+u.Stat(F.NormalDamageRatioChange)/10000d;
        int element = u.Row.ElementId.FirstOrDefault()/100000;
        int enemy = v.Row.ElementId.FirstOrDefault()/100000;
        // Fire > Wind > Iron > Electric > Water > Fire (table ids 1,3,5,4,2).
        // Neither a decoy nor a barrier inherits its owner's elemental weakness.
        bool decoy = v.Decoy > 0 && normal && (!impacts || !barrier);
        double neutral = damage;
        if ((!impacts || !barrier) && (element,enemy) is (1,3) or (3,5) or (5,4) or (4,2) or (2,1))
            damage *= 1.1 + u.Stat(F.IncElementDmg)/10000d;
        int reduction = v.Stat(F.DamageReduction) + (element == 3 ? v.Stat(F.WindReduction) : 0);
        damage *= Math.Max(0, 1 + (u.Stat(F.AddDamage)-reduction) / 10000d);
        if (impacts && decoy)
        {
            int loss = (int)Math.Clamp(Math.Round(neutral * Math.Max(0,1+u.Stat(F.AddDamage)/10000d),
                MidpointRounding.AwayFromZero),0,100000000);
            v.Decoy = Math.Max(0,v.Decoy-loss);
            u.Tally.Dealt += loss;
            if (!blast) return; // explosions reach both the decoy and the unit
        }
        // Main-HP protection still lets covers, decoys and shields take their own
        // contacts. Stop before damage sharing so a protected body cannot hurt allies.
        if (champion && !barrier && v.Has(F.ImmuneDamageMainHP)) return;
        int amount = (int)Math.Clamp(u.Detailed ? Math.Round(damage,MidpointRounding.AwayFromZero) : damage,0,100000000);
        u.Tally.Dealt += amount;
        if (!impacts && v.Decoy > 0 && normal)
        {
            v.Decoy = Math.Max(0,v.Decoy-amount);
            return;
        }
        if (absorbs)
        {
            int absorb = Math.Min(v.Shield, Math.Max(0,amount+Percent(amount,u.Stat(F.BarrierDamage))));
            amount -= absorb;
            var pool = v.BarrierId;
            List<Fighter>? broken = null;
            foreach (var ally in units)
            {
                if (ally.BarrierId != pool || ally.Shield == 0) continue;
                ally.Shield -= absorb;
                Log(CupAction.Absorb,u,ally,absorb);
                if (ally.Shield != 0) continue;
                if (champion) (broken ??= []).Add(ally);
                else Trigger(ally,T.OnBrokenBarrier,u);
            }
            // All copies of the same pool must be empty before any passive
            // can inspect teammates or install a replacement barrier.
            if (broken != null)
                foreach (var ally in broken) Trigger(ally,T.OnBrokenBarrier,u);
        }
        if (amount <= 0 || barrier) return;
        if (v.Has(F.DamageShare))
        {
            var link = v.Buffs.Values.First(b=>b.Row.FunctionType == F.DamageShare);
            int group = Group(link.Row);
            var others = units.Where(x => x != v && x.Side == v.Side && x.Hp > 0 && x.Stacks(group)>0).ToArray();
            if (others.Length > 0)
            {
                int share = Percent(amount,Math.Clamp(link.Amount,0,10000))/others.Length;
                amount -= share*others.Length;
                foreach (var other in others) Lose(u,other,share,kind,hits);
            }
        }
        Lose(u,v,amount,kind,hits);
    }

    void Lose(Fighter u, Fighter v, int amount, CupAction kind, int hits)
    {
        // Linked damage and mark detonations enter directly here.
        if (v.Hp == 0 || v.Has(F.ImmuneDamage) || champion && v.Has(F.ImmuneDamageMainHP)) return;
        int before = HpRatio(v);
        amount = Math.Min(amount, v.Hp - (v.Has(F.Immortal) ? 1 : 0));
        // Hits on an immortal unit with nothing left to lose still count as hits.
        if (amount <= 0 && !(u.Detailed && v.Has(F.Immortal))) return;
        v.Hp -= amount;
        v.Tally.BodyHits++;
        v.Tally.BodyDamage += amount;
        int damageEvent = events.Count;
        Log(kind,u,v,amount);
        if (v.Marker != null && v.MarkedUntil > now) v.MarkDamage = Math.Min(v.MarkLimit,v.MarkDamage + amount);
        if (u.Has(F.DrainHpBuff)) Heal(u,u,Percent(amount,u.Stat(F.DrainHpBuff)));
        // "On death: immortal" keeps the unit fighting on its last health point. It falls, and allies that answer
        // a death act, only after that: in four client fights it had lost its health and all healing to the point.
        bool asked = u.Detailed && v.Hp == 0;
        if (asked)
        {
            Trigger(v,T.OnDead,u);
            if (v.Has(F.Immortal))
            {
                v.Hp = 1;
                // OnDead can log several buffs. Correct the original lethal hit so
                // playback retains the same last point as the simulator.
                events[damageEvent] = events[damageEvent] with { Amount = amount - 1 };
                if (champion) v.Tally.BodyDamage--;
            }
        }
        if (v.Hp == 0)
        {
            teams[v.Side].Alive--;
            Log(CupAction.Down,u,v);
            Detonate(v);
            if (!asked) Trigger(v,T.OnDead,u);
            // Only the own squad's losses count: revivals still came after enemies had fallen first.
            if (!u.Detailed || v.Side == 0) TeamTrigger(0,T.OnNikkeDead,v);
            if (!u.Detailed || v.Side == 1) TeamTrigger(1,T.OnNikkeDead,v);
            // Rosanna's death passive includes opponents. Revive counters
            // on other characters still only receive allied deaths.
            if (impacts)
                foreach (var ally in units)
                    if (ally.Side != v.Side && ally.Row.ResourceId == 280)
                        Trigger(ally,T.OnNikkeDead,v);
            TeamTrigger(u.Side,T.OnEnemyDead,v);
            Trigger(u,T.OnKillRatio,v);
            return;
        }
        LowHealth(v,before);
        ExpireAfter(v,DurationType.Hits);
        if (kind is CupAction.Hit or CupAction.Critical or CupAction.Skill)
        {
            Trigger(v,T.OnHurtCount,u,count:hits);
            for (int i=0;i<hits;i++) Trigger(v,T.OnHurtRatio,u);
        }
    }
}
