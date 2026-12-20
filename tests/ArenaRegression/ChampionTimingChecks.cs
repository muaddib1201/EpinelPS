using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;

internal static class ChampionTimingChecks
{
    public static void Run(GameData db)
    {
        if (Environment.GetEnvironmentVariable("NIKKE_ARENA_TRACE") == "1")
            DescribeArenaData(db);
        void Check(bool ok, string what)
        {
            if (!ok) throw new Exception("CUP timing: " + what);
            Console.WriteLine("PASS: CUP timing " + what);
        }
        // Observations in https://nikke-synergy.com/arena-guide sections 2.3 and 4.3-4.4.
        Check(ChampionBattle.SavedChargeFrames([492,492,345,433]) == 10 &&
            ChampionBattle.SavedChargeFrames([433,433,433,463]) == 12,
            "identical total 17.62% yields different frames after grouping");
        Check(ChampionBattle.SavedChargeFrames([]) == 0 && ChampionBattle.SavedChargeFrames([198]) == 2 &&
            ChampionBattle.SavedChargeFrames([492,492,492,433]) == 12 &&
            ChampionBattle.SavedChargeFrames([9000,2000]) == 60, "charge steps and cap");

        ChampionLineup Line(int id, int first, int rest, CupBuild? build = null) => new(0,null,
            Enumerable.Range(1,5).Select(i => new ChampionSlot(1,i,i,id,0,50000,i == 1 ? first : rest)
                { Training = new(0,1,1,1), Build = build ?? new() }).ToList());
        CupReplay Fight(ChampionLineup red, ChampionLineup blue, int rules) =>
            ChampionBattle.Run([4,2,1],1,400,red,blue,null,rules);
        int jackal = db.CharacterTable.Values.First(x => x.IsVisible && x.ResourceId == 111 && x.UltiSkillId > 0).Id;
        var stalled = Line(jackal,1,1);
        var idle = Line(jackal,3,3);
        var fight = Fight(stalled,idle,ChampionBattle.TimingRules);
        var start = fight.Events.First(e => e.Source < 5 && e.Kind == CupAction.Burst);
        Console.WriteLine($"CUP missing link fight {fight.Duration} ms, first stage at {start.Ms} ms");
        bool Reset(CupReplay r) => r.Events.Any(e => e.Source < 5 && e.Kind == CupAction.Gauge && e.Amount == 0);
        Check(fight.Events.Any(e => e.Source == start.Source && e.Kind == CupAction.Gauge &&
            e.Amount == 0 && e.Ms == start.Ms+10000), "missing stage II clears the gauge ten seconds from stage I");
        Check(fight.Events.Any(e => e.Source < 5 && e.Kind == CupAction.Burst && e.Ms > start.Ms+10000),
            "stalled team charges again and casts a new first stage");
        Check(!Reset(Fight(stalled,idle,ChampionBattle.BuildRules)), "v3 season retains the original chain");
        Check(fight.Pack().SequenceEqual(Fight(stalled,idle,ChampionBattle.TimingRules).Pack()) &&
            CupReplay.Unpack(fight.Pack()).Events.SequenceEqual(fight.Events), "v4 deterministic replay and round trip");

        var sniper = Line(321004,3,3);
        var shots = Fight(sniper,sniper,ChampionBattle.TimingRules);
        int Target(int source) => shots.Events.First(e => e.Source == source &&
            e.Kind is CupAction.Hit or CupAction.Critical).Target;
        Check(Target(0) == 9 && Target(5) == 4, "both sniper teams aim at slot five");

        int Option(int speed) => db.StateEffects.Keys.First(id => id is >= 7000000 and < 7100000 &&
            CombatBuild.Functions(id).Any(f => f.FunctionType == FunctionType.StatChargeTime && f.FunctionValue == -speed));
        int FirstShot(params int[] speeds)
        {
            var gear = speeds.Select((speed,i) => new CupGear(3111001 + i*100000, 5, 0, [Option(speed)])).ToList();
            var equipped = Line(jackal,1,1,new CupBuild { Gear = gear });
            return Fight(equipped,idle,ChampionBattle.TimingRules).Events
                .First(e => e.Source == 0 && e.Kind is CupAction.Hit or CupAction.Critical).Ms;
        }
        int baseline = FirstShot();
        Check(baseline - FirstShot(492,492,345,433) == 166 && baseline - FirstShot(433,433,433,463) == 200,
            "gear options shorten the first rocket by 166 and 200 ms");
        // Use a natural stage II caster. Jackal's own ultimate routes to II even
        // when put in an artificial stage II slot.
        int noah = db.CharacterTable.Values.First(x => x.IsVisible && x.ResourceId == 232 && x.UltiSkillId > 0).Id;
        var twoStages = Line(jackal,1,1);
        twoStages.Slots[1] = twoStages.Slots[1] with { Tid = noah, Burst = 2 };
        var missingThird = Fight(twoStages,idle,ChampionBattle.TimingRules);
        var second = missingThird.Events.First(e => e.Source < 5 && e.Kind == CupAction.Burst && e.Amount == 2);
        Check(missingThird.Events.First(e => e.Source < 5 && e.Kind == CupAction.Gauge && e.Amount == 0).Ms ==
            second.Ms + 10000, "stage II replaces the first timeout when stage III is unavailable");

        // Default EX-S rocket observations, expressed on the 60f timeline.
        var tally = new ChampionBattle.CupTally[10];
        var latest = ChampionBattle.Run([4,2,1],1,400,stalled,idle,tally,ChampionBattle.ImpactRules);
        int[] Impacts(int source) => latest.Events.Where(e => e.Source == source &&
            e.Kind is CupAction.Hit or CupAction.Critical).Select(e=>e.Ms).Distinct().Take(7).ToArray();
        Console.WriteLine($"Rocket contacts at {string.Join(',',Impacts(0))} and {string.Join(',',Impacts(4))}");
        Check(Impacts(0).SequenceEqual(new[]{76,150,224,298,372,446,648}.Select(ChampionBattle.FrameMs)) &&
            Impacts(4).SequenceEqual(new[]{74,148,222,296,370,444,646}.Select(ChampionBattle.FrameMs)), "launcher slot delay, same firing period");
        Check(tally.Sum(t=>t.JackalProcs)>0 && tally.Sum(t=>t.RocketContacts)>0, "ten-hit passive and rocket contacts");
        Check(latest.Pack().SequenceEqual(Fight(stalled,idle,ChampionBattle.ImpactRules).Pack()) &&
            CupReplay.Unpack(latest.Pack()).Events.SequenceEqual(latest.Events),"v5 replay packing and determinism");
        var chain = Fight(twoStages,idle,ChampionBattle.ImpactRules);
        var steps = chain.Events.Where(e=>e.Kind==CupAction.Burst && e.Source<5).Take(2).ToArray();
        var filled = chain.Events.First(e=>e.Kind==CupAction.Gauge && e.Source<5 && e.Amount==10000);
        Check(Math.Abs(steps[0].Ms-filled.Ms-433)<=1,"first burst follows gauge fill after 26 frames");
        Check(steps.Length==2 && Math.Abs(steps[1].Ms - steps[0].Ms - 533)<=1,
            "stage II follows I after 32 frames");
        Check(chain.Events.Any(e=>e.Kind==CupAction.Immune && e.Source==1 && e.Ms==steps[1].Ms+100),
            "Noah invulnerability begins six frames after activation");
        Check(chain.Events.Any(e => e.Kind == CupAction.Gauge && e.Source == 1 && e.Amount == 0 &&
            e.Ms == steps[1].Ms+10000), "delayed effect does not shift the chain deadline");
        int Unit(int rid) => db.CharacterTable.Values.First(x=>x.IsVisible && x.ResourceId==rid && x.UltiSkillId>0).Id;
        var stars = Line(jackal,3,3);
        stars.Slots[2] = stars.Slots[2] with { Tid=Unit(17), Training=new(0,10,10,10) };
        var starReport = new ChampionBattle.CupTally[10];
        ChampionBattle.Run([4,2,1],1,400,stars,idle,starReport,ChampionBattle.ImpactRules);
        Check(starReport[0].StarGauge > 0 && starReport[0].StarGauge % 840 == 0,
            "Star Anis adds 0.084 percent per contact to a different weapon");
        var shielded = Line(Unit(80),2,2);
        var shieldFight = Fight(stalled,shielded,ChampionBattle.ImpactRules);
        Check(shieldFight.Events.Where(e=>e.Kind==CupAction.Shield && e.Source==5).Select(e=>e.Target).Distinct().Count()==5 &&
            shieldFight.Events.Where(e=>e.Kind==CupAction.Absorb).GroupBy(e=>(e.Source,e.Ms,e.Amount))
                .Any(g=>g.Select(e=>e.Target).Distinct().Count()==5),"Centi barrier shares the same loss across five slots");
        var rose = Line(jackal,3,3);
        rose.Slots[4] = rose.Slots[4] with { Tid=Unit(280), Training=new(0,10,10,10) };
        // Keep the target fragile and its opponents alive until Rosanna can react.
        var opponent = Line(Unit(101),3,3);
        for (int i=0; i<5; i++) opponent.Slots[i] = opponent.Slots[i] with { Power = 15000 };
        var roseFight = Fight(rose,opponent,ChampionBattle.ImpactRules);
        Console.WriteLine("Death sequence: " + string.Join(" ",roseFight.Events
            .Where(e=>e.Kind==CupAction.Down || e.Source==4 && e.Kind is CupAction.Gauge or CupAction.AttackUp)
            .Take(12).Select(e=>$"{e.Ms}:{e.Kind}:{e.Target}")));
        Check(roseFight.Events.Any(e=>e.Kind==CupAction.Down && e.Target>=5 &&
            roseFight.Events.Any(x=>x.Ms==e.Ms && x.Source==4 && x.Kind==CupAction.AttackUp)),
            "Rosanna observes an opposing death");
        Check(roseFight.Events.Any(e=>e.Kind==CupAction.Down && e.Target>=5 &&
            roseFight.Events.Any(x=>x.Ms==e.Ms && x.Source==4 && x.Kind==CupAction.Gauge && x.Amount>=3654)),
            "Rosanna gains gauge on an enemy death");
        Check(Enumerable.Range(0,12).Any(seed =>
        {
            var report = new ChampionBattle.CupTally[10];
            ChampionBattle.Run(BitConverter.GetBytes(seed),1,400,stalled,opponent,report,ChampionBattle.ImpactRules);
            return report.Any(t=>t.MissedRockets>0);
        }), "a rocket in flight misses if its target falls");
    }

