using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Arena;
using EpinelPS.Models;
using EpinelPS.Services;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json.Linq;
using Paseto;
using Paseto.Builder;

// Builds the save for a separate calibration server and reads the reports it collects.
//   prepare <StaticData.pack> <output folder>   new accounts, writes db.json and epinelps.db
//   prepare2, verify2                           same with the second-round squads: full bursts and all six weapon types
//   prepare3, verify3                           new squads with equipment and bursts, plus forecast.json written before anyone plays
//            [earlier server folder]            keeps its accounts with everything already unlocked and only changes the squads
//   prepare4, verify4                           33 rivals against three squads of the player, needs the folder of an earlier server
//   plan4                                       searches those squads
//   plan3, show3                                search such squads, or print one simulated fight
//   verify  <StaticData.pack> <output folder>   same, then plays one synthetic report through the arena service
//   compare <report folder>                     predicted against reported panel stats
//   dump    <StaticData.pack> <report folder>   writes the settings behind the reported units to static.json
//   replay  <StaticData.pack> <report folder>   simulates each reported fight many times next to the client's numbers
//   score   <StaticData.pack> <samples.json> [rules...]  known winners and lengths against each rule set
//   plan    <StaticData.pack> <seed>            searches second-round squads that reach full burst and cover many rules
//   probe   <server folder> <https address>     opens the lobby and arena as the test player, plays nothing
if (args.Length == 2 && args[0] == "compare") return Compare(args[1]);
if (args.Length == 3 && args[0] == "probe") return await Probe(args[1], args[2]);
if (args.Length == 3 && args[0] == "dump") return await Dump(args[1], args[2]);
if (args.Length == 3 && args[0] == "plan") return await Plan(args[1], int.Parse(args[2]));
if (args.Length == 3 && args[0] is "plan3" or "show3" or "plan4")
{
    var planned = new GameData(args[1]);
    typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, planned);
    await GameDataInitializer.InitializeGameData(new Progress<double>());
    if (args[0] == "plan4") return FourthRound.Plan(int.Parse(args[2]));
    return args[0] == "show3" ? ThirdRound.Show(args[2]) : ThirdRound.Plan(int.Parse(args[2]));
}
if (args.Length == 3 && args[0] == "replay") return await Replay(args[1], args[2]);
if (args.Length >= 3 && args[0] == "score")
{
    typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, new GameData(args[1]));
    await GameDataInitializer.InitializeGameData(new Progress<double>());
    return ArenaScore.Run(args[2], 400, args.Length > 3 ? args[3..].Select(int.Parse).ToArray() : [ChampionBattle.SeasonRules]);
}
if (args.Length != 3 && !(args.Length == 4 && args[0] is "prepare3" or "verify3" or "prepare4" or "verify4") || args[0] is not ("prepare" or "verify" or "prepare2" or "verify2" or "prepare3" or "verify3" or "prepare4" or "verify4"))
{
    Console.Error.WriteLine("usage: prepare|verify|prepare2|verify2|prepare3|verify3|prepare4|verify4 <StaticData.pack> <output folder> | dump|replay <StaticData.pack> <report folder> | plan <StaticData.pack> <seed> | compare <report folder> | probe <server folder> <https address>");
    return 2;
}

bool second = args[0].EndsWith('2'), third = args[0].EndsWith('3'), fourth = args[0].EndsWith('4');
const string Email = "calibration@nikke.local", Password = "calib400";
string output = Path.GetFullPath(args[2]);
Directory.CreateDirectory(output);
foreach (string name in new[] { "db.json", "epinelps.db" })
    if (File.Exists(Path.Combine(output, name))) throw new InvalidOperationException($"{name} already exists in {output}");

string save = Path.Combine(AppContext.BaseDirectory, "db.json");
string? earlier = args.Length == 4 ? Path.GetFullPath(args[3]) : null;
if (fourth && earlier == null) { Console.Error.WriteLine("prepare4 needs the folder of an earlier calibration server"); return 2; }
if (earlier == null) File.WriteAllText(save, "{}");
else
{
    // Copies only: the earlier server stays as it was. Its database may still have a write-ahead log.
    File.Copy(Path.Combine(earlier, "db.json"), save, true);
    foreach (string name in new[] { "epinelps.db", "epinelps.db-wal" })
        if (File.Exists(Path.Combine(earlier, name))) File.Copy(Path.Combine(earlier, name), Path.Combine(output, name));
}
var db = new GameData(args[1]);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, db);
await GameDataInitializer.InitializeGameData(new Progress<double>());
GameContext.InitializeOptions($"Data Source={Path.Combine(output, "epinelps.db")}", "sqlite");
using var context = GameContext.CreateNew();
context.Database.Migrate();
GameContext.SetInstance(context);

