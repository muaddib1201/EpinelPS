using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Services;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

const ulong player = 1901, other = 1902;
var workspace = Environment.GetEnvironmentVariable("NIKKE_WORKSPACE_ROOT") ?? throw new Exception("Isolated workspace required.");
var data = new GameData(Directory.GetFiles(Path.Combine(workspace,"Server and Server selector/cache"),"StaticData.pack",SearchOption.AllDirectories).Single());
typeof(GameData).GetField("_instance",BindingFlags.NonPublic|BindingFlags.Static)!.SetValue(null,data);
await GameDataInitializer.InitializeGameData(new Progress<double>());
Console.WriteLine("STATIC Alice max-affinity messenger dependencies: "+data.MessageConditions.Values.Count(c=>c.TriggerList?.Any(t=>t.Trigger==Trigger.CharacterAttractiveLevelMax && t.ConditionId==5004)==true));
var jsonDb = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
var save = Path.Combine(AppContext.BaseDirectory,"db.json");
const string connection = "Data Source=alice-diary;Mode=Memory;Cache=Shared";
GameContext.InitializeOptions(connection,"sqlite");
using var sqlite = new SqliteConnection(connection); sqlite.Open();
using(var db = GameContext.CreateNew())
{
    db.Database.EnsureCreated();
    db.Users.AddRange(new GameUser { ID=player,Nickname="AliceFixture" },new GameUser { ID=other,Nickname="OtherFixture" });
    db.SaveChanges();
}
using var services = new ServiceCollection().AddDbContext<GameContext>(o=>o.UseSqlite(connection)).BuildServiceProvider();
int passed=0,failed=0;

