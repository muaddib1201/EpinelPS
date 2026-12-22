using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.RegularExpressions;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using EpinelPS.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Paseto;
using Paseto.Builder;

const ulong target = 1601, other = 1602;
const int alice = 5004;
var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Server and Server selector"))) root = root.Parent;
string workspace = root?.FullName ?? throw new DirectoryNotFoundException();
var pack = Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());

var db = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
string save = Path.Combine(AppContext.BaseDirectory, "db.json");
void Reload() => db.GetMethod("Reload")!.Invoke(null, null);
CoreInfo State() => (CoreInfo)db.GetProperty("Instance")!.GetValue(null)!;
User Current(ulong id = target) => State().Users.Single(u => u.ID == id);
string Snapshot() => JsonConvert.SerializeObject(State());
int passes = 0;

var weapons = data.CharacterTable.Values.Where(c => c.GradeCoreId == 1 && data.CharacterShots.ContainsKey(c.ShotId))
    .GroupBy(c => data.CharacterShots[c.ShotId].WeaponType).ToDictionary(g => g.Key, g => g.First());
var collections = data.FavoriteItemTable.Values.Where(f => f.FavoriteType == FavoriteItemType.Collection).ToArray();
var srs = collections.Where(f => f.FavoriteRare == FavoriteItemRare.SR).ToArray();
Console.WriteLine("SR collections: " + string.Join(", ", srs.Select(f => $"{f.Id}/{f.WeaponType}/max{f.MaxLevel}")));
Check(srs.Length == 6 && srs.All(f => f.MaxLevel == 15 && weapons.ContainsKey(f.WeaponType)), "unexpected SR collection table");
Check(data.CharacterTable.Values.Where(c => c.IsVisible).All(c => data.CharacterShots.TryGetValue(c.ShotId, out var s) &&
    srs.Count(f => f.WeaponType == s.WeaponType) == 1), "a playable character has no unique SR collection");
var ar = srs[0];
var arR = collections.Single(f => f.FavoriteRare == FavoriteItemRare.R && f.WeaponType == ar.WeaponType);
var wrong = srs[1];
var ssr = data.FavoriteItemTable.Values.First(f => f.FavoriteType == FavoriteItemType.Favorite);

var tokenKey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
void Reset(int characterTid, params NetUserFavoriteItemData[] items)
{
    var user = new User { ID = target, LastReset = DateTime.UtcNow, LastWeeklyReset = DateTime.UtcNow };
    user.Characters.Add(new CharacterModel { Csn = 1001, Tid = characterTid });
    user.Characters.Add(new CharacterModel { Csn = 1002, Tid = weapons[wrong.WeaponType].Id });
    user.FavoriteItems.AddRange(items);
    user.FavoriteItems.Add(Item(900, wrong.Id, 1002, 4, 30)); // Another character's piece must never move.
    user.Items.Add(new DbItemData { Isn = 901, ItemType = 7150003, Count = 11 });
    user.Currency[CurrencyType.Gold] = 777;
    var foreign = new User { ID = other };
    foreign.FavoriteItems.Add(Item(950, ar.Id));
    File.WriteAllText(save, JsonConvert.SerializeObject(new CoreInfo { DbVersion = 5, BondRewardLevelsMigrated = true,
        LauncherTokenKey = tokenKey, EncryptionTokenKey = new byte[32], Users = [user, foreign] }));
    Reload();
}
NetUserFavoriteItemData Item(long id, int tid, long csn = 0, int level = 0, int exp = 0) =>
    new() { FavoriteItemId = id, Tid = tid, Csn = csn, Lv = level, Exp = exp };
Reset(weapons[ar.WeaponType].Id);

string connection = $"Data Source={Path.Combine(AppContext.BaseDirectory, "collection-test.db")}";
GameContext.InitializeOptions(connection, "sqlite");
using (var sql = GameContext.CreateNew())
{
    sql.Database.EnsureDeleted();
    sql.Database.EnsureCreated();
    sql.SdkUsers.Add(new SdkUser { ID = target, Email = "collection-test.invalid", PasswordHash = "unused", IsAdmin = true, PlayerName = "Test" });
    sql.Users.Add(new GameUser { ID = target, Nickname = "Test" });
    sql.SaveChanges();
}
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
builder.Services.AddHttpContextAccessor();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddDbContext<GameContext>(o => o.UseSqlite(connection));
builder.Services.AddScoped<MessengerAdminService>();
builder.Services.AddControllersWithViews().AddApplicationPart(typeof(GameContext).Assembly);
await using var app = builder.Build();
app.MapControllers();
await app.StartAsync();
var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false };
using var http = new HttpClient(handler) { BaseAddress = new Uri(app.Urls.Single()) };
string baseUrl = $"/admin/Users/Collection/{target}", url = baseUrl + "/1001";