var shown = db.CharacterTable.Values.Where(c => c.IsVisible && c.UltiSkillId > 0 && c.GradeCoreId is 1 or 101 && c.IsVisible).ToArray();
CharacterRecord Find(string what, Func<CharacterRecord, bool> match, List<CharacterRecord> taken)
{
    var row = shown.Where(c => match(c) && taken.All(t => t.NameCode != c.NameCode)).OrderBy(c => c.Order).FirstOrDefault()
        ?? throw new InvalidDataException("No character for " + what);
    taken.Add(row);
    return row;
}
bool HasFavorite(CharacterRecord c) => db.FavoriteItemTable.Values.Any(f => f.NameCode == c.NameCode);
var cast = new List<CharacterRecord>();
// Found with the plan command, seed 9. Both sides reached full burst in all 200 simulated fights of each pairing.
int[] secondOwn = [338001, 319101, 328201, 338101, 583501];
int[][] secondRivals = [[311201, 301501, 343001, 140201, 586001], [360101, 136101, 204301, 320001, 204001], [343201, 218101, 328101, 352201, 357001]];
List<CharacterRecord> Rows(int[] ids) => ids.Select(id => db.CharacterTable[id]).ToList();
// One squad for everybody: every class, three rarity/manufacturer combinations and a full burst chain.
Find("burst 1 supporter", c => c.OriginalRare == OriginalRareType.SSR && c.UseBurstSkill == BurstStep.Step1 && c.Class == CharacterClassType.Supporter && c.Corporation == CorporationType.TETRA, cast);
Find("burst 2 defender", c => c.OriginalRare == OriginalRareType.SSR && c.UseBurstSkill == BurstStep.Step2 && c.Class == CharacterClassType.Defender && c.Corporation == CorporationType.ELYSION, cast);
Find("burst 3 attacker with favorite item", c => c.OriginalRare == OriginalRareType.SSR && c.UseBurstSkill == BurstStep.Step3 && c.Class == CharacterClassType.Attacker && HasFavorite(c), cast);
Find("burst 3 pilgrim", c => c.OriginalRare == OriginalRareType.SSR && c.UseBurstSkill == BurstStep.Step3 && c.Corporation == CorporationType.PILGRIM && c.Class == CharacterClassType.Attacker, cast);
Find("SR unit", c => c.OriginalRare == OriginalRareType.SR && c.Class == CharacterClassType.Attacker, cast);

User NewUser(string email, string nickname, string description)
{
    if (earlier != null)
    {
        User known;
        if (context.SdkUsers.SingleOrDefault(u => u.Email == email) is { } registered) known = JsonDb.GetUser(registered.ID)!;
        else
        {
            // Everything is unlocked on the earlier rivals already, so a further one is a copy.
            var model = JsonDb.GetUser(context.SdkUsers.Single(u => u.Email == "rival1@nikke.local").ID)!;
            string hash = Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(Password))).ToLowerInvariant();
            ulong id = AccountRegistrationService.Register(context, email, hash).ID;
            known = Newtonsoft.Json.JsonConvert.DeserializeObject<User>(Newtonsoft.Json.JsonConvert.SerializeObject(model))!;
            known.ID = id;
            JsonDb.Instance.Users = [.. JsonDb.Instance.Users.Where(u => u.ID != id), known];
        }
        // Records, ratings and attempts start afresh.
        if (fourth) known.Arena = null;
        context.Users.Find(known.ID)!.Nickname = nickname;
        context.SaveChanges();
        known.Description = description;
        // Take off whatever the last round put on.
        known.Items.RemoveAll(i => i.Csn > 0 || i.CsnList is { Count: > 0 });
        known.EquipmentAwakenings.Clear();
        known.FavoriteItems.Clear();
        return known;
    }
    string secret = Convert.ToHexString(MD5.HashData(Encoding.ASCII.GetBytes(Password))).ToLowerInvariant();
    var account = AccountRegistrationService.Register(context, email, secret);
    context.Users.Find(account.ID)!.Nickname = nickname;
    context.SaveChanges();
    var user = JsonDb.GetUser(account.ID)!;
    user.Description = description;
    var done = AdminCommands.CompleteAllStages(user.ID);
    if (!done.ok) throw new InvalidOperationException("Stages: " + done.error);
    AdminCommands.FinishAllTutorials(user);
    return user;
}

