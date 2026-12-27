using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Interfaces;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Networking;
using EpinelPS.Services;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Paseto;
using Paseto.Builder;

var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Server and Server selector"))) root = root.Parent;
if (root == null) throw new Exception("Workspace not found");
if (args.Contains("--probe-live-readonly"))
{
    try
    {
    var livePath = Path.Combine(root.FullName, "Server and Server selector/db.json");
    var live = JObject.Parse(File.ReadAllText(livePath));
    var people = live["Users"]!.Cast<JObject>().ToArray();
    var human = people.First(u => u["ManagedNpc"] == null);
    ulong humanId = (ulong)human["ID"]!;
    var specialNpc = people.First(u => u["ManagedNpc"] != null && (int)u["LastNormalStageCleared"]! >= 6011018 && u["Characters"]!.Count() >= 15);
    using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };
    using var probe = new HttpClient(handler) { BaseAddress = new Uri("https://127.0.0.1/v1/") };
    async Task<T> Read<T>(ulong id, string route, IMessage request) where T : IMessage<T>, new()
    {
        string token = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
            .WithKey(Convert.FromBase64String((string)live["LauncherTokenKey"]!), Encryption.SymmetricKey)
            .AddClaim("userId", id).Expiration(DateTime.UtcNow.AddMinutes(5)).Encode();
        using var message = new HttpRequestMessage(HttpMethod.Post, route);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        message.Content = new ByteArrayContent(request.ToByteArray());
        message.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream+protobuf");
        using var response = await probe.SendAsync(message);
        response.EnsureSuccessStatusCode();
        return new MessageParser<T>(() => new T()).ParseFrom(await response.Content.ReadAsByteArrayAsync());
    }
    var entry = await Read<ResGetArena>(humanId, "arena/get", new ReqGetArena());
    var enemies = await Read<ResGetArenaEnemyList>(humanId, "arena/getenemylist", new ReqGetArenaEnemyList());
    Check(!entry.IsBan && entry.BanInfo == null && entry.User.Rank > 0 && enemies.List2.Count > 0, "live rookie arena disabled or empty");
    Check(enemies.List2.Any(r => r.User.User.Usn >= 1_500_000_000) && enemies.List2.All(r => !r.User.User.IsBot && r.Team.Slots.Count == 5), "live NPC squads invalid");
    var refreshed = await Read<ResGetUserData>(humanId, "User/Get", new ReqGetUserData { IsSimple = true });
    Check(refreshed.User.ArenaCount == entry.ArenaCount,
        $"live user refresh changed rookie attempts from {entry.ArenaCount} to {refreshed.User.ArenaCount}");
    Console.WriteLine($"PASS: live user refresh preserves {entry.ArenaCount} consumed rookie attempts");
    Console.WriteLine($"PASS: live authenticated rookie entry and {enemies.List2.Count} actual-player opponents with five-character teams");
    ulong npcId = (ulong)specialNpc["ID"]!;
    var special = await Read<ResGetSpecialArena>(npcId, "arena/special/get", new ReqGetSpecialArena());
    var rivals = await Read<ResGetSpecialArenaEnemyList>(npcId, "arena/special/getenemylist", new ReqGetSpecialArenaEnemyList());
    var ranking = await Read<ResGetSpecialArenaTopRank>(npcId, "arena/special/toprank", new ReqGetSpecialArenaTopRank());
    SpecialMatchmakingChecks.VerifySpecialProbe(special, rivals, ranking);
    foreach (var rival in rivals.List2)
    {
        var teams = await Read<ResGetSpecialArenaEnemyData>(npcId, "arena/special/getenemydata", new ReqGetSpecialArenaEnemyData { EnemyUsn = rival.User.User.Usn });
        Check(teams.Teams.Count == 3 && teams.Teams.SelectMany(t => t.Team.Slots).Select(s => s.Csn).Distinct().Count() == 15, "live special duplicates");
    }
    var ban = await Read<ResGetArenaBanInfo>(humanId, "arena/getbaninfo", new ReqGetArenaBanInfo());
    Check(ban.RookieArenaBanInfo == null && ban.SpecialArenaBanInfo == null && ban.ChampionArenaBanInfo != null, "live ban flags wrong");
    Console.WriteLine($"PASS: live special entry and {rivals.List2.Count} opponents each expose three distinct five-character teams");
    var after = JObject.Parse(File.ReadAllText(livePath));
    var afterHuman = after["Users"]!.Cast<JObject>().Single(u => (ulong)u["ID"]! == humanId);
    var beforeHuman = (JObject)human.DeepClone(); var compared = (JObject)afterHuman.DeepClone();
    foreach (string key in new[] { "Arena", "ArenaHarmonyCubeAssignments" }) { beforeHuman.Remove(key); compared.Remove(key); }
    foreach (string team in new[] { "3", "4", "12", "13" }) if (beforeHuman["UserTeams"]![team] == null) ((JObject)compared["UserTeams"]!).Remove(team);
    Check(JToken.DeepEquals(beforeHuman, compared), "read-only probe changed existing human progress/inventory");
    Check(people.Length == after["Users"]!.Count() && people.Count(u => u["ManagedNpc"] != null) == after["Users"]!.Count(u => u["ManagedNpc"] != null), "population changed");
    Console.WriteLine("PASS: probes spent no attempts or tickets and preserved existing human progress/inventory/teams");
    return 0;
    }
    catch (Exception exception)
    {
        Console.Error.WriteLine("FAIL: live arena probe: " + exception.Message);
        return 1;
    }
}
var data = new GameData(Directory.GetFiles(Path.Combine(root.FullName, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single());
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());
string save = Path.Combine(AppContext.BaseDirectory, "db.json");
bool restarting = args.Contains("--verify-saved");
if (!restarting) ChampionMechanicChecks.Run(data);
if (!restarting) ChampionTimingChecks.Run(data);
if (!restarting) ChampionReferenceChecks.Run(data);
if (!restarting) ArenaScore.Check(Path.Combine(AppContext.BaseDirectory, "arena-samples.json"));
if (!restarting) ChampionProtectionChecks.Run(data);
if (!restarting) ChampionBuildChecks.Run(data);
if (!restarting) File.WriteAllText(save, JsonConvert.SerializeObject(new CoreInfo()));
var stateProperty = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!.GetProperty("Instance")!;
CoreInfo State() => (CoreInfo)stateProperty.GetValue(null)!;
User Player(ulong id) => State().Users.Single(u => u.ID == id);
string conn = $"Data Source={Path.Combine(AppContext.BaseDirectory, "arena-test.db")}";
GameContext.InitializeOptions(conn, "sqlite");
var clock = new ArenaClock { Now = new DateTimeOffset(2026, 11, 6, 13, 0, 0, TimeSpan.Zero) };
using (var db = GameContext.CreateNew())
{
    db.Database.EnsureCreated();
    if (!restarting)
    {
        db.Triggers.ExecuteDelete(); db.Users.ExecuteDelete();
        ManagedNpcService.CreateBatch(db, 30, "arena-tests", clock.Now.UtcDateTime);
        var template = State().Users.OrderByDescending(u => u.LastNormalStageCleared).First();
        for (ulong id = 7001; id <= 7020; id++)
        {
            var u = JsonConvert.DeserializeObject<User>(JsonConvert.SerializeObject(template))!;
            u.ID = id; u.ManagedNpc = null; u.Currency.Clear(); u.LastReset = clock.Now.UtcDateTime; u.LastWeeklyReset = clock.Now.UtcDateTime;
            // These players share the NPC's battle roster but start with a fresh cosmetic profile.
            u.TitleList.Clear();
            u.FrameList.Clear();
            u.TitleId = 1;
            u.ProfileFrame = 1;
            State().Users.Add(u); db.Users.Add(new GameUser { ID = id, Nickname = "Arena" + id, LastAction = clock.Now.UtcDateTime });
        }
        db.SaveChanges();
        File.WriteAllText(save, JsonConvert.SerializeObject(State()));
    }
}
var builder = WebApplication.CreateBuilder();
builder.Logging.ClearProviders();
builder.WebHost.ConfigureKestrel(k => { k.Listen(IPAddress.Loopback, 0); k.AllowSynchronousIO = true; });
builder.Services.AddSingleton<TimeProvider>(clock);
builder.Services.AddHttpContextAccessor(); builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddDbContext<GameContext>(o => o.UseSqlite(conn));
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddControllersWithViews(o => o.OutputFormatters.Insert(0, new ProtobufOutputFormatter())).AddApplicationPart(typeof(User).Assembly);
await using var app = builder.Build();
app.Use(async (ctx, next) =>
{
    if (ulong.TryParse(ctx.Request.Headers["Test-User"], out var id)) ctx.Items["UserID"] = id;
    if (ctx.Request.Headers.TryGetValue("Test-Nonce", out var n)) ctx.Items["Nonce"] = Convert.FromHexString(n.ToString());
    await next();
});
app.MapControllers();
app.MapPost("/v1/User/Get", c => new EpinelPS.LobbyServer.LobbyUser.GetUser().HandleAsync(c));
app.MapPost("/v1/lobby/usertitle/get", c => new EpinelPS.LobbyServer.LobbyUser.GetUserTitle().HandleAsync(c));
app.MapPost("/v1/lobby/usertitle/set", c => new EpinelPS.LobbyServer.LobbyUser.SetUserTitleData().HandleAsync(c));
app.MapPost("/v1/wallet/get", c => new EpinelPS.LobbyServer.Wallet.GetWallet().HandleAsync(c));
app.MapPost("/v1/team/get", c => new EpinelPS.LobbyServer.Team.GetTeamData().HandleAsync(c));
app.MapPost("/v1/team/setteam", c => new EpinelPS.LobbyServer.Team.SetTeam().HandleAsync(c));
app.MapPost("/v1/mail/obtain2", c => new EpinelPS.LobbyServer.LobbyUser.Mail.Obtain2().HandleAsync(c));
app.MapPost("/v1/mail/allobtain", c => new EpinelPS.LobbyServer.LobbyUser.Mail.AllObtain().HandleAsync(c));
app.MapPost("/v1/arena/champion/get", c => new EpinelPS.LobbyServer.Arena.GetChampion().HandleAsync(c));
app.MapPost("/v1/badge/permanentcontent", c => new EpinelPS.LobbyServer.Badge.PermanentContent().HandleAsync(c));
app.MapPost("/v1/badge/record/content", c => LobbyHandler.DispatchSingle(c));
app.MapPost("/v1/badge/sync", c => LobbyHandler.DispatchSingle(c));
app.MapPost("/v1/badge/delete", c => LobbyHandler.DispatchSingle(c));
app.MapPost("/v1/arena/legacy/getbaninfo", c => new EpinelPS.LobbyServer.Arena.GetArenaBanInfo().HandleAsync(c));
await app.StartAsync();
using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/v1/") };
int passed = 0, failed = 0;
ulong ratingFixtureId = 8100;
if (restarting)
{
    clock.Now = new DateTimeOffset(2026, 11, 6, 13, 0, 0, TimeSpan.Zero).AddDays(14);
    await Test("restart retains settled battle receipts and ranking rewards", async () =>
    {
        var before = Player(7002).Currency.ToDictionary();
        var req = JsonConvert.DeserializeObject<ReqArenaResult>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "result-request.json")))!;
        var r = await Post<ResArenaResult>(7002, "arena/result", req, "02");
        Check(r.ArenaCount == 1 && Player(7002).Currency.OrderBy(x => x.Key).SequenceEqual(before.OrderBy(x => x.Key)), "restart replay granted rewards");
        int mails = Player(7001).MailDatas.Count;
        await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        Check(Player(7001).MailDatas.Count == mails, "restart repeated ranking mail");
    });
    await Test("restart resumes the exact pending snapshot and settles it only once", async () =>
    {
        var saved = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "pending-battle.json")));
        long target = (long)saved["target"]!;
        var started = ResArenaStart.Parser.ParseFrom(Convert.FromBase64String((string)saved["response"]!));
        var replay = await Post<ResArenaStart>(7014, "arena/start", new ReqArenaStart { EnemyUsn = target }, "71");
        Check(started.Equals(replay), "restart changed pending battle nonce/snapshot");
        var req = new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true };
        var result = await Post<ResArenaResult>(7014, "arena/result", req, "72");
        Check(result.ArenaCount == 1 && result.Equals(await Post<ResArenaResult>(7014, "arena/result", req, "72")), "restart duplicated/lost settlement");
    });
    await Test("restart preserves purchased arena tickets and does not charge a replayed purchase", async () =>
    {
        Check(Player(7009).Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 2 &&
            Player(7009).Currency.GetValueOrDefault(CurrencyType._2nd_Arena_Ticket) == 1,
            "purchased tickets were not persisted");
        string before = JsonConvert.SerializeObject(Player(7009).Currency);
        var replay = await Post<ResBuyTicket>(7009, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 2 }, "b001");
        var receipt = ResBuyTicket.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "ticket-receipt.bin")));
        Check(replay.Equals(receipt) && JsonConvert.SerializeObject(Player(7009).Currency) == before,
            "restarted purchase retry charged or granted again");
    });
    await Test("restart replays a dynamic rating receipt without changing either participant", async () =>
    {
        var saved = JObject.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "rating-retry.json")));
        ulong id = (ulong)saved["attacker"]!, enemyId = (ulong)saved["defender"]!;
        var request = new ReqArenaResult { EnemyUsn = (long)enemyId, TeamNumber = 1, IsWin = true };
        var receipt = ResArenaResult.Parser.ParseFrom(Convert.FromBase64String((string)saved["response"]!));
        var replay = await Post<ResArenaResult>(id, "arena/result", request, (string)saved["nonce"]!);
        Check(replay.Equals(receipt) && Player(id).Arena!.Rating == 1745 && Player(enemyId).Arena!.Rating == 1775,
            "restart changed or repeated the dynamic rating settlement");
        Check(Player(id).Arena!.RookieRecords.Count == 1 && Player(enemyId).Arena!.RookieRecords.Count == 1,
            "restart duplicated attack or defense records");
    });
}
else
{
    await Test("champion entry without qualifying standings is closed instead of a successful empty season", async () =>
    {
        var entry = await Post<ResGetChampionArena>(7001, "arena/champion/get", new ReqGetChampionArena());
        Check(entry.IsBan && entry.BanInfo != null, "champion entry still reports an available tournament");
        Check(entry.ChampionArenaContentsState == ChampionArenaContentsState.Closed,
            "champion entry asks the client to load or refresh an unavailable season");
        Check(entry.BanInfo.StartAt.ToDateTime() <= DateTime.UtcNow && entry.BanInfo.EndAt.ToDateTime() > DateTime.UtcNow,
            "champion closure has no active maintenance interval");
        Check(entry.BadgeData != null && entry.BadgeData.ChampionArenaContentsState == ChampionArenaContentsState.Closed,
            "champion view construction receives missing or contradictory badge data");
        Check(entry.Schedule != null && entry.Schedule.Equals(entry.BadgeData.Schedule), "entry and badge disagree on the champion schedule");
        Check(!entry.BadgeData.CanTeamSet && !entry.BadgeData.HasBetCurrentRound && !entry.BadgeData.HasUncheckedBetting,
            "unavailable champion tournament advertises playable or claimable content");
    });
    await Test("champion entry and badge reads preserve player state and agree with both ban-info paths", async () =>
    {
        string before = JsonConvert.SerializeObject(State());
        var entry = await Post<ResGetChampionArena>(7001, "arena/champion/get", new ReqGetChampionArena());
        var badges = await Post<ResPermanentContentBadgeData>(7001, "badge/permanentcontent", new ReqPermanentContentBadgeData());
        var legacyBan = await Post<ResGetArenaBanInfo>(7001, "arena/legacy/getbaninfo", new ReqGetArenaBanInfo());
        Check(entry.BadgeData != null && entry.BadgeData.Equals(badges.ChampionArenaBadgeData), "badge refresh contradicts champion entry");
        Check(legacyBan.RookieArenaBanInfo == null && legacyBan.SpecialArenaBanInfo == null && entry.BanInfo != null &&
            entry.BanInfo.Equals(legacyBan.ChampionArenaBanInfo), "legacy ban info closes the working arenas or opens champion");
        Check(before == JsonConvert.SerializeObject(State()), "champion availability requests changed player state");
        // The existing controller also advances arena clocks; only compare its availability payload here.
        var ban = await Post<ResGetArenaBanInfo>(7001, "arena/getbaninfo", new ReqGetArenaBanInfo());
        Check(ban.RookieArenaBanInfo == null && ban.SpecialArenaBanInfo == null && entry.BanInfo.Equals(ban.ChampionArenaBanInfo),
            "controller ban info contradicts champion entry");
    });
    await Test("rookie entry is enabled with persisted five-character defense", async () =>
    {
        var r = await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        Check(!r.IsBan && r.BanInfo == null && r.User.Rank > 0 && r.ArenaCount == 0, "rookie still disabled or invalid entry");
        Check(r.DefenseTeam.Teams.Single().Slots.Count(s => s.Value > 0) == 5, "missing defense");
    });
    await RookieMatchmakingChecks.Run(Test,
        id => Post<ResGetArenaEnemyList>(id, "arena/getenemylist", new ReqGetArenaEnemyList()),
        id => Post<ResGetArena>(id, "arena/get", new ReqGetArena()),
        id => Post<ResGetSpecialArenaEnemyList>(id, "arena/special/getenemylist", new ReqGetSpecialArenaEnemyList()),
        clock.Now.UtcDateTime, save);
    await SpecialMatchmakingChecks.Run(Test, Send, clock.Now.UtcDateTime, save);
    await SpecialRewardWindowChecks.Run(Test, Send, clock, save);
    await Test("both arenas expose NPC opponents, valid teams, rankings and profiles", async () =>
    {
        var normal = await Post<ResGetArenaEnemyList>(7001, "arena/getenemylist", new ReqGetArenaEnemyList());
        Check(normal.List2.Count is > 0 and <= 3 && normal.List2.All(x => x.User.User.Usn != 7001 && x.Team.Slots.Count == 5), "invalid normal rivals");
        Check(normal.List2.Any(x => x.User.User.Usn >= 1_500_000_000), "managed NPCs not matched");
        var special = await Post<ResGetSpecialArena>(7001, "arena/special/get", new ReqGetSpecialArena());
        Check(!special.IsBan && special.User.Rank > 0 && special.User.Tier > 0 && special.SpecialArenaCount == 0, "special not enabled");
        var rivals = await Post<ResGetSpecialArenaEnemyList>(7020, "arena/special/getenemylist", new ReqGetSpecialArenaEnemyList());
        Check(rivals.List2.Count > 0 && rivals.List2.All(x => x.RoundCharacter.Count == 15 && x.TotalCombat > 0), "special squads malformed");
        var enemy = await Post<ResGetSpecialArenaEnemyData>(7001, "arena/special/getenemydata", new ReqGetSpecialArenaEnemyData { EnemyUsn = rivals.List2[0].User.User.Usn });
        Check(enemy.Teams.Count == 3 && enemy.Teams.SelectMany(x => x.Team.Slots).Select(x => x.Csn).Distinct().Count() == 15, "special duplicated characters");
        Check((await Post<ResGetArenaTopRank>(7001, "arena/toprank", new ReqGetArenaTopRank())).RankList.Count > 0, "empty rank list");
    });
    await Test("own title selection agrees with the special arena card and rankings", async () =>
    {
        const int equipped = 237;
        await Post<ResSetUserTitle>(7001, "lobby/usertitle/set", new ReqSetUserTitle { UserTitleId = equipped });
        var arena = await Post<ResGetSpecialArena>(7001, "arena/special/get", new ReqGetSpecialArena());
        var ranking = await Post<ResGetSpecialArenaTopRank>(7001, "arena/special/toprank", new ReqGetSpecialArenaTopRank());
        var ranked = ranking.RankList.Single(r => r.User.Usn == 7001);
        Check(arena.User.User.UserTitleId == equipped && ranked.User.UserTitleId == equipped, "arena profile or ranking lost the equipped title");

        var titles = await Post<ResGetUserTitleList>(7001, "lobby/usertitle/get", new ReqGetUserTitleList());
        Check(titles.UserTitleList.Any(t => t.UserTitleId == equipped), "equipped title missing from available titles");
        Check(titles.CurrentUserTitle == equipped, $"own title sync returned {titles.CurrentUserTitle}, expected {equipped}");
        var other = await Post<ResGetUserTitleList>(7002, "lobby/usertitle/get", new ReqGetUserTitleList());
        Check(other.CurrentUserTitle == 1, $"untouched account lost its default title: {other.CurrentUserTitle}");
    });
    await Test("arena team validation rejects foreign characters and preserves manual presets", async () =>
    {
        var valid = Player(7001).UserTeams[3].Teams[0].Clone();
        (valid.Slots[0].Value, valid.Slots[1].Value) = (valid.Slots[1].Value, valid.Slots[0].Value);
        await Post<ResSetTeam>(7001, "team/setteam", new ReqSetTeam { Type = 3, Teams = { valid } });
        var bad = valid.Clone(); bad.Slots[0].Value = -1;
        await Status(7001, "team/setteam", new ReqSetTeam { Type = 3, Teams = { bad } }, 400);
        await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        Check(Player(7001).UserTeams[3].Teams[0].Equals(valid), "manual team overwritten");
        var dup = Player(7001).UserTeams[12].Clone(); dup.Teams[1].Slots[0].Value = dup.Teams[0].Slots[0].Value;
        await Status(7001, "team/setteam", new ReqSetTeam { Type = 12, Teams = { dup.Teams } }, 400);
    });
    await Test("rookie start and result are idempotent and write both players' records", async () =>
    {
        var target = await Target(7002, false);
        var begin = await Post<ResArenaStart>(7002, "arena/start", new ReqArenaStart { EnemyUsn = target }, "01");
        Check(begin.Enemy.Character.Count == 5 && begin.Nonce != 0, "missing battle snapshot");
        Check(begin.Equals(await Post<ResArenaStart>(7002, "arena/start", new ReqArenaStart { EnemyUsn = target }, "01")), "start retry changed snapshot");
        var request = new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true };
        var r = await Post<ResArenaResult>(7002, "arena/result", request, "02");
        Check(r.ArenaCount == 1 && r.ArenaResult.User.AfterRating > r.ArenaResult.User.BeforeRating && r.Reward.Currency.Count > 0, "no paid settlement");
        long chips = Player(7002).Currency.GetValueOrDefault(CurrencyType.ArenaChip);
        Check(r.Equals(await Post<ResArenaResult>(7002, "arena/result", request, "02")) && chips == Player(7002).Currency.GetValueOrDefault(CurrencyType.ArenaChip), "double settlement");
        Check((await Post<ResGetArenaRecordList>(7002, "arena/getrecordlist", new ReqGetArenaRecordList())).List.Count == 1, "missing attack record");
        Check((await Post<ResGetArenaRecordList>((ulong)target, "arena/getrecordlist", new ReqGetArenaRecordList())).List.Any(x => !x.IsAttack && !x.IsWin), "missing defense loss");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "result-request.json"), JsonConvert.SerializeObject(request));
    });
    await Test("rookie allows five free battles before requiring tickets and validates the active start", async () =>
    {
        var target = await Target(7003, false);
        await Status(7003, "arena/result", new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true }, 409);
        for (int i = 0; i < 5; i++)
        {
            await Post<ResArenaStart>(7003, "arena/start", new ReqArenaStart { EnemyUsn = target });
            await Status(7003, "arena/result", new ReqArenaResult { EnemyUsn = target + 100, TeamNumber = 1, IsWin = true }, 409);
            var r = await Post<ResArenaResult>(7003, "arena/result", new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = i != 2 });
            Check(r.ArenaCount == i + 1, "same-target normal battle swallowed");
            var refreshed = await Post<ResGetUserData>(7003, "User/Get", new ReqGetUserData { IsSimple = i % 2 == 0 });
            Check(refreshed.User.ArenaCount == i + 1,
                $"user refresh reset rookie attempts after battle {i + 1}: {refreshed.User.ArenaCount}");
        }
        await Status(7003, "arena/start", new ReqArenaStart { EnemyUsn = target }, 400);
        Check(Player(7003).Arena!.RookieCount == 5 && Player(7003).Arena!.Pending == null,
            "rejected sixth battle changed attempts or created a pending match");
        Player(7003).Currency[CurrencyType.FreeCash] = 100;
        await Post<ResBuyTicket>(7003, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 });
        Check(Player(7003).Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 1 && Player(7003).Arena!.RookieCount == 5,
            "purchasing a ticket did not add one ticket or changed consumed attempts");
        await Post<ResArenaStart>(7003, "arena/start", new ReqArenaStart { EnemyUsn = target });
        Check(Player(7003).Currency[CurrencyType.ArenaTicket] == 0 && Player(7003).Arena!.RookieCount == 6,
            "sixth battle did not consume exactly one ticket and attempt");
    });
    await Test("arena ticket purchases charge configured gems and return final wallet balances", async () =>
    {
        var user = Player(7009);
        user.Currency[CurrencyType.FreeCash] = 300;
        user.Currency[CurrencyType.ChargeCash] = 20;
        var purchase = await Post<ResBuyTicket>(7009, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 2 }, "b001");
        Check(user.Currency[CurrencyType.FreeCash] == 100 && user.Currency[CurrencyType.ChargeCash] == 20 &&
            user.Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 2, "rookie purchase did not exchange 200 free gems for two tickets");
        Check(purchase.Currencies.Single(c => c.Type == 99).Value == 100 &&
            purchase.Currencies.Single(c => c.Type == 6001).Value == 2, "purchase response omitted final gem/ticket balances");
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "ticket-receipt.bin"), purchase.ToByteArray());
        var special = await Post<ResBuyTicket>(7009, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6002, Count = 1 }, "b002");
        Check(user.Currency[CurrencyType.FreeCash] == 0 && user.Currency[CurrencyType.ChargeCash] == 20 &&
            special.Currencies.Single(c => c.Type == 6002).Value == 1, "special purchase used the wrong ticket or price");
        var wallet = await Post<ResGetCurrencyData>(7009, "wallet/get", new ReqGetCurrencyData());
        Check(wallet.Currency.Single(c => c.Type == 6001).Value == 2 && wallet.Currency.Single(c => c.Type == 6002).Value == 1,
            "wallet refresh lost purchased tickets");
        var saved = JObject.Parse(File.ReadAllText(save))["Users"]!.Single(u => (ulong)u["ID"]! == 7009);
        Check((long)saved["Currency"]!["ArenaTicket"]! == 2 && (long)saved["Currency"]!["_2nd_Arena_Ticket"]! == 1,
            "purchase was acknowledged before saving the tickets");
    });
    await Test("arena ticket purchases spend free gems first and accept an exact paid-gem remainder", async () =>
    {
        var user = Player(7011);
        user.Currency[CurrencyType.FreeCash] = 40;
        user.Currency[CurrencyType.ChargeCash] = 60;
        var purchase = await Post<ResBuyTicket>(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 });
        Check(purchase.Currencies.Single(c => c.Type == 99).Value == 0 && purchase.Currencies.Single(c => c.Type == 98).Value == 0 &&
            user.Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 1, "free/paid split or exact paid balance was wrong");
        string before = JsonConvert.SerializeObject(user.Currency);
        await Status(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 }, 400);
        Check(JsonConvert.SerializeObject(user.Currency) == before, "insufficient gems partially charged or granted a ticket");
    });
    await Test("invalid arena ticket purchases cannot spend gems or mint unrelated currencies", async () =>
    {
        string before = JsonConvert.SerializeObject(Player(7011).Currency);
        await Status(0, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 }, 401);
        await Status(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 5000, Count = 1 }, 400);
        await Status(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 0 }, 400);
        await Status(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = -1 }, 400);
        using var noNonce = await Send(7011, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 }, "");
        Check((int)noNonce.StatusCode == 400 && JsonConvert.SerializeObject(Player(7011).Currency) == before,
            "invalid or nonce-less purchase changed the wallet");
    });
    await Test("concurrent retries of an arena ticket purchase charge and grant exactly once", async () =>
    {
        Player(7013).Currency[CurrencyType.FreeCash] = 100;
        var request = new ReqBuyTicket { CurrencyType = 6001, Count = 1 };
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Post<ResBuyTicket>(7013, "wallet/buyticket", request, "b013")));
        Check(responses.All(r => r.Equals(responses[0])) && Player(7013).Currency[CurrencyType.FreeCash] == 0 &&
            Player(7013).Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 1, "concurrent retries duplicated the charge or ticket");
        using var reused = await Send(7013, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 2 }, "b013");
        Check((int)reused.StatusCode == 409 && Player(7013).Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 1,
            "a reused purchase nonce accepted a different quantity");
    });
    await Test("failed arena ticket saves roll back the charge and permit one successful retry", async () =>
    {
        var user = Player(7015);
        user.Currency[CurrencyType.FreeCash] = 100;
        string before = JsonConvert.SerializeObject(State());
        Directory.CreateDirectory(save + ".tmp");
        try
        {
            using var failedSave = await Send(7015, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 }, "b015");
            Check((int)failedSave.StatusCode == 500, "purchase acknowledged a failed save");
        }
        finally { Directory.Delete(save + ".tmp"); }
        Check(JsonConvert.SerializeObject(State()) == before, "failed purchase save left a partial wallet or receipt");
        await Post<ResBuyTicket>(7015, "wallet/buyticket", new ReqBuyTicket { CurrencyType = 6001, Count = 1 }, "b015");
        Check(user.Currency[CurrencyType.FreeCash] == 0 && user.Currency.GetValueOrDefault(CurrencyType.ArenaTicket) == 1,
            "purchase could not recover after the failed save");
    });
    await Test("special best-of-three validates rounds and swaps unique ranks", async () =>
    {
        var before = await Post<ResGetSpecialArena>(7010, "arena/special/get", new ReqGetSpecialArena());
        var target = await Target(7010, true);
        var begin = await Post<ResSpecialArenaStart>(7010, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target });
        Check(begin.SimulationTarget == SpecialArenaSimulationTarget.Client && begin.Enemy.Character.Count == 15, "not client simulation");
        await Status(7010, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target, Result = { new NetSpecialArenaRoundResult { Round = 1, IsWin = true }, new NetSpecialArenaRoundResult { Round = 1, IsWin = true } } }, 400);
        var result = await Post<ResSpecialArenaResult>(7010, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target, Result = { new NetSpecialArenaRoundResult { Round = 1, IsWin = true }, new NetSpecialArenaRoundResult { Round = 2, IsWin = true } } });
        Check(result.SpecialArenaCount == 1 && result.Battle.User.After.Rank <= before.User.Rank, "rank exchange incorrect");
        var refreshed = await Post<ResGetUserData>(7010, "User/Get", new ReqGetUserData());
        Check(refreshed.User.SpecialArenaCount == 1, "user refresh reset special arena attempts");
        var top = await Post<ResGetSpecialArenaTopRank>(7010, "arena/special/toprank", new ReqGetSpecialArenaTopRank());
        Check(top.RankList.Select(x => x.Rank).Distinct().Count() == top.RankList.Count, "duplicate special ranks");
    });
    await Test("unlocked content, session, invalid enemies and unsupported simulation are checked", async () =>
    {
        await Status(0, "arena/get", new ReqGetArena(), 401);
        await Status(7001, "arena/start", new ReqArenaStart { EnemyUsn = 7001 }, 400);
        await Status(7001, "arena/start", new ReqArenaStart { EnemyUsn = -1 }, 400);
        Player(7008).LastNormalStageCleared = 6000001; Player(7008).FieldInfoNew.Clear();
        await Status(7008, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = await Target(7020, true) }, 403);
        await Status(7001, "arena/special/simulation/result", new ReqSpecialArenaResultV2 { EnemyUsn = 1 }, 400);
    });
    await Test("special timed rewards accrue once, claims are idempotent and time cannot rewind", async () =>
    {
        await Post<ResGetSpecialArena>(7004, "arena/special/get", new ReqGetSpecialArena());
        clock.Now = clock.Now.AddHours(1);
        var show = await Post<ResShowSpecialArenaReward>(7004, "arena/special/showreward", new ReqShowSpecialArenaReward());
        Check(show.Reward.Currency.Any(x => x.Type == 5000 && x.Value > 0), "time rewards did not accrue");
        long old = Player(7004).Currency.GetValueOrDefault(CurrencyType.ArenaChip);
        var claim = await Post<ResObtainSpecialArenaReward>(7004, "arena/special/obtainreward", new ReqObtainSpecialArenaReward(), "41");
        long balance = Player(7004).Currency.GetValueOrDefault(CurrencyType.ArenaChip);
        Check(balance > old && claim.Equals(await Post<ResObtainSpecialArenaReward>(7004, "arena/special/obtainreward", new ReqObtainSpecialArenaReward(), "41")), "claim retry failed");
        clock.Now = clock.Now.AddMinutes(-20);
        await Post<ResObtainSpecialArenaReward>(7004, "arena/special/obtainreward", new ReqObtainSpecialArenaReward());
        Check(Player(7004).Currency.GetValueOrDefault(CurrencyType.ArenaChip) == balance, "backward clock minted rewards");
        clock.Now = clock.Now.AddMinutes(20);
    });
    await Test("concurrent starts charge one pending battle and disk failure rolls back", async () =>
    {
        var target = await Target(7005, false);
        var begins = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Post<ResArenaStart>(7005, "arena/start", new ReqArenaStart { EnemyUsn = target }, "51")));
        Check(begins.All(x => x.Equals(begins[0])), "concurrent starts differed");
        string before = JsonConvert.SerializeObject(State());
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(7005, "arena/result", new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true }, 500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(JsonConvert.SerializeObject(State()) == before, "save failure left partial rank/currency state");
        await Post<ResArenaResult>(7005, "arena/result", new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true });
    });
    await Test("refresh rotates valid managed opponents and underfilled special squads stay excluded", async () =>
    {
        var a = await Post<ResGetArenaEnemyList>(7012, "arena/getenemylist", new ReqGetArenaEnemyList());
        var b = await Post<ResGetArenaEnemyList>(7012, "arena/getenemylist", new ReqGetArenaEnemyList());
        Check(!a.List2.Select(r => r.User.User.Usn).SequenceEqual(b.List2.Select(r => r.User.User.Usn)), "refresh always returns the same opponents");
        foreach (var npc in State().Users.Where(u => u.ManagedNpc != null && u.Characters.Count < 15))
            await Status(7012, "arena/special/getenemydata", new ReqGetSpecialArenaEnemyData { EnemyUsn = (long)npc.ID }, 404);
    });
    await Test("nonce-less delayed results cannot settle a second battle against the same opponent", async () =>
    {
        long target = await Target(7018, false);
        var req = new ReqArenaResult { EnemyUsn = target, TeamNumber = 1, IsWin = true };
        await Post<ResArenaStart>(7018, "arena/start", new ReqArenaStart { EnemyUsn = target });
        await Post<ResArenaResult>(7018, "arena/result", req);
        await Post<ResArenaStart>(7018, "arena/start", new ReqArenaStart { EnemyUsn = target });
        long chips = Player(7018).Currency.GetValueOrDefault(CurrencyType.ArenaChip);
        using var response = await Send(7018, "arena/result", req, "");
        Check((int)response.StatusCode == 400 && Player(7018).Arena!.Pending != null && chips == Player(7018).Currency.GetValueOrDefault(CurrencyType.ArenaChip), "old nonce-less body settled the second battle");
    });
    await Test("receipt pressure cannot turn an old encrypted result into a fresh battle result", async () =>
    {
        var request = JsonConvert.DeserializeObject<ReqArenaResult>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "result-request.json")))!;
        for (int i = 0; i < 130; i++) await Post<ResObtainSpecialArenaReward>(7002, "arena/special/obtainreward", new ReqObtainSpecialArenaReward());
        await Post<ResArenaStart>(7002, "arena/start", new ReqArenaStart { EnemyUsn = request.EnemyUsn });
        long chips = Player(7002).Currency.GetValueOrDefault(CurrencyType.ArenaChip);
        using var response = await Send(7002, "arena/result", request, "02");
        Check((response.IsSuccessStatusCode || (int)response.StatusCode == 409) && Player(7002).Arena!.Pending != null && chips == Player(7002).Currency.GetValueOrDefault(CurrencyType.ArenaChip), "evicted result settled a newer battle");
    });
    await Test("a team save using an account replaced by reload returns a stale-session error", () =>
    {
        var old = Player(7015); int index = State().Users.IndexOf(old);
        var current = JsonConvert.DeserializeObject<User>(JsonConvert.SerializeObject(old))!;
        State().Users[index] = current;
        var method = typeof(User).Assembly.GetType("EpinelPS.LobbyServer.Arena.ArenaTeams")!.GetMethod("Save", BindingFlags.Static | BindingFlags.NonPublic)!;
        try { method.Invoke(null, [old, new ReqSetTeam { Type = 3, Teams = { old.UserTeams[3].Teams[0].Clone() } }]); }
        catch (TargetInvocationException e) when (e.InnerException is Microsoft.AspNetCore.Http.BadHttpRequestException { StatusCode: 409 }) { return Task.CompletedTask; }
        throw new Exception("stale team save was accepted");
    });
    await Test("special rank swaps accrue old and new tier points on the correct side of the battle", async () =>
    {
        var before = await Post<ResGetSpecialArena>(7020, "arena/special/get", new ReqGetSpecialArena());
        var top = await Post<ResGetSpecialArenaTopRank>(7020, "arena/special/toprank", new ReqGetSpecialArenaTopRank());
        long target = top.RankList.First(x => x.Rank < before.User.Rank).User.Usn;
        decimal points = Player(7020).Arena!.PointScaled;
        int oldRate = data.ArenaTimeRewards[before.User.Tier].TimeStackReward.Single(r => (int)r.ItemType == 9).ItemValue;
        await Post<ResSpecialArenaStart>(7020, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target });
        clock.Now = clock.Now.AddMinutes(5);
        var result = await Post<ResSpecialArenaResult>(7020, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target,
            Result = { new NetSpecialArenaRoundResult { Round = 1, IsWin = true }, new NetSpecialArenaRoundResult { Round = 2, IsWin = true } } });
        int newRate = data.ArenaTimeRewards[result.Battle.User.After.Tier].TimeStackReward.Single(r => (int)r.ItemType == 9).ItemValue;
        clock.Now = clock.Now.AddMinutes(5);
        await Post<ResGetSpecialArena>(7020, "arena/special/get", new ReqGetSpecialArena());
        Check(Player(7020).Arena!.PointScaled - points == 5m * oldRate + 5m * newRate, "tier change applied retroactively");
    });
    await Test("late entrants cannot alter or receive ranking mail for past days", async () =>
    {
        var top = await Post<ResGetArenaTopRank>(7001, "arena/toprank", new ReqGetArenaTopRank());
        var old = top.RankList.First(r => r.User.Usn < 10000 && r.Rating == 1000 && data.ArenaRewards.Values.Any(x => x.MaxRank == r.Rank));
        int rewardId = data.ArenaRewards.Values.Single(r => old.Rank >= r.MinRank && (r.MaxRank == 0 || old.Rank <= r.MaxRank)).DailyRewardId;
        var late = JsonConvert.DeserializeObject<User>(JsonConvert.SerializeObject(Player(7006)))!;
        late.ID = 1; late.Arena = null; late.ManagedNpc = null; late.MailDatas.Clear();
        State().Users.Add(late);
        using (var db = GameContext.CreateNew()) { db.Users.Add(new GameUser { ID = 1, Nickname = "Late", LastAction = clock.Now.UtcDateTime }); db.SaveChanges(); }
        clock.Now = clock.Now.AddDays(2);
        await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        var mail = Player((ulong)old.User.Usn).MailDatas.Values.First(m => m.Title.Str == "新手竞技场每日排名奖励");
        var expected = data.RewardDataRecords[rewardId].Rewards.Select(r => ((int)r.RewardType, r.RewardId, r.RewardValue));
        Check(mail.Items.Select(r => (r.RewardType, r.RewardId, r.RewardValue)).SequenceEqual(expected), "late entrant changed historical rank rewards");
        Check(Player(1).MailDatas.Count == 0, "late entrant received pre-enrollment rewards");
    });
    await Test("special attempts, daily refill, timeout and seasonal boundaries cannot replay a battle", async () =>
    {
        long target = await Target(7016, true);
        for (int i = 0; i < 2; i++)
        {
            await Post<ResSpecialArenaStart>(7016, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target });
            await Post<ResSpecialArenaResult>(7016, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target,
                Result = { new NetSpecialArenaRoundResult { Round = 1 }, new NetSpecialArenaRoundResult { Round = 2 } } });
        }
        await Status(7016, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target }, 400);
        Player(7016).Currency[CurrencyType._2nd_Arena_Ticket] = 1;
        await Post<ResSpecialArenaStart>(7016, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target });
        Check(Player(7016).Currency[CurrencyType._2nd_Arena_Ticket] == 0, "special paid ticket not spent");
        clock.Now = clock.Now.AddMinutes(16);
        await Status(7016, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target,
            Result = { new NetSpecialArenaRoundResult { Round = 1 }, new NetSpecialArenaRoundResult { Round = 2 } } }, 409);
        clock.Now = new DateTimeOffset(clock.Now.UtcDateTime.Date.AddHours(20).AddMinutes(1), TimeSpan.Zero);
        var refreshed = await Post<ResGetUserData>(7016, "User/Get", new ReqGetUserData { IsSimple = true });
        Check(refreshed.User.ArenaCount == 0 && refreshed.User.SpecialArenaCount == 0,
            "user refresh exposed yesterday's arena attempts before re-entering arena");
        Check((await Post<ResGetSpecialArena>(7016, "arena/special/get", new ReqGetSpecialArena())).SpecialArenaCount == 0, "daily attempts not reset");
        async Task CheckCountdown(TimeSpan remaining)
        {
            var entry = await Post<ResGetSpecialArena>(7016, "arena/special/get", new ReqGetSpecialArena());
            var schedule = entry.Schedules.Single().Periodic ?? throw new Exception("no recurring special arena schedule");
            Check(schedule.Period == TimeSpan.FromDays(14).Ticks && schedule.Duration == schedule.Period,
                "special arena season has a gap or a wrong period");
            Check(schedule.InitialStartTime + schedule.Duration - clock.Now.UtcDateTime.Ticks == remaining.Ticks,
                "special arena countdown disagrees with settlement");
        }
        clock.Now = new DateTimeOffset(2026, 11, 19, 19, 58, 0, TimeSpan.Zero);
        await CheckCountdown(TimeSpan.FromMinutes(2));
        await Post<ResSpecialArenaStart>(7016, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = target });
        clock.Now = clock.Now.AddMinutes(3);
        await Status(7016, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = target,
            Result = { new NetSpecialArenaRoundResult { Round = 1, IsWin = true }, new NetSpecialArenaRoundResult { Round = 2, IsWin = true } } }, 409);
        await CheckCountdown(TimeSpan.FromDays(14) - TimeSpan.FromMinutes(1));
        var reward = await Post<ResShowSpecialArenaReward>(7006, "arena/special/showreward", new ReqShowSpecialArenaReward());
        Check(reward.Reward.Currency.Single(x => x.Type == 5000).Value <= 9999 && Player(7006).Arena!.BoxTicks <= TimeSpan.TicksPerDay, "offline box exceeded cap");
    });
    await Test("user refresh preserves consumed attempts if the clock rewinds across daily reset", async () =>
    {
        var target = await Target(7019, false);
        await Post<ResArenaStart>(7019, "arena/start", new ReqArenaStart { EnemyUsn = target });
        await Post<ResArenaResult>(7019, "arena/result", new ReqArenaResult { EnemyUsn = target, TeamNumber = 1 });
        var present = clock.Now;
        try
        {
            clock.Now = clock.Now.AddMinutes(-2);
            var refreshed = await Post<ResGetUserData>(7019, "User/Get", new ReqGetUserData { IsSimple = true });
            var entry = await Post<ResGetArena>(7019, "arena/get", new ReqGetArena());
            Check(entry.ArenaCount == 1 && refreshed.User.ArenaCount == 1,
                "clock rollback changed the user snapshot count while arena kept the consumed attempt");
        }
        finally { clock.Now = present; }
    });
    await Test("daily and season ranking mail are issued once, and mail cannot pay twice", async () =>
    {
        clock.Now = new DateTimeOffset(2026, 11, 20, 13, 0, 0, TimeSpan.Zero);
        await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        var mails = Player(7001).MailDatas.Values.Where(x => x.Title.Str.Contains("竞技场")).ToArray();
        Check(mails.Length >= 3, "daily/season ranking rewards absent");
        int count = mails.Length;
        await Post<ResGetArena>(7001, "arena/get", new ReqGetArena());
        Check(Player(7001).MailDatas.Values.Count(x => x.Title.Str.Contains("竞技场")) == count, "duplicate ranking mail");
        var request = new ReqObtainMail2 { Msn = mails[0].Msn };
        await Post<ResObtainMail2>(7001, "mail/obtain2", request);
        var balance = JsonConvert.SerializeObject(Player(7001).Currency);
        await Post<ResObtainMail2>(7001, "mail/obtain2", request);
        Check(JsonConvert.SerializeObject(Player(7001).Currency) == balance, "mail paid twice");
    });
    await Test("rank mail claims restore attachments and balances after a failed save", async () =>
    {
        var mail = Player(7007).MailDatas.Values.First(x => x.State == 1);
        string before = JsonConvert.SerializeObject(Player(7007));
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(7007, "mail/obtain2", new ReqObtainMail2 { Msn = mail.Msn }, 500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(JsonConvert.SerializeObject(Player(7007)) == before, "mail save failure changed inventory/state");
        await Post<ResAllObtainMail>(7007, "mail/allobtain", new ReqAllObtainMail());
        var wallet = JsonConvert.SerializeObject(Player(7007).Currency);
        await Post<ResObtainMail2>(7007, "mail/obtain2", new ReqObtainMail2 { Msn = mail.Msn });
        Check(JsonConvert.SerializeObject(Player(7007).Currency) == wallet, "single claim paid an all-claimed mail");
    });
    await Test("mail reward task triggers wait for the durable grant and cannot duplicate on retry", async () =>
    {
        int bgm = data.jukeboxListDataRecords.Keys.First(k => !Player(7017).JukeboxBgm.Contains(k));
        long msn = 900000001;
        Player(7017).MailDatas[msn] = new NetUserMailData { Msn = msn, State = 1, HasReward = true, Title = new() { Str = "BGM" },
            Items = { new NetMailRewardItem { RewardType = (int)RewardType.Bgm, RewardId = bgm, RewardValue = 1, ExpiredAt = DateTime.UtcNow.AddDays(30).Ticks } } };
        using var db = GameContext.CreateNew();
        int count = db.Triggers.Count(t => t.UserId == 7017 && t.Type == Trigger.ObtainJukeboxTheme);
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(7017, "mail/obtain2", new ReqObtainMail2 { Msn = msn }, 500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(db.Triggers.Count(t => t.UserId == 7017 && t.Type == Trigger.ObtainJukeboxTheme) == count && !Player(7017).JukeboxBgm.Contains(bgm), "uncommitted mail wrote task triggers");
        await Post<ResObtainMail2>(7017, "mail/obtain2", new ReqObtainMail2 { Msn = msn });
        await Post<ResObtainMail2>(7017, "mail/obtain2", new ReqObtainMail2 { Msn = msn });
        Check(db.Triggers.Count(t => t.UserId == 7017 && t.Type == Trigger.ObtainJukeboxTheme) == count + 1, "mail retry duplicated task trigger");
    });
    await Test("a pending battle persists its exact snapshot for the next process", async () =>
    {
        long target = await Target(7014, false);
        var start = await Post<ResArenaStart>(7014, "arena/start", new ReqArenaStart { EnemyUsn = target }, "71");
        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "pending-battle.json"), JsonConvert.SerializeObject(new { target, response = Convert.ToBase64String(start.ToByteArray()) }));
        var saved = JObject.Parse(File.ReadAllText(save));
        var pending = saved["Users"]!.Single(u => (ulong)u["ID"]! == 7014)["Arena"]!["Pending"]!;
        Check((long)pending["EnemyId"]! == target && Convert.FromBase64String((string)pending["Enemy"]!).SequenceEqual(start.Enemy.ToByteArray()), "pending snapshot missing from disk");
    });
    foreach (var sample in new (string Name, int Attacker, int Defender, bool Won, int AfterAttacker, int AfterDefender, bool NpcAttack, bool NpcDefense)[]
    {
        ("equal ratings", 1000, 1000, true, 1020, 980, false, false),
        ("underdog win", 1720, 1800, true, 1745, 1775, false, true),
        ("underdog loss", 1720, 1800, false, 1705, 1815, false, true),
        ("NPC favorite win", 1800, 1720, true, 1815, 1705, true, false),
        ("NPC favorite loss", 1800, 1720, false, 1775, 1745, true, false),
        ("NPC upset at a 400 point gap", 1000, 1400, true, 1036, 1364, true, true),
        ("NPC favorite at a 400 point gap", 1400, 1000, true, 1404, 996, true, true),
        ("zero floor", 10, 10, true, 30, 0, false, false),
        ("extreme upset", 0, int.MaxValue, true, 40, int.MaxValue - 40, false, true),
        ("integer ceiling", int.MaxValue, int.MaxValue, true, int.MaxValue, int.MaxValue - 20, true, false),
        ("minimum transfer", 2000, 0, true, 2001, 0, false, true)
    })
    {
        await Test("rookie dynamic rating: " + sample.Name, async () =>
        {
            var (attacker, defender) = await RatingPair(sample.NpcAttack, sample.NpcDefense);
            attacker.Arena!.Rating = sample.Attacker;
            defender.Arena!.Rating = sample.Defender;
            await Post<ResArenaStart>(attacker.ID, "arena/start", new ReqArenaStart { EnemyUsn = (long)defender.ID });
            var request = new ReqArenaResult { EnemyUsn = (long)defender.ID, TeamNumber = 1, IsWin = sample.Won };
            string nonce = Guid.NewGuid().ToString("N");
            var result = await Post<ResArenaResult>(attacker.ID, "arena/result", request, nonce);
            Check(result.ArenaResult.User.BeforeRating == sample.Attacker && result.ArenaResult.Enemy.BeforeRating == sample.Defender &&
                result.ArenaResult.User.AfterRating == sample.AfterAttacker && result.ArenaResult.Enemy.AfterRating == sample.AfterDefender,
                $"expected {sample.AfterAttacker}/{sample.AfterDefender}, got {result.ArenaResult.User.AfterRating}/{result.ArenaResult.Enemy.AfterRating}");
            Check(attacker.Arena.Rating == sample.AfterAttacker && defender.Arena.Rating == sample.AfterDefender,
                "response and participant ratings disagree");
            var attack = NetRookieArenaRecordData.Parser.ParseFrom(attacker.Arena.RookieRecords.Single());
            var defense = NetRookieArenaRecordData.Parser.ParseFrom(defender.Arena.RookieRecords.Single());
            Check(attack.IsAttack && !defense.IsAttack && attack.IsWin == sample.Won && defense.IsWin != sample.Won &&
                attack.BeforeRating == sample.Attacker && attack.AfterRating == sample.AfterAttacker &&
                defense.BeforeRating == sample.Defender && defense.AfterRating == sample.AfterDefender && attack.MatchId == defense.MatchId,
                "attack/defense history disagrees with the actual rating transfer");
            var persisted = JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(save))!;
            Check(persisted.Users.Single(u => u.ID == attacker.ID).Arena!.Rating == sample.AfterAttacker &&
                persisted.Users.Single(u => u.ID == defender.ID).Arena!.Rating == sample.AfterDefender, "ratings were not durably saved");
            var replay = await Post<ResArenaResult>(attacker.ID, "arena/result", request, nonce);
            Check(replay.Equals(result) && attacker.Arena.Rating == sample.AfterAttacker && defender.Arena.Rating == sample.AfterDefender &&
                attacker.Arena.RookieRecords.Count == 1 && defender.Arena.RookieRecords.Count == 1, "retry applied the transfer twice");
            if (sample.Name == "underdog win")
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "rating-retry.json"), JsonConvert.SerializeObject(new
                { attacker = attacker.ID, defender = defender.ID, nonce, response = Convert.ToBase64String(result.ToByteArray()) }));
        });
    }
    await Test("rookie rating uses both current ratings when a started battle settles", async () =>
    {
        var (attacker, defender) = await RatingPair(false, true);
        await Post<ResArenaStart>(attacker.ID, "arena/start", new ReqArenaStart { EnemyUsn = (long)defender.ID });
        attacker.Arena!.Rating = 1720; defender.Arena!.Rating = 1800;
        var result = await Post<ResArenaResult>(attacker.ID, "arena/result", new ReqArenaResult { EnemyUsn = (long)defender.ID, TeamNumber = 1, IsWin = true });
        Check(result.ArenaResult.User.BeforeRating == 1720 && result.ArenaResult.Enemy.BeforeRating == 1800 &&
            attacker.Arena.Rating == 1745 && defender.Arena.Rating == 1775, "settlement used stale ratings or updated one side before calculating the other");
    });
    await Test("autonomous NPC rookie matches use the same dynamic rating transfer", async () =>
    {
        var enabled = State().Users.Where(u => u.ManagedNpc != null).ToDictionary(u => u.ID, u => u.ManagedNpc!.Enabled);
        try
        {
            foreach (var id in enabled.Keys) Player(id).ManagedNpc!.Enabled = false;
            var (attacker, defender) = await RatingPair(true, true);
            attacker.Arena!.Rating = 1720; defender.Arena!.Rating = 1800;
            attacker.Arena.RookieCount = 4; attacker.Arena.SpecialCount = 2;
            var assembly = typeof(User).Assembly;
            var scopeType = assembly.GetType("EpinelPS.Utils.RewardMutationScope")!;
            var serviceType = assembly.GetType("EpinelPS.LobbyServer.Arena.ArenaService")!;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            using var scope = (IDisposable)Activator.CreateInstance(scopeType, flags, null, [attacker, clock.Now.UtcDateTime], null)!;
            var service = Activator.CreateInstance(serviceType, flags, null, [attacker, clock.Now.UtcDateTime, null], null)!;
            int played = (int)serviceType.GetMethod("RunNpcRoutine", flags)!.Invoke(service, null)!;
            Check(played == 1 && attacker.Arena.RookieCount == 5 && attacker.Arena.Rating == 1745 && defender.Arena.Rating == 1775,
                $"NPC routine did not share rating settlement: {played} matches, {attacker.Arena.Rating}/{defender.Arena.Rating}");
            Check(NetRookieArenaRecordData.Parser.ParseFrom(defender.Arena.RookieRecords.Single()).AfterRating == 1775,
                "autonomous defense record lost the dynamic rating");
        }
        finally
        {
            foreach (var entry in enabled) Player(entry.Key).ManagedNpc!.Enabled = entry.Value;
        }
    });
}
if (!restarting)
{
    foreach (var scenario in new[]
    {
        (Name: "two wins", Wins: new[] { true, true }, Won: true),
        (Name: "two losses", Wins: new[] { false, false }, Won: false),
        (Name: "three-round win", Wins: new[] { false, true, true }, Won: true),
        (Name: "three-round loss", Wins: new[] { true, false, false }, Won: false)
    })
    await Test("special client zero-based rounds settle " + scenario.Name + " exactly once", async () =>
    {
        var (attacker, defender) = await RatingPair(false, false);
        // Put the attacker below this opponent so a win must exchange both ranks.
        (attacker.Arena!.SpecialRank, defender.Arena!.SpecialRank) = (defender.Arena!.SpecialRank, attacker.Arena!.SpecialRank);
        long attackRank = attacker.Arena.SpecialRank, defendRank = defender.Arena.SpecialRank;
        await Post<ResSpecialArenaStart>(attacker.ID, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = (long)defender.ID });
        var request = new ReqSpecialArenaResult { EnemyUsn = (long)defender.ID,
            Result = { scenario.Wins.Select((won, round) => new NetSpecialArenaRoundResult { Round = round, IsWin = won }) } };
        string nonce = Guid.NewGuid().ToString("N");
        var result = await Post<ResSpecialArenaResult>(attacker.ID, "arena/special/result", request, nonce);
        Check(result.Battle.User.After.Rank == (scenario.Won ? defendRank : attackRank) &&
            result.Battle.Enemy.After.Rank == (scenario.Won ? attackRank : defendRank), "wrong best-of-three rank settlement");
        Check(attacker.Arena.SpecialCount == 1 && attacker.Arena.Pending == null, "completed battle remained pending or charged again");
        var attackRecord = NetSpecialArenaRecordData.Parser.ParseFrom(attacker.Arena.SpecialRecords.Single());
        var defendRecord = NetSpecialArenaRecordData.Parser.ParseFrom(defender.Arena.SpecialRecords.Single());
        Check(attackRecord.IsWin == scenario.Won && defendRecord.IsWin != scenario.Won &&
            attackRecord.IsAttack && !defendRecord.IsAttack, "attack and defense records disagree with client outcome");
        string settled = JsonConvert.SerializeObject(State());
        Check(result.Equals(await Post<ResSpecialArenaResult>(attacker.ID, "arena/special/result", request, nonce)) &&
            settled == JsonConvert.SerializeObject(State()), "retried zero-based result settled twice");
    });
    await Test("special malformed round sequences preserve the pending battle and both ranks", async () =>
    {
        var (attacker, defender) = await RatingPair(false, false);
        if (attacker.Arena!.SpecialRank < defender.Arena!.SpecialRank)
            (attacker.Arena.SpecialRank, defender.Arena.SpecialRank) = (defender.Arena.SpecialRank, attacker.Arena.SpecialRank);
        await Post<ResSpecialArenaStart>(attacker.ID, "arena/special/start", new ReqSpecialArenaStart { EnemyUsn = (long)defender.ID });
        var before = JToken.FromObject(State());
        foreach (var ids in new[] { Array.Empty<int>(), new[] { 0 }, new[] { 0, 0 }, new[] { 0, 2 },
            new[] { -1, 0 }, new[] { 2, 3 }, new[] { 0, 1, 3 }, new[] { 0, 1, 2, 3 } })
        {
            await Status(attacker.ID, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = (long)defender.ID,
                Result = { ids.Select(round => new NetSpecialArenaRoundResult { Round = round, IsWin = true }) } }, 400);
            Check(JToken.DeepEquals(before, JToken.FromObject(State())), "invalid round sequence changed saved state");
        }
        await Status(attacker.ID, "arena/special/result", new ReqSpecialArenaResult { EnemyUsn = (long)defender.ID,
            Result = { new NetSpecialArenaRoundResult { Round = 0, IsWin = true }, new NetSpecialArenaRoundResult { Round = 1, IsWin = false } } }, 400);
        Check(JToken.DeepEquals(before, JToken.FromObject(State())), "unfinished tied match changed saved state");
    });
}
ReqSyncBadge ArenaBadgeRequest()
{
    var request = new ReqSyncBadge { LastBadgeSeq = -1, LastUniqueBadgeSeq = -1 };
    foreach (var location in new[] { "10", "11", "12", "13", "11", "74", "75", "1", "011" })
    {
        request.NewClientBadgeList.Add(new NetBadge { Seq = -1, BadgeGuid = ByteString.CopyFrom(Guid.NewGuid().ToByteArray()),
            BadgeContent = BadgeContents.ContentsOpen, Location = location });
        request.NewUniqueBadgeList.Add(new NetUniqueBadge { Seq = -1, BadgeGuid = ByteString.CopyFrom(Guid.NewGuid().ToByteArray()),
            BadgeContent = BadgeContents.ContentsOpen, Location = location });
    }
    foreach (var type in new[] { BadgeContents.UserFrame, BadgeContents.JukeboxTheme, BadgeContents.ChampionArenaParticipating })
    {
        request.NewClientBadgeList.Add(new NetBadge { Seq = -1, BadgeContent = type, Location = "11" });
        request.NewUniqueBadgeList.Add(new NetUniqueBadge { Seq = -1, BadgeContent = type, Location = "11" });
    }
    return request;
}
if (restarting)
{
    await Test("Arena unlock acknowledgements survive restart without resurrecting the deleted entrance", async () =>
    {
        var player = Player(7018);
        var next = player.LastBadgeSeq;
        var expected = ResSyncBadge.Parser.ParseFrom(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "arena-unlocks.bin")));
        var restored = await Post<ResSyncBadge>(7018, "badge/sync", ArenaBadgeRequest());
        Check(expected.Equals(restored) && restored.UniqueBadgeList.Count == 4 && next == player.LastBadgeSeq,
            "restart or retried unlocks reassigned sequences or restored the deleted notification");
    });
    await Test("full login after clearing Arena 11 and 12 excludes the closed champion reminder and preserves the shop", async () =>
    {
        const ulong id = 7018;
        var player = Player(id);
        // Exercise the no-season fallback explicitly even when earlier calls seeded a live tournament.
        State().Arena!.Championship = null;
        var stored = player.Arena!.UnlockBadgeReceipts!;
        var special = stored.Single(b => b.Location == "12" && !b.Unique);
        await Post<ResDeleteBadge>(id, "badge/delete", new ReqDeleteBadge { BadgeSeqList = { special.Seq } });
        var stateBefore = JsonConvert.SerializeObject(player);
        var login = new ReqSyncBadge { LastBadgeSeq = -1, LastUniqueBadgeSeq = -1 };
        var reply = await Post<ResSyncBadge>(id, "badge/sync", login);
        var visible = reply.BadgeList.Where(b => b.BadgeContent == BadgeContents.ContentsOpen).ToArray();
        Check(visible.Length == 1 && visible[0].Location == "10" && reply.BadgeList.Any(b => b.BadgeContent == BadgeContents.NikkeNew),
            "full sync must only hide the inaccessible champion unlock, preserving shop and non-Arena badges");
        Check(reply.UniqueBadgeList.Count == 4 && reply.UniqueBadgeList.Any(b => b.Location == "13") &&
            JsonConvert.SerializeObject(player) == stateBefore, "suppression must preserve unlock history and receipts");
        var retry = ArenaBadgeRequest();
        var champion = retry.NewClientBadgeList.Single(b => b.Location == "13");
        var ack = await Post<ResSyncBadge>(id, "badge/sync", new ReqSyncBadge { NewClientBadgeList = { champion } });
        Check(ack.BadgeList.Any(b => b.Location == "13" && b.Seq == stored.Single(x => !x.Unique && x.Location == "13").Seq),
            "a pending client upload still needs its original acknowledgement");
    });
    await Test("recorded arena overview visits survive a server restart", async () =>
    {
        Check(Player(7020).Arena!.OverviewEnteredUtc is { } saved && saved > DateTime.UnixEpoch &&
            await ArenaEnteredAt(7020) == DateTime.SpecifyKind(saved, DateTimeKind.Utc), "restart lost or replaced the recorded overview visit");
        Check(await ArenaEnteredAt(7019) == clock.Now.AddHours(4).UtcDateTime,
            "restart lost the later overview visit after local midnight");
        var entry = await Post<ResGetArena>(7020, "arena/get", new ReqGetArena());
        Check(entry.ArenaCount == 0, "recording a visit spent a free entry");
    });
}
else
{
    await Test("badge sync traces empty and populated client lists across an Arena visit without applying them", async () =>
    {
        const ulong id = 7020;
        var player = Player(id);
        var expected = new ResSyncBadge();
        expected.BadgeList.AddRange(player.Badges.Select(b => b.ToNet()));
        var before = player.LastBadgeSeq;
        var output = Console.Out;
        using var capture = new StringWriter();
        try
        {
            Console.SetOut(capture);
            Check(expected.Equals(await Post<ResSyncBadge>(id, "badge/sync", new ReqSyncBadge())), "empty sync changed");
            await Post<ResRecordContentEnter>(id, "badge/record/content", new ReqRecordContentEnter { ContentType = NetEnteredContentType.Arena });
            var request = new ReqSyncBadge
            {
                LastBadgeSeq = 17, LastUniqueBadgeSeq = 19,
                NewClientBadgeList = { new NetBadge { Seq = 18, BadgeContent = BadgeContents.ContentsOpen, Location = "11\nnext" } },
                NewUniqueBadgeList = { new NetUniqueBadge { Seq = 20, BadgeContent = BadgeContents.ChampionArenaParticipating, Location = "13" } }
            };
            Check(expected.Equals(await Post<ResSyncBadge>(id, "badge/sync", request)), "sync changed the server reply");
        }
        finally { Console.SetOut(output); }
        const string prefix = "[ArenaBadgeSync] ";
        var rows = capture.ToString().Split('\n').Where(line => line.StartsWith(prefix)).Select(line => JObject.Parse(line[prefix.Length..])).ToArray();
        Check(rows.Length == 2 && !rows[0]["NewClientBadgeList"]!["Types"]!.Any() && !rows[0]["NewUniqueBadgeList"]!["Types"]!.Any(), "missing empty sync");
        var row = rows[1];
        Check((long)row["LastBadgeSeq"]! == 17 && (long)row["LastUniqueBadgeSeq"]! == 19 &&
            (DateTime)row["ArenaEnteredUtc"]! == player.Arena!.OverviewEnteredUtc &&
            (string?)row.SelectToken("NewClientBadgeList.Focus[0].Location") == "11\nnext" &&
            (int)row.SelectToken("NewUniqueBadgeList.Focus[0].Type")! == (int)BadgeContents.ChampionArenaParticipating &&
            !row.ToString().Contains("BadgeGuid"), "sync trace lost the visit, sequence or list details");
        Check(player.LastBadgeSeq == before && player.Badges.Count == expected.BadgeList.Count, "sync saved client badges");
    });
    await Test("badge sync counts 39379 records including late Arena unlocks and unknown types", async () =>
    {
        var request = new ReqSyncBadge { LastBadgeSeq = -1, LastUniqueBadgeSeq = -1 };
        for (int i = 0; i < 38273; i++)
            request.NewClientBadgeList.Add(new NetBadge { BadgeContent = BadgeContents.JukeboxTheme, Location = "theme" + i });
        foreach (var location in new[] { "11", "11", "{\"Id\":1,\"ContentsOpenTableId\":12}", "{invalid" })
            request.NewClientBadgeList.Add(new NetBadge { BadgeContent = BadgeContents.ContentsOpen, Location = location });
        request.NewClientBadgeList.Add(new NetBadge { BadgeContent = (BadgeContents)99999, Location = "ark_ARENA" });
        for (int i = 0; i < 1099; i++)
            request.NewUniqueBadgeList.Add(new NetUniqueBadge { BadgeContent = BadgeContents.UserFrame, Location = "11" });
        request.NewUniqueBadgeList.Add(new NetUniqueBadge { BadgeContent = BadgeContents.ContentsOpen, Location = "ChampionArena" });
        request.NewUniqueBadgeList.Add(new NetUniqueBadge { BadgeContent = BadgeContents.ChampionArenaParticipating });
        var output = Console.Out;
        using var capture = new StringWriter();
        try
        {
            Console.SetOut(capture);
            await Post<ResSyncBadge>(7020, "badge/sync", request);
        }
        finally { Console.SetOut(output); }
        const string prefix = "[ArenaBadgeSync] ";
        var line = capture.ToString().Split('\n').Single(l => l.StartsWith(prefix));
        var trace = JObject.Parse(line[prefix.Length..]);
        var regular = trace["NewClientBadgeList"]!;
        var unique = trace["NewUniqueBadgeList"]!;
        Check((int)trace["Version"]! == 2 && regular["Types"]!.Sum(t => (int)t["Count"]!) == 38278 &&
            unique["Types"]!.Sum(t => (int)t["Count"]!) == 1101 && regular["Types"]!.Any(t => (int)t["Type"]! == 99999),
            "truncated type histogram");
        Check((int)regular["ArenaMatches"]! == 4 && (int)unique["ArenaMatches"]! == 2 &&
            (int)regular["UnparsedUnlocks"]! == 1 && (int)regular.SelectToken("Unlocks[0].Count")! == 2 &&
            (int)regular.SelectToken("Unlocks[1].Id")! == 12 && (int)unique.SelectToken("Unlocks[0].Id")! == 13,
            "incorrect arena classification, duplicate count or unknown format handling");
        Check(line.Length < 4096 && !line.Contains("theme0") && unique["Focus"]!.Count() == 2,
            "unrelated details leaked into the summary or a late match was lost");
    });
    await Test("only the four played Arena unlocks are acknowledged, independent of other badge types and users", async () =>
    {
        var player = Player(7018);
        var request = ArenaBadgeRequest();
        foreach (int id in new[] { 1, 10, 11, 12, 13, 74, 75 }) player.ContentsOpenUnlocked[id] = new(true, true);
        var unrelated = player.AddBadge(BadgeContents.NikkeNew, "11").ToNet();
        var original = player.Badges.Select(b => b.ToNet()).ToArray();
        long next = player.LastBadgeSeq;
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(7018, "badge/sync", request, 500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(player.LastBadgeSeq == next && player.Arena!.UnlockBadgeReceipts == null, "failed save retained receipts");
        var parallel = await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Post<ResSyncBadge>(7018, "badge/sync", request)));
        var reply = parallel[0];
        Check(parallel.All(r => r.Equals(reply)) && player.LastBadgeSeq == next + 8, "retry allocated more than eight sequences");
        Check(reply.BadgeList.Take(original.Length).SequenceEqual(original) && player.Badges.Select(b => b.ToNet()).SequenceEqual(original),
            "ordinary server badges changed");
        var regular = reply.BadgeList.Skip(original.Length).ToArray();
        Check(regular.Length == 4 && reply.UniqueBadgeList.Count == 4 &&
            regular.Select(b => b.Seq).Concat(reply.UniqueBadgeList.Select(b => b.Seq)).Order().SequenceEqual(Enumerable.Range(0, 8).Select(i => next + i)),
            "wrong number of receipts or overlapping sequences");
        for (int i = 0; i < 4; i++)
        {
            var normal = request.NewClientBadgeList[i].Clone();
            normal.Seq = regular[i].Seq;
            var unique = request.NewUniqueBadgeList[i].Clone();
            unique.Seq = reply.UniqueBadgeList[i].Seq;
            Check(regular[i].Equals(normal) && reply.UniqueBadgeList[i].Equals(unique), "ack changed the location, type or GUID");
        }
        var delta = await Post<ResSyncBadge>(7018, "badge/sync", new ReqSyncBadge
            { LastBadgeSeq = regular.Last().Seq, LastUniqueBadgeSeq = reply.UniqueBadgeList[1].Seq });
        Check(delta.BadgeList.SequenceEqual(original) && delta.UniqueBadgeList.SequenceEqual(reply.UniqueBadgeList.Skip(2)),
            "independent cursors affected other badges");
        Player(7016).ContentsOpenUnlocked[11] = new(true, false);
        var unopened = await Post<ResSyncBadge>(7016, "badge/sync", new ReqSyncBadge { NewClientBadgeList = { request.NewClientBadgeList[1] } });
        Check(!unopened.BadgeList.Any(b => b.BadgeContent == BadgeContents.ContentsOpen) && !unopened.UniqueBadgeList.Any(),
            "unplayed unlock or other account was acknowledged");
        var deletion = new ReqDeleteBadge { BadgeSeqList = { regular[1].Seq, reply.UniqueBadgeList[0].Seq, -1 } };
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(7018, "badge/delete", deletion, 500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(reply.Equals(await Post<ResSyncBadge>(7018, "badge/sync", request)), "failed delete changed badges");
        await Post<ResDeleteBadge>(7018, "badge/delete", deletion);
        await Post<ResDeleteBadge>(7018, "badge/delete", deletion);
        var after = await Post<ResSyncBadge>(7018, "badge/sync", request);
        reply.BadgeList.Remove(regular[1]);
        Check(after.Equals(reply) && after.BadgeList.Contains(unrelated), "delete affected another badge or failed to persist");
        File.WriteAllBytes(Path.Combine(AppContext.BaseDirectory, "arena-unlocks.bin"), after.ToByteArray());
    });
    await Test("Arena badge reports the recorded overview visit without synthesising daily reminders", async () =>
    {
        // Free attempts, a half-full reward box and a new game day used to replace the visit
        // with 1970 to light a reminder. The Ark badge does not follow this value; report the visit.
        const ulong id = 7020;
        var arena = Player(id).Arena!;
        arena.OverviewEnteredUtc = null;
        arena.RewardHistory.Clear();
        arena.RookieCount = 0;
        arena.SpecialCount = 2;
        arena.ChipScaled = 5000 * 10000m;
        Check(await ArenaEnteredAtOrNull(id) == null, "an arena that was never opened reported an entry time");
        await Post<ResGetArena>(id, "arena/get", new ReqGetArena());
        await Post<ResGetSpecialArena>(id, "arena/special/get", new ReqGetSpecialArena());
        await Post<ResGetArenaEnemyList>(id, "arena/getenemylist", new ReqGetArenaEnemyList());
        await Post<ResGetSpecialArenaEnemyList>(id, "arena/special/getenemylist", new ReqGetSpecialArenaEnemyList());
        Check(await ArenaEnteredAtOrNull(id) == null, "opening a mode recorded an overview visit");
        var present = clock.Now;
        await Post<ResRecordContentEnter>(id, "badge/record/content", new ReqRecordContentEnter { ContentType = NetEnteredContentType.Arena });
        var visited = await ArenaEnteredAt(id);
        Check(visited >= present.UtcDateTime && visited == DateTime.SpecifyKind(arena.OverviewEnteredUtc!.Value, DateTimeKind.Utc),
            "the overview visit was not reported as recorded");
        try
        {
            var reset = new DateTimeOffset(present.UtcDateTime.Date.AddHours(State().ResetHourUtcTime), TimeSpan.Zero);
            if (reset <= present) reset = reset.AddDays(1);
            clock.Now = reset.AddMinutes(1);
            Check(await ArenaEnteredAt(id) == visited, "a new game day replaced the visit with a synthetic reminder");
        }
        finally { clock.Now = present; }
        Check(arena.RookieCount == 0 && arena.SpecialCount == 2 && arena.ChipScaled == 5000 * 10000m &&
            arena.RookieReminderSeenUtc == null && arena.SpecialReminderSeenUtc == null, "badge handling changed gameplay or reminder data");
    });
    await Test("quiet Arena badge reports the last overview visit across local midnight", async () =>
    {
        const ulong id = 7019;
        var arena = Player(id).Arena!;
        var firstVisit = clock.Now;
        var secondVisit = firstVisit.AddHours(4); // 21:00 to 01:00 in UTC+8, before the 04:00 game reset.
        var enter = new ReqRecordContentEnter { ContentType = NetEnteredContentType.Arena };
        try
        {
            arena.RookieCount = 5;
            arena.SpecialCount = 0;
            arena.ChipScaled = 1200 * 10000m;
            await Post<ResRecordContentEnter>(id, "badge/record/content", enter);
            clock.Now = firstVisit.AddSeconds(4);
            var claim = await Post<ResObtainSpecialArenaReward>(id, "arena/special/obtainreward", new ReqObtainSpecialArenaReward());
            Check(claim.Reward.Currency.Any(c => c.Type == 5000 && c.Value > 0), "the fixture did not claim a reward");
            var afterClaim = await ArenaEnteredAt(id);

            clock.Now = secondVisit;
            arena.ChipScaled = 1200 * 10000m;
            arena.AccruedUtc = secondVisit.UtcDateTime;
            await Post<ResRecordContentEnter>(id, "badge/record/content", enter);
            var afterVisit = await ArenaEnteredAt(id);
            clock.Now = secondVisit.AddSeconds(-1);
            await Post<ResRecordContentEnter>(id, "badge/record/content", enter);
            var afterOlderRequest = await ArenaEnteredAt(id);

            Check(afterClaim == firstVisit.UtcDateTime && afterVisit == secondVisit.UtcDateTime && afterOlderRequest == afterVisit,
                $"wrong overview entry after claim ({afterClaim:O}), revisit ({afterVisit:O}) or older request ({afterOlderRequest:O})");
            Check(arena.RookieCount == 5 && arena.SpecialCount == 0 && arena.ChipScaled == 1200 * 10000m,
                "recording a visit changed attempts or accrued rewards");
        }
        finally { clock.Now = firstVisit; }
    });
}
if (restarting)
{
    await Test("championship uses local players, protects roster edits, plays 159 matches and rolls over", async () =>
    {
        using (var more = GameContext.CreateNew()) ManagedNpcService.CreateBatch(more, 150, "cup-64", clock.Now.UtcDateTime);
        if (Environment.GetEnvironmentVariable("NIKKE_CUP_FIXTURE") is { } file)
        {
            var legacy = JsonConvert.DeserializeObject<ChampionSeason>(File.ReadAllText(file))!;
            var method = typeof(ChampionSeason).Assembly.GetType("EpinelPS.LobbyServer.Arena.ArenaService",true)!
                .GetMethod("RestoreQualifying",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
            var old = JsonConvert.SerializeObject(legacy.Matches.Where(m=>m.Size==0));
            var now = legacy.EarlyStartsUtc![120].AddMinutes(1);
            method.Invoke(null,[legacy,legacy.StartUtc.Ticks,now]);
            Check(legacy.Players.Count==64 && legacy.Matches.Count==128 && old==JsonConvert.SerializeObject(legacy.Matches.Take(12)), "migration");
            File.WriteAllText(file+".after", JsonConvert.SerializeObject(legacy));
            try { method.Invoke(null,[legacy,legacy.StartUtc.Ticks,now]); throw new Exception("repeat migration"); }
            catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is InvalidOperationException) {}
        }
        const ulong human = 7018, spectator = 7016;
        ChampionSeason Active() => State().Arena!.Championship!;
        DateTime start = State().Arena!.LastUtc;
        clock.Now = new DateTimeOffset(DateTime.SpecifyKind(start, DateTimeKind.Utc));
        var users = State().Users.Where(u => u.Arena?.SpecialJoinedUtc != null && !u.IsBanned).ToList();
        Console.WriteLine($"CUP static: rules {data.ChampionRules.Count}, ranks {data.ChampionRanks.Count}, candidates {users.Count}, teams {data.ChampionRules.Values.FirstOrDefault()?.TeamCount}, level {data.ChampionRules.Values.FirstOrDefault()?.CharacterLv}");
        foreach (var u in users) u.Arena!.PointScaled = u.ID == human ? 1000000000 : u.ManagedNpc != null ? 100000000 : 10000;
        State().Arena!.Championship = null;
        var entry = await Post<ResGetChampionArena>(human, "arena/champion/get", new ReqGetChampionArena());
        var activeLogin = await Post<ResSyncBadge>(human, "badge/sync", new ReqSyncBadge { LastBadgeSeq = -1, LastUniqueBadgeSeq = -1 });
        Check(activeLogin.BadgeList.Any(b => b.BadgeContent == BadgeContents.ContentsOpen && b.Location == "13"),
            "active tournament did not restore its unlock");
        var teamView = await Post<ResGetTeamData>(human, "team/get", new ReqGetTeamData());
        Check(teamView.TypeTeams.Single(t => t.Type == 19).Teams.Count == 5, "active champion lineup missing");
        Check(!entry.IsBan && entry.Group == 1 && entry.BadgeData.CanTeamSet && entry.Schedule.Schedules.Count == 1, "not seeded");
        Check(Active().Players.Count == 64 && Active().Players.Count(p => p.Npc) == 63, "incorrect NPC field");
        var first = Active().Players.First();
        Check(first.Id == (long)human && first.Lineups[0].Slots.Count == 25 && first.Lineups[0].Slots.All(s => s.Power > 0),
            "qualification or 25-character roster failed");
        var group = await Post<ResGetChampionArenaGroupList>(human, "arena/champion/getgrouplist", new ReqGetChampionArenaGroupList());
        Check(group.GroupUsers.Count == 4 && group.GroupUsers.All(u => u.Characters.Count == 5), "group/profile invalid");
        var badge = await Post<ResPermanentContentBadgeData>(human, "badge/permanentcontent", new ReqPermanentContentBadgeData());
        Check(badge.ChampionArenaBadgeData.Equals(entry.BadgeData), "entry and badge clocks disagree");
        var teams = new ReqSetChampionArenaTeam { Type = 19 };
        foreach (var team in first.Lineups[0].Slots.GroupBy(s => s.Round))
            teams.Teams.Add(new NetTeamData { TeamNumber = team.Key, Slots = { team.Select(s => new NetTeamSlot { Slot = s.Slot, Value = s.Csn }) } });
        var invalid = teams.Clone();
        invalid.Teams[1].Slots[0].Value = teams.Teams[0].Slots[0].Value;
        await Status(human,"arena/champion/setteam",invalid,400);
        await Status(spectator,"arena/champion/setteam",teams,403);
        var set = await Post<ResSetChampionArenaTeam>(human,"arena/champion/setteam",teams);
        Check(set.MostLatestTeamSetSaveInfo != null && set.Teams.Count == 5, "save failed");
        // Exercise the actual client route after a team save. An unhandled path can return HTTP 200 with no data.
        async Task<ResGetChampionArenaGroupList> OpenGroup(ulong viewer, int number) =>
            await Post<ResGetChampionArenaGroupList>(viewer, "arena/champion/group",
                new ReqGetChampionArenaGroupList { Group = number });
        var mine = await OpenGroup(human, 0);
        Check(mine.GroupUsers.Count == 4 && mine.GroupUsers.Select(u => u.UserWithLastSeasonRankCondition.User.Usn)
            .ToHashSet().SetEquals(Active().Players.Where(p => p.Group == entry.Group).Select(p => p.Id)),
            "client group route missing entrants after team save");
        Check(mine.GroupUsers.All(u => u.Characters.Select(c => c.Round).Order().SequenceEqual(Enumerable.Range(1, 5))
            && u.Characters.All(c => c.CharacterTableId > 0 && c.Level == 400 && c.Combat > 0)), "empty group squads");
        Check((await OpenGroup(spectator, 0)).Equals(mine), "default spectator group");
        var officialIds = Active().Players.Take(8).Select(p => p.Id).ToHashSet();
        var guests = await OpenGroup(human, 5);
        var guestIds = guests.GroupUsers.Select(p => p.UserWithLastSeasonRankCondition.User.Usn).ToHashSet();
        Check(guestIds.Count == 4 && !guestIds.Overlaps(officialIds)
            && guestIds.All(id => Player((ulong)id).ManagedNpc != null), "group 5 repeated the qualifiers");
        foreach (int page in new[] { 9, 11, 43 })
        {
            var alt = await OpenGroup(human, page);
            Check(alt.GroupUsers.Count == 4 && alt.GroupUsers.All(u => u.Characters.Count == 5 &&
                !officialIds.Contains(u.UserWithLastSeasonRankCondition.User.Usn)), "exhibition roster or squads");
        }
        var guestProfile = await Post<ResGetChampionArenaProfile>(human,"arena/champion/profile",
            new ReqGetChampionArenaProfile { Usn = guestIds.First() });
        Check(guestProfile.Teams.Count == 5 && guestProfile.Teams.All(t => t.Slots.Count == 5), "NPC profile");
        Check((await OpenGroup(spectator, 5)).Equals(guests), "exhibition changed for another viewer");
        var other = await OpenGroup(human, 2);
        Check(other.GroupUsers.Count == 4 && other.GroupUsers.Select(u => u.UserWithLastSeasonRankCondition.User.Usn)
            .ToHashSet().SetEquals(Active().Players.Where(p => p.Group == 2).Select(p => p.Id)), "group switch");
        Check(Active().Matches.Count == 0, "opening the group before play simulated a match");
        var profile = await Post<ResGetChampionArenaProfile>(human,"arena/champion/profile", new ReqGetChampionArenaProfile());
        Check(profile.Teams.Count == 5 && profile.Teams.All(t => t.Slots.Count == 5), "profile not complete");
        void Hour(int h) => clock.Now = new DateTimeOffset(Active().StartUtc.AddTicks((Active().EndUtc - Active().StartUtc).Ticks*h/336));
        Hour(10);
        Active().LeagueLockedUtc = clock.Now.UtcDateTime;
        var waiting = await Post<ResGetChampionArena>(human, "arena/champion/get", new ReqGetChampionArena());
        Check(waiting.Schedule.ScheduleType == ChampionArenaScheduleType.LeagueWait && !waiting.BadgeData.CanTeamSet &&
            waiting.BadgeData.NextSchedule.ScheduleType == ChampionArenaScheduleType.LeagueBattle &&
            waiting.Schedule.Schedules.Single().OnlyOnce.EndAt == entry.BadgeData.NextSchedule.Schedules.Single().OnlyOnce.EndAt,
            "early lock changed match time or failed to close edits");
        await Status(human,"arena/champion/setteam",teams,403);
        Hour(71);
        Check((await OpenGroup(human, 1)).Equals(mine) && Active().Matches.Count == 0,
            "league wait changed the lineup or started battles early");
        stateProperty.SetValue(null, JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(save))!);
        Check(Active().LeagueLockedUtc.HasValue && (await OpenGroup(human, 5)).Equals(guests),
            "restart lost league lock or NPC lineup");
        // The PC client calls groupresult, without a slash or a list suffix.
        Hour(98);
        var announced = await Post<ResGetChampionArena>(human, "arena/champion/get", new ReqGetChampionArena());
        Check(announced.Schedule.ScheduleType == ChampionArenaScheduleType.LeagueResult, "expected group results");
        var savedCup = JsonConvert.SerializeObject(Active());
        async Task<ResGetChampionArenaGroupResultList> ResultsFor(int number) =>
            await Post<ResGetChampionArenaGroupResultList>(human, "arena/champion/groupresult",
                new ReqGetChampionArenaGroupResultList { Group = number });
        var mineResults = await ResultsFor(0);
        Check(mineResults.Equals(await ResultsFor(1)), "default result group");
        foreach (int number in new[] { 1, 2, 5 })
        {
            var standings = await ResultsFor(number);
            var members = await OpenGroup(human, number);
            Check(standings.User.Select(r => r.Rank).SequenceEqual([1, 2, 3, 4]) &&
                standings.User.All(r => r.WinCount + r.LoseCount == 3 && r.GroupUser.Characters.Count == 5) &&
                standings.User.Sum(r => r.WinCount) == 6 &&
                standings.User.Select(r => r.GroupUser.UserWithLastSeasonRankCondition.User.Usn).ToHashSet()
                    .SetEquals(members.GroupUsers.Select(p => p.UserWithLastSeasonRankCondition.User.Usn)), $"groupresult {number}");
        }
        var myGames = await Post<ResGetChampionArenaGroupReplay>(human,"arena/champion/groupreplay",new ReqGetChampionArenaGroupReplay());
        Check(myGames.Matches.Count == 3 && myGames.Matches.All(g => g.Replays.Count is >= 3 and <= 5) &&
            myGames.Matches.Count(g => g.IsWin) == mineResults.User.Single(r =>
                r.GroupUser.UserWithLastSeasonRankCondition.User.Usn == (long)human).WinCount, "league replay mismatch");
        var draw = await Post<ResChampionArenaMatchList>(human,"arena/champion/match",new ReqChampionArenaMatchList { Group = 1 });
        Check(draw.Matches.Count == 4 && draw.Matches.All(m => !m.IsMatch) &&
            JsonConvert.SerializeObject(Active()) == savedCup, "reading results changed saved matches or schedule");
        await Status(0, "arena/champion/groupresult", new ReqGetChampionArenaGroupResultList(), 401);
        Console.WriteLine("PASS: client groupresult returns four ranked players per group, league rounds and unchanged draw");
        Hour(105);
        var league = await Post<ResGetChampionArenaGroupResultList>(human,"arena/champion/getgroupresultlist",new ReqGetChampionArenaGroupResultList());
        Check(league.User.Count == 4 && league.User.All(u => u.WinCount+u.LoseCount == 3), "league");
        var results = await Post<ResGetChampionArenaGroupResultList>(human, "arena/champion/group/result",
            new ReqGetChampionArenaGroupResultList { Group = 5 });
        Check(results.User.Count == 4 && results.User.All(r => r.WinCount + r.LoseCount == 3)
            && results.User.Select(r => r.GroupUser.UserWithLastSeasonRankCondition.User.Usn).ToHashSet().SetEquals(guestIds)
            && Active().Matches.Count == 128, "exhibition standings polluted the tournament");
        var pairs = await Post<ResChampionArenaMatchList>(human,"arena/champion/matchlist",new ReqChampionArenaMatchList());
        Check(pairs.Matches.Count == 4 && pairs.Matches.All(m => m.WinnerUsn == 0), "premature or missing bracket");
        await Status(human,"arena/champion/setteam",teams,403);
        // The client opens the cheer dialog using BettingHistory.MatchId BEFORE it
        // knows either side. Never substitute a match chosen by the test itself.
        async Task<NetChampionArenaMatch> OpenCheer(ulong viewer, ChampionArenaBattleType round)
        {
            NetChampionArenaMatchBetting? offer;
            IEnumerable<NetChampionArenaMatch> matches;
            if (round <= ChampionArenaBattleType.Battle16)
            {
                async Task<ResChampionArenaMatchList> Page(int section) =>
                    await Post<ResChampionArenaMatchList>(viewer, "arena/champion/match", new ReqChampionArenaMatchList { Group = section });
                var initial = await Page(0);
                Check(initial.BettingMatchGroup is >= 1 and <= 8, "no promotion cheer tab");
                offer = initial.BettingHistory;
                var other = await Page(initial.BettingMatchGroup % 8 + 1);
                var designated = await Page(initial.BettingMatchGroup);
                Check(other.BettingMatchGroup == initial.BettingMatchGroup &&
                    Equals(offer, other.BettingHistory) && Equals(offer, designated.BettingHistory),
                    "browsing the bracket changed the assigned match");
                matches = designated.Matches;
            }
            else
            {
                var final = await Post<ResChampionArenaFinalList>(viewer, "arena/champion/final", new ReqChampionArenaFinalList());
                offer = final.BettingHistory;
                matches = final.Matches;
            }
            Check(offer?.MatchId.Length > 0 && offer.BettingUsn == 0, $"missing unvoted match for {round}");
            var match = matches.Single(m => m.MatchId.Equals(offer!.MatchId));
            Check(match.Type == round && match.WinnerUsn == 0, "cheer points at the wrong round");
            var detail = await Post<ResGetChampionArenaBetting>(viewer, "arena/champion/betting/get",
                new ReqGetChampionArenaBetting { MatchId = offer!.MatchId });
            Check(detail.BettingUsn == 0 && detail.RedUser.UserWithLastSeasonRankCondition.Equals(match.RedUser) &&
                detail.BlueUser.UserWithLastSeasonRankCondition.Equals(match.BlueUser), "cheer dialog sides disagree with the bracket");
            var badge = await Post<ResGetChampionArena>(viewer, "arena/champion/get", new ReqGetChampionArena());
            Check(!badge.BadgeData.HasBetCurrentRound, "opening a cheer dialog voted for a player");
            return match;
        }
        Check(draw.BettingHistory == null, "cheer offered before the window");
        var pair = await OpenCheer(human, ChampionArenaBattleType.Battle64);
        await OpenCheer(spectator, ChampionArenaBattleType.Battle64);
        Check(Active().Cheers.Count == 0, "preview created a cheer");
        stateProperty.SetValue(null, JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(save))!);
        Check(pair.Equals(await OpenCheer(human, ChampionArenaBattleType.Battle64)), "restart changed the cheer target");
        var pick = new ReqChampionArenaBetting { MatchId = pair.MatchId, BettingUsn = pair.RedUser.User.Usn };
        foreach (ulong id in new[] { human, spectator })
        {
            pick.BettingUsn = id == human ? pair.RedUser.User.Usn : pair.BlueUser.User.Usn;
            await Post<ResChampionArenaBetting>(id,"arena/champion/betting",pick);
            await Post<ResChampionArenaBetting>(id,"arena/champion/betting",pick);
        }
        var votes = await Post<ResGetChampionArenaBetting>(human,"arena/champion/getbetting",new ReqGetChampionArenaBetting { MatchId = pair.MatchId });
        Check(votes.BlueUser.BettingCount == 1 && votes.RedUser.BettingCount == 1, "duplicated picks");
        var voted = await Post<ResChampionArenaMatchList>(human, "arena/champion/match", new ReqChampionArenaMatchList { Group = 8 });
        Check(voted.BettingHistory.MatchId.Equals(pair.MatchId) && voted.BettingHistory.BettingUsn == pair.RedUser.User.Usn &&
            voted.BettingMatchGroup == pair.TournamentGroupId && Active().Cheers.Count == 2, "actual picks were replaced by previews");
        Hour(118);
        var completed = await Post<ResChampionArenaMatchList>(human,"arena/champion/getmatch",new ReqChampionArenaMatchList());
        Check(completed.Matches.Count == 6 && completed.Matches.Count(m => m.IsMatch) == 4, "quarterfinal progression");
        var last = await Post<ResChampionArenaLastMatch>(human,"arena/champion/lastmatch",new ReqChampionArenaLastMatch());
        var played = completed.Matches.Single(m => m.MatchId.Equals(last.MatchId));
        Check(played.RedUser.User.Usn == (long)human || played.BlueUser.User.Usn == (long)human, "last match not mine");
        var rounds = await Post<ResGetChampionArenaReplay>(human, "arena/champion/replay",
            new ReqGetChampionArenaReplay { MatchId = last.MatchId });
        Check(rounds.Replays.Count(r => r.WinnerUsn == played.WinnerUsn) == 3 &&
            rounds.Replays.All(r => r.WinnerUsn != r.LoserUsn), "knockout rounds do not match bracket");
        var history = await Post<ResChampionArenaBettingHistory>(human, "arena/champion/bettinghistory", new ReqChampionArenaBettingHistory());
        var voteInfo = await Post<ResGetChampionArenaBetting>(human,"arena/champion/bettinginfo",new ReqGetChampionArenaBetting { MatchId = pair.MatchId });
        Check(history.History.Count == 1 && history.History.Single().MatchId.Equals(pair.MatchId) &&
            voteInfo.BettingReward.BettingHistory.Equals(history.History.Single()), "betting result and history disagree");
        Console.WriteLine("PASS: quarterfinal bracket, last match, rounds, cheer details and history agree");
        Check(completed.BettingHistory == null && completed.NonReceivedBettingHistory != null, "closed round still has a live offer");
        Hour(128);
        await OpenCheer(human, ChampionArenaBattleType.Battle32);
        Hour(142);
        var bracket = await Post<ResChampionArenaMatchList>(human,"arena/champion/matchlist",new ReqChampionArenaMatchList());
        Check(bracket.Matches.Count == 7 && bracket.Matches.Count(m => m.WinnerUsn > 0) == 6, "bracket progression");
        var victor = bracket.Matches.Single(m => m.MatchId.Equals(pair.MatchId)).WinnerUsn == pair.RedUser.User.Usn ? human : spectator;
        long balance = Player(victor).Currency.GetValueOrDefault(CurrencyType.Gold);
        var prize = await Post<ResObtainChampionArenaBettingReward>(victor,"arena/champion/obtainbettingreward",new ReqObtainChampionArenaBettingReward(),"c101");
        var again = await Post<ResObtainChampionArenaBettingReward>(victor,"arena/champion/betting/reward/obtain",new ReqObtainChampionArenaBettingReward(),"c101");
        Check(prize.Equals(again) && prize.Reward.Currency.Single().Value > 0 &&
            Player(victor).Currency[CurrencyType.Gold] == balance + prize.Reward.Currency.Single().Value, "double award");
        Hour(150);
        await OpenCheer(human, ChampionArenaBattleType.Battle16);
        Hour(175);
        var quarters = await Post<ResChampionArenaFinalList>(human,"arena/champion/final",new ReqChampionArenaFinalList());
        Check(quarters.Matches.Count == 4 && quarters.Matches.All(m => !m.IsMatch), "quarterfinal draw");
        var qualified = Active().Players.Select(p=>p.Id).ToHashSet();
        foreach (int size in new[] {64,32,16,8})
        {
            var games = Active().Matches.Where(m=>m.Size==size).ToList();
            Check(games.Count == size/2 && qualified.SetEquals(games.SelectMany(m=>new[]{m.Red,m.Blue})), $"draw {size}");
            if (size != 8) qualified = games.Select(m=>m.Winner).ToHashSet();
        }
        Check(Active().Players.Where(p=>p.Npc).All(p=>p.Lineups.Count == (qualified.Contains(p.Id)?2:1)), "NPC eligibility");
        if (!qualified.Contains((long)human)) await Status(human,"arena/champion/setteam",teams,403);
        else
        {
            (teams.Teams[0].TeamNumber, teams.Teams[1].TeamNumber) = (2, 1);
            var stage = await Post<ResSetChampionArenaTeam>(human,"arena/champion/setteam",teams);
            Check(stage.MostLatestTeamSetSaveInfo.Stage == NetChampionArenaTeamSetStage.Tournament8, "second edit");
            var oldView = await Post<ResGetChampionArenaProfile>(human,"arena/champion/getprofile",new ReqGetChampionArenaProfile());
            var newView = await Post<ResGetChampionArenaProfile>(human,"arena/champion/getprofile",
                new ReqGetChampionArenaProfile { Stage = NetChampionArenaTeamSetStage.Tournament8 });
            Check(oldView.Equals(profile) && newView.Teams[0].Slots[0].Tid == profile.Teams[1].Slots[0].Tid,
                "stage history changed after edit");
        }
        Hour(192);
        await OpenCheer(human, ChampionArenaBattleType.Battle8);
        Hour(220);
        await OpenCheer(human, ChampionArenaBattleType.Battle4);
        Hour(270);
        var finals = await Post<ResChampionArenaFinalList>(human,"arena/champion/finallist",new ReqChampionArenaFinalList());
        Check(finals.Matches.Count == 7 && !finals.Matches.Single(m=>m.Type==ChampionArenaBattleType.Battle2).IsMatch &&
            finals.Equals(await Post<ResChampionArenaFinalList>(human,"arena/champion/final",new ReqChampionArenaFinalList())), "final aliases");
        var duel = Active().Matches.Single(m => m.Size == 2);
        Check(Active().Players.Where(p => p.Npc).All(p => p.Lineups.Count ==
            (p.Id == duel.Red || p.Id == duel.Blue ? 3 : qualified.Contains(p.Id) ? 2 : 1)), "NPC final edit eligibility");
        var finalist = (ulong)finals.Matches.Single(m=>m.Type==ChampionArenaBattleType.Battle2).RedUser.User.Usn;
        Check((await Post<ResGetChampionArena>(finalist,"arena/champion/get",new ReqGetChampionArena())).BadgeData.CanTeamSet, "final roster window");
        Hour(300);
        await OpenCheer(human, ChampionArenaBattleType.Battle2);
        Check(Active().Cheers.Count == 2, "later rounds created automatic votes");
        Console.WriteLine("PASS: cheer button opens both sides across all six rounds without voting, even across tabs and restarts");
        Hour(320);
        Directory.CreateDirectory(save + ".tmp");
        try { await Status(human,"arena/champion/toprank",new ReqTopRankChampionArena(),500); }
        finally { Directory.Delete(save + ".tmp"); }
        Check(!Active().Settled && Active().Matches.Count(m => m.Winner != 0) == 158, "failed settlement was not rolled back");
        var ranking = await Post<ResTopRankChampionArena>(human,"arena/champion/toprank",new ReqTopRankChampionArena());
        Check(ranking.Rankers.Count == 64 && Active().Settled && Active().Matches.Count == 159 &&
            Active().Matches.All(m => m.Rounds.Count is >=3 and <=5 && m.Rounds.Count(r=>r.Winner==m.Winner)==3), "final standings");
        var finished = await Post<ResChampionArenaFinalList>(human,"arena/champion/getfinal",new ReqChampionArenaFinalList());
        Check(finished.Matches.Single(m=>m.Type==ChampionArenaBattleType.Battle2).IsMatch && finished.Matches.Single(m=>m.Type==ChampionArenaBattleType.Battle2).WinnerUsn == ranking.Rankers.First().User.Usn,
            "final winner and season rank disagree");
        var count = State().Arena!.ChampionResults.Count;
        Console.WriteLine($"CUP settled: {Active().Matches.Count} matches, {Player(human).Arena!.ChampionMilestones.Count} milestones, cheer {prize.Reward.Currency.Single().Value}");
        var oldStart = Active().StartUtc;
        stateProperty.SetValue(null,JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(save))!);
        Check(ranking.Equals(await Post<ResTopRankChampionArena>(human,"arena/champion/toprank",new ReqTopRankChampionArena())), "restart standings changed");
        Hour(336);
        await Post<ResGetChampionArena>(human,"arena/champion/get",new ReqGetChampionArena());
        Check(Active().StartUtc > oldStart && State().Arena!.ChampionResults.Count == count && !Active().Settled
            && Active().LeagueLockedUtc == null,
            "season did not roll over or settled twice");
    });
    await Test("admin steps through all 26 champion phases with client, replay, rollback and rollover checks", () =>
        ChampionAdminChecks.Run(client.BaseAddress!, State, clock, save,
            () => stateProperty.SetValue(null, JsonConvert.DeserializeObject<CoreInfo>(File.ReadAllText(save))!),
            () => Post<ResGetChampionArena>(7018, "arena/champion/get", new ReqGetChampionArena()),
            id => Post<ResGetChampionArenaReplay>(7018, "arena/champion/replay",
                new ReqGetChampionArenaReplay { MatchId = Google.Protobuf.ByteString.CopyFrom(id) }),
            () => Post<ResChampionArenaFinalList>(7018, "arena/champion/final", new ReqChampionArenaFinalList()),
            async match =>
            {
                await Status(7018, "arena/champion/setteam", new ReqSetChampionArenaTeam(), 403);
                await Status(7018, "arena/champion/betting", new ReqChampionArenaBetting
                {
                    MatchId = Google.Protobuf.ByteString.CopyFrom(match.Id),
                    BettingUsn = match.Winner == match.Red ? match.Blue : match.Red
                }, 409);
            }));
}
Console.WriteLine($"Arena: {passed} PASS, {failed} FAIL");
return failed == 0 ? 0 : 1;

