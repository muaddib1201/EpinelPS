using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using EpinelPS;
using EpinelPS.Controllers.AdminPanel;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Services;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Paseto;
using Paseto.Builder;

const ulong target = 1001, other = 1002;
var liveRoot = args.FirstOrDefault(a => a.StartsWith("--probe-live-root="));
if (liveRoot != null)
{
    await ProbeLive(liveRoot["--probe-live-root=".Length..]);
    return;
}
var save = Path.Combine(AppContext.BaseDirectory, "db.json");
if (args.Contains("--verify-saved"))
{
    var saved = JObject.Parse(File.ReadAllText(save));
    var player = saved["Users"]!.Single(u => u.Value<ulong>("ID") == target)!;
    var savedActive = player["LiberateDatas"]![player.Value<int>("CurCharacterIdId").ToString()]!;
    Check(savedActive.Value<int>("ProgressPoint") == 175 && savedActive.Value<int>("Step") == 2 &&
        savedActive.Value<int>("RewardedCount") == 0 && savedActive["MissionData"]!.All(m => m.Value<int>("MissionState") == 0),
        "reset state did not survive a separate process");
    Console.WriteLine("PASS: reset missions, points and stage survive a separate process");
    return;
}

var workspace = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../../.."));
var pack = Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
foreach (var row in await data.LoadZip<EquipmentOptionRecord>("EquipmentOptionTable.json", new Progress<double>())) data.EquipmentOptionTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<ItemEquipRecord>("ItemEquipTable.json", new Progress<double>())) data.ItemEquipTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<StateEffectRecord>("StateEffectTable.json", new Progress<double>())) data.StateEffects.Add(row.Id, row);
foreach (var row in await data.LoadZip<FunctionRecord>("FunctionTable.json", new Progress<double>())) data.FunctionRecords.Add(row.Id, row);
foreach (var row in await data.LoadZip<LiberateCharacterRecord>("LiberateCharacterTable.json", new Progress<double>())) data.LiberateCharacterTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<LiberateMissionGroupRecord>("LiberateMissionGroupTable.json", new Progress<double>())) data.LiberateMissionGroupTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<LiberateMissionRecord>("LiberateMissionTable.json", new Progress<double>())) data.LiberateMissionTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<InfraCoreGradeRecord>("InfraCoreGradeTable.json", new Progress<double>())) data.InfracoreTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<DispatchBoardRecord>("DispatchBoardTable.json", new Progress<double>())) data.DispatchBoardTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<AttractiveLevelRecord>("AttractiveLevelTable.json", new Progress<double>())) data.AttractiveLevelTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<CharacterRecord>("CharacterTable.json", new Progress<double>())) data.CharacterTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<RewardRecord>("RewardTable.json", new Progress<double>()))
    if (row.Id == 3003001) data.RewardDataRecords.Add(row.Id, row);
var character = data.LiberateCharacterTable.Values.OrderBy(c => c.Id).First();
var group = data.LiberateMissionGroupTable.Values.Single(g => g.MissionStepGroup == character.MissionStepGroup && g.MissionStep == 2);
var first = new User { ID = target, InfraCoreLvl = 17, CurCharacterIdId = character.Id };
first.Characters.Add(new CharacterModel { Csn = 73001, Tid = 426001 });
first.Items.Add(new DbItemData { Isn = 73002, Csn = 73001, ItemType = 3211001, Count = 1 });
first.EquipmentAwakenings.Add(new EquipmentAwakeningData { Isn = 73002, Option = new NetEquipmentAwakeningOption { Option1Id = 7001204 } });
var second = new User { ID = other, InfraCoreLvl = 1 };
first.Currency[CurrencyType.FreeCash] = 345;
first.ResetableData.DailyMissionPoints = 40;
first.OpenLiberateTypeIdList.Add(character.TypeGroupId);
var active = new NetLiberateData { CharacterId = character.Id, Step = 2, ProgressPoint = 175, RewardedCount = character.MissionMaxClearAmount };
int slot = 1;
foreach (var mission in data.LiberateMissionTable.Values.Where(m => m.GroupId == group.DefaultMissionGroupId).Take(3))
    active.MissionData.Add(new NetLiberateMissionData { Id = slot++, MissionTid = mission.Id, LiberateCharacterId = character.Id,
        MissionState = LiberateMissionState.Rewarded, CreatedAt = DateTime.UtcNow.AddHours(-1).Ticks,
        ReceivedAt = DateTime.UtcNow.AddHours(-1).Ticks, TriggerStartAt = DateTime.UtcNow.AddHours(-1).Ticks, TriggerEndAt = DateTime.UtcNow.AddHours(23).Ticks });