void Upgrade(User user, List<CharacterRecord> cast, Spec[] specs, int research, int team = 1)
{
    foreach (var stat in db.RecycleResearchStats.Keys)
        if (research > 0) user.ResearchProgress[stat] = new RecycleRoomResearchProgress { Level = research,
            Hp = db.RecycleResearchStats[stat].Hp * research, Attack = db.RecycleResearchStats[stat].Attack * research, Defense = db.RecycleResearchStats[stat].Defence * research };
    // Keep only the five test units so nothing else can slip into a team.
    // A replaced unit passes on its serial number, so other teams that use it stay valid.
    int Serial(int nameCode) => user.Characters.FirstOrDefault(c => db.CharacterTable.GetValueOrDefault(c.Tid)?.NameCode == nameCode)?.Csn ?? user.GenerateUniqueCharacterId();
    int[] serials = cast.Select(r => Serial(r.NameCode)).ToArray();
    user.Characters.RemoveAll(c => cast.Any(r => r.NameCode == db.CharacterTable.GetValueOrDefault(c.Tid)?.NameCode));
    if (team == 1) user.ArenaHarmonyCubeAssignments = [];
    var csns = new List<long>();
    for (int i = 0; i < 5; i++)
    {
        var (row, s) = (cast[i], specs[i]);
        var evolved = ThirdRound.Evolved(row, s.Grade);
        int grade = evolved.GradeCoreId - row.GradeCoreId;
        var unit = new CharacterModel { Csn = serials[i], Tid = evolved.Id, Grade = grade, Level = 400,
            Skill1Lvl = s.Skill, Skill2Lvl = s.Skill, UltimateLevel = s.Skill };
        user.Characters.Add(unit);
        csns.Add(unit.Csn);
        user.BondInfo.RemoveAll(b => b.NameCode == row.NameCode);
        user.BondInfo.Add(new NetUserAttractiveData { NameCode = row.NameCode, Lv = s.Bond });
        for (int position = 0; position < 4 && s.Tier > 0; position++)
        {
            int tid = 3000000 + (position + 1) * 100000 + (int)ClassDigit(row.Class) * 10000 + s.Tier * 100 + 1;
            if (!db.ItemEquipTable.ContainsKey(tid)) throw new InvalidDataException("No gear " + tid);
            var item = new DbItemData { ItemType = tid, Count = 1, Csn = unit.Csn, Level = s.GearLevel, Position = position,
                Corp = s.SameMaker ? (int)row.Corporation : 0, Isn = user.GenerateUniqueItemId() };
            user.Items.Add(item);
            if (s.Tier == 10 && s.Lines != null) user.EquipmentAwakenings.Add(new EquipmentAwakeningData { Isn = item.Isn,
                Option = new NetEquipmentAwakeningOption { Option1Id = s.Lines[0], Option2Id = s.Lines[1], Option3Id = s.Lines[2] } });
        }
        if (s.Cube > 0)
        {
            var cube = new DbItemData { ItemType = s.Cube, Count = 1, Level = s.CubeLevel, Isn = user.GenerateUniqueItemId(), CsnList = [unit.Csn] };
            user.Items.Add(cube);
            user.ArenaHarmonyCubeAssignments[cube.Isn] = [unit.Csn];
        }
        if (s.Collection != Collection.None)
        {
            var weapon = db.CharacterShots[row.ShotId].WeaponType;
            var item = s.Collection == Collection.Favorite ? db.FavoriteItemTable.Values.First(f => f.NameCode == row.NameCode)
                : db.FavoriteItemTable.Values.First(f => f.NameCode == 0 && f.WeaponType == weapon &&
                    f.FavoriteRare == (s.Collection == Collection.R ? FavoriteItemRare.R : FavoriteItemRare.SR));
            user.FavoriteItems.Add(new NetUserFavoriteItemData { FavoriteItemId = user.GenerateUniqueItemId(), Tid = item.Id, Csn = unit.Csn, Lv = s.CollectionLevel });
        }
    }
    if (team > 1)
    {
        // Only the attack formation has several pages.
        user.UserTeams[4].Teams.Add(new NetTeamData { TeamNumber = team, Slots = { csns.Select((csn, i) => new NetTeamSlot { Slot = i + 1, Value = csn }) } });
        return;
    }
    foreach (int type in new[] { 3, 4 })
        user.UserTeams[type] = new NetUserTeamData { Type = type, LastContentsTeamNumber = 1, Teams = { new NetTeamData { TeamNumber = 1,
            Slots = { csns.Select((csn, i) => new NetTeamSlot { Slot = i + 1, Value = csn }) } } } };
    user.RepresentationTeamDataNew = [.. csns];
}
int ClassDigit(CharacterClassType type) => type switch { CharacterClassType.Attacker => 1, CharacterClassType.Defender => 2, _ => 3 };

// Each opponent isolates different rules, so a single fight exposes five panels.
int[] ol = [7000815, 7000515, 7000705]; // ATK, element and ammo lines
var bare = new Spec();
(string Name, string Note, Spec[] Specs, int Research)[] opponents =
[
    ("校准甲", "突破、核心、好感", [bare, bare with { Grade = 3 }, bare with { Grade = 10 }, bare with { Grade = 10, Bond = 40 }, bare with { Grade = 2, Bond = 20 }], 0),
    ("校准乙", "装备、魔方、收藏品", [bare with { Tier = 9, GearLevel = 5, SameMaker = true }, bare with { Tier = 10, GearLevel = 3, Lines = ol },
        bare with { Collection = Collection.Favorite, CollectionLevel = 2 }, bare with { Cube = 1000301, CubeLevel = 15 }, bare with { Tier = 9, GearLevel = 1 }], 0),
    ("校准丙", "全部叠加", [bare with { Grade = 10, Tier = 10, GearLevel = 5, Lines = ol, Bond = 30 }, bare with { Grade = 5, Cube = 1000306, CubeLevel = 7, Bond = 30 },
        bare with { Grade = 10, Tier = 10, GearLevel = 5, Bond = 30, Collection = Collection.SR, CollectionLevel = 15, Cube = 1000305, CubeLevel = 15 },
        bare with { Grade = 3, Tier = 9, GearLevel = 5, SameMaker = true, Bond = 40 }, bare with { Grade = 2, Collection = Collection.R, CollectionLevel = 5 }], 60)
];
var own = new[] { bare with { Grade = 3, Bond = 10, Tier = 9, GearLevel = 3 }, bare with { Grade = 3, Bond = 10, Cube = 1000303, CubeLevel = 5 }, bare with { Grade = 3, Bond = 10, Tier = 9, GearLevel = 3 },
    bare with { Grade = 3, Bond = 10 }, bare with { Grade = 1, Bond = 10, Collection = Collection.SR, CollectionLevel = 3 } };

// The second round measures weapons, skills and bursts, so every unit gets the same plain upgrades.
var plain = Enumerable.Repeat(bare with { Grade = 3, Bond = 10 }, 5).ToArray();
if (second)
{
    cast = Rows(secondOwn);
    own = plain;
    opponents = [("校准丁", "冲锋枪、霰弹枪、火箭筒爆裂", plain, 0), ("校准戊", "狙击、机枪、步枪爆裂", plain, 0), ("校准己", "机枪、霰弹枪、步枪爆裂", plain, 0)];
}

if (third)
{
    cast = Rows(ThirdRound.OwnIds);
    own = ThirdRound.Own;
    opponents = ThirdRound.Rivals.Select(x => (x.Name, x.Note, x.Specs, 0)).ToArray();
}

if (fourth)
{
    cast = Rows(FourthRound.OwnIds[0]);
    own = FourthRound.Own[0];
    opponents = Enumerable.Range(0, FourthRound.RivalIds.Length).Select(k => (FourthRound.Name(k), "", FourthRound.Specs(k), 0)).ToArray();
}