async Task Test(string name, Func<Task> body) { try { await body(); passed++; Console.WriteLine("PASS: " + name); } catch (Exception e) { failed++; Console.WriteLine("FAIL: " + name + ": " + e.Message); } }
async Task<DateTime> ArenaEnteredAt(ulong id)
{
    var badges = await Post<ResPermanentContentBadgeData>(id, "badge/permanentcontent", new ReqPermanentContentBadgeData());
    var entry = badges.ContentEnterTimes.SingleOrDefault(t => t.ContentType == NetEnteredContentType.Arena);
    return entry?.EnteredAt?.ToDateTime() ?? throw new Exception("the permanent badge response is missing the arena day marker");
}
async Task<DateTime?> ArenaEnteredAtOrNull(ulong id)
{
    var badges = await Post<ResPermanentContentBadgeData>(id, "badge/permanentcontent", new ReqPermanentContentBadgeData());
    return badges.ContentEnterTimes.SingleOrDefault(t => t.ContentType == NetEnteredContentType.Arena)?.EnteredAt?.ToDateTime();
}
void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
async Task<HttpResponseMessage> Send(ulong id, string route, IMessage request, string? nonce = null)
{
    using var msg = new HttpRequestMessage(HttpMethod.Post, route);
    if (id != 0) msg.Headers.Add("Test-User", id.ToString());
    nonce ??= Guid.NewGuid().ToString("N");
    if (nonce.Length != 0) msg.Headers.Add("Test-Nonce", nonce.PadRight(48, '0'));
    msg.Content = new ByteArrayContent(request.ToByteArray()); msg.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream+protobuf");
    return await client.SendAsync(msg);
}
async Task<T> Post<T>(ulong id, string route, IMessage request, string? nonce = null) where T : IMessage<T>, new()
{
    using var response = await Send(id, route, request, nonce);
    if (!response.IsSuccessStatusCode) throw new Exception(route + " HTTP " + (int)response.StatusCode + " " + (await response.Content.ReadAsStringAsync()).Substring(0, Math.Min(120, (int)(response.Content.Headers.ContentLength ?? 120))));
    return new MessageParser<T>(() => new()).ParseFrom(await response.Content.ReadAsByteArrayAsync());
}
async Task Status(ulong id, string route, IMessage request, int expected)
{
    using var r = await Send(id, route, request);
    Check((int)r.StatusCode == expected, route + " expected " + expected + " got " + (int)r.StatusCode);
}
async Task<long> Target(ulong id, bool special)
{
    if (special) return (await Post<ResGetSpecialArenaEnemyList>(id, "arena/special/getenemylist", new ReqGetSpecialArenaEnemyList())).List2.First().User.User.Usn;
    return (await Post<ResGetArenaEnemyList>(id, "arena/getenemylist", new ReqGetArenaEnemyList())).List2.First().User.User.Usn;
}
async Task<(User Attacker, User Defender)> RatingPair(bool attackerNpc, bool defenderNpc)
{
    var template = State().Users.Where(u => u.ManagedNpc != null).OrderByDescending(u => u.LastNormalStageCleared).First();
    User Add(bool npc)
    {
        var player = JsonConvert.DeserializeObject<User>(JsonConvert.SerializeObject(template))!;
        player.ID = ++ratingFixtureId; player.Arena = null;
        // Retain constructor currency defaults so rollback deserialization does not repair an artificial empty wallet.
        player.Currency = new User().Currency;
        if (!npc) player.ManagedNpc = null;
        else player.ManagedNpc!.Enabled = true;
        State().Users.Add(player);
        using var db = GameContext.CreateNew();
        db.Users.Add(new GameUser { ID = player.ID, Nickname = "Rating" + player.ID, LastAction = clock.Now.UtcDateTime });
        db.SaveChanges();
        return player;
    }
    var attacker = Add(attackerNpc); var defender = Add(defenderNpc);
    await Post<ResGetArena>(attacker.ID, "arena/get", new ReqGetArena());
    await Post<ResGetArena>(defender.ID, "arena/get", new ReqGetArena());
    return (attacker, defender);
}
sealed class ArenaClock : TimeProvider { public DateTimeOffset Now; public override DateTimeOffset GetUtcNow() => Now; }