Check((await http.GetAsync(url)).StatusCode == HttpStatusCode.Unauthorized, "anonymous read accepted");
handler.CookieContainer.Add(http.BaseAddress, new Cookie("token", new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
    .WithKey(tokenKey, Encryption.SymmetricKey).AddClaim("userId", target).Expiration(DateTime.UtcNow.AddMinutes(5)).Encode()));
var html = await http.GetStringAsync($"/admin/Users/Modify/{target}");
Check(html.Contains($"data-collection-url=\"{baseUrl}\"") && html.Contains("id=\"ol-collection-max\""), "modify page has no collection control");
var csrf = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]+value=\"([^\"]+)\"").Groups[1].Value;
var untouched = Snapshot();
Check((await http.PostAsJsonAsync(url, new { revision = (await View()).Value<string>("revision") })).StatusCode == HttpStatusCode.BadRequest &&
    Snapshot() == untouched, "missing CSRF accepted");
http.DefaultRequestHeaders.Add("RequestVerificationToken", csrf);
Pass("page control, authentication and CSRF");

foreach (var sr in srs)
{
    Reset(weapons[sr.WeaponType].Id);
    var view = await View();
    Check(view.Value<string>("source") == "new" && view["target"]!.Value<int>("tid") == sr.Id && view["worn"]!.Type == JTokenType.Null, "wrong preview " + view);
    Check(view["target"]!.Value<string>("name") is { Length: > 0 } name && !name.Contains(':') && !name.Contains('_'), "raw item key shown to the administrator");
    await Expect(sr.Id, 2);
}
Pass("an empty character of each weapon type gets its matching SR at the maximum level");

Reset(weapons[ar.WeaponType].Id, Item(1, ar.Id, 1001, 7, 120), Item(2, ar.Id, 0, 12));
Check((await View()).Value<string>("source") == "worn", "worn SR was not preferred");
await Expect(ar.Id, 3, 1);
Check(Current().FavoriteItems.Single(f => f.FavoriteItemId == 2).Equals(Item(2, ar.Id, 0, 12)), "bag SR consumed");
Pass("a worn SR is levelled in place");

Reset(weapons[ar.WeaponType].Id, Item(1, arR.Id, 1001, 9, 40), Item(2, ar.Id, 0, 3), Item(3, ar.Id, 0, 8, 5));
Check((await View()).Value<string>("source") == "bag", "idle SR was not preferred");
await Expect(ar.Id, 4, 3);
Check(Current().FavoriteItems.Single(f => f.FavoriteItemId == 1).Equals(Item(1, arR.Id, 0, 9, 40)), "worn R was not returned intact");
Pass("a worn R returns to the bag and the best idle SR is used");

Reset(weapons[ar.WeaponType].Id, Item(1, wrong.Id, 1001, 15));
await Expect(ar.Id, 3);
Check(Current().FavoriteItems.Single(f => f.FavoriteItemId == 1).Equals(Item(1, wrong.Id, 0, 15)), "mismatched SR lost");
Pass("an SR for another weapon is replaced");

Reset(weapons[ar.WeaponType].Id, Item(1, ar.Id, 1001, 15));
var done = await View();
untouched = Snapshot();
Check(done.Value<bool>("done") && (await Post(done)).IsSuccessStatusCode && Snapshot() == untouched, "a finished SR was changed");
Reset(weapons[ar.WeaponType].Id, Item(1, ssr.Id, 1001, 1), Item(2, ar.Id));
untouched = Snapshot();
var blocked = await View();
Check(blocked.Value<string>("blocked") != null && (await Post(blocked)).StatusCode == HttpStatusCode.Conflict && Snapshot() == untouched, "SSR item replaced");
Reset(weapons[ar.WeaponType].Id, Item(1, ar.Id, 1001), Item(2, ar.Id, 1001));
untouched = Snapshot();
Check((await Post(await View())).StatusCode == HttpStatusCode.Conflict && Snapshot() == untouched, "ambiguous equipment changed");
Pass("maximum SR, SSR items and ambiguous equipment stay untouched");