var player = NewUser(Email, "校准员", "竞技场校准专用");
if (earlier == null) AdminCommands.AddAllCharacters(player);
foreach (var c in player.Characters) c.Level = 400;
Upgrade(player, cast, own, second || third || fourth ? 0 : 20);
if (fourth) for (int t = 1; t < FourthRound.Teams; t++) Upgrade(player, Rows(FourthRound.OwnIds[t]), FourthRound.Own[t], 0, t + 1);
player.Currency[(CurrencyType)6001] = 50;
var rivals = new List<User>();
foreach (var o in opponents)
{
    var user = NewUser($"rival{rivals.Count + 1}@nikke.local", o.Name, o.Note);
    Upgrade(user, second ? Rows(secondRivals[rivals.Count]) : third ? Rows(ThirdRound.RivalIds[rivals.Count]) : fourth ? Rows(FourthRound.RivalIds[rivals.Count]) : cast, o.Specs, o.Research);
    rivals.Add(user);
}

long Power(User user)
{
    var inventory = new CombatBuild.Inventory(user);
    return user.UserTeams[3].Teams[0].Slots.Sum(s =>
    {
        var c = user.GetCharacterBySerialNumber(s.Value)!;
        return (long)CombatBuild.Stats(db.CharacterTable[c.Tid], 400, new(c.Grade, c.Skill1Lvl, c.Skill2Lvl, c.UltimateLevel), inventory.Freeze(c)).Power;
    });
}
int lowest = second ? 7 : 1;
// A weaker squad gets a stat penalty in the arena. Skill levels do not touch panels, so use them to level the totals.
void Balance(User user, long goal)
{
    var units = user.UserTeams[3].Teams[0].Slots.Select(s => user.GetCharacterBySerialNumber(s.Value)!).ToArray();
    foreach (var c in units) c.Skill1Lvl = c.Skill2Lvl = c.UltimateLevel = lowest;
    bool moved = true;
    while (moved && Power(user) < goal)
    {
        moved = false;
        foreach (var c in units)
        {
            foreach (int slot in new[] { 0, 1, 2 })
            {
                int old = slot == 0 ? c.Skill1Lvl : slot == 1 ? c.Skill2Lvl : c.UltimateLevel;
                if (old >= 10) continue;
                long before = Math.Abs(Power(user) - goal);
                void Set(int v) { if (slot == 0) c.Skill1Lvl = v; else if (slot == 1) c.Skill2Lvl = v; else c.UltimateLevel = v; }
                Set(old + 1);
                if (Math.Abs(Power(user) - goal) < before) moved = true; else Set(old);
            }
        }
    }
}
// Third-round squads differ by a few percent, far from the first penalty step, and keep their planned skill levels.
long target = third || fourth ? Power(player) : rivals.Append(player).Max(u => { foreach (var c in u.Characters) c.Skill1Lvl = c.Skill2Lvl = c.UltimateLevel = lowest; return Power(u); });
if (!third && !fourth) foreach (var u in rivals.Append(player)) Balance(u, target);
foreach (var u in rivals.Append(player))
    Console.WriteLine($"{context.Users.Find(u.ID)!.Nickname}: power {Power(u)} ({(Power(u) - target) * 100.0 / target:+0.00;-0.00}%), skills " +
        string.Join(" ", u.UserTeams[3].Teams[0].Slots.Select(s => u.GetCharacterBySerialNumber(s.Value)!).Select(c => $"{c.Skill1Lvl}/{c.Skill2Lvl}/{c.UltimateLevel}")));
Console.WriteLine("squad: " + string.Join(", ", cast.Select(c => $"{LocaleNameResolver.Resolve(c.NameLocalkey, "zh") ?? c.NameLocalkey} ({c.Id})")));
JsonDb.Save();
if (third || fourth) ThirdRound.Forecast(player, rivals, Path.Combine(output, "forecast.json"), fourth: fourth);
if (fourth) JsonDb.Instance.Arena = null;
if (fourth) JsonDb.Save();

if (args[0].StartsWith("verify"))
{
    string reports = Path.Combine(output, "reports");
    Environment.SetEnvironmentVariable(ArenaCalibration.Variable, reports);
    byte nonce = 1;
    T Call<T>(Func<ArenaService, T> f)
    {
        lock (player)
        lock (JsonDb.SaveLock)
        {
            var service = new ArenaService(player, DateTime.UtcNow, Enumerable.Repeat(nonce++, 24).ToArray());
            return service.Execute(() => f(service));
        }
    }
    var listed = Call(s => s.Enemies()).List2.Select(r => (ulong)r.User.User.Usn).ToHashSet();
    if (fourth ? listed.Count != 3 : !listed.SetEquals(rivals.Select(r => r.ID))) throw new Exception($"Arena lists {listed.Count} rivals");
    for (int k = 0; k < rivals.Count; k++)
    {
        var rival = rivals[k];
        int team = fourth ? FourthRound.Team(k) + 1 : 1;
        // The whole session as it will be played: whoever is listed first is fought, without refreshing in between.
        if (fourth && Call(s => s.Enemies()).List2 is var page && (page.Count != 3 || (ulong)page[0].User.User.Usn != rival.ID))
            throw new Exception($"Rival {k + 1} is not listed first");
        var start = Call(s => s.Start(new ReqArenaStart { EnemyUsn = (long)rival.ID }));
        NetAntiCheatCharacter Reported(User u, long csn, int slot)
        {
            var c = u.GetCharacterBySerialNumber(csn)!;
            return new NetAntiCheatCharacter { Csn = csn, Tid = c.Tid, Slot = slot, CharacterStat = new() { Hp = 1, Attack = 1, Defence = 1 },
                CharacterSpec = new() { Level = c.Level, Combat = 1 } };
        }
        var report = new NetAntiCheatArenaBattleData();
        report.Characters.AddRange(player.UserTeams[4].Teams[team - 1].Slots.Select(s => Reported(player, s.Value, s.Slot)));
        report.EnemyCharacters.AddRange(start.Enemy.Character.Select(c => Reported(rival, c.Character.Default.Csn, c.Slot)));
        Call(s => s.Result(new ReqArenaResult { EnemyUsn = (long)rival.ID, TeamNumber = team, IsWin = k % 2 == 0, AntiCheatBattleData = report }));
    }
    int complete = Directory.GetFiles(reports, "*.json").Count(f => JObject.Parse(File.ReadAllText(f))["units"]!.Count(u => u["predicted"] != null) == 10);
    if (complete != rivals.Count) throw new Exception($"Only {complete} complete reports");
    Compare(reports);
    Console.WriteLine($"PASS: {complete} rivals fought in order, complete reports saved, tickets left {player.Currency[(CurrencyType)6001]}");
    return 0;
}

