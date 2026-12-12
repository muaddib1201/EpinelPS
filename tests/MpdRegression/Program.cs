using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.LobbyServer.Event.Minigame.Mpd;
using EpinelPS.Models;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

var root = Environment.GetEnvironmentVariable("NIKKE_WORKSPACE_ROOT")
    ?? throw new Exception("Use the isolated NIKKE test workflow");
var savePath = Path.Combine(AppContext.BaseDirectory, "db.json");
var pack = Directory.GetFiles(Path.Combine(root, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
var progress = new Progress<double>();
foreach (var row in await data.LoadZip<EventMPDManagerRecord_Raw>("EventMPDManagerTable.json", progress)) data.EventMPDManagerTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventMPDMissionRecord_Raw>("EventMPDMissionTable.json", progress)) data.EventMPDMissionTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventMPDSkillRecord_Raw>("EventMPDSkillTable.json", progress)) data.EventMPDSkillTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventMPDCutsceneRecord_Raw>("EventMPDCutsceneTable.json", progress)) data.EventMPDCutsceneTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventMPDCharacterRecord_Raw>("EventMPDCharacterTable.json", progress)) data.EventMPDCharacterTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventMPDConfigRecord_Raw>("EventMPDConfigTable.json", progress)) data.EventMPDConfigTable.Add(row.Key, row);
foreach (var row in await data.LoadZip<RewardRecord>("RewardTable.json", progress)) data.RewardDataRecords.Add(row.Id, row);

// The layouts were decoded from the pack; every record must parse to the exact values the client uses.
var manager = data.EventMPDManagerTable.Values.Single();
Assert(manager.EventId == 83601 && manager.DailyRewardId == 30 && manager.DailyRewardScore == 1500 &&
    manager.EnterScenario == "d_contents_mechapatroldrift_01", "Manager table must decode to event 83601 with a 30-gem daily reward at 1500 points");
Assert(data.EventMPDMissionTable.Count == 23 && data.EventMPDSkillTable.Count == 32 && data.EventMPDCutsceneTable.Count == 9 &&
    data.EventMPDCharacterTable.Count == 3 && data.EventMPDConfigTable.Count == 13, "All Mecha Patrol Drift rows must load");
var m1001 = data.EventMPDMissionTable[1001];
Assert(m1001.ConditionType == EventMPDConditionType.MdrPlayCount && m1001.ConditionValue == 1 && m1001.UpgradeCurrencyType == 4 && m1001.UpgradeCurrencyValue == 6 &&
    m1001.NameLocalkey!.EndsWith("MDRPlayCount_1001"), "Mission 1001 must decode as one drift-cart play for 6 upgrade coins");
Assert(data.EventMPDMissionTable[1113].ConditionType == EventMPDConditionType.PointCount && data.EventMPDMissionTable[1113].ConditionValue == 400000 &&
    data.EventMPDMissionTable[1113].RewardId == 8185057, "Mission 1113 must decode with its reward");
Assert(data.EventMPDSkillTable[10602].SkillType == 5 && data.EventMPDSkillTable[10602].Level == 1 && data.EventMPDSkillTable[10602].CostValue == 5 &&
    data.EventMPDSkillTable[10602].OpenDay == 7, "Extra life level 1 must cost 5 coins from day 7");
Assert(data.EventMPDCharacterTable[1].NameLocalkey!.Contains("_MDR_") && data.EventMPDCharacterTable[2].OpenDay == 7 &&
    data.EventMPDCharacterTable[3].NameLocalkey!.Contains("_MPR_") && data.EventMPDCharacterTable[3].OpenDay == 14, "Cart table must decode names and open days");
Assert(data.EventMPDConfigTable["s_grade_min"].Value == 20000 && data.EventMPDConfigTable["fever_move_speed"].Value == 16, "Config table must decode key/value pairs");
int coinRewards = data.EventMPDMissionTable.Values.Where(m => m.UpgradeCurrencyType == 4).Sum(m => m.UpgradeCurrencyValue);
int coinCosts = data.EventMPDSkillTable.Values.Sum(s => s.CostValue);
Assert(coinRewards == 55 && coinCosts == 55, "Mission coins must exactly pay for every skill level");
Assert(data.EventMPDMissionTable.Values.Where(m => m.RewardId > 0).All(m => data.RewardDataRecords.ContainsKey(m.RewardId)) &&
    data.RewardDataRecords.ContainsKey(manager.DailyRewardId), "Mission and daily rewards must exist in RewardTable");
