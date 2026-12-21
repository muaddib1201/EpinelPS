using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;

internal static class ChampionMechanicChecks
{
    public static void Run(GameData db)
    {
        var playable = db.CharacterTable.Values.Where(x => x.IsVisible && x.UltiSkillId > 0)
            .DistinctBy(x => x.ResourceId).ToDictionary(x=>x.ResourceId);
        ChampionLineup Line(int[] ids, int level = 10, int power = 50000) =>
            new(0,null,ids.Select((id,i) =>
            {
                var c = playable[id];
                return new ChampionSlot(1,i+1,i+1,c.Id,0,power,(int)c.UseBurstSkill)
                    { Training = new(0,level,level,level) };
            }).ToList());

        int[] basic = [80,111,12,101,271];
        CupReplay Fight(int[] red, int[]? blue = null, int level = 10, int power = 50000, byte seed = 1) =>
            ChampionBattle.Run([seed,9,4,7],1,400,Line(red,level,power),Line(blue ?? basic),null,ChampionBattle.ImpactRules);

        int failed = 0;
        void Check(bool ok, string description)
        {
            if (!ok) { failed++; Console.WriteLine("FAIL: CUP v2 " + description); return; }
            Console.WriteLine("PASS: CUP v2 " + description);
        }

        Check(db.StateEffects.Count>0 && db.StageStatIncreases.Count>0, "state and stage tables loaded");
        var jackal = Fight([111,222,80,220,12]);
        var linked = jackal.Events.Where(e=>e.Kind == CupAction.Link && e.Source==0 && e.Ms==0).Select(e=>e.Target).ToArray();
        Check(linked.Length==3 && linked.Contains(0) && linked.Contains(1) && linked.Contains(3), "Jackal links self and two highest ATK at start");
        Check(jackal.Events.Any(e=>e.Kind==CupAction.Counter && e.Source==1 && e.Target>=5), "Scarlet counters shared hits");
        Check(jackal.Events.Any(e=>e.Kind==CupAction.Reduction && e.Source==0 && e.Target>=5), "Jackal reacts to incoming hits");
        Check(jackal.Events.Any(e=>e.Kind==CupAction.HpCost && e.Source==1), "Scarlet pays HP on stacked attacks");

        var red = Fight([470,80,12,111,101]);
        Check(red.Events.Where(e=>e.Kind==CupAction.Burst && e.Source<5).Take(3).Select(e=>(e.Source,e.Amount))
            .SequenceEqual([(0,1),(0,2),(0,3)]) && red.Events.Any(e=>e.Kind==CupAction.WeaponChange && e.Source==0),
            "Red Hood I, II, III with first-use cooldown resets and weapon swap");

        var noah = Fight([232,111,80,12,222],[80,111,12,271,101]);
        var immunity = noah.Events.Where(e=>e.Kind==CupAction.Immune && e.Source==0).ToArray();
        Check(immunity.Length==5 && immunity.All(e=>e.Amount==3000) &&
            !noah.Events.Any(e=>e.Ms>immunity[0].Ms && e.Ms<immunity[0].Ms+3000 &&
            e.Target<5 && e.Kind is CupAction.Skill or CupAction.Critical or CupAction.Hit),
            "Noah absorbs a three-second enemy damage window");
        // A short win with Jackal never reaches the HP threshold. Test it alongside
        // a sustained duel where front-line defenders cross 50% on separate hits.
        var safe = Fight([80,381,12,111,101],[80,12,101,271,300]);
        Check(!safe.Events.Any(e=>e.Kind==CupAction.Immune && e.Source==1),
            "Biscuit does not cast protection at high health");
        var biscuit = Fight([80,381,300,12,101],[300,101,271,222,191]);
        var protection = biscuit.Events.Where(e=>e.Kind==CupAction.Immune && e.Source==1).ToArray();
        Check(protection.Length == 2 && protection.All(e=>e.Amount==5000 &&
            db.CharacterTable[biscuit.Units[e.Target].Tid].Class==CharacterClassType.Defender), "Biscuit protects low-HP defenders at most twice");
        var rapi = Fight([16,80,12,101,271]);
        Check(rapi.Events.Any(e=>e.Kind==CupAction.Burst && e.Source==0 && e.Amount==1), "Rapi switches to stage I when absent");
        var tia = Fight([451,111,80,12,101]);
        Check(tia.Events.Where(e=>e.Source<5 && e.Kind==CupAction.Burst).Take(4).Select(e=>e.Amount).SequenceEqual([1,1,2,3]),
            "Tia returns to stage I before progressing");
        var threshold = Fight(basic,power:42300);
        Check(threshold.Units[0].Hp==threshold.Units[5].Hp && Fight(basic,power:42000).Units[0].Hp < threshold.Units[0].Hp,
            "arena power penalty follows static ratio bands");
        Check(red.Pack().SequenceEqual(Fight([470,80,12,111,101]).Pack()) &&
            CupReplay.Unpack(red.Pack()).Events.SequenceEqual(red.Events), "deterministic recording and roundtrip");
        var legacy = red with { Version=1, Events=[new(1,CupAction.Hit,1,6,7)] };
        Check(CupReplay.Unpack(legacy.Pack()).Version==1, "version 1 replay remains readable");

        var original = playable[470];
        var stats = db.characterStatTable.Values.First(s=>s.Group==original.StatEnhanceId && s.Level==400);
        int Cp(int skill) => (int)Math.Round((original.CriticalRatio/10000d*(original.CriticalDamage/10000d-1)+1)
            * stats.LevelAttack * 18 * (1.3+.04*skill)/100 +
            (stats.LevelDefence*100d+stats.LevelHp)*.7*(1.3+.04*skill)/100);
        Check(ChampionBattle.RecoverTraining(original,stats,Cp(1)) == new CupTraining(0,1,1,1) &&
            ChampionBattle.RecoverTraining(original,stats,Cp(10)) == new CupTraining(0,10,10,10) &&
            ChampionBattle.RecoverTraining(original,stats,Cp(5)) == null,
            "legacy CP recovers only unambiguous skill levels");

        var snow = Fight([471,80,111,12,101]);
        Check(snow.Events.Any(e=>e.Kind==CupAction.Skill && e.Source==0 && e.Ms>=1200) &&
              !snow.Events.Any(e=>e.Kind==CupAction.Skill && e.Source==0 && e.Ms==0),
              "Heavy Arms locks during charge and fires on release");
        var observed = new HashSet<CupAction>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var id in playable.Keys)
        {
            int[] squad = new[] { id,111,80,222,12,101 }.Distinct().Take(5).ToArray();
            var result = Fight(squad);
            if (result.Events.Count == 0 || result.Events.Count>500000 || result.Duration>60000)
                throw new Exception("Invalid recording for " + id);
            foreach (var e in result.Events) observed.Add(e.Kind);
        }
        Check(observed.Contains(CupAction.ActiveSkill) && observed.Contains(CupAction.Shield) &&
            observed.Contains(CupAction.WeaponReturn) && observed.Contains(CupAction.Stun),
            $"smoke tested {playable.Count} character variants in {watch.ElapsedMilliseconds} ms, {observed.Count} event types");
        if (failed > 0) throw new Exception($"Champion mechanics failed: {failed}");
    }
}
