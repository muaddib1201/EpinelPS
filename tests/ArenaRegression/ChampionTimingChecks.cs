using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;

internal static class ChampionTimingChecks
{
    public static void Run(GameData db)
    {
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
    }
}