Console.WriteLine("PASS: all six Mecha Patrol Drift tables decode exactly from static data");

// Routing: known paths are exact; other spellings of the remaining calls still reach the right handler.
foreach (var (path, type) in new (string, Type)[] {
    ("/event/minigame/mpd/enter", typeof(EnterMpd)), ("/event/minigame/mpd/red-dot", typeof(GetMpdRedDot)),
    ("/event/minigame/mpd/finish", typeof(FinishMpd)), ("/event/minigame/mpd/mission/obtain-reward", typeof(ObtainMpdMissionReward)),
    ("/event/minigame/mpd/skill/upgrade", typeof(UpgradeMpdSkill)), ("/event/minigame/mpd/skill/reset", typeof(ResetMpdSkill)),
    ("/event/minigame/mpd/union-ranking", typeof(GetMpdUnionRanking)), ("/event/minigame/mpd/cutscene/set-seen", typeof(SetMpdCutsceneAsSeen)) })
    Assert(LobbyHandler.Handlers.TryGetValue(path, out var h) && h.GetType() == type, $"{path} must be registered");
foreach (var (path, type) in new (string, Type?)[] {
    ("/event/minigame/mpd/obtain-mission-reward", typeof(ObtainMpdMissionReward)), ("/event/minigame/mpd/missionreward/obtain", typeof(ObtainMpdMissionReward)),
    ("/event/minigame/mpd/play/finish", typeof(FinishMpd)), ("/event/minigame/mpd/result", typeof(FinishMpd)),
    ("/event/minigame/mpd/upgrade-skill", typeof(UpgradeMpdSkill)), ("/event/minigame/mpd/skill/level-up", typeof(UpgradeMpdSkill)),
    ("/event/minigame/mpd/reset-skill", typeof(ResetMpdSkill)), ("/event/minigame/mpd/get-union-ranking", typeof(GetMpdUnionRanking)),
    ("/event/minigame/mpd/set-cutscene-as-seen", typeof(SetMpdCutsceneAsSeen)), ("/event/minigame/mpd/reddot", typeof(GetMpdRedDot)),
    ("/event/minigame/mpd/title/enter", typeof(EnterMpd)),
    ("/event/minigame/mpd/cheat/reset-all", null), ("/event/minigame/mpd/set-high-score", null), ("/event/minigame/mpd/set-skill-level", null),
    ("/event/minigame/mpd/obtain-cutscene", null), ("/event/minigame/azx/finish", null) })
    Assert(MpdRoutes.Resolve(path) == type, $"{path} must resolve to {type?.Name ?? "nothing"}");
Console.WriteLine("PASS: exact paths are registered and other spellings reach the matching handler; cheat calls are ignored");

var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero) };
var user = new User { ID = 1, Nickname = "Commander" };
var friend = new User { ID = 2, Nickname = "Ally" };
typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!
    .SetValue(null, new CoreInfo { Users = [user, friend], BondRewardLevelsMigrated = true });
GameContext.InitializeOptions($"Data Source={Path.Combine(AppContext.BaseDirectory, "mpd-fixture.sqlite")}", "sqlite");
using var db = GameContext.CreateNew();
db.Database.EnsureDeleted();
db.Database.EnsureCreated();
db.Users.Add(new GameUser { ID = user.ID });
db.Users.Add(new GameUser { ID = friend.ID });
db.SaveChanges();
using var services = new ServiceCollection().AddSingleton(db).AddSingleton<TimeProvider>(clock).BuildServiceProvider();

bool unauthorized = false;
try { await Call<ResEnterMpdTitle>("/event/minigame/mpd/enter", new ReqEnterMpdTitle(), authenticated: false); }
catch (BadHttpRequestException e) when (e.StatusCode == 401) { unauthorized = true; }
Assert(unauthorized, "Entering without a session must return HTTP 401");