context.Dispose();
SqliteConnection.ClearAllPools();
File.Copy(save, Path.Combine(output, "db.json"));
Console.WriteLine($"account {Email} / {Password}");
return 0;

static async Task<int> Probe(string folder, string address)
{
    var state = JObject.Parse(File.ReadAllText(Path.Combine(folder, "db.json")));
    ulong id = (ulong)state["Users"]![0]!["ID"]!;
    string token = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local)
        .WithKey(Convert.FromBase64String((string)state["LauncherTokenKey"]!), Encryption.SymmetricKey)
        .AddClaim("userId", id).Expiration(DateTime.UtcNow.AddMinutes(5)).Encode();
    using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator };
    using var http = new HttpClient(handler) { BaseAddress = new Uri(address + "/v1/") };
    int failed = 0;
    async Task<T> Read<T>(string route, IMessage request) where T : IMessage<T>, new()
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, route) { Content = new ByteArrayContent(request.ToByteArray()) };
        message.Headers.Authorization = new("Bearer", token);
        message.Content.Headers.ContentType = new("application/octet-stream+protobuf");
        using var response = await http.SendAsync(message);
        byte[] body = await response.Content.ReadAsByteArrayAsync();
        Console.WriteLine($"{(response.IsSuccessStatusCode ? "PASS" : "FAIL")}: {route} {(int)response.StatusCode}, {body.Length} bytes");
        if (response.IsSuccessStatusCode) return new MessageParser<T>(() => new T()).ParseFrom(body);
        failed++;
        return new T();
    }
    await Read<ResEnterLobbyServer>("enterlobbyserver", new ReqEnterLobbyServer());
    await Read<ResGetUserData>("User/Get", new ReqGetUserData());
    await Read<ResGetInventoryData>("inventory/get", new ReqGetInventoryData());
    var arena = await Read<ResGetArena>("arena/get", new ReqGetArena());
    var rivals = await Read<ResGetArenaEnemyList>("arena/getenemylist", new ReqGetArenaEnemyList());
    foreach (var r in rivals.List2) Console.WriteLine($"rival {r.User.User.Nickname} team {r.Team.Slots.Count} levels {string.Join(",", r.Team.Slots.Select(s => s.Lv).Distinct())}");
    if (arena.IsBan || rivals.List2.Count != 3) { Console.WriteLine("FAIL: arena closed or rivals missing"); failed++; }
    return failed == 0 ? 0 : 1;
}