await Run("saved 10/10/22 completes the actual skill and bond diary requirements",async()=>
{
    Alice().Skill1Lvl=Alice().Skill2Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    string before=JsonConvert.SerializeObject(State());
    var response=await Sync();
    Check(Total(response,133,0)==10 && Total(response,134,0)==10 && Total(response,76,5004)==22,"saved levels were not delivered to the diary");
    var missions=data.DailyEventTable.Values.Where(m=>m.EventId==20002 && (m.Trigger==Trigger.AliceSkill1Level || m.Trigger==Trigger.AliceSkillBurstLevel || (m.Trigger==Trigger.CharacterAttractiveLevelMax && m.ConditionId==5004))).ToArray();
    Check(missions.Length==15 && missions.All(m=>m.IsStack && m.IgnoreEventPeriod && Total(response,(int)m.Trigger,m.ConditionId)>=m.ConditionValue),"actual diary thresholds are not met by the sync payload");
    Check(JsonConvert.SerializeObject(State())==before,"repair changed saved characters, rewards or claimed missions");
});
await Run("partial history receives only its missing values and retains unrelated events",async()=>
{
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    Current().AddTrigger(Trigger.AliceSkill1Level,4);
    Current().AddTrigger(Trigger.AliceSkillBurstLevel,7);
    Current().AddTrigger(Trigger.CharacterAttractiveLevelMax,2,5004);
    Current().AddTrigger(Trigger.CharacterAttractiveLevelMax,40,5185);
    var response=await Sync();
    Check(response.Triggers.Any(t=>t.Trigger==133 && t.UserValue==6) && response.Triggers.Any(t=>t.Trigger==134 && t.UserValue==3) && response.Triggers.Any(t=>t.Trigger==76 && t.ConditionId==5004 && t.UserValue==20),"repair did not preserve cumulative history");
    Check(Total(response,133,0)==10 && Total(response,134,0)==10 && Total(response,76,5004)==22 && Total(response,76,5185)==40,"repair inflated or mixed up progress");
});
await Run("incremental sync and save reload do not pay or count the repair twice",async()=>
{
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    var first=await Sync();
    Check(first.Triggers.Count==3,"initial repair should publish exactly three notifications");
    jsonDb.GetMethod("Save")!.Invoke(null,null); jsonDb.GetMethod("Reload")!.Invoke(null,null);
    var second=await Sync(first.Triggers.Max(t=>t.Seq));
    Check(second.Triggers.Count==0 && (await Sync()).Triggers.Count==3,"restart or incremental sync duplicated progress");
});
await Run("simultaneous sync requests cannot duplicate the same recovery",async()=>
{
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    await Task.WhenAll(Enumerable.Range(0,8).Select(_=>Task.Run(()=>Sync())));
    using var db=GameContext.CreateNew();
    Check(db.Triggers.Count(t=>t.UserId==player)==3,"parallel repair lost or duplicated notifications");
});
await Run("a reset and re-upgrade cannot count previously reported levels again",async()=>
{
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    await Sync();
    Alice().Skill1Lvl=Alice().UltimateLevel=1; Bond().Lv=2;
    await Sync();
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=23;
    var result=await Sync();
    Check(Total(result,133,0)==10 && Total(result,134,0)==10 && Total(result,76,5004)==23,"replayed levels inflated the diary");
});
await Run("an unowned Alice and other characters cannot fabricate Alice progress",async()=>
{
    Current().Characters.Clear(); Bond().Lv=22;
    var nonAlice=data.CharacterTable.Values.First(c=>c.NameCode!=5004);
    Current().Characters.Add(new CharacterModel { Csn=2,Tid=nonAlice.Id,Skill1Lvl=10,UltimateLevel=10 });
    Check((await Sync()).Triggers.Count==0,"unowned Alice received progress from a different character");
    Check((await Send<ResSyncTrigger>(other,"/trigger/sync",new ReqSyncTrigger())).Triggers.Count==0,"another account received Alice's progress");
});
foreach(bool legacy in new[]{true,false})
await Run($"{(legacy?"legacy":"V2")} skill upgrades update Alice skill 1 and burst on the next sync",async()=>
{
    await Sync();
    foreach(var category in new[]{CharacterSkillCategory.Skill1,CharacterSkillCategory.Ultimate})
    {
        if(legacy)
            for(int i=1;i<4;i++) await Send<ResCharacterSkillLevelUp>(player,"/character/skill/levelup",new ReqCharacterSkillLevelUp { Csn=1,Category=(int)category });
        else await Send<ResCharacterSkillLevelUpV2>(player,"/character/skill/levelupV2",new ReqCharacterSkillLevelUpV2 { Csn=1,SkillCategory=category,TargetLevel=4 });
    }
    var result=await Sync();
    Check(Total(result,133,0)==4 && Total(result,134,0)==4,"skill action was saved without diary progress");
});
foreach(bool legacy in new[]{true,false})
await Run($"a failed {(legacy?"legacy":"V2")} skill save cannot publish an unearned diary level",async()=>
{
    await Sync();
    string before=JsonConvert.SerializeObject(Current());
    Directory.CreateDirectory(save+".tmp");
    bool rejected=false;
    try
    {
        if(legacy) await Send<ResCharacterSkillLevelUp>(player,"/character/skill/levelup",new ReqCharacterSkillLevelUp { Csn=1,Category=(int)CharacterSkillCategory.Skill1 });
        else await Send<ResCharacterSkillLevelUpV2>(player,"/character/skill/levelupV2",new ReqCharacterSkillLevelUpV2 { Csn=1,SkillCategory=CharacterSkillCategory.Skill1,TargetLevel=2 });
    }
    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { rejected=true; }
    finally { Directory.Delete(save+".tmp"); }
    var result=await Sync();
    Check(rejected && JsonConvert.SerializeObject(Current())==before && Total(result,133,0)==1 && result.Triggers.All(t=>t.Trigger!=92),"failed skill save exposed an unsaved upgrade, spent materials or published progress");
});
foreach(string route in new[]{"normal","quick","gift"})
await Run($"{route} affinity gains count below the cap",async()=>
{
    Bond().Exp=data.AttractiveLevelTable.Values.Single(l=>l.AttractiveLevel==1).AttractivePoint-50;
    await Sync();
    if(route=="normal") await Send<ResCharacterCounsel>(player,"/character/attractive/counsel",new ReqCharacterCounsel { NameCode=5004 });
    else if(route=="quick") await Send<ResCharacterQuickCounsel>(player,"/character/counsel/quick",new ReqCharacterQuickCounsel { NameCode=5004 });
    else
    {
        var gift=data.itemMaterialTable.Values.First(m=>m.ItemSubType==ItemSubType.AttractiveMaterial && m.ItemValue>=50 && m.ItemValue<=100);
        await Send<ResCharacterPresent>(player,"/character/attractive/present",new ReqCharacterPresent { NameCode=5004,Items={new NetItemData { Tid=gift.Id,Count=1 }} });
    }
    Check(Bond().Lv==2 && Total(await Sync(),76,5004)==2,"sub-cap affinity did not update the diary");
});
await Run("reaching the affinity cap adds the remaining level exactly once",async()=>
{
    Bond().Lv=29;
    Bond().Exp=data.AttractiveLevelTable.Values.Single(l=>l.AttractiveLevel==29).AttractivePoint-50;
    await Sync();
    await Send<ResCharacterCounsel>(player,"/character/attractive/counsel",new ReqCharacterCounsel { NameCode=5004 });
    Check(Bond().Lv==30 && Total(await Sync(),76,5004)==30,"cap notification duplicated already reported affinity");
});
await Run("a database rejection leaves all repair values retryable without partial history",async()=>
{
    Alice().Skill1Lvl=Alice().UltimateLevel=10; Bond().Lv=22;
    using(var db=GameContext.CreateNew()) db.Database.ExecuteSqlRaw("CREATE TRIGGER reject_alice BEFORE INSERT ON Triggers WHEN NEW.Type = 134 BEGIN SELECT RAISE(FAIL, 'temporary diary delivery failure'); END;");
    bool rejected=false;
    try { await Sync(); } catch(DbUpdateException) { rejected=true; }
    finally { using var db=GameContext.CreateNew(); db.Database.ExecuteSqlRaw("DROP TRIGGER reject_alice;"); }
    using(var db=GameContext.CreateNew()) Check(rejected && !db.Triggers.Any(t=>t.UserId==player),"failed repair committed partial progress");
    var result=await Sync();
    Check(Total(result,133,0)==10 && Total(result,134,0)==10 && Total(result,76,5004)==22,"retry lost or duplicated repair values");
});