var title = await Enter();
Assert(title.LastPlayedCharacterId == 1 && title.UpgradeCoin == 0 && !title.IsDailyRewarded && title.DailyRewardProgress == 0 && !title.IsInGuild,
    "A new player opens the title with the drift cart, no coins and no daily reward");
Assert(title.SkillLevels.Count == 6 && title.SkillLevels.All(s => s.Value == 0) && title.SkillLevels.Keys.Order().SequenceEqual([0, 1, 2, 3, 4, 5]),
    "The title must list all six skills at level 0; the client builds its upgrade screen from this map");
Assert(title.MissionDataList.Count == 23 && title.MissionDataList.All(m => m.Progress == 0 && !m.IsReceived) && title.CutsceneDataList.Count == 0,
    "A new player has every mission at 0 and no cutscenes");
Assert(!(await RedDot()).MissionRewardExists, "No mission reward is ready for a new player");
Assert(!user.MpdDatas.Any(), "Opening the title must not write a save entry");
Console.WriteLine("PASS: opening the minigame returns complete initial data instead of an empty reply");

long gems = user.GetCurrencyVal(CurrencyType.FreeCash);
var run1 = Run(1, score: 21000, coin: 210, fuel: 26);
var first = await Finish(run1);
Assert(first.Grade == MpdGrade.S && first.IsDailyRewarded && first.DailyRewardProgress == 1500 && first.CutsceneId == 1,
    "A 21000-point run grades S, completes the daily reward and opens the first drift-cart cutscene");
Assert(user.GetCurrencyVal(CurrencyType.FreeCash) == gems + 30 && first.DailyReward.CalculateSize() > 0, "The daily reward pays 30 gems once");
var resent = await Finish(run1);
Assert(resent.Equals(first) && user.MpdDatas[83601].TotalPlayCount == 1 && user.GetCurrencyVal(CurrencyType.FreeCash) == gems + 30,
    "Resending the same result returns the same answer without counting or paying again");
var second = await Finish(Run(1, score: 9000, coin: 5, fuel: 1, duration: 61));
Assert(second.Grade == MpdGrade.C && second.IsDailyRewarded && second.DailyReward == null && second.CutsceneId == 2 &&
    user.GetCurrencyVal(CurrencyType.FreeCash) == gems + 30, "Later runs keep the day's reward state, pay nothing more and open the next cutscene");
var third = await Finish(Run(1, score: 14999, duration: 62));
var fourth = await Finish(Run(1, score: 15000, duration: 63));
Assert(third.Grade == MpdGrade.B && fourth.Grade == MpdGrade.A, "Grades follow the table thresholds");
Assert(third.CutsceneId == 3 && fourth.CutsceneId == 3,
    "The fourth run needs a valid result scene even when only one cart has finished its story");
var afterRuns = await Enter();
Assert(afterRuns.UserScore == 21000 && afterRuns.LastPlayedCharacterId == 1 && afterRuns.CutsceneDataList.Select(c => c.CutsceneId).SequenceEqual([1, 2, 3]) &&
    afterRuns.CutsceneDataList.All(c => c.IsNew), "Best score, last cart and three new drift-cart cutscenes are saved");
Assert(afterRuns.MissionDataList.Single(m => m.MissionId == 1101).Progress == 1 && afterRuns.MissionDataList.Single(m => m.MissionId == 1102).Progress == 4 &&
    afterRuns.MissionDataList.Single(m => m.MissionId == 1104).Progress == 215 && afterRuns.MissionDataList.Single(m => m.MissionId == 1110).Progress == 59999,
    "Mission progress counts plays, coins and points across runs and is capped at the target");
Console.WriteLine("PASS: run results grade, pay the daily reward once, open cutscenes and survive resends");

