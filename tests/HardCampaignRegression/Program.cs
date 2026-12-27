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
using EpinelPS.LobbyServer.Stage;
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
using Newtonsoft.Json.Linq;

const ulong target = 1001, other = 1002;

var workspace = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../../../.."));
var pack = Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());

var player = new User { ID = target, LastHardStageCleared = 7003014, LastNormalStageCleared = 6005026,
    LastReset = DateTime.UtcNow, LastWeeklyReset = DateTime.UtcNow };
player.MainQuestData[21] = true;
var map = data.ChapterCampaignData[3].HardFieldId!;
player.FieldInfoNew[map] = new FieldInfoNew { CompletedStages = [7003014] };
player.ResetableData.SupportCharacterUsedCounts[1] = new() { [10820401] = 1 };
var jsonDb = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
var instance = jsonDb.GetProperty("Instance")!;
var state = (CoreInfo)instance.GetValue(null)!;
state.Users = [player, new User { ID = other }];
jsonDb.GetMethod("Save")!.Invoke(null, null);
User Current(ulong id = target) => ((CoreInfo)instance.GetValue(null)!).Users.Single(u => u.ID == id);
void Reload() => jsonDb.GetMethod("Reload")!.Invoke(null, null);
string password = Guid.NewGuid().ToString("N");

const string connection = "Data Source=hard-campaign-regression;Mode=Memory;Cache=Shared";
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
        PasswordHash = Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(password))).ToLowerInvariant() });
    db.Users.AddRange(new GameUser { ID = target }, new GameUser { ID = other });
    db.SaveChanges();
}
app.MapControllers();
await app.StartAsync();
var cookies = new CookieContainer();
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, CookieContainer = cookies }) { BaseAddress = new Uri(app.Urls.Single()) };
Check((await (await http.PostAsJsonAsync("/adminapi/login", new { username = "tester", password }))
    .Content.ReadFromJsonAsync<EpinelPS.Models.Admin.LoginApiResponse>())?.OK == true, "fixture login failed");

const string path = "/admin/Users/HardQuickBattle/1001";
var html = await http.GetStringAsync($"/admin/Users/Modify/{target}");
var form = Regex.Match(html, @"<form\b[^>]*id=""hardBattleForm""[\s\S]*?</form>").Value;
Check(form.Contains($"action=\"{path}\"") && form.Contains("hardBattleStage") && form.Contains("hardToBoss"), "missing hard quick battle form");
string token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
Check(token.Length > 0, "missing anti-forgery token");
async Task<JObject> Preview() => JObject.Parse(await http.GetStringAsync(path));
async Task<HttpStatusCode> Submit(int stage, string? csrf = null)
{
    using var response = await http.PostAsync(path, new FormUrlEncodedContent([
        new("__RequestVerificationToken", csrf ?? token), new("stageId", stage.ToString())]));
    return response.StatusCode;
}
async Task<HttpStatusCode> ToBoss(int stage)
{
    using var response = await http.PostAsync(path, new FormUrlEncodedContent([
        new("__RequestVerificationToken", token), new("stageId", stage.ToString()), new("toBoss", "true")]));
    return response.StatusCode;
}
using var anon = new HttpClient { BaseAddress = http.BaseAddress };
Check((await anon.GetAsync(path)).StatusCode == HttpStatusCode.Unauthorized, "anonymous access");
Check(await Submit(7003015, "") == HttpStatusCode.BadRequest, "missing CSRF accepted");
var preview = (await Preview())["next"]!;
Check(preview.Value<int>("stageId") == 7003015 && preview.Value<string>("label") == "3-15" &&
    !preview.Value<bool>("boss"), "wrong target");
foreach (int invalid in new[] { 7003014, 7003016, 7003017, 7004001, 6003015, 8000001, 0 })
    Check(await Submit(invalid) == HttpStatusCode.Conflict, $"accepted invalid stage {invalid}");
Check(Current().LastHardStageCleared == 7003014 && Current().OutpostBattleLevel.Exp == 0, "preview or rejected POST mutated progress");
Console.WriteLine("PASS: authenticated preview, CSRF and strict one-stage targeting");