await Run("day nine rejects missing conditions, credits one paid clear and never duplicates claims", async () =>
{
    const int intercept = 200020903, collection = 200020905, summary = 200020901;
    await Claim(summary, intercept, collection);
    var ids = Current().EventMissionInfo[20002].MissionIdList;
    Check(!ids.Contains(intercept) && !ids.Contains(collection) && !ids.Contains(summary), "unearned progress was paid");
    Current().Interception = new();
    var boss = data.InterceptSpecial[2];
    long threshold = data.ConditionRewards.Values.Single(x => x.Group == boss.ConditionRewardGroup && x.Priority == 8).ValueMin;
    Current().Interception.BestByBoss["2:2"] = new() { Damage = threshold - 1 };
    await Claim(intercept);
    Check(!ids.Contains(intercept), "stage seven credited as stage eight");
    Current().Interception.BestByBoss["2:2"].Damage = threshold;
    await Claim(intercept, intercept, collection, summary);
    await Claim(intercept);
    Check(ids.Count(i => i == intercept) == 1 && !ids.Contains(collection) && !ids.Contains(summary), "mixed claim or retry failed");
    var sync = await Sync();
    Check(Total(sync,(int)Trigger.InterceptNormalClearWithCondition,0)==8 &&
        Total(sync,(int)Trigger.InterceptSpecialClearWithCondition,0)==8, "higher interception did not count towards both records");
});
await Run("only an SR collection equipped by Alice counts, including the exact equip and level transitions", async () =>
{
    var item = new NetUserFavoriteItemData { FavoriteItemId = 98765, Tid = data.FavoriteItemTable.Values.First(x =>
        x.FavoriteType == FavoriteItemType.Collection && x.FavoriteRare == FavoriteItemRare.SR).Id, Lv = 1 };
    Current().FavoriteItems.Add(item);
    Check(Total(await Sync(),(int)Trigger.AliceEquipCollectionItemLevel,0)==0, "inventory item counted");
    item.Lv = 0;
    await Send<ResEquipFavoriteItem>(player,"/favoriteitem/equip", new ReqEquipFavoriteItem { Csn=1, FavoriteItemId=item.FavoriteItemId });
    var equipped=await Sync();
    Check(Total(equipped,(int)Trigger.AliceEquipCollectionItemSR,0)==1 &&
        Total(equipped,(int)Trigger.AliceEquipCollectionItemLevel,0)==0, "SR equip and level one were confused");
    var rate = data.FavoriteItemProbabilityTable.Values.First(x =>
        x.ProbabilityGroup == data.FavoriteItemTable[item.Tid].ProbabilityGroup && x.LevelMin == 0);
    item.Exp = data.FavoriteItemExpTable.Values.Single(x => x.FavoriteRare == FavoriteItemRare.SR && x.Level == 1).NeedExp - 1;
    var material = new DbItemData { Isn=87654, ItemType=rate.NeedItemId, Count=rate.NeedItemCount };
    Current().Items.Insert(0,material);
    var increase = new ReqIncreaseExpFavoriteItem { FavoriteItemId=item.FavoriteItemId, LoopCount=1,
        ItemData=new() { Isn=material.Isn, Tid=material.ItemType, Count=material.Count } };
    await Send<ResIncreaseExpFavoriteItem>(player,"/favoriteitem/increaseexp",increase);
    Check(item.Lv >= 1 && Current().AliceBestSrCollectionLevel == item.Lv, "successful care did not persist the high-water mark");
    await Claim(200020905);
    Check(Current().EventMissionInfo[20002].MissionIdList.Contains(200020905), "eligible collection claim lost");
    Check(Total(await Sync(),(int)Trigger.AliceEquipCollectionItemLevel,0)==item.Lv, "collection level counted twice");
});
await Run("bulk claim checks the five receipts before the day bonus", async () =>
{
    var user=Current();
    user.EventMissionInfo[20002].MissionIdList.AddRange([200020902,200020903,200020904,200020905]);
    Alice().Level=125;
    await Claim(200020901,200020906);
    var ids=user.EventMissionInfo[20002].MissionIdList;
    Check(ids.Contains(200020906) && ids.Contains(200020901), "eligible day bonus lost due to request ordering");
});