first.LiberateDatas.Add(character.Id, active);
first.LiberateDatas.Add(9999, new NetLiberateData { CharacterId = 9999, Step = 4, ProgressPoint = 91, RewardedCount = 2 });
File.WriteAllText(save, JsonConvert.SerializeObject(new CoreInfo { DbVersion = 5, BondRewardLevelsMigrated = true, Users = [first, second] }));
var jsonDb = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
User Current(ulong id) => ((CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!).Users.Single(u => u.ID == id);
void Reload() => jsonDb.GetMethod("Reload")!.Invoke(null, null);

const string connection = "Data Source=liberate-reset-regression;Mode=Memory;Cache=Shared";
GameContext.InitializeOptions(connection, "sqlite");
using var sqlite = new SqliteConnection(connection);
sqlite.Open();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ApplicationName = typeof(UsersController).Assembly.GetName().Name });
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.ClearProviders();
builder.Logging.AddConsole().SetMinimumLevel(LogLevel.Error);
builder.Services.AddDbContext<GameContext>(o => o.UseSqlite(connection));
builder.Services.AddSingleton<MessengerAdminService>();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddControllersWithViews();
await using var app = builder.Build();
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<GameContext>();
    db.Database.EnsureCreated();
    db.SdkUsers.Add(new SdkUser { ID = target, IsAdmin = true, Email = "tester", PlayerName = "tester",
        PasswordHash = Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes("local-test"))).ToLowerInvariant() });
    db.Users.AddRange(new GameUser { ID = target }, new GameUser { ID = other });
    db.SaveChanges();
}
app.MapControllers();
await app.StartAsync();
var cookies = new CookieContainer();
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies }) { BaseAddress = new Uri(app.Urls.Single()) };
Check((await (await http.PostAsJsonAsync("/adminapi/login", new { username = "tester", password = "local-test" }))
    .Content.ReadFromJsonAsync<EpinelPS.Models.Admin.LoginApiResponse>())?.OK == true, "fixture login failed");
