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
Check(form.Contains($"action=\"{path}\"") && form.Contains("hardBattleStage"), "missing hard quick battle form");
string token = Regex.Match(form, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
Check(token.Length > 0, "missing anti-forgery token");
async Task<JObject> Preview() => JObject.Parse(await http.GetStringAsync(path));
async Task<HttpStatusCode> Submit(int stage, string? csrf = null)
{
    using var response = await http.PostAsync(path, new FormUrlEncodedContent([
        new("__RequestVerificationToken", csrf ?? token), new("stageId", stage.ToString())]));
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