var result = await Task.WhenAll(Submit(7003015), Submit(7003015));
Check(result.Count(r => r == HttpStatusCode.OK) == 1 && result.Count(r => r == HttpStatusCode.Conflict) == 1, "double award");
Reload();
var after = Current();
Check(after.LastHardStageCleared == 7003015 && after.LastNormalStageCleared == 6005026 &&
    after.LastClearedDifficulty == (int)ChapterMod.Hard && after.OutpostBattleLevel.Exp == 1 &&
    after.FieldInfoNew[map].CompletedStages.SequenceEqual(new[] { 7003014, 7003015 }) &&
    after.Currency.GetValueOrDefault(CurrencyType.CharacterExp) > 0 &&
    after.ResetableData.SupportCharacterUsedCounts[1][10820401] == 1 && Current(other).LastHardStageCleared == 0, "wrong saved state");
var currency = after.Currency[CurrencyType.CharacterExp];
Check(await Submit(7003015) == HttpStatusCode.Conflict, "stale replay accepted");
var boss = (await Preview())["next"]!;
Check(boss.Value<bool>("boss") && boss.Value<string>("label") == "3-16" &&
    await Submit(7003016) == HttpStatusCode.Conflict, "boss did not block quick battle");
await Send(new ClearStage(), new ReqClearStage { StageId = 7003015, BattleResult = 1, TeamNumber = 1 });
await Send(new FastClear(), new ReqFastClearCampaignStage { CampaignStageId = 7003015 });
await Send(new FastClear(), new ReqFastClearCampaignStage { CampaignStageId = 7003016 });
Reload();
Check(Current().Currency[CurrencyType.CharacterExp] == currency && Current().OutpostBattleLevel.Exp == 1 &&
    !Current().IsStageCompleted(7003016), "late battle replay or boss skip");
using (var db = GameContext.CreateNew())
    Check(db.Triggers.Count(t => t.UserId == target && t.Type == Trigger.CampaignClear && t.ConditionId == 7003015) == 1, "mission replay");
Console.WriteLine("PASS: concurrent clicks, rewards, mission, outpost, support, account isolation and late game results");

await Send(new ClearStage(), new ReqClearStage { StageId = 7003016, BattleResult = 0, TeamNumber = 1 });
Check((await Preview())["next"]!.Value<bool>("boss"), "lost battle passed boss");
await Send(new ClearStage(), new ReqClearStage { StageId = 7003016, BattleResult = 1, TeamNumber = 1 });
Reload();
Check((await Preview())["next"]!.Value<string>("label") == "4-1", "extra stage or wrong next chapter");
Check(await Submit(7004001) == HttpStatusCode.OK && await Submit(7004001) == HttpStatusCode.Conflict &&
    (await Preview())["next"]!.Value<string>("label") == "4-2", "stale click advanced twice");
// Start partway into a chapter, then simulate a missing reward in the middle of a batch.
var partial = (await Preview())["next"]!;
int remaining = partial.Value<int>("remaining");
Check(remaining > 2 && await ToBoss(7004001) == HttpStatusCode.Conflict, "accepted stale batch");
long Outpost() => Current().OutpostBattleLevel.Level * 5L + Current().OutpostBattleLevel.Exp;
long oldOutpost = Outpost();
long oldExp = Current().Currency[CurrencyType.CharacterExp];
var broken = data.StageDataRecords[7004003];
int reward = broken.RewardId;
try
{
    broken.RewardId = -1;
    Check(await ToBoss(7004002) == HttpStatusCode.InternalServerError, "missing reward did not abort");
}
finally { broken.RewardId = reward; }
Check(!Current().IsStageCompleted(7004002) && Outpost() == oldOutpost &&
    Current().Currency[CurrencyType.CharacterExp] == oldExp, "partial batch left in memory");
Reload();
Check(Current().LastHardStageCleared == 7004001 && !Current().IsStageCompleted(7004002) &&
    Outpost() == oldOutpost && Current().Currency[CurrencyType.CharacterExp] == oldExp, "partial batch saved");
using (var db = GameContext.CreateNew())
    Check(!db.Triggers.Any(t => t.UserId == target && t.Type == Trigger.CampaignClear && t.ConditionId == 7004002),
        "partial batch published triggers");
Console.WriteLine("PASS: missing reward rolls back the whole batch, including pending triggers");

var race = await Task.WhenAll(ToBoss(7004002), ToBoss(7004002));
Check(race.Count(r => r == HttpStatusCode.OK) == 1 && race.Count(r => r == HttpStatusCode.Conflict) == 1,
    "concurrent batch advanced twice");