Task<ResObtainDailyEventReward> Claim(params int[] ids) =>
    Send<ResObtainDailyEventReward>(player,"/event/dailymission/obtainreward",
        new ReqObtainDailyEventReward { EventId=20002, DailyEventId={ids} });

await Run("only watched Alice episodes accrue; prior credit, duplicate sync and other accounts are isolated", async () =>
{
    var user = Current();
    Bond().Lv = 22;
    user.CompletedScenarios.AddRange(["d_nikke_alice_02", "d_nikke_alice_02", "d_nikke_alice_05", "d_nikke_anis_01"]);
    user.AddTrigger(Trigger.AliceAccessAttractiveScenario, 1, 65);
    var before = JsonConvert.SerializeObject(user);
    await Sync();
    var history = await Sync();
    for (int i = 1; i <= 5; i++)
        Check(Total(history, 129, 60+i) == (i is 2 or 5 ? 1 : 0), $"wrong progress for episode {i}");
    Check(JsonConvert.SerializeObject(user) == before, "sync changed claims, currency or watched scenarios");
    var otherHistory = await Send<ResSyncTrigger>(other, "/trigger/sync", new ReqSyncTrigger());
    Check(otherHistory.Triggers.All(t => t.Trigger != 129), "episode credit crossed accounts");
});

await Run("new watches satisfy their own diary claims without replaying episode rewards", async () =>
{
    var missions = data.DailyEventTable.Values.Where(m => m.EventId == 20002 && m.Trigger == Trigger.AliceAccessAttractiveScenario)
        .OrderBy(m => m.ConditionId).ToArray();
    Check(missions.Select(m => m.ConditionId).SequenceEqual(Enumerable.Range(61,5)), "unexpected episode mapping");
    await Claim(missions[0].Id);
    Check(!Current().EventMissionInfo[20002].MissionIdList.Contains(missions[0].Id), "unwatched episode claimed");
    foreach (var mission in missions)
    {
        var scene=data.AttractiveLevelReward[mission.ConditionId].AttractiveScenarioGroupId!;
        await Send<ResSetScenarioComplete>(player, "/User/SetScenarioComplete", new ReqSetScenarioComplete { ScenarioId=scene });
    }
    await Claim(missions.Select(m => m.Id).ToArray());
    var history=await Sync();
    Check(missions.All(m => Total(history,129,m.ConditionId)==1 &&
        Current().EventMissionInfo[20002].MissionIdList.Contains(m.Id)), "newly watched episodes did not qualify");
});