Assert((await RedDot()).MissionRewardExists, "Completed missions must light the red dot");
gems = user.GetCurrencyVal(CurrencyType.FreeCash);
var claim = await Claim(1001, 1006, 1008, 1101, 1001);
Assert(claim.AfterUpgradeCoin == 18 && claim.Reward.CalculateSize() > 0 && claim.MissionDataList.Count(m => m.IsReceived) == 4,
    "Claiming four ready missions pays 18 upgrade coins and the item reward, counting a repeated ID once");
var claimAgain = await Claim(1001, 1101, 1010);
Assert(claimAgain.AfterUpgradeCoin == 18 && claimAgain.Reward.CalculateSize() == 0 && !claimAgain.MissionDataList.Single(m => m.MissionId == 1010).IsReceived,
    "Claimed or unfinished missions pay nothing");
await Reject(() => Claim(999999));
var claimAll = await Claim();
Assert(claimAll.MissionDataList.Single(m => m.MissionId == 1107).IsReceived && !claimAll.MissionDataList.Single(m => m.MissionId == 1104).IsReceived &&
    claimAll.MissionDataList.Count(m => m.IsReceived) == 5, "Claim-all takes the finished fuel mission and nothing unfinished");
Console.WriteLine("PASS: mission rewards pay coins and items exactly once");

var up = await Upgrade(0);
Assert(up.AfterUpgradeCoin == 17 && up.AfterSkillLevels[0] == 1 && up.AfterSkillLevels.Count == 6, "Level 1 of a skill costs 1 coin");
await Upgrade(0); await Upgrade(0); await Upgrade(0);
var lv5 = await Upgrade(0);
Assert(lv5.AfterUpgradeCoin == 9 && lv5.AfterSkillLevels[0] == 5, "Levels 2-5 cost 1, 2, 2 and 3 coins");
await Reject(() => Upgrade(0));
var life = await Upgrade(5);
Assert(life.AfterUpgradeCoin == 4 && life.AfterSkillLevels[5] == 1, "Extra life costs 5 coins");
await Upgrade(1); await Upgrade(1); await Upgrade(1);
Assert((await Enter()).UpgradeCoin == 0, "Coins are spent exactly");
await Reject(() => Upgrade(1));
await Reject(() => Upgrade(42));
var reset = await Call<ResResetMpdSkill>("/event/minigame/mpd/skill/reset", new ReqResetMpdSkill());
Assert(reset.AfterUpgradeCoin == 18 && reset.AfterSkillLevels.All(s => s.Value == 0) && reset.AfterSkillLevels.Count == 6, "Reset refunds every spent coin");
Console.WriteLine("PASS: skill upgrades charge table costs, stop at max level or without coins, and reset refunds all");

var seen = new ReqSetMpdCutsceneAsSeen();
seen.CutsceneIdList.AddRange([1, 2, 9]);
await Call<ResSetMpdCutsceneAsSeen>("/event/minigame/mpd/cutscene/set-seen", seen);
var seenTitle = await Enter();
Assert(seenTitle.CutsceneDataList.Select(c => (c.CutsceneId, c.IsNew)).SequenceEqual([(1, false), (2, false), (3, true)]),
    "Only unlocked cutscenes are marked seen; locked ones stay locked");
Console.WriteLine("PASS: cutscene badges clear without unlocking others");

var noGuild = await Ranking();
Assert(noGuild.RankingDataList.Count == 0 && noGuild.UserRankingData.User != null && noGuild.UserRankingData.Rank == 0, "Without a guild the ranking is empty");
user.Guild.guildId = 7;
friend.Guild.guildId = 7;
friend.MpdDatas[83601] = new MpdData { HighScore = 30000 };
var ranked = await Ranking();
Assert(ranked.RankingDataList.Select(r => (r.Rank, r.Score)).SequenceEqual([(1, 30000), (2, 21000)]) && ranked.UserRankingData.Rank == 2 && ranked.UserRankingData.Score == 21000,
    "Guild members are ranked by best score");
var guildTitle = await Enter();
Assert(guildTitle.IsInGuild && guildTitle.UserRank == 2, "The title shows the guild rank");
Console.WriteLine("PASS: union ranking lists guild members by best score");

