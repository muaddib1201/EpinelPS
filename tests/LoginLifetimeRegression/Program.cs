using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Paseto;
using Paseto.Builder;

// The client stores token_expire_time from the password login and never renews it on auto login. Once it passes, the game
// stops with INTL 1002 and "Login failed, please login from launcher again." although the launcher still starts it.
const string account = "login-test.invalid", password = "test-password-hash";
const long day = 24 * 60 * 60;
int passes = 0;

File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "db.json"), JsonConvert.SerializeObject(new CoreInfo { DbVersion = 5,
    BondRewardLevelsMigrated = true, LauncherTokenKey = RandomNumberGenerator.GetBytes(32), EncryptionTokenKey = new byte[32] }));
string connection = $"Data Source={Path.Combine(AppContext.BaseDirectory, "login-test.db")}";
GameContext.InitializeOptions(connection, "sqlite");
using (var sql = GameContext.CreateNew())
{
    sql.Database.EnsureDeleted();
    sql.Database.EnsureCreated();
}
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0));
builder.Services.AddDbContext<GameContext>(o => o.UseSqlite(connection));
builder.Services.AddControllersWithViews().AddApplicationPart(typeof(GameContext).Assembly);
await using var app = builder.Build();
app.MapControllers();
await app.StartAsync();
using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new Uri(app.Urls.Single()) };

var registered = await Post("/account/register", new { account, password });
Check(registered.Value<int>("ret") == 0, "could not create the test account: " + registered);
var login = await Post("/account/login", new { account, password });
Check(login.Value<int>("ret") == 0 && login.Value<string>("token") is { Length: > 0 }, "password login failed: " + login);
string token = login.Value<string>("token")!;

long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
var session = await Post("/v2/auth/login", new { channel_info = new { account_token = token } });
Check(session.Value<int>("ret") == 0 && session.Value<string>("token") == token, "launcher session was refused: " + session.Value<string>("msg"));
long expires = session.Value<long>("token_expire_time");
Check(expires - now >= 365 * day - 60 && expires - now <= 366 * day + 60, $"login expires after {(expires - now) / (double)day:0.##} days instead of one year");
Check(expires <= int.MaxValue, "expiry is not a Unix time the client can hold");
Pass("a password login stays valid for one year");

Check((await Post("/v2/auth/auto_login", new { token })).Value<int>("ret") == 0, "auto login was refused");
var info = await Post("/account/getuserinfo", new { token });
Check(info.Value<int>("ret") == 0 && Math.Abs(info.Value<long>("expire") - expires) <= 60, "account page reports a different expiry: " + info.Value<long>("expire"));
Pass("auto login accepts the same token and the account page reports the same expiry");

var wrong = await Post("/account/login", new { account, password = "wrong" });
Check(wrong.Value<int>("ret") == 2002 && wrong["token"] == null, "wrong password accepted");
string foreign = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local).WithKey(RandomNumberGenerator.GetBytes(32), Encryption.SymmetricKey)
    .AddClaim("userId", ulong.Parse(login.Value<string>("uid")!)).IssuedAt(DateTime.UtcNow).Encode();
using (var response = await http.PostAsJsonAsync("/v2/auth/login?seq=test", new { channel_info = new { account_token = foreign } }))
    Check(!response.IsSuccessStatusCode || JObject.Parse(await response.Content.ReadAsStringAsync()).Value<int>("ret") != 0, "token signed by another server accepted");
Pass("wrong passwords and tokens from another server are still refused");

Console.WriteLine($"PASS: {passes} login scenarios");

async Task<JObject> Post(string path, object body)
{
    using var response = await http.PostAsJsonAsync(path + "?seq=test", body);
    var text = await response.Content.ReadAsStringAsync();
    Check(response.IsSuccessStatusCode, $"{path} returned {(int)response.StatusCode}: {text}");
    return JObject.Parse(text);
}
void Pass(string name) { passes++; Console.WriteLine("PASS: " + name); }
static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