int[] rooms = [10401, 10402, 10403, 10501];
int[] roomMissions = [200020402, 200020802, 200021002, 200021403];
await Run("only settled normal rooms count, and each real diary condition is delivered once", async () =>
{
    var user = Current();
    var sim = user.ResetableData.SimRoomData;
    user.AddTrigger(Trigger.SimulationRoomClearCount1Only, 11);
    sim.CurrentDifficulty = 5;
    sim.CurrentChapter = 3;
    sim.ReceivedRewardChapters.AddRange([new() { Difficulty=99999,Chapter=1 }, new() { Difficulty=5,Chapter=9 }]);
    await Claim(roomMissions);
    var empty = await Sync();
    Check(rooms.All(id => Total(empty,137,id)==0) && !user.EventMissionInfo[20002].MissionIdList.Intersect(roomMissions).Any(),
        "generic counts, selected chapter or sentinel unlocked a diary room");

    sim.ReceivedRewardChapters.Add(new() { Difficulty=4,Chapter=2 });
    user.AddTrigger(Trigger.SimulationRoomClearCount1Only, 1, 10401);
    var partial = await Sync();
    Check(rooms.Select(id => Total(partial,137,id)).SequenceEqual(new long[]{1,1,0,0}), "4-B threshold or pre-existing credit was wrong");
    await Claim(roomMissions);
    Check(user.EventMissionInfo[20002].MissionIdList.Intersect(roomMissions).SequenceEqual(roomMissions.Take(2)), "4-B paid a higher reward");
    sim.ReceivedRewardChapters.Add(new() { Difficulty=5,Chapter=1 });
    await Claim(roomMissions);
    var all = await Sync();
    Check(rooms.All(id => Total(all,137,id)==1) && Total(all,137,0)==11 &&
        roomMissions.All(id => user.EventMissionInfo[20002].MissionIdList.Count(x=>x==id)==1), "5-A did not cover 4-C exactly once");
});
foreach (bool weekly in new[]{false,true})
await Run($"5-C settlement survives {(weekly ? "weekly" : "daily")} reset before first sync without claiming", async () =>
{
    await Send<ResSkipAllSimRoomSimpleMode>(player,"/simroom/simplemode/skipall",new ReqSkipAllSimRoomSimpleMode());
    Current().LastReset = DateTime.UtcNow.AddDays(-2);
    if (weekly) Current().LastWeeklyReset = DateTime.UtcNow.AddDays(-10);
    Current().ResetDataIfNeeded();
    jsonDb.GetMethod("Save")!.Invoke(null,null);
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    var user = Current();
    Check(user.ResetableData.SimRoomData.ReceivedRewardChapters.Count == 0 && user.BestSimulationRoomChapterId == 10503, "receipt lost across reset");
    user.CompletedTacticAcademyLessons.Add(9004);
    string before=JsonConvert.SerializeObject(user);
    await Task.WhenAll(Enumerable.Range(0,4).Select(_=>Task.Run(()=>Sync())));
    var all=await Sync();
    Check(rooms.All(id=>Total(all,137,id)==1) && Total(all,138,0)==1 && Total(all,137,0)==1 && Total(all,97,0)==1, "duplicate or missing milestone");
    Check(JsonConvert.SerializeObject(user)==before && (await Sync(all.Triggers.Max(t=>t.Seq))).Triggers.Count==0, "sync changed save, claimed or replayed progress");
    var otherSync=await Send<ResSyncTrigger>(other,"/trigger/sync",new ReqSyncTrigger());
    Check(otherSync.Triggers.All(t=>t.Trigger is not (137 or 138 or 132)), "diary crossed accounts");
});
Task<ResTacticAcademyClearLesson> Learn() => Send<ResTacticAcademyClearLesson>(player,"/outpost/tactic/clearlesson",
    new ReqTacticAcademyClearLesson { LessonTid=9004 });