// Content opens on days 0, 7 and 14 of the event.
Core().ChallengeEventStartUtc[83601] = clock.Now.UtcDateTime.AddDays(-1);
await Reject(() => Finish(Run(2, score: 100, duration: 70)));
user.MpdDatas[83601].CharacterPlayCounts[2] = 1;
Assert(!(await Claim(1002)).MissionDataList.Single(m => m.MissionId == 1002).IsReceived, "Day-7 missions cannot be claimed on day 1");
await Upgrade(2);
await Reject(() => Upgrade(2)); // level 2 opens on day 7
Core().ChallengeEventStartUtc.Remove(83601);
Assert((await Finish(Run(2, score: 100, duration: 71))).CutsceneId == 4, "Once open, the magnet cart plays and opens its first cutscene");
Console.WriteLine("PASS: carts, missions and skill levels respect their open days");

// The next game day starts at the reset hour (20:00 UTC).
clock.Now = new DateTimeOffset(2026, 12, 11, 19, 59, 0, TimeSpan.Zero);
Assert((await Enter()).IsDailyRewarded, "The daily reward stays claimed until the reset hour");
clock.Now = new DateTimeOffset(2026, 12, 11, 20, 0, 0, TimeSpan.Zero);
var newDay = await Enter();
Assert(!newDay.IsDailyRewarded && newDay.DailyRewardProgress == 0 && !(await RedDot()).IsDailyRewarded, "A new day resets the daily reward");
gems = user.GetCurrencyVal(CurrencyType.FreeCash);
var partial = await Finish(Run(1, score: 1000, duration: 80));
Assert(!partial.IsDailyRewarded && partial.DailyRewardProgress == 1000 && partial.DailyReward == null, "Daily progress adds up below the target");
var complete = await Finish(Run(1, score: 600, duration: 81));
Assert(complete.IsDailyRewarded && complete.DailyRewardProgress == 1500 && user.GetCurrencyVal(CurrencyType.FreeCash) == gems + 30,
    "Reaching 1500 points across runs pays the next day's reward");
Console.WriteLine("PASS: the daily reward resets at the server reset hour and accumulates points");

ReloadSave();
var restored = await Enter();
Assert(restored.UserScore == 21000 && restored.UpgradeCoin == 17 && restored.SkillLevels[2] == 1 && restored.IsDailyRewarded &&
    restored.MissionDataList.Count(m => m.IsReceived) == 5 && restored.CutsceneDataList.Count == 4, "Progress survives the real JSON save roundtrip");
Console.WriteLine("PASS: saved progress survives reload");

// Complete the other two stories, then exercise the result view with a mix of seen and unseen scenes.
foreach (var (cart, id) in new[] { (2, 5), (2, 6), (3, 7), (3, 8), (3, 9) })
    Assert((await Finish(Run(cart, score: 100, duration: 80 + id))).CutsceneId == id, $"Expected scene {id} for cart {cart}");
seen.CutsceneIdList.Clear();
seen.CutsceneIdList.AddRange([3, 4, 5, 6, 7, 9]);
await Call<ResSetMpdCutsceneAsSeen>("/event/minigame/mpd/cutscene/set-seen", seen);
var full = await Enter();
Assert(full.CutsceneDataList.Count == 9 && full.CutsceneDataList.Single(c => c.IsNew).CutsceneId == 8,
    "All stories should be unlocked with just scene 8 unread");
gems = user.GetCurrencyVal(CurrencyType.FreeCash);
var plays = user.MpdDatas[83601].TotalPlayCount;
foreach (var (cart, id) in new[] { (1, 3), (2, 6), (3, 9) })
{
    var result = await Finish(Run(cart, score: 22000 + cart));
    Assert(result.CutsceneId == id && data.EventMPDCutsceneTable.ContainsKey(result.CutsceneId),
        $"GameOver must be able to look up a scene for cart {cart} after all stories are unlocked");
}
var lastRun = Run(3, score: 22003);
ReloadSave();
var savedState = user.MpdDatas[83601];
var savedResult = ResFinishMpd.Parser.ParseFrom(ByteString.FromBase64(savedState.LastFinishResponse!));
Assert(savedResult.CutsceneId == 9 && (await Finish(lastRun)).Equals(savedResult), "The result scene survives reload and retry");