static async Task<int> Dump(string pack, string folder)
{
    var db = new GameData(pack);
    typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, db);
    await GameDataInitializer.InitializeGameData(new Progress<double>());
    var units = Directory.GetFiles(folder, "2*.json").SelectMany(f => JObject.Parse(File.ReadAllText(f))["units"]!).ToArray();
    JToken Row(object? row) => row == null ? JValue.CreateNull() : JToken.FromObject(row);
    JToken Effects(int id) => db.StateEffects.TryGetValue(id, out var s)
        ? new JObject { ["id"] = id, ["functions"] = new JArray(s.Functions.Select(f => f.Function).Concat(s.UseFunctionIdList).Concat(s.HurtFunctionIdList).Where(f => f > 0).Distinct().Select(f => Row(db.FunctionRecords.GetValueOrDefault(f)))) } : Row(null);
    var result = new JObject();
    foreach (int tid in units.Select(u => (int)u["tid"]!).Distinct().Order())
    {
        var c = db.CharacterTable[tid];
        var seen = units.Where(u => (int)u["tid"]! == tid).ToArray();
        var entry = new JObject { ["row"] = Row(c), ["shot"] = Row(db.CharacterShots.GetValueOrDefault(c.ShotId)),
            ["stats"] = Row(db.characterStatTable.Values.First(s => s.Group == c.StatEnhanceId && s.Level == 400)),
            ["enhance"] = Row(db.CharacterStatEnhancements.GetValueOrDefault(c.StatEnhanceId)) };
        var skills = new JObject();
        foreach (var t in seen.Select(u => u["training"]!))
            foreach (var (id, level) in new[] { (c.Skill1Id, (int)t["Skill1"]!), (c.Skill2Id, (int)t["Skill2"]!), (c.UltiSkillId, (int)t["Ultimate"]!) })
            {
                skills[$"{id}@{level}/state"] = Effects(id + level - 1);
                skills[$"{id}@{level}/active"] = Row(db.CharacterSkills.GetValueOrDefault(id + level - 1));
            }
        entry["skills"] = skills;
        var builds = new JArray();
        foreach (var u in seen)
        {
            var build = u["build"]!.ToObject<CupBuild>()!;
            builds.Add(new JObject { ["build"] = u["build"], ["gear"] = new JArray((build.Gear ?? []).Select(g => Row(db.ItemEquipTable.GetValueOrDefault(g.Tid)))),
                ["effects"] = new JArray(CombatBuild.Effects(c, build).StateEffects.Select(Effects)),
                ["bond"] = Row(db.AttractiveLevelTable.Values.FirstOrDefault(a => a.AttractiveLevel == build.Bond)),
                ["cube"] = build.Cube == 0 ? null : Row(db.ItemHarmonyCubeLevelTable.Values.FirstOrDefault(l => l.LevelEnhanceId == db.ItemHarmonyCubeTable[build.Cube].LevelEnhanceId && l.Level == build.CubeLevel)),
                ["favorite"] = build.Favorite == 0 ? null : Row(db.FavoriteItemLevelTable.Values.FirstOrDefault(l => l.LevelEnhanceId == db.FavoriteItemTable[build.Favorite].LevelEnhanceId && l.Level == build.FavoriteLevel)) });
        }
        entry["builds"] = builds;
        result[tid.ToString()] = entry;
    }
    // Everything those skills and upgrades set off, followed through connected functions.
    var functions = new JObject();
    var casts = new JObject();
    var queue = new Queue<int>(result.Descendants().OfType<JProperty>()
        .Where(p => p.Name is "Id" && p.Value.Type == JTokenType.Integer && p.Parent?["FunctionType"] != null || p.Name is "BeforeUseFunctionIdList" or "BeforeHurtFunctionIdList" or "AfterUseFunctionIdList" or "AfterHurtFunctionIdList")
        .SelectMany(p => p.Value is JArray list ? list.Select(v => (int)v) : [(int)p.Value]));
    while (queue.TryDequeue(out int id))
    {
        if (functions.ContainsKey(id.ToString()) || !db.FunctionRecords.TryGetValue(id, out var f)) continue;
        // Functions can cast further skills, and some skills swap the weapon.
        if (f.FunctionType == FunctionType.UseCharacterSkillId && db.CharacterSkills.TryGetValue((int)f.FunctionValue, out var cast))
        {
            casts[cast.Id.ToString()] = Row(cast);
            foreach (int next in new[] { cast.BeforeUseFunctionIdList, cast.BeforeHurtFunctionIdList, cast.AfterUseFunctionIdList, cast.AfterHurtFunctionIdList }.SelectMany(l => l))
                queue.Enqueue(next);
        }
        functions[id.ToString()] = Row(f);
        foreach (int next in f.ConnectedFunction) queue.Enqueue(next);
    }
    result["functions"] = functions;
    result["casts"] = casts;
    // Weapons that a skill swaps in. Their id sits in one of the skill's values.
    result["swaps"] = new JObject(result.Descendants().OfType<JProperty>().Where(p => p.Name == "SkillValue" && p.Value.Type == JTokenType.Integer)
        .Select(p => (int)Math.Clamp((long)p.Value, 0, int.MaxValue)).Distinct().Where(id => id > 1000000 && db.CharacterShots.ContainsKey(id))
        .Select(id => new JProperty(id.ToString(), Row(db.CharacterShots[id]))));
    result["cover"] = Row(CombatBuild.Cover(400));
    result["research"] = Row(db.RecycleResearchStats);
    result["settings"] = Row(db.GameSettings.Where(s => new[] { "Power", "Arena", "Crit", "Damage", "Burst", "Equip", "Core", "Elem", "Range", "Cover", "Def" }.Any(k => s.Key.Contains(k, StringComparison.OrdinalIgnoreCase))).ToDictionary(s => s.Key, s => s.Value.Value));
    result["penalty"] = Row(db.StageStatIncreases.Values);
    File.WriteAllText(Path.Combine(folder, "static.json"), result.ToString());
    Console.WriteLine($"{result.Count} entries");
    return 0;
}