await Run("academy 9-4 requires that exact paid lesson and is safe to retry", async () =>
{
    var user=Current();
    user.CompletedTacticAcademyLessons.AddRange([9003,10001]);
    var currency=(CurrencyType)data.GetTacticAcademyLesson(9004).CurrencyId;
    user.Currency[currency]=0;
    await Learn();
    await Claim(200020103);
    Check(!user.EventMissionInfo[20002].MissionIdList.Contains(200020103) && Total(await Sync(),138,0)==0, "unpaid lesson counted");
    user.Currency[currency]=1_000_000_000;
    await Learn();
    long after=user.Currency[currency];
    await Learn();
    Check(user.Currency[currency]==after && user.CompletedTacticAcademyLessons.Count(i=>i==9004)==1, "duplicate payment");
    await Claim(200020103);
    Check(Total(await Sync(),138,0)==1 && user.EventMissionInfo[20002].MissionIdList.Contains(200020103), "paid lesson missing");
});
DbItemData Gear(long isn, long csn=1, int corp=3, int level=5, int tid=3110901)
{
    var item = new DbItemData { Isn=isn, ItemType=tid, Count=1, Level=level, Corp=corp, Csn=csn };
    Current().Items.Add(item);
    return item;
}
Task<ResEquipmentAwakening> Awaken(long isn) => Send<ResEquipmentAwakening>(player,"/inventory/equipment/awakening",new ReqEquipmentAwakening { Isn=isn });
void ExistingOverload(long isn, int effect = 7000815, bool pending = false)
{
    Current().EquipmentAwakenings.Add(new EquipmentAwakeningData
    {
        Isn = isn, IsNewData = pending, Option = new NetEquipmentAwakeningOption { Option1Id = effect }
    });
}
await Run("Alice's four saved T10s restore one day 14 credit and leave both rewards for manual claim", async () =>
{
    var user = Current();
    Alice().Tid = 319111;
    var claimed = user.EventMissionInfo[20002].MissionIdList;
    claimed.AddRange([200021402, 200021403, 200021404, 200021405, 200021500]);
    var initial = await Sync();
    Check(Total(initial,132,0) == 0, "no gear yet");
    var revision = OverloadEditor.Read(user, Alice().Csn).Revision;
    GearChoice[] choices = [
        new(0, 5, [7000815, 7000515, 7000715]), new(1, 5, [7000715, 7000815, 7000515]),
        new(2, 5, [7000815, 7001015, 7000515]), new(3, 5, [7001015, 7000815, 7000515])
    ];
    OverloadEditor.Save(user, Alice().Csn, new(revision, choices));
    jsonDb.GetMethod("Save")!.Invoke(null,null);
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    string before = JsonConvert.SerializeObject(Current());
    long seq = initial.Triggers.Max(t => t.Seq);
    await Task.WhenAll(Enumerable.Range(0,4).Select(_ => Task.Run(() => Sync(seq))));
    var delta = await Sync(seq);
    Check(Total(delta,132,0) == 1 && Total(await Sync(),132,0) == 1, "saved overload did not deliver exactly one incremental credit");
    Check((await Sync(delta.Triggers.Max(t => t.Seq))).Triggers.Count == 0 &&
        JsonConvert.SerializeObject(Current()) == before, "sync replayed or changed equipment, claims or balances");
    var otherHistory = await Send<ResSyncTrigger>(other, "/trigger/sync", new ReqSyncTrigger());
    Check(Total(otherHistory,132,0) == 0, "gear counted for another account");
    await Claim(200021401);
    claimed = Current().EventMissionInfo[20002].MissionIdList;
    Check(!claimed.Contains(200021401), "day 14 granted before claiming the fifth task");
    await Claim(200021406);
    Check(claimed.Contains(200021406) && !claimed.Contains(200021401), "overload was blocked or day reward auto-claimed");
    await Claim(200021401, 200021406);
    await Claim(200021401, 200021406);
    Check(new[] { 200021401, 200021406, 200021500 }.All(id => claimed.Count(x => x == id) == 1) &&
        Total(await Sync(),132,0) == 1, "day 14 claim was blocked or repeated");
});
await Run("one confirmed level-zero T10 works on direct claim and survives later removal", async () =>
{
    var item = Gear(811, corp:0, level:0, tid:3411001);
    item.Position = 3;
    ExistingOverload(item.Isn, 7001015);
    ExistingOverload(item.Isn, pending:true);
    await Claim(200021406);
    item.Csn = 0;
    jsonDb.GetMethod("Save")!.Invoke(null,null);
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    Check(Current().EventMissionInfo[20002].MissionIdList.Contains(200021406) && Total(await Sync(),132,0) == 1,
        "claim required prior sync or credit disappeared");
});
await Run("unworn, mismatched, stacked, bare or pending gear cannot restore overload credit", async () =>
{
    Current().Characters.Add(new CharacterModel { Csn=2, Tid=data.CharacterTable.Values.First(c=>c.NameCode!=5004).Id });
    Gear(820, csn:0, corp:0, tid:3111001);
    Gear(821, csn:2, corp:0, tid:3111001);
    Gear(822, corp:0, tid:3121001);
    Gear(823, corp:0, tid:3111001).Count = 2;
    Gear(824);
    Gear(825, corp:0, tid:3411001).Position = 1;
    for (int id = 820; id <= 825; id++) ExistingOverload(id);
    Gear(826, corp:0, tid:3111001);
    Gear(827, corp:0, tid:3111001); ExistingOverload(827, pending:true);
    Gear(828, corp:0, tid:3111001); ExistingOverload(828, 0);
    Gear(829, corp:0, tid:3111001); ExistingOverload(829, int.MaxValue);
    Gear(830, corp:0, tid:3111001); Gear(830, csn:2, corp:0, tid:3111001); ExistingOverload(830);
    await Claim(200021406);
    Check(!Current().EventMissionInfo[20002].MissionIdList.Contains(200021406) && Total(await Sync(),132,0)==0,
        "unconfirmed or mismatched equipment counted");
});
await Run("editing the options of a known non-qualifying conversion cannot turn it into a legacy item", async () =>
{
    Gear(831, corp:2);
    await Awaken(831);
    var user = Current();
    var view = OverloadEditor.Read(user, 1);
    Check(view.Slots[0].Overload, "expected T10 conversion");
    OverloadEditor.Save(user, 1, new(view.Revision, [new GearChoice(0, 5, [7000815, 0, 0])]));
    Check(Total(await Sync(),132,0) == 0, "edited non-qualifying conversion counted as legacy");
});
await Run("only a successful matching T9 conversion worn by Alice earns the overload diary entry", async () =>
{
    var user=Current();
    user.Characters.Add(new CharacterModel { Csn=2,Tid=data.CharacterTable.Values.First(c=>c.NameCode!=5004).Id });
    Gear(601,csn:0); Gear(602,csn:2); Gear(603,corp:0); Gear(604,corp:2); Gear(605,level:4);
    Gear(606,tid:3120901); Gear(607,tid:3111001);
    for (long id=601;id<=607;id++) await Awaken(id);
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    user = Current();
    user.Items.Single(i => i.Isn == 602).Csn = 1;
    await Claim(200021406);
    Check(Total(await Sync(),132,0)==0 && !user.EventMissionInfo[20002].MissionIdList.Contains(200021406), "wrong item, level, manufacturer or wearer counted");
    var item=Gear(608);
    user.Items.RemoveAll(x=>x.ItemType==7080001);
    await Awaken(608);
    Check(item.ItemType==3110901 && Total(await Sync(),132,0)==0, "missing module counted");
    var module=new DbItemData { Isn=609,ItemType=7080001,Count=2 };
    user.Items.Add(module);
    var result=await Awaken(608);
    await Awaken(608);
    Check(result.Awakening?.Option.Option1Id>0 && item.ItemType==3111001 && item.Corp==0 && module.Count==1, "awakening result or retry cost incorrect");
    item.Csn=0;
    jsonDb.GetMethod("Save")!.Invoke(null,null);
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    Check(Total(await Sync(),132,0)==1 && !Current().EventMissionInfo[20002].MissionIdList.Contains(200021406), "overload was lost or auto-claimed");
    await Claim(200021406,200021406);
    Check(Current().EventMissionInfo[20002].MissionIdList.Count(i=>i==200021406)==1 && Total(await Sync(),132,0)==1, "overload claim failed or repeated");
});
foreach(bool academy in new[]{true,false})
await Run($"failed {(academy ? "lesson" : "overload")} save cannot leak progress or costs", async () =>
{
    Gear(700);
    Current().Items.Insert(0,new DbItemData { Isn=701,ItemType=7080001,Count=1 });
    await Sync();
    string before=JsonConvert.SerializeObject(Current());
    Directory.CreateDirectory(save+".tmp");
    bool failedSave=false;
    try { if (academy) await Learn(); else await Awaken(700); }
    catch(Exception e) when(e is IOException or UnauthorizedAccessException) { failedSave=true; }
    finally { Directory.Delete(save+".tmp"); }
    var sync=await Sync();
    Check(failedSave && JsonConvert.SerializeObject(Current())==before && Total(sync,132,0)==0 && Total(sync,138,0)==0, "failed save left progress or costs");
});

