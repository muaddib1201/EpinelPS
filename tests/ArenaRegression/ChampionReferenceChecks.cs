using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;

internal static class ChampionReferenceChecks
{
    // https://rapilove.com/simulation v2.266, one guest Rookie preset at level 400.
    // Its CP (401543/407070), seed and mode differ. Pin the observed opening
    // without forcing the outcome, damage or time to elimination.
    public static void Run(GameData db)
    {
        ChampionLineup Team(params int[] ids) => new(0, null, ids.Select((rid, i) =>
        {
            int grade = rid is 352 or 281 ? 2 : 0;
            var row = db.CharacterTable.Values.First(c => c.ResourceId == rid && c.IsVisible &&
                c.UltiSkillId > 0 && c.GradeCoreId == grade + 1);
            int role = row.Class switch { CharacterClassType.Attacker => 1, CharacterClassType.Defender => 2, _ => 3 };
            var training = new CupTraining(grade, 10, 10, 10);
            var build = new CupBuild
            {
                Gear = Enumerable.Range(1, 4).Select(part => new CupGear(3001001 + part * 100000 + role * 10000,
                    0, (int)row.Corporation, null)).ToList(),
                Favorite = grade == 0 ? 0 : db.FavoriteItemTable.Values.First(f => f.NameCode == row.NameCode).Id,
                // FAV 3 is grade three, stored as level 2.
                FavoriteLevel = grade == 0 ? 0 : 2
            };
            int power = CombatBuild.Stats(row, 400, training, build).Power;
            return new ChampionSlot(1, i+1, i+1, row.Id, 0, power, (int)row.UseBurstSkill)
                { Training = training, Build = build };
        }).ToList());

        var mirror = Team(232, 352, 17, 471, 111);
        var lower = mirror with { Slots = mirror.Slots.Select(s => s with { Power = s.Power * 4 / 5 }).ToList() };
        var old = ChampionBattle.Run([6],1,400,lower,mirror,null,ChampionBattle.ImpactRules);
        var current = ChampionBattle.Run([6],1,400,lower,mirror);
        if (old.Units[0].Hp >= old.Units[5].Hp || current.Units[0].Hp != current.Units[5].Hp ||
            current.Units[0].Attack != current.Units[5].Attack || current.Units[0].Defense != current.Units[5].Defense)
            throw new Exception("Champion CP gap should affect only the legacy rules");
        var boundary = current with { Duration = 90_000 };
        if (CupReplay.Unpack(boundary.Pack()).Duration != 90_000) throw new Exception("90s replay truncated");
        try
        {
            CupReplay.Unpack((boundary with { Duration = 90_001 }).Pack());
            throw new Exception("Invalid replay duration accepted");
        }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS: champion V6 no CP handicap, legacy penalty retained and 90s replay boundary");
        var attack = Team(232, 352, 17, 471, 111); // Noah, Helm, Anis: Star, Snow White: Heavy Arms, Jackal
        var defense = Team(281, 111, 18, 270, 94); // Moran, Jackal, Neon: Vision Eye, Blanc, Vesti: Tactical Upgrade
        Console.WriteLine($"CUP RapiLove Rookie sample, 60 fps, local CP {attack.Slots.Sum(s => s.Power)}/{defense.Slots.Sum(s => s.Power)}");
        foreach (int rules in new[] { ChampionBattle.ImpactRules, ChampionBattle.ChampionRules })
        {
            CupReplay Play(int id) => ChampionBattle.Run(BitConverter.GetBytes(id), 1, 400, attack, defense, null, rules);
            var runs = Enumerable.Range(0, 30).Select(Play).ToArray();
            if (!runs[0].Pack().SequenceEqual(Play(0).Pack()) || runs.Select(r => r.Seed).Distinct().Count() != runs.Length)
                throw new Exception($"CUP v{rules} reference seed or determinism failure");

            if (runs.Any(r => r.Events.Count == 0 || r.Events[^1].Ms > r.Duration ||
                !r.Events.SequenceEqual(CupReplay.Unpack(r.Pack()).Events)))
                throw new Exception($"CUP v{rules} incomplete reference replay");

            void Report(string label, Func<CupReplay, int?> read, int? reference = null)
            {
                var times = runs.Select(read).OfType<int>().Order().ToArray();
                if (times.Length == 0) { Console.WriteLine($"CUP v{rules} {label} absent"); return; }
                double ms = (times[(times.Length-1)/2] + times[times.Length/2]) / 2d;
                double frame = Math.Round(ms * 0.06);
                string delta = reference.HasValue ? $" vs {reference}F ({frame - reference.Value:+0;-0;0}F)" : "";
                Console.WriteLine($"CUP v{rules} {label} n={times.Length} median={ms}ms {frame}F{delta}");
            }

            void Side(int side, string label, int? hit, int gauge, params (int Slot, int Stage, int Frame)[] chain)
            {
                IEnumerable<CupEvent> Events(CupReplay r) => r.Events.Where(e => e.Source / 5 == side);
                int? Full(CupReplay r) => Events(r).Where(e => e.Kind == CupAction.Gauge && e.Amount == 10000)
                    .Select(e => (int?)e.Ms).FirstOrDefault();
                foreach (var run in runs)
                {
                    var casts = Events(run).TakeWhile(e => e.Kind != CupAction.FullBurst)
                        .Where(e => e.Kind == CupAction.Burst).ToArray();
                    if (rules == ChampionBattle.ChampionRules &&
                        (Full(run) is not int filled || Math.Round(filled * .06) != gauge ||
                         chain.Where((x,i) => i < casts.Length
                             ? casts[i].Source % 5 + 1 != x.Slot || casts[i].Amount != x.Stage ||
                               Math.Round(casts[i].Ms * .06) != x.Frame
                             : !run.Events.Any(e => e.Kind == CupAction.Down &&
                                 e.Target == side * 5 + x.Slot - 1 && e.Ms < ChampionBattle.FrameMs(x.Frame))).Any()))
                        throw new Exception($"V6 {label} reference timing drift, seed {run.Seed}");
                    if (Full(run) is not int ready || casts.Length == 0 || casts[0].Ms <= ready || casts[0].Amount != 1 ||
                        casts.Zip(casts.Skip(1)).Any(pair => pair.Second.Ms <= pair.First.Ms))
                        throw new Exception($"CUP v{rules} {label} invalid burst order, seed {run.Seed}");
                }
                Report(label + " hit", r => Events(r).Where(e => e.Kind is CupAction.Hit or CupAction.Critical)
                    .Select(e => (int?)e.Ms).FirstOrDefault(), hit);
                Report(label + " gauge", Full, gauge);
                foreach (var (slot, stage, frame) in chain)
                    Report($"{label} P{slot} B{stage}", r => Events(r).TakeWhile(e => e.Kind != CupAction.FullBurst)
                        .Where(e => e.Kind == CupAction.Burst && e.Source % 5 == slot-1 && e.Amount == stage)
                        .Select(e => (int?)e.Ms).FirstOrDefault(), frame);
                Report(label + " full burst", r => Events(r).Where(e => e.Kind == CupAction.FullBurst)
                    .Select(e => (int?)e.Ms).FirstOrDefault());
                IEnumerable<CupEvent> Downs(CupReplay r) => r.Events.Where(e => e.Kind == CupAction.Down && e.Target / 5 == side);
                Report(label + " first down", r => Downs(r).Select(e => (int?)e.Ms).FirstOrDefault());
                var counts = runs.GroupBy(r => Downs(r).Count(e => e.Ms <= 6300)).OrderBy(g => g.Key);
                Console.WriteLine($"CUP v{rules} {label} downs by 378F (downs:games) " +
                    string.Join(", ", counts.Select(g => $"{g.Key}:{g.Count()}")));
            }

            Side(0, "attack", null, 136, (3,1,160), (5,1,192), (1,2,224), (2,3,256));
            Side(1, "defense", 0, 228, (1,1,252), (4,2,284), (3,3,316));
            Report("end", r => r.Duration, 378);
            Console.WriteLine($"PASS: CUP v{rules} 30 reference fights, attack wins {runs.Count(r => r.RedWon)}/30, " +
                $"duration {runs.Min(r => r.Duration)}-{runs.Max(r => r.Duration)}ms (RapiLove sample attack won at 6300ms)");
        }
    }
}