static async Task<int> Replay(string pack, string folder)
{
    var db = new GameData(pack);
    typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, db);
    await GameDataInitializer.InitializeGameData(new Progress<double>());
    const int runs = 400;
    foreach (string file in Directory.GetFiles(folder, "2*.json").Order())
    {
        var r = JObject.Parse(File.ReadAllText(file));
        var battle = r["request"]!["antiCheatBattleData"]!;
        ChampionLineup Line(string side) => new(0, null, r["units"]!.Where(u => (string)u["side"]! == side).Select(u =>
        {
            var build = u["build"]!.ToObject<CupBuild>()!;
            // The client ignored the opponent's harmony cubes, so a faithful replay has to as well.
            if (side == "enemy") build = build with { Cube = 0, CubeLevel = 0 };
            var row = db.CharacterTable[(int)u["tid"]!];
            return new ChampionSlot(1, (int)u["slot"]!, (long)u["csn"]!, row.Id, 0, 50000, (int)row.UseBurstSkill)
                { Training = u["training"]!.ToObject<CupTraining>(), Build = build };
        }).ToList());
        var (own, enemy) = (Line("own"), Line("enemy"));
        int wins = 0, bursts = 0;
        var durations = new List<int>();
        var alive = new[] { new List<int>(), new List<int>() };
        var sums = Enumerable.Range(0, 10).Select(_ => new double[9]).ToArray();
        for (int i = 0; i < runs; i++)
        {
            var tallies = new ChampionBattle.CupTally[10];
            var fight = ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, own, enemy, tallies);
            if (fight.RedWon) wins++;
            if (i == 0 && Environment.GetEnvironmentVariable("ARENA_TRACE") is { Length: > 0 } trace && file.Contains(trace))
                foreach (var e in fight.Events)
                    Console.WriteLine($"@{e.Ms / 1000d,7:0.000} {e.Kind,-12} {e.Source}:{fight.Units[e.Source].Tid} > {e.Target}:{fight.Units[e.Target].Tid} {e.Amount}");
            if (fight.Events.Any(e => e.Kind == CupAction.Burst)) bursts++;
            durations.Add(fight.Duration);
            for (int side = 0; side < 2; side++)
                alive[side].Add(5 - fight.Events.Count(e => e.Kind == CupAction.Down && e.Target / 5 == side) + fight.Events.Count(e => e.Kind == CupAction.Revive && e.Target / 5 == side));
            for (int u = 0; u < 10; u++)
            {
                var t = tallies[u];
                double[] one = [t.Shots, t.Hits, t.Crits, t.Dealt, t.BodyHits, t.BodyDamage, t.CoverHits, t.CoverDamage, t.Energy];
                for (int k = 0; k < one.Length; k++) sums[u][k] += one[k] / runs;
            }
        }
        durations.Sort();
        int Left(string key) => battle[key]!.Count(x => (long?)x["hp"]?["endHp"] > 0);
        Console.WriteLine($"\n{r["utc"]} client: {((int?)battle["battleDuration"] ?? 0) / 1000d:0.0} s, {((bool)r["isWin"]! ? "win" : "loss")}, left {Left("characters")}:{Left("enemyCharacters")}" +
            $" | simulated: {durations[runs / 20] / 1000d:0.0}-{durations[runs / 2] / 1000d:0.0}-{durations[runs * 19 / 20] / 1000d:0.0} s, wins {wins * 100d / runs:0}%, left {alive[0].Average():0.0}:{alive[1].Average():0.0}, fights with a burst {bursts * 100d / runs:0}%");
        Console.WriteLine("            shots        dealt (k)          body hits    body dmg (k)       cover hits   cover dmg (k)   energy (k)     [client / simulated mean]");
        for (int u = 0; u < 10; u++)
        {
            var c = battle[u < 5 ? "characters" : "enemyCharacters"]![u % 5]!;
            double N(string a, string b) => (double?)c[a]?[b] ?? 0;
            int pellets = db.CharacterShots[db.CharacterTable[(int)c["tid"]!].ShotId].ShotCount;
            string Pair(double a, double b, int width) => $"{a:0} / {b:0}".PadRight(width);
            Console.WriteLine($"{(u < 5 ? "own" : "enemy"),-5} {c["tid"]} {Pair(N("attack", "attackCount") / pellets, sums[u][0], 13)}{Pair(N("attack", "totalDamage") / 1000, sums[u][3] / 1000, 18)}" +
                $"{Pair(N("hp", "damageCountReceived"), sums[u][4], 13)}{Pair(N("hp", "totalDamageReceived") / 1000, sums[u][5] / 1000, 18)}{Pair(N("coverHp", "damageCountReceived"), sums[u][6], 13)}" +
                $"{Pair(N("coverHp", "totalDamageReceived") / 1000, sums[u][7] / 1000, 16)}{Pair(N("burstEnergy", "burstEnergyCharged") / 1000, sums[u][8] / 1000, 14)}");
        }
    }
    return 0;
}