// Exercise the equipment probability form through MVC binding, persistence and reset.
const string bandsPage = "/admin/Configuration";
const string bandsUrl = "/admin/Configuration/EffectChangeBands";
var form = await http.GetStringAsync(bandsPage);
Check(form.Contains(bandsUrl) && form.Contains("EffectBands.MiddleEnd"), "equipment band editor is missing");
var bandToken = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
CoreInfo Settings() => (CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!;
async Task<HttpStatusCode> SaveBands(string lowEnd, string middleEnd, string lowRate, string midRate, string highRate, bool restore = false)
{
    using var response = await http.PostAsync(bandsUrl, new FormUrlEncodedContent([
        new("__RequestVerificationToken", bandToken), new("restoreDefaults", restore.ToString()),
        new("EffectBands.LowEnd", lowEnd), new("EffectBands.MiddleEnd", middleEnd),
        new("EffectBands.LowPercent", lowRate), new("EffectBands.MiddlePercent", midRate), new("EffectBands.HighPercent", highRate)
    ]));
    return response.StatusCode;
}
Check(await SaveBands("2","13","0.01","49.99","50") == HttpStatusCode.Redirect, "valid percent and cutoff update rejected");
Reload();
Check(Settings().EffectChangeBands is { LowEnd: 2, MiddleEnd: 13, LowPercent: 0.01m, MiddlePercent: 49.99m, HighPercent: 50m },
    "wrong band values after save and reload");
foreach (var invalid in new[] { ("5","5","60","35","5"), ("2","14","60","35","6"), ("2","15","60","35","5"), ("2","14","0.001","49.999","50") })
    Check(await SaveBands(invalid.Item1, invalid.Item2, invalid.Item3, invalid.Item4, invalid.Item5) == HttpStatusCode.OK &&
        Settings().EffectChangeBands?.MiddleEnd == 13, "invalid bands changed the saved configuration");
const string resetTiersUrl = "/admin/Configuration/ValueResetTiers";
Check(form.Contains(resetTiersUrl) && Enumerable.Range(0,15).All(i => form.Contains($"name=\"ValueResetRates[{i}]\"")),
    "all 15 tier fields must be accessible in the server configuration form");
async Task<HttpStatusCode> SaveResetRates(string[] rates, bool restore = false)
{
    var fields = rates.Select((r, i) => new KeyValuePair<string,string>($"ValueResetRates[{i}]", r)).ToList();
    fields.Add(new("__RequestVerificationToken", bandToken));
    fields.Add(new("restoreDefaults", restore.ToString()));
    using var response = await http.PostAsync(resetTiersUrl, new FormUrlEncodedContent(fields));
    return response.StatusCode;
}
var resetRates = Enumerable.Repeat("0", 15).ToArray();
resetRates[0] = "0.01";
resetRates[14] = "99.99";
Check(await SaveResetRates(resetRates) == HttpStatusCode.Redirect, "valid 15-tier table was rejected");
Reload();
Check(Settings().ValueResetTierRates is { Length: 15 } savedRates && savedRates[0] == 0.01m && savedRates[14] == 99.99m &&
    Settings().EffectChangeBands?.MiddleEnd == 13, "global tables were not persisted independently");
foreach (var bad in new[] { resetRates[..14], resetRates.Append("0").ToArray(),
    resetRates.Select((v,i) => i == 0 ? "0.50" : v).ToArray(),
    resetRates.Select((v,i) => i == 0 ? "-0.01" : v).ToArray(),
    resetRates.Select((v,i) => i == 0 ? "0.001" : v).ToArray() })
    Check(await SaveResetRates(bad) == HttpStatusCode.OK && Settings().ValueResetTierRates![14] == 99.99m,
        "invalid tier table replaced saved rates");
Check(await SaveResetRates([], true) == HttpStatusCode.Redirect, "failed to restore static tier weights");
Reload();
Check(Settings().ValueResetTierRates == null && Settings().EffectChangeBands?.MiddleEnd == 13, "restore affected another setting");
Console.WriteLine("PASS: all 15 value-reset probabilities save, validate, survive reload and restore independently");

Check(await SaveBands("x","x","x","x","x",restore:true) == HttpStatusCode.Redirect, "restore should ignore invalid edits");
Reload();
Check(Settings().EffectChangeBands == null, "restore did not return to the static game rates");
Console.WriteLine("PASS: web admin equipment bands validate, persist decimals, and restore defaults");

var html = await http.GetStringAsync($"/admin/Users/Modify/{target}");
// The overload editor renders client-side, so check its page hook and the data it loads for the worn armor.
var gearUrl = $"/admin/Users/Equipment/{target}";
Check(html.Contains($"data-url=\"{gearUrl}\"") && Regex.IsMatch(html, "<section id=\"ol-editor\"[\\s\\S]*?href=\"/admin/Configuration\""),
    "modify page has no overload editor or server settings shortcut for this player");
var gearCatalog = JObject.Parse(await http.GetStringAsync(gearUrl + "?lang=zh"));
var gearView = JObject.Parse(await http.GetStringAsync(gearUrl + "/73001"));
var armor = gearView["slots"]!.Single(s => s.Value<int>("tid") == 3211001);
var critDamage = gearCatalog["effects"]!.Single(e => e.Value<int>("id") == 7001204);
Check(armor.Value<int>("slot") == 1 && armor.Value<bool>("overload") && armor["effects"]!.Values<int>().SequenceEqual([7001204, 0, 0]) &&
    critDamage.Value<int>("group") == 100800 && gearCatalog["characters"]!.Single(c => c.Value<int>("csn") == 73001).Value<int>("count") == 1,
    "overload editor did not return the worn armor's critical damage effect: " + armor + critDamage);
Console.WriteLine("PASS: overload editor loads the worn armor's selected effect and links the server settings");
var token = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
var path = $"/admin/Users/ResetLiberate/{target}";
Check(token.Length > 0 && Regex.IsMatch(html, $"<form\\b[^>]*action=\"{path}\""), "modify page has no independent liberation reset button");
Console.WriteLine("PASS: authenticated modify page exposes a separate liberation reset form");
Task<HttpResponseMessage> Post(ulong id) => http.PostAsync($"/admin/Users/ResetLiberate/{id}", new FormUrlEncodedContent([new("__RequestVerificationToken", token)]));
var otherSnapshot = JToken.FromObject(Current(other));
var before = JToken.FromObject(Current(target));
var anonymousCookies = new CookieContainer();
foreach (Cookie cookie in cookies.GetCookies(http.BaseAddress))
    if (cookie.Name != "token") anonymousCookies.Add(http.BaseAddress, new Cookie(cookie.Name, cookie.Value));
using var anonymous = new HttpClient(new HttpClientHandler { CookieContainer = anonymousCookies }) { BaseAddress = http.BaseAddress };
Check((await anonymous.PostAsync(path, new FormUrlEncodedContent([new("__RequestVerificationToken", token)]))).StatusCode == HttpStatusCode.Unauthorized,
    "unauthenticated request reset liberation");
Check((await http.PostAsync(path, null)).StatusCode == HttpStatusCode.BadRequest, "tokenless reset accepted");
Check((await http.GetAsync(path)).StatusCode == HttpStatusCode.MethodNotAllowed, "GET reset accepted");
Check((await Post(99999)).StatusCode == HttpStatusCode.NotFound, "unknown player accepted");
Check(JToken.DeepEquals(before, JToken.FromObject(Current(target))), "rejected request changed the player");
Console.WriteLine("PASS: authentication, forgery protection, POST-only and account checks prevent unintended resets");

Directory.CreateDirectory(save + ".tmp");
try
{
    Check((await Post(target)).StatusCode == HttpStatusCode.InternalServerError, "failed save reported success");
    Check(JToken.DeepEquals(before, JToken.FromObject(Current(target))), "failed save left a partial reset");
}
finally { Directory.Delete(save + ".tmp"); }
Console.WriteLine("PASS: a failed disk save rolls the reset back");

async Task Reset()
{
    var response = await Post(target);
    Check(response.IsSuccessStatusCode, "reset failed (HTTP " + (int)response.StatusCode + "): " + await response.Content.ReadAsStringAsync());
    var result = JObject.Parse(await response.Content.ReadAsStringAsync());
    Check(result.Value<int>("missionCount") == 3 && result.Value<int>("characterId") == character.Id, "reset returned an invalid batch");
}
var resetStart = DateTime.UtcNow.Ticks;
await Reset();
await Reset();
Reload();
var refreshed = Current(target).LiberateDatas[character.Id];
Check(refreshed.RewardedCount == 0 && refreshed.MissionData.Count == 3 &&
    refreshed.MissionData.All(m => m.MissionState == LiberateMissionState.Running && m.LiberateCharacterId == character.Id &&
        m.CreatedAt >= resetStart && m.TriggerStartAt >= resetStart && m.TriggerEndAt > m.TriggerStartAt &&
        data.LiberateMissionTable[m.MissionTid].GroupId == group.DefaultMissionGroupId), "reset did not create a fresh current-stage mission batch");
var expected = (JObject)before.DeepClone();
expected["LiberateDatas"]![character.Id.ToString()]!["RewardedCount"] = 0;
expected["LiberateDatas"]![character.Id.ToString()]!["MissionData"] = JToken.FromObject(refreshed.MissionData);
Check(JToken.DeepEquals(expected, JToken.FromObject(Current(target))), "reset changed progress, stage, another character, currency or daily missions");
Check(JToken.DeepEquals(otherSnapshot, JToken.FromObject(Current(other))), "reset changed another account");
var client = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
Check(client.LiberateData.Equals(refreshed), "client read does not expose refreshed missions");
var progress = await Send<ResGetLiberateProgressList>("/liberate/getprogresslist", new ReqGetLiberateProgressList());
Check(progress.LiberateProgressData.Single(p => p.CharacterId == character.Id).ProgressPoint == 175,
    "client progress list changed accumulated points");
Console.WriteLine("PASS: repeated resets persist three running tasks, preserve earned progress and appear in client reads");

Task<ResGetLiberateData> blockedRead;
bool readWhileLocked;
using (var started = new ManualResetEventSlim())
{
    lock (Current(target))
    {
        blockedRead = Task.Run(async () => { started.Set(); return await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData()); });
        Check(started.Wait(TimeSpan.FromSeconds(5)), "reader task did not start");
        readWhileLocked = blockedRead.Wait(TimeSpan.FromMilliseconds(500));
    }
}
await blockedRead;
Check(!readWhileLocked, "lobby liberation reads bypass the reset's user lock and can observe a partially replaced mission list");
await Task.WhenAll(Enumerable.Range(0, 12).Select(async _ =>
{
    var reading = Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
    await Reset();
    Check((await reading).LiberateData.MissionData.Count == 3, "overlapping read returned an incomplete mission packet");
}));
Console.WriteLine("PASS: a lobby read waits until the administrator's mission update is complete");