// Older servers cached completed runs without a scene. A retry must repair only the reply.
var legacy = savedResult.Clone();
legacy.CutsceneId = 0;
savedState.LastFinishResponse = legacy.ToByteString().ToBase64();
var points = savedState.TotalScore;
Assert((await Finish(lastRun)).Equals(savedResult), "A legacy cached result must also have a valid scene on retry");
ReloadSave();
Assert(user.MpdDatas[83601].LastFinishResponse == savedResult.ToByteString().ToBase64(),
    "The repaired reply must be cached for subsequent retries");
var replayed = await Enter();
Assert(replayed.CutsceneDataList.Equals(full.CutsceneDataList) && replayed.UserScore == 22003 &&
    user.MpdDatas[83601].TotalPlayCount == plays + 3 && user.MpdDatas[83601].TotalScore == points &&
    user.GetCurrencyVal(CurrencyType.FreeCash) == gems, "Replays preserve story badges and retries cannot double count or pay");
Console.WriteLine("PASS: completed cart stories and legacy resends keep valid result scenes without changing badges or rewards");

CoreInfo Core() => (CoreInfo)typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!.GetValue(null)!;
void ReloadSave()
{
    var saved = JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(savePath))!;
    user = saved.Users.Single(u => u.ID == 1);
    typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!.SetValue(null, saved);
}
ReqFinishMpd Run(int cart, int score, int coin = 0, int fuel = 0, int duration = 60) => new()
{
    CharacterId = cart, Score = score, CoinCount = coin, FuelCount = fuel, DistanceCount = score / 10,
    EndReason = MpdEndReason.FuelExhausted, PlayDuration = duration
};
Task<ResEnterMpdTitle> Enter() => Call<ResEnterMpdTitle>("/event/minigame/mpd/enter", new ReqEnterMpdTitle());
Task<ResGetMpdRedDotData> RedDot() => Call<ResGetMpdRedDotData>("/event/minigame/mpd/red-dot", new ReqGetMpdRedDotData());
Task<ResFinishMpd> Finish(ReqFinishMpd req) => Call<ResFinishMpd>("/event/minigame/mpd/finish", req);
Task<ResUpgradeMpdSkill> Upgrade(int type) => Call<ResUpgradeMpdSkill>("/event/minigame/mpd/skill/upgrade", new ReqUpgradeMpdSkill { SkillType = type });
Task<ResGetMpdUnionRanking> Ranking() => Call<ResGetMpdUnionRanking>("/event/minigame/mpd/union-ranking", new ReqGetMpdUnionRanking());
Task<ResObtainMpdMissionReward> Claim(params int[] ids)
{
    var req = new ReqObtainMpdMissionReward();
    req.MissionIdList.AddRange(ids);
    return Call<ResObtainMpdMissionReward>("/event/minigame/mpd/mission/obtain-reward", req);
}
void Assert(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
async Task Reject(Func<Task> action)
{
    try { await action(); } catch (BadHttpRequestException e) when (e.StatusCode == 400) { return; }
    throw new Exception("FAIL: an invalid minigame request was accepted");
}
async Task<T> Call<T>(string path, IMessage request, bool authenticated = true) where T : IMessage<T>, new()
{
    var ctx = new DefaultHttpContext { RequestServices = services };
    if (authenticated) ctx.Items["UserID"] = user.ID;
    using var input = new MemoryStream(request.ToByteArray());
    using var output = new MemoryStream();
    ctx.Request.Body = input;
    ctx.Response.Body = output;
    var handler = (LobbyMessage)Activator.CreateInstance(LobbyHandler.Handlers[path].GetType())!;
    await handler.HandleAsync(ctx);
    if (ctx.Response.StatusCode >= 400) throw new BadHttpRequestException("Request rejected", ctx.Response.StatusCode);
    var response = new T();
    response.MergeFrom(output.ToArray());
    return response;
}

sealed class TestClock : TimeProvider { public DateTimeOffset Now; public override DateTimeOffset GetUtcNow() => Now; }