static async Task<int> Plan(string pack, int seed)
{
    var db = new GameData(pack);
    typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, db);
    await GameDataInitializer.InitializeGameData(new Progress<double>());
    var random = new Random(seed);
    var pool = db.CharacterTable.Values.Where(c => c.IsVisible && c.UltiSkillId > 0 && c.GradeCoreId == 1 && c.OriginalRare == OriginalRareType.SSR)
        .DistinctBy(c => c.NameCode).ToArray();
    WeaponType Weapon(CharacterRecord c) => db.CharacterShots[c.ShotId].WeaponType;
    CharacterRecord[] Pick(Func<CharacterRecord, bool> match, int n) => pool.Where(match).OrderBy(_ => random.Next()).Take(n).ToArray();
    // Snipers shoot the last position and everything else the first, so the burst chain stands in the middle.
    CharacterRecord[]? Squad()
    {
        var one = Pick(c => c.UseBurstSkill == BurstStep.Step1, 1);
        var two = Pick(c => c.UseBurstSkill == BurstStep.Step2, 2);
        var three = Pick(c => c.UseBurstSkill == BurstStep.Step3, 2);
        var squad = new[] { two[0], three[0], one[0], two[1], three[1] };
        return squad.Select(c => c.NameCode).Distinct().Count() == 5 ? squad : null;
    }
    ChampionLineup Line(CharacterRecord[] squad) => new(0, null, squad.Select((c, i) => new ChampionSlot(1, i + 1, i + 1, c.Id, 0, 50000, (int)c.UseBurstSkill)
        { Training = new(3, 7, 7, 7), Build = new CupBuild { Bond = 10 } }).ToList());
    (double Bursts, double Seconds) Try(CharacterRecord[] a, CharacterRecord[] b, int runs)
    {
        double worst = 99, seconds = 0;
        for (int i = 0; i < runs; i++)
        {
            var f = ChampionBattle.Run(BitConverter.GetBytes(i), 1, 400, Line(a), Line(b));
            worst = Math.Min(worst, new[] { 0, 1 }.Min(side => f.Events.Count(e => e.Kind == CupAction.FullBurst && e.Source / 5 == side)));
            seconds += f.Duration / 1000d / runs;
        }
        return (worst, seconds);
    }
    var known = new Dictionary<int, HashSet<string>>();
    HashSet<string> Covers(CharacterRecord c)
    {
        if (known.TryGetValue(c.Id, out var tags)) return tags;
        tags = [$"weapon {Weapon(c)}", $"weapon {Weapon(c)}"];
        void Functions(IEnumerable<int> ids) { foreach (int id in ids) if (db.FunctionRecords.TryGetValue(id, out var f)) tags.Add("function " + f.FunctionType); }
        foreach (int id in new[] { c.Skill1Id, c.Skill2Id, c.UltiSkillId }.Select(x => x + 6))
        {
            if (db.CharacterSkills.TryGetValue(id, out var s))
            {
                tags.Add("skill " + s.SkillType);
                Functions(s.BeforeUseFunctionIdList.Concat(s.BeforeHurtFunctionIdList).Concat(s.AfterUseFunctionIdList).Concat(s.AfterHurtFunctionIdList));
            }
            if (db.StateEffects.TryGetValue(id, out var e)) Functions(e.Functions.Select(f => f.Function));
        }
        return known[c.Id] = tags;
    }
    double Value(IEnumerable<CharacterRecord> units)
    {
        var all = units.ToArray();
        return all.SelectMany(Covers).Distinct().Sum(t => t.StartsWith("function") ? 1 : 3) + all.GroupBy(Weapon).Sum(g => Math.Min(g.Count(), 3)) * 2;
    }
    var trial = Enumerable.Range(0, 400).Select(_ => (A: Squad(), B: Squad())).Where(p => p.A != null && p.B != null).Select(p => Try(p.A!, p.B!, 3)).ToArray();
    Console.WriteLine($"random squads: {trial.Count(x => x.Bursts >= 1) * 100 / trial.Length}% reach full burst on both sides, {trial.Count(x => x.Bursts >= 2) * 100 / trial.Length}% twice; " +
        $"duration {trial.Min(x => x.Seconds):0.0}-{trial.Average(x => x.Seconds):0.0}-{trial.Max(x => x.Seconds):0.0} s");
    (double Score, CharacterRecord[] Own, List<CharacterRecord[]> Rivals) best = (0, [], []);
    for (int t = 0; t < 60; t++)
    {
        if (Squad() is not { } own || own.Select(Weapon).Distinct().Count() < 4) continue;
        var rivals = new List<CharacterRecord[]>();
        for (int tries = 0; tries < 400; tries++)
        {
            if (Squad() is not { } rival || rival.Concat(own).GroupBy(c => c.NameCode).Any(g => g.Count() > 1)) continue;
            if (Try(own, rival, 2) is not { Bursts: >= 1, Seconds: >= 20 } || Try(own, rival, 12).Bursts < 1) continue;
            rivals.Add(rival);
            if (rivals.Count == 12) break;
        }
        for (int k = 0; k < 200 && rivals.Count >= 3; k++)
        {
            var three = rivals.OrderBy(_ => random.Next()).Take(3).ToList();
            if (three.SelectMany(r => r).Concat(own).Select(c => c.NameCode).Distinct().Count() < 20) continue;
            double score = Value(three.SelectMany(r => r).Concat(own));
            if (score > best.Score) best = (score, own, three);
        }
    }
    if (best.Rivals.Count == 0) { Console.WriteLine("no squads found"); return 1; }
    string Name(CharacterRecord c) => $"{c.Id} {LocaleNameResolver.Resolve(c.NameLocalkey, "zh") ?? c.NameLocalkey} [{c.UseBurstSkill} {Weapon(c)} {c.Class}]";
    Console.WriteLine($"score {best.Score}\nown: " + string.Join(", ", best.Own.Select(Name)));
    foreach (var r in best.Rivals)
    {
        var (bursts, seconds) = Try(best.Own, r, 200);
        Console.WriteLine("rival: " + string.Join(", ", r.Select(Name)) + $"  | full bursts per side at least {bursts}, {seconds:0.0} s");
    }
    Console.WriteLine("covers " + string.Join(", ", best.Rivals.SelectMany(r => r).Concat(best.Own).SelectMany(Covers).Distinct().Order()));
    Console.WriteLine("arena order by weapon: " + string.Join(", ", pool.GroupBy(Weapon).Select(g => $"{g.Key}: " + string.Join("/", g.GroupBy(c => db.CharacterShots[c.ShotId].PreferTargetArena).Select(x => $"{x.Key} x{x.Count()}")))));
    return 0;
}

static int Compare(string folder)
{
    foreach (string file in Directory.GetFiles(folder, "*.json").Order())
    {
        var r = JObject.Parse(File.ReadAllText(file));
        Console.WriteLine($"{Path.GetFileName(file)} win={r["isWin"]} nonce={r["nonce"]} report={r["hasReport"]}");
        foreach (var u in r["units"]!)
        {
            Console.Write($"  {u["side"],-5} {u["tid"]} slot {u["slot"]}");
            foreach (string key in new[] { "hp", "attack", "defense", "power" })
            {
                double? seen = (double?)u["reported"]?[key], expected = (double?)u["predicted"]?[key];
                Console.Write(seen is > 0 && expected is > 0 ? $"  {key} {seen:0} / {expected:0.0} ({(expected / seen - 1) * 100:+0.000;-0.000;0.000}%)" : $"  {key} {seen}/{expected}");
            }
            Console.WriteLine();
        }
    }
    return 0;
}

internal enum Collection { None, R, SR, Favorite }
internal sealed record Spec
{
    public int Grade { get; init; }
    public int Skill { get; init; } = 1;
    public int Bond { get; init; } = 1;
    public int Tier { get; init; }
    public int GearLevel { get; init; }
    public bool SameMaker { get; init; }
    public int[]? Lines { get; init; }
    public int Cube { get; init; }
    public int CubeLevel { get; init; }
    public Collection Collection { get; init; }
    public int CollectionLevel { get; init; }
}