Console.WriteLine($"RESULT {passed} passed, {failed} failed");
return failed==0?0:1;

CoreInfo State()=>(CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!;
User Current()=>State().Users.Single(u=>u.ID==player);
CharacterModel Alice()=>Current().Characters.Single(c=>c.Csn==1);
NetUserAttractiveData Bond()=>Current().BondInfo.Single(b=>b.NameCode==5004);
static long Total(ResSyncTrigger r,int trigger,int condition)=>r.Triggers.Where(t=>t.Trigger==trigger && t.ConditionId==condition).Sum(t=>t.UserValue);
Task<ResSyncTrigger> Sync(long seq=0)=>Send<ResSyncTrigger>(player,"/trigger/sync",new ReqSyncTrigger { Seq=seq });
void Reset()
{
    var user=new User { ID=player,LastReset=DateTime.UtcNow,LastWeeklyReset=DateTime.UtcNow,TriggerSyncClockVersion=1 };
    user.Characters.Add(new CharacterModel { Csn=1,Tid=319110,Grade=9,Skill1Lvl=1,Skill2Lvl=1,UltimateLevel=1 });
    user.BondInfo.Add(new NetUserAttractiveData { NameCode=5004,Lv=1,CanCounselToday=true });
    foreach(CurrencyType currency in Enum.GetValues<CurrencyType>()) user.Currency[currency]=1_000_000_000;
    user.Items.AddRange(data.itemMaterialTable.Keys.Select(id=>new DbItemData { ItemType=id,Count=1_000_000 }));
    user.EventMissionInfo[20002]=new EventMissionData { MissionIdList=[200020206],LastDay=user.GetDateDay() };
    File.WriteAllText(save,JsonConvert.SerializeObject(new CoreInfo { DbVersion=5,BondRewardLevelsMigrated=true,LauncherTokenKey=new byte[32],EncryptionTokenKey=new byte[32],Users=[user,new User { ID=other,TriggerSyncClockVersion=1 }] }));
    jsonDb.GetMethod("Reload")!.Invoke(null,null);
    using var db=GameContext.CreateNew(); db.Triggers.RemoveRange(db.Triggers); db.SaveChanges();
}
async Task<T> Send<T>(ulong id,string route,IMessage request) where T:IMessage<T>,new()
{
    using var scope=services.CreateScope();
    var ctx=new DefaultHttpContext { RequestServices=scope.ServiceProvider };
    ctx.Items["UserID"]=id; ctx.Request.Path="/v1"+route;
    ctx.Request.Body=new MemoryStream(request.ToByteArray()); ctx.Response.Body=new MemoryStream();
    await LobbyHandler.DispatchSingle(ctx);
    return (T)new T().Descriptor.Parser.ParseFrom(((MemoryStream)ctx.Response.Body).ToArray());
}
async Task Run(string name,Func<Task> body)
{
    try { Reset(); await body(); passed++; Console.WriteLine("PASS "+name); }
    catch(Exception ex) { failed++; Console.WriteLine("FAIL "+name+": "+ex.Message); }
}
static void Check(bool value,string message) { if(!value) throw new InvalidOperationException(message); }