    // Inspect the frozen game tables behind the timing fixtures, without an account or network access.
    static void DescribeArenaData(GameData db)
    {
        foreach (var c in db.CharacterTable.Values.Where(x => x.IsVisible && x.UltiSkillId > 0).DistinctBy(x => x.ResourceId))
        {
            var s = db.CharacterShots[c.ShotId];
            Console.WriteLine($"WEAPON {c.ResourceId} {c.Id} {LocaleNameResolver.Resolve(c.NameLocalkey, "zh")} {s.WeaponType} {s.FireType} {s.SpotFirstDelay}/{s.SpotLastDelay} {s.SpotProjectileSpeed} {s.ChargeTime} {s.RateOfFire} {s.BurstEnergyPershot} {s.SpotExplosionRange} {s.MaxAmmo}/{s.ReloadTime}");
            foreach (int id in new[] { c.Skill1Id+9, c.Skill2Id+9 })
                if (db.StateEffects.TryGetValue(id, out var state))
                    foreach (var key in state.Functions.Select(x=>x.Function).Concat(state.HurtFunctionIdList).Concat(state.UseFunctionIdList).Distinct())
                        if (db.FunctionRecords.TryGetValue(key, out var f))
                            Console.WriteLine($"TRAIT {c.ResourceId} {key} {f.TimingTriggerType} {f.TimingTriggerValue} {f.FunctionType} {f.FunctionValue} {f.FunctionTarget}");
        }
        foreach (var skill in db.CharacterSkills.Values.Where(x => x.SkillType==CharacterSkillType.InstallBarrier).DistinctBy(x=>x.Id/100))
            Console.WriteLine($"BARRIER {skill.Id} {string.Join(',',skill.SkillValueData.Take(5).Select(x=>x.SkillValue))} {skill.DurationValue}");
    }
}