Reload();
var fourthBoss = (await Preview())["next"]!;
Check(fourthBoss.Value<bool>("boss") && fourthBoss.Value<string>("label") == partial.Value<string>("bossLabel") &&
    Outpost() == oldOutpost + remaining && await ToBoss(fourthBoss.Value<int>("stageId")) == HttpStatusCode.Conflict,
    "did not stop at the first boss");
await Send(new ClearStage(), new ReqClearStage { StageId = fourthBoss.Value<int>("stageId"), BattleResult = 1, TeamNumber = 1 });
var fifth = (await Preview())["next"]!;
Check(fifth.Value<string>("label") == "5-1" && fifth.Value<string>("bossLabel") == "5-20" &&
    fifth.Value<int>("remaining") == 19, "incorrect chapter 5 preview");
var chapter = data.StageDataRecords.Values.Where(s => s.ChapterMod == ChapterMod.Hard && s.ChapterId == 6 &&
    s.StageType == StageType.Main).OrderBy(s => s.Id).ToArray();
var boss5 = chapter.Last();
var previousCategory = boss5.StageCategory;
try
{
    boss5.StageCategory = StageCategory.Normal;
    Check((await Preview())["next"]!.Value<int>("remaining") == 0 &&
        await ToBoss(chapter[0].Id) == HttpStatusCode.Conflict, "batch ran without a chapter boss");
}
finally { boss5.StageCategory = previousCategory; }
var field5 = data.ChapterCampaignData[5].HardFieldId!;
Current().FieldInfoNew[field5] = new FieldInfoNew { CompletedStages = [chapter[2].Id] };
oldOutpost = Outpost();
oldExp = Current().Currency[CurrencyType.CharacterExp];
Check((await Preview())["next"]!.Value<int>("remaining") == 18 && await ToBoss(chapter[0].Id) == HttpStatusCode.OK,
    "already cleared stages should be skipped");
Reload();
var stop = (await Preview())["next"]!;
Check(stop.Value<string>("label") == "5-20" && stop.Value<bool>("boss") && stop.Value<int>("remaining") == 0 &&
    !Current().IsStageCompleted(boss5.Id) && Current().LastHardStageCleared == chapter[^2].Id &&
    Current().FieldInfoNew[field5].CompletedStages.Order().SequenceEqual(chapter[..^1].Select(s => s.Id)) &&
    Outpost() == oldOutpost + 18 && Current().Currency[CurrencyType.CharacterExp] > oldExp &&
    Current().ResetableData.SupportCharacterUsedCounts[1][10820401] == 1 && Current().LastNormalStageCleared == 6005026 &&
    Current(other).LastHardStageCleared == 0, "wrong 5-20 boundary, rewards or account");
using (var db = GameContext.CreateNew())
{
    var ids = db.Triggers.Where(t => t.UserId == target && t.Type == Trigger.CampaignClear)
        .Select(t => t.ConditionId).ToList();
    Check(chapter[..^1].All(s => ids.Count(id => id == s.Id) == (s == chapter[2] ? 0 : 1)) &&
        !ids.Contains(boss5.Id), "missing or repeated chapter 5 trigger");
}
Check(await ToBoss(boss5.Id) == HttpStatusCode.Conflict, "cannot clear 5-20 automatically");
Console.WriteLine("PASS: concurrent and partial batches, missing boss, 5-20 stop, field gaps, missions and rewards");

Current().LastHardStageCleared = data.StageDataRecords.Values.Where(s => s.ChapterMod == ChapterMod.Hard && s.StageType == StageType.Main).Max(s => s.Id);
Check((await Preview())["next"]!.Type == JTokenType.Null && await Submit(7004002) == HttpStatusCode.Conflict, "end of campaign");
Console.WriteLine("PASS: manual boss victory required, extras skipped, next chapter and final stage");
await app.StopAsync();

async Task Send(LobbyMessage handler, IMessage request)
{
    using var scope = app.Services.CreateScope();
    var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    context.Items["UserID"] = target;
    context.Request.Body = new MemoryStream(request.ToByteArray());
    context.Response.Body = new MemoryStream();
    await handler.HandleAsync(context);
}

static void Check(bool ok, string message)
{
    if (!ok) throw new Exception(message);
}
