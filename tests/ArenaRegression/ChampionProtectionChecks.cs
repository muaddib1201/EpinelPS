using System.Reflection;
using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using F = EpinelPS.Data.FunctionType;

internal static class ChampionProtectionChecks
{
    public static void Run(GameData db)
    {
        static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("CUP protection: " + message);
            Console.WriteLine("PASS: CUP protection " + message);
        }

        // Isolate individual contacts before any squad passives, cooldowns or
        // attack rolls. Do not add a public single-hit entry point to the server.
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        static System.Reflection.FieldInfo Field(object obj, string name) => obj.GetType().GetField(name, flags)!;
        static void Set(object obj, string name, object value) => Field(obj,name).SetValue(obj,value);
        static T Read<T>(object obj, string name) => (T)Field(obj,name).GetValue(obj)!;
        var battle = new ChampionBattle();
        Set(battle,"champion",true);
        Set(battle,"impacts",true);
        var units = Read<object[]>(battle,"units");
        var events = Read<List<CupEvent>>(battle,"events");
        var row = db.CharacterTable.Values.First(c => c.IsVisible && c.ResourceId == 111 && c.UltiSkillId > 0);
        var panel = new CupUnit(row.Id,0,50000,1,100000,10000,0,1,1,1);
        for (int i=0; i<units.Length; i++)
        {
            units[i] = Activator.CreateInstance(units.GetType().GetElementType()!,flags,null,
                [i,panel,row,db.CharacterShots[row.ShotId]],null)!;
            Set(units[i],"Detailed",true);
        }
        var hit = typeof(ChampionBattle).GetMethod("Hit",flags)!;
        void Fire(bool blast = false) => hit.Invoke(battle,hit.GetParameters().Select(p => p.Name switch
        {
            "u" => units[0], "v" => units[5], "kind" => CupAction.Hit, "ratio" => 1d,
            "blast" or "through" => blast, _ => p.DefaultValue
        }).ToArray());
        int Hp(int i) => Read<int>(units[i],"Hp");
        int[] Stats(int i) => Read<int[]>(units[i],"Stats");
        for (int i=5; i<10; i++)
        {
            Set(units[i],"BarrierId",1);
            Set(units[i],"Shield",500);
        }
        Stats(5)[(int)F.ImmuneDamageMainHP] = 1;
        Fire(true);
        Check(Hp(5)==100000 && Read<int>(units[5],"Cover")==40000 &&
            events.Count(e=>e.Kind==CupAction.Absorb && e.Amount==500)==5 &&
            Read<ChampionBattle.CupTally>(units[0],"Tally").Hits==1,
            "one blast hits cover and shared shield once without damaging protected HP");
        Stats(5)[(int)F.ImmuneDamageMainHP] = 0;
        Set(units[5],"Shield",1);
        Set(units[5],"BarrierId",2);
        Fire();
        Check(Hp(5)==100000 && Read<int>(units[5],"Shield")==0, "ordinary shield break has no overflow");

        // Deliberately use an exact 50% transfer to isolate rounding and immunity.
        var link = new FunctionRecord { Id=1, GroupId=1, FunctionType=F.DamageShare };
        var buff = typeof(ChampionBattle).GetMethod("Buff",flags)!;
        for (int i=5; i<=7; i++) buff.Invoke(battle,[units[5],units[i],link,5000,null]);
        Stats(6)[(int)F.ImmuneDamageMainHP] = 1;
        Fire();
        Check(Hp(5)==95000 && Hp(6)==100000 && Hp(7)==97500,
            "main HP immunity stops transferred damage without redirecting it");
        Set(battle,"champion",false);
        Fire();
        Check(Hp(6)==97500, "V5 seeded transfer remains unchanged");
    }
}