var pointBefore = refreshed.ProgressPoint;
var missionToComplete = refreshed.MissionData.First();
var expectedPoint = data.LiberateMissionTable[missionToComplete.MissionTid].MissionPointValue;
var complete = await Send<ResCompleteLiberateMission>("/liberate/completemission", new ReqCompleteLiberateMission { MissionId = missionToComplete.Id });
Check(complete.Data.ProgressPoint == pointBefore + expectedPoint && complete.Data.RewardedCount == 1,
    "new mission did not add its configured liberation points");
await Reset();
Check(Current(target).LiberateDatas[character.Id].ProgressPoint == pointBefore + expectedPoint, "a later reset erased earned points");
Console.WriteLine("PASS: a refreshed mission earns points and the next reset retains them");

var current = Current(target);
var curId = current.CurCharacterIdId;
current.CurCharacterIdId = 0;
Check((await Post(target)).StatusCode == HttpStatusCode.Conflict, "reset accepted no active character");
current.CurCharacterIdId = curId;
current.LiberateDatas[curId].IsCompleted = true;
Check((await Post(target)).StatusCode == HttpStatusCode.Conflict, "reset reopened a completed character");
current.LiberateDatas[curId].IsCompleted = false;
var originalStep = current.LiberateDatas[curId].Step;
current.LiberateDatas[curId].Step = 999;
Check((await Post(target)).StatusCode == HttpStatusCode.Conflict, "missing stage configuration accepted");
current.LiberateDatas[curId].Step = originalStep;
Console.WriteLine("PASS: absent, completed and unconfigured liberation states return clear failures");

current.LiberateDatas[curId].MissionData.Clear();
await Reset();
Check(current.LiberateDatas[curId].MissionData.Count == 3, "empty legacy mission list could not refill");
current.LiberateDatas[curId].ProgressPoint = 175;
await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Reset()));
Reload();
Check(Current(target).LiberateDatas[curId].RewardedCount == 0 && Current(target).LiberateDatas[curId].MissionData.Count == 3,
    "overlapping resets corrupted the batch");
Check(JToken.DeepEquals(otherSnapshot, JToken.FromObject(Current(other))), "overlapping resets changed another player");
Console.WriteLine("PASS: empty legacy lists and overlapping button requests remain usable");
int refreshChecks = await VerifyDailyRefresh();
Console.WriteLine($"LiberateReset: {8 + refreshChecks} PASS, 0 FAIL");