Reset(weapons[ar.WeaponType].Id, Item(1, ar.Id, 1001, 2));
var stale = await View();
Current().FavoriteItems[0].Lv = 3;
untouched = Snapshot();
Check((await Post(stale)).StatusCode == HttpStatusCode.Conflict, "stale revision accepted");
Check((await http.GetAsync(baseUrl + "/9999")).StatusCode == HttpStatusCode.NotFound &&
    (await http.GetAsync("/admin/Users/Collection/99999/1001")).StatusCode == HttpStatusCode.NotFound, "unknown target accepted");
Check(Snapshot() == untouched, "rejected request changed the save");
Pass("stale pages and unknown targets are rejected");

foreach (var items in new[] { new[] { Item(1, arR.Id, 1001, 9, 40), Item(3, ar.Id, 0, 8, 5) }, [Item(1, ar.Id, 1001, 2, 10)], [] })
{
    Reset(weapons[ar.WeaponType].Id, items);
    var view = await View();
    untouched = Snapshot();
    Directory.CreateDirectory(save + ".tmp");
    try
    {
        Check((await Post(view)).StatusCode == HttpStatusCode.InternalServerError, "failed save reported success");
        Check(Snapshot() == untouched, "failed save left a partial change");
    }
    finally { Directory.Delete(save + ".tmp"); }
}
Pass("a failed save restores the original pieces");

var aliceRow = data.CharacterTable.Values.First(c => c.NameCode == alice);
Reset(aliceRow.Id);
var aliceSr = srs.Single(f => f.WeaponType == data.CharacterShots[aliceRow.ShotId].WeaponType);
Check((await Post(await View())).IsSuccessStatusCode && Current().AliceBestSrCollectionLevel == aliceSr.MaxLevel, "Alice diary progress not updated");
Reload();
Check(Current().AliceBestSrCollectionLevel == aliceSr.MaxLevel, "Alice diary progress not saved");
Pass("Alice's diary records the new level");

if (Environment.GetEnvironmentVariable("COLLECTION_RENDER_URL") is { } marker)
{
    Reset(weapons[ar.WeaponType].Id, Item(1, arR.Id, 1001, 9, 40));
    var cookie = handler.CookieContainer.GetCookies(http.BaseAddress)["token"]!.Value;
    File.WriteAllText(marker, http.BaseAddress + "\n" + cookie);
    await Task.Delay(TimeSpan.FromMinutes(4));
}
Console.WriteLine($"PASS: {passes} collection scenarios");

async Task<JObject> View() => JObject.Parse(await http.GetStringAsync(url + "?lang=zh"));
Task<HttpResponseMessage> Post(JObject view) => http.PostAsJsonAsync(url + "?lang=zh", new { revision = view.Value<string>("revision") });
async Task Expect(int tid, int count, long? id = null)
{
    var before = JObject.FromObject(Current());
    var foreign = JsonConvert.SerializeObject(Current(other));
    var response = await Post(await View());
    Check(response.IsSuccessStatusCode, "maximize failed: " + await response.Content.ReadAsStringAsync());
    var after = JObject.Parse(await response.Content.ReadAsStringAsync());
    Check(after.Value<bool>("done") && after["worn"]!.Value<int>("level") == 15, "response is not the finished piece");
    Reload();
    var worn = Current().FavoriteItems.Single(f => f.Csn == 1001);
    Check(worn.Tid == tid && worn.Lv == 15 && worn.Exp == 0 && worn.FavoriteItemId > 0 && (id == null || worn.FavoriteItemId == id), "wrong piece equipped " + worn);
    Check(Current().FavoriteItems.Count == count && Current().FavoriteItems.Select(f => f.FavoriteItemId).Distinct().Count() == count, "wrong number of pieces");
    Check(Current().FavoriteItems.Single(f => f.FavoriteItemId == 900).Equals(Item(900, wrong.Id, 1002, 4, 30)), "another character's piece changed");
    var saved = JObject.FromObject(Current());
    before.Remove("FavoriteItems"); saved.Remove("FavoriteItems");
    Check(JToken.DeepEquals(before, saved) && foreign == JsonConvert.SerializeObject(Current(other)), "unrelated data changed");
}
void Pass(string name) { passes++; Console.WriteLine("PASS: " + name); }
static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
