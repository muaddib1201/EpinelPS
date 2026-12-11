using EpinelPS;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

var savePath = Path.Combine(AppContext.BaseDirectory, "db.json");
var clock = new TestClock { Now = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero) };
var user = new User { ID = 1, Nickname = "Commander" };
typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!
    .SetValue(null, new CoreInfo { Users = [user], BondRewardLevelsMigrated = true });
GameContext.InitializeOptions($"Data Source={Path.Combine(AppContext.BaseDirectory, "birthday-fixture.sqlite")}", "sqlite");
using var db = GameContext.CreateNew();
db.Database.EnsureDeleted();
db.Database.EnsureCreated();
db.Users.Add(new GameUser { ID = user.ID });
db.SaveChanges();
using var services = new ServiceCollection().AddSingleton(db).AddSingleton<TimeProvider>(clock).BuildServiceProvider();

Assert(LobbyHandler.Handlers.ContainsKey("/user/birthday/get") && LobbyHandler.Handlers.ContainsKey("/user/birthday/set"),
    "Both birthday paths used by the client must be registered");
bool unauthorized = false;
try { await Get(authenticated: false); } catch (UnauthorizedAccessException) { unauthorized = true; }
Assert(unauthorized, "Reading a birthday requires a session");
Assert((await Get()).Birthday == null, "A player who has not chosen a birthday gets none, so the menu keeps its prompt");
Console.WriteLine("PASS: an unset birthday is reported as unset");

foreach (var (month, day) in new[] { (0, 1), (13, 1), (1, 0), (1, 32), (2, 30), (4, 31), (-1, -1) })
    await Reject(() => Set(month, day));
Assert(user.Birthday == null, "Rejected dates must not be saved");
Console.WriteLine("PASS: impossible dates are rejected without saving");

var set = await Set(12, 12);
Assert(set.Birthday.Month == 12 && set.Birthday.Day == 12, "The chosen date is returned");
// The 04:00 UTC+8 reset means 12 December starts at 20:00 UTC on 11 December.
Assert(set.Birthday.NextBirthdayAt.ToDateTime() == new DateTime(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc), "The next birthday starts at the game-day reset");
Assert(set.Birthday.ChangeableAt.ToDateTime() <= clock.Now.UtcDateTime, "The birthday can be changed again right away");
var got = await Get();
Assert(got.Birthday.Equals(set.Birthday), "Reading returns the saved birthday");
clock.Now = new DateTimeOffset(2026, 12, 12, 19, 59, 0, TimeSpan.Zero);
Assert((await Get()).Birthday.NextBirthdayAt.ToDateTime() == new DateTime(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc), "During the birthday the current one is reported");
clock.Now = new DateTimeOffset(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);
Assert((await Get()).Birthday.NextBirthdayAt.ToDateTime() == new DateTime(2027, 12, 11, 20, 0, 0, DateTimeKind.Utc), "After the birthday the next year's is reported");
Console.WriteLine("PASS: the birthday is saved and its next occurrence follows the reset hour");

var leap = await Set(2, 29);
Assert(leap.Birthday.Month == 2 && leap.Birthday.Day == 29 &&
    leap.Birthday.NextBirthdayAt.ToDateTime() == new DateTime(2027, 2, 27, 20, 0, 0, DateTimeKind.Utc), "29 February is kept and celebrated on 28 February in common years");
var jan1 = await Set(1, 1);
Assert(jan1.Birthday.NextBirthdayAt.ToDateTime() == new DateTime(2026, 12, 31, 20, 0, 0, DateTimeKind.Utc), "1 January starts on the previous evening UTC");
Console.WriteLine("PASS: the birthday can be changed again, including leap-day and New Year dates");

ReloadSave();
var restored = await Get();
Assert(restored.Birthday.Month == 1 && restored.Birthday.Day == 1, "The birthday survives the real JSON save roundtrip");
Console.WriteLine("PASS: the birthday survives reload");

void ReloadSave()
{
    var saved = JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(savePath))!;
    user = saved.Users.Single();
    typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!.SetValue(null, saved);
}
Task<ResGetBirthday> Get(bool authenticated = true) => Call<ResGetBirthday>("/user/birthday/get", new ReqGetBirthday(), authenticated);
Task<ResSetBirthday> Set(int month, int day) => Call<ResSetBirthday>("/user/birthday/set", new ReqSetBirthday { Month = month, Day = day });
void Assert(bool condition, string message) { if (!condition) throw new Exception("FAIL: " + message); }
async Task Reject(Func<Task> action)
{
    try { await action(); } catch (BadHttpRequestException e) when (e.StatusCode == 400) { return; }
    throw new Exception("FAIL: an invalid birthday was accepted");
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