async Task<int> VerifyDailyRefresh()
{
    var baseline = JToken.FromObject(Current(target));
    var definition = data.LiberateCharacterTable[2];
    var finalGroup = data.LiberateMissionGroupTable.Values.Single(g => g.MissionStepGroup == definition.MissionStepGroup && g.MissionStep == 5);
    var resetPool = data.LiberateMissionTable.Values.Where(m => m.GroupId == finalGroup.ResetMissionGroupId).OrderBy(m => m.Id).ToArray();
    Check(resetPool.Length == 39, "real Quency fixture does not contain the reported 39-task reset pool");
    var failures = new List<string>();
    int passed = 0;
    // The game day starts at the server reset hour (04:00 UTC+8), the same boundary the client counts down to.
    DateTime DayStart()
    {
        int reset = ((CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!).ResetHourUtcTime;
        return DateTime.UtcNow.AddHours(-reset).Date.AddHours(reset);
    }
    DateTime Today() => new(Math.Max(DayStart().Ticks, DateTime.UtcNow.AddHours(-1).Ticks), DateTimeKind.Utc);

    User Setup(bool completed, int count, DateTime created)
    {
        var core = (CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!;
        var user = baseline.ToObject<User>()!;
        user.CurCharacterIdId = 2;
        user.Characters.Add(new CharacterModel { Csn = 5555001, Tid = 140201, Level = 1, Skill1Lvl = 1, Skill2Lvl = 1, UltimateLevel = 1 });
        user.BondInfo.Add(new() { NameCode = 5078, Lv = 1 });
        var lib = new NetLiberateData { CharacterId = 2, Step = 5, ProgressPoint = completed ? 1450 : 1430,
            IsCompleted = completed, RewardedCount = count == 0 ? 0 : 1 };
        for (int i = 0; i < count; i++)
            lib.MissionData.Add(new NetLiberateMissionData { Id = i + 1, MissionTid = resetPool[i].Id, LiberateCharacterId = 2,
                MissionState = i == 1 ? LiberateMissionState.Rewarded : LiberateMissionState.Running,
                CreatedAt = created.Ticks, ReceivedAt = created.Ticks, TriggerStartAt = created.Ticks, TriggerEndAt = created.AddHours(24).Ticks });
        if (count == 39) lib.MissionData[0].MissionTid = resetPool[^1].Id;
        user.LiberateDatas[2] = lib;
        core.Users[core.Users.FindIndex(u => u.ID == target)] = user;
        jsonDb.GetMethod("Save")!.Invoke(null, null);
        return user;
    }

    async Task Case(string name, Func<Task> run)
    {
        try { await run(); passed++; Console.WriteLine("PASS: " + name); }
        catch (Exception error) { failures.Add(name + ": " + error.Message); Console.WriteLine("FAIL: " + failures[^1]); }
    }

    await Case("expired refreshed missions regenerate three tasks from Quency's default daily group", async () =>
    {
        var user = Setup(false, 3, DateTime.UtcNow.AddHours(-48));
        var beforeRead = JToken.FromObject(user);
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.MissionData.Count == 3, "expired reset-pool tasks expanded into the 39-entry candidate pool");
        Check(result.LiberateData.MissionData.All(m => data.LiberateMissionTable[m.MissionTid].GroupId == finalGroup.DefaultMissionGroupId),
            "daily refresh retained a reset-pool group instead of the stage's default group");
        var expectedRead = beforeRead.DeepClone();
        expectedRead["LiberateDatas"]!["2"]!["MissionData"] = JToken.FromObject(result.LiberateData.MissionData);
        expectedRead["LiberateDatas"]!["2"]!["RewardedCount"] = 0;
        Check(JToken.DeepEquals(expectedRead, JToken.FromObject(Current(target))), "daily refresh changed character, bond, points, stage or wallet");
    });

    await Case("missions issued just before the daily reset refresh at the reset, not 24 hours later", async () =>
    {
        var user = Setup(false, 3, DayStart().AddSeconds(-1));
        user.LiberateDatas[2].RewardedCount = data.LiberateCharacterTable[2].MissionMaxClearAmount;
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.RewardedCount == 0 && result.LiberateData.MissionData.All(m => m.MissionState == LiberateMissionState.Running &&
            m.CreatedAt >= DayStart().Ticks), "yesterday's missions and daily count survived the reset");
        Check(result.LiberateData.ProgressPoint == 1430 && result.LiberateData.Step == 5, "daily reset changed points or stage");
        Check(result.LiberateData.MissionData.All(m => m.TriggerEndAt == DayStart().AddDays(1).Ticks), "missions do not end at the next daily reset");
        var again = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(again.LiberateData.Equals(result.LiberateData), "a second read on the same day rerolled the missions");
    });

    await Case("missions issued exactly at the daily reset stay for the whole day", async () =>
    {
        var before = JToken.FromObject(Setup(false, 3, DayStart()));
        await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(JToken.DeepEquals(before, JToken.FromObject(Current(target))), "today's missions were refreshed twice");
    });

    await Case("claiming yesterday's mission after the reset pays nothing and returns today's missions", async () =>
    {
        Setup(false, 3, DayStart().AddSeconds(-1));
        var reply = await Send<ResCompleteLiberateMission>("/liberate/completemission", new ReqCompleteLiberateMission { MissionId = 1 });
        Check(reply.Error == LiberateDataExpiredError.Expired && reply.Data.ProgressPoint == 1430 && reply.Data.RewardedCount == 0 &&
            reply.Data.MissionData.Count == 3 && reply.Data.MissionData.All(m => m.MissionState == LiberateMissionState.Running && m.CreatedAt >= DayStart().Ticks),
            "stale claim paid points or kept yesterday's missions");
    });

    await Case("swapping missions on a screen left open past the reset cannot keep yesterday's count", async () =>
    {
        var user = Setup(false, 3, DayStart().AddSeconds(-1));
        user.LiberateDatas[2].RewardedCount = data.LiberateCharacterTable[2].MissionMaxClearAmount;
        for (int slot = 1; slot <= 3; slot++)
            await Send<ResResetLiberateMission>("/liberate/resetmission", new ReqResetLiberateMission { MissionId = slot });
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.RewardedCount == 0 && result.LiberateData.MissionData.Count == 3 && result.LiberateData.ProgressPoint == 1430,
            "swapping every slot hid the daily reset");
    });

    await Case("each mission pays its own points whichever slot it is in", async () =>
    {
        var user = Setup(false, 3, Today());
        user.LiberateDatas[2].RewardedCount = 0;
        var worth = new[] { 30, 30, 10 };
        for (int i = 0; i < 3; i++)
        {
            user.LiberateDatas[2].MissionData[i].MissionTid = resetPool.First(m => m.MissionPointValue == worth[i]).Id;
            user.LiberateDatas[2].MissionData[i].MissionState = LiberateMissionState.Running;
        }
        int points = 1430;
        for (int slot = 1; slot <= 3; slot++)
        {
            var reply = await Send<ResCompleteLiberateMission>("/liberate/completemission", new ReqCompleteLiberateMission { MissionId = slot });
            points += worth[slot - 1];
            Check(reply.Data.ProgressPoint == points && reply.Data.RewardedCount == slot,
                $"slot {slot} paid {reply.Data.ProgressPoint - points + worth[slot - 1]} points for a {worth[slot - 1]} point mission");
        }
    });

    await Case("swapping a mission today changes only that slot and ends at the same reset", async () =>
    {
        var user = Setup(false, 3, Today());
        var kept = user.LiberateDatas[2].MissionData.Skip(1).Select(m => m.Clone()).ToArray();
        var reply = await Send<ResResetLiberateMission>("/liberate/resetmission", new ReqResetLiberateMission { MissionId = 1 });
        Check(reply.Error == LiberateDataExpiredError.Success && reply.Data.RewardedCount == 1 && reply.Data.MissionData.Skip(1).SequenceEqual(kept) &&
            reply.Data.MissionData[0].TriggerEndAt == DayStart().AddDays(1).Ticks, "swap changed another slot, the count or the reset time");
    });

    await Case("refreshing the first slot cannot postpone the expiry of the other daily slots", async () =>
    {
        var user = Setup(false, 3, DateTime.UtcNow.AddHours(-48));
        var firstSlot = user.LiberateDatas[2].MissionData[0];
        firstSlot.CreatedAt = firstSlot.ReceivedAt = firstSlot.TriggerStartAt = DateTime.UtcNow.Ticks;
        firstSlot.TriggerEndAt = DateTime.UtcNow.AddHours(24).Ticks;
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.MissionData.Count == 3 && result.LiberateData.RewardedCount == 0 &&
            result.LiberateData.MissionData.All(m => data.LiberateMissionTable[m.MissionTid].GroupId == finalGroup.DefaultMissionGroupId),
            "a fresh first slot hid the expired daily slots");
    });

    await Case("an empty legacy daily list returns three missions without indexing an absent first slot", async () =>
    {
        Setup(false, 0, DateTime.UtcNow);
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.MissionData.Count == 3 && result.LiberateData.ProgressPoint == 1430 && result.LiberateData.Step == 5,
            "empty-list recovery erased progress or returned an invalid batch");
    });

    await Case("an unfinished oversized list retains its three displayed slots and earned count", async () =>
    {
        var user = Setup(false, 39, Today());
        var expectedRead = JToken.FromObject(user);
        expectedRead["LiberateDatas"]!["2"]!["MissionData"] = JToken.FromObject(user.LiberateDatas[2].MissionData.Take(3));
        await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(JToken.DeepEquals(expectedRead, JToken.FromObject(Current(target))), "oversized-list recovery rerolled earned or displayed tasks");
    });

    await Case("completed empty-list recovery preserves the completed flag, count and all rewards", async () =>
    {
        var user = Setup(true, 0, DateTime.UtcNow);
        user.LiberateDatas[2].RewardedCount = 1;
        var expectedRead = JToken.FromObject(user);
        var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(result.LiberateData.MissionData.Count == 3, "completed empty list did not recover three UI slots");
        expectedRead["LiberateDatas"]!["2"]!["MissionData"] = JToken.FromObject(result.LiberateData.MissionData);
        Check(JToken.DeepEquals(expectedRead, JToken.FromObject(Current(target))), "completed empty-list recovery changed completed progress or rewards");
    });

    foreach (int hours in new[] { 0, -48 })
        await Case($"completed liberation trims a 39-task list while preserving claimed slots ({hours}h)", async () =>
        {
            var user = Setup(true, 39, hours == 0 ? Today() : DateTime.UtcNow.AddHours(hours));
            var expectedRead = JToken.FromObject(user);
            expectedRead["LiberateDatas"]!["2"]!["MissionData"] = JToken.FromObject(user.LiberateDatas[2].MissionData.Take(3));
            var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
            Check(result.LiberateData.MissionData.Count == 3, "completed liberation still exposes 39 tasks");
            Check(JToken.DeepEquals(expectedRead, JToken.FromObject(Current(target))), "completed repair changed points, reward count, ownership or claimed task metadata");
            await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
            Reload();
            Check(JToken.DeepEquals(expectedRead, JToken.FromObject(Current(target))), "repeated or persisted completed reads renewed claimed tasks");
        });

    await Case("a failed legacy-list save restores the entire previous liberation state", async () =>
    {
        var beforeRead = JToken.FromObject(Setup(true, 39, Today()));
        Directory.CreateDirectory(save + ".tmp");
        bool failed = false;
        try { await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { failed = true; }
        finally { Directory.Delete(save + ".tmp"); }
        Check(failed, "blocked save did not fail");
        Check(JToken.DeepEquals(beforeRead, JToken.FromObject(Current(target))), "failed normalization left an in-memory partial repair");
    });

    await Case("a valid fresh mixed daily/reset list is not rerolled on read", async () =>
    {
        var user = Setup(false, 3, Today());
        var daily = data.LiberateMissionTable.Values.First(m => m.GroupId == finalGroup.DefaultMissionGroupId);
        user.LiberateDatas[2].MissionData[0].MissionTid = daily.Id;
        var beforeRead = JToken.FromObject(user);
        await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
        Check(JToken.DeepEquals(beforeRead, JToken.FromObject(Current(target))), "normal reading rerolled legitimate mixed tasks");
    });

    foreach (bool completed in new[] { false, true })
        await Case($"legitimate repeated task types preserve both slot records (completed={completed})", async () =>
        {
            var user = Setup(completed, 3, Today());
            user.LiberateDatas[2].MissionData[2].MissionTid = user.LiberateDatas[2].MissionData[1].MissionTid;
            user.LiberateDatas[2].MissionData[2].MissionState = LiberateMissionState.Rewarded;
            user.LiberateDatas[2].RewardedCount = 2;
            var beforeRead = JToken.FromObject(user);
            await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
            Check(JToken.DeepEquals(beforeRead, JToken.FromObject(Current(target))), "a legitimate repeated task type lost its original slot state");
        });

    await Case("filling a missing first slot preserves a claimed later slot of the same task type", async () =>
    {
        var user = Setup(false, 3, Today());
        var dailyRows = data.LiberateMissionTable.Values.Where(m => m.GroupId == finalGroup.DefaultMissionGroupId).OrderBy(m => m.Id).ToArray();
        var selected = dailyRows[0].SubGroupId;
        var removed = dailyRows.Where(m => m.SubGroupId != selected).ToArray();
        user.LiberateDatas[2].MissionData.RemoveAt(0);
        user.LiberateDatas[2].MissionData[0].MissionTid = dailyRows[0].Id;
        var claimed = user.LiberateDatas[2].MissionData[0].Clone();
        var last = user.LiberateDatas[2].MissionData[1].Clone();
        try
        {
            foreach (var row in removed) data.LiberateMissionTable.Remove(row.Id);
            var result = await Send<ResGetLiberateData>("/liberate/get", new ReqGetLiberateData());
            Check(result.LiberateData.MissionData.Count == 3 && result.LiberateData.MissionData[1].Equals(claimed) &&
                result.LiberateData.MissionData[2].Equals(last), "filling an earlier slot replaced a retained later slot");
            Check(result.LiberateData.ProgressPoint == 1430 && result.LiberateData.RewardedCount == 1,
                "partial recovery changed progress or claim count");
        }
        finally { foreach (var row in removed) data.LiberateMissionTable[row.Id] = row; }
    });

    await Case("retrying a completed final reward never grants another character copy", async () =>
    {
        var beforeClaim = JToken.FromObject(Setup(true, 3, Today()));
        var result = await Send<ResObtainLiberateStepReward>("/liberate/obtainstepreward", new ReqObtainLiberateStepReward());
        Check(JToken.DeepEquals(beforeClaim, JToken.FromObject(Current(target))), "completed reward retry granted another copy or changed the save");
        Check(result.Reward == null || result.Reward.Character.Count == 0 && result.Reward.Item.Count == 0 && result.Reward.Currency.Count == 0,
            "completed reward retry returned another grant");
    });

    await Case("a mission retry cannot modify a completed liberation's retained progress", async () =>
    {
        var beforeClaim = JToken.FromObject(Setup(true, 3, Today()));
        await Send<ResCompleteLiberateMission>("/liberate/completemission", new ReqCompleteLiberateMission { MissionId = 1 });
        Check(JToken.DeepEquals(beforeClaim, JToken.FromObject(Current(target))), "completed mission retry changed retained points or claim count");
    });

    var core = (CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!;
    core.Users[core.Users.FindIndex(u => u.ID == target)] = baseline.ToObject<User>()!;
    jsonDb.GetMethod("Save")!.Invoke(null, null);
    Check(JToken.DeepEquals(otherSnapshot, JToken.FromObject(Current(other))), "refresh tests changed another account");
    if (failures.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, failures));
    return passed;
}

async Task<T> Send<T>(string route, IMessage body) where T : IMessage<T>, new()
{
    using var scope = app.Services.CreateScope();
    var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    context.Items["UserID"] = target;
    context.Request.Path = "/v1" + route;
    context.Request.Body = new MemoryStream(body.ToByteArray());
    context.Response.Body = new MemoryStream();
    await LobbyHandler.DispatchSingle(context);
    var result = new T();
    result.MergeFrom(((MemoryStream)context.Response.Body).ToArray());
    return result;
}
static void Check(bool ok, string reason)
{
    if (!ok) throw new InvalidOperationException(reason);
}

static async Task ProbeLive(string root)
{
    var runtime = Path.Combine(root, "Server and Server selector");
    var saved = JObject.Parse(File.ReadAllText(Path.Combine(runtime, "db.json")));
    ulong adminId;
    using (var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(runtime, "epinelps.db"), Mode = SqliteOpenMode.ReadOnly }.ToString()))
    {
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT ID FROM SdkUsers WHERE IsAdmin = 1 LIMIT 1";
        adminId = Convert.ToUInt64(command.ExecuteScalar() ?? throw new InvalidOperationException("No local administrator"));
    }
    string auth = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
        .WithKey(Convert.FromBase64String(saved.Value<string>("LauncherTokenKey")!), Encryption.SymmetricKey)
        .AddClaim("userId", adminId).IssuedAt(DateTime.UtcNow).Expiration(DateTime.UtcNow.AddMinutes(5)).Encode();
    var cookies = new CookieContainer();
    var address = new Uri("https://127.0.0.1");
    cookies.Add(address, new Cookie("token", auth));
    using var http = new HttpClient(new HttpClientHandler { UseProxy = false, CookieContainer = cookies, AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator }) { BaseAddress = address };
    const ulong player = 1552239268;
    var html = await http.GetStringAsync($"/admin/Users/Modify/{player}");
    Check(Regex.IsMatch(html, $"<form\\b[^>]*action=\"/admin/Users/ResetLiberate/{player}\""), "live page has no liberation reset form");
    Check(html.Contains("id=\"liberateResetStatus\"") && html.Contains("users.modify.resetLiberate"), "live form has no status/button label");
    Check((await http.GetAsync($"/admin/Users/ResetLiberate/{player}")).StatusCode == HttpStatusCode.MethodNotAllowed,
        "live reset endpoint is absent or permits GET mutation");
    foreach (var language in new[] { "zh", "en", "ja", "ko" })
    {
        var translation = JObject.Parse(await http.GetStringAsync($"/admin/assets/i18n/{language}.json"));
        Check(!string.IsNullOrWhiteSpace(translation["users"]?["modify"]?.Value<string>("resetLiberate")), "live translation missing: " + language);
    }
    Console.WriteLine("PASS: live authenticated account page exposes the Liberation reset button, status and four translations");
    Console.WriteLine("PASS: live reset endpoint requires POST; no player reset was submitted");

    var savedPlayer = saved["Users"]!.Single(u => u.Value<ulong>("ID") == player)!;
    var activeId = savedPlayer.Value<int>("CurCharacterIdId");
    var expectedLiberation = savedPlayer["LiberateDatas"]![activeId.ToString()]!.ToObject<NetLiberateData>()!;
    string playerAuth = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
        .WithKey(Convert.FromBase64String(saved.Value<string>("LauncherTokenKey")!), Encryption.SymmetricKey)
        .AddClaim("userId", player).IssuedAt(DateTime.UtcNow).Expiration(DateTime.UtcNow.AddMinutes(5)).Encode();
    http.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", playerAuth);
    using var body = new ByteArrayContent(new ReqGetLiberateData().ToByteArray());
    body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream+protobuf");
    using var packetResponse = await http.PostAsync("/v1/liberate/get", body);
    packetResponse.EnsureSuccessStatusCode();
    var packet = ResGetLiberateData.Parser.ParseFrom(await packetResponse.Content.ReadAsByteArrayAsync());
    Check(packet.LiberateData != null && packet.LiberateData.MissionData.Count == 3 && packet.LiberateData.Equals(expectedLiberation),
        "live client packet does not preserve the repaired three-slot liberation state");
    var afterRead = JObject.Parse(File.ReadAllText(Path.Combine(runtime, "db.json")));
    Check(JToken.DeepEquals(saved, afterRead), "read-only live protocol verification changed the save");
    Console.WriteLine("PASS: live protobuf read returns three unchanged missions with the saved progress and completion status");
}
