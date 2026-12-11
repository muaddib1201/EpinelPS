using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

// Reads a conversation the way the game does: a server-created opener is never
// entered, only /messenger/proceed is sent while the player reads.
const ulong player = 2101, other = 2102;
var workspace = Environment.GetEnvironmentVariable("NIKKE_WORKSPACE_ROOT") ?? throw new Exception("Isolated workspace required.");
var data = new GameData(Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single());
typeof(GameData).GetField("_instance", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());
var jsonDb = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
var completion = typeof(User).Assembly.GetType("EpinelPS.LobbyServer.Messenger.MessengerCompletion")!;
var finalIds = (Dictionary<string, string>)completion.GetMethod("FinalMessageIds", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, null)!;
var save = Path.Combine(AppContext.BaseDirectory, "db.json");

// Read-only rehearsal on a copied save: --preview-save <directory containing db.json and epinelps.db>
if (args.Length == 2 && args[0] == "--preview-save") return Preview(args[1]);

const string connection = "Data Source=messenger-completion;Mode=Memory;Cache=Shared";
GameContext.InitializeOptions(connection, "sqlite");
using var sqlite = new SqliteConnection(connection); sqlite.Open();
using (var db = GameContext.CreateNew())
{
    db.Database.EnsureCreated();
    db.Users.AddRange(new GameUser { ID = player, Nickname = "Reader" }, new GameUser { ID = other, Nickname = "Other" });
    db.SaveChanges();
}
using var services = new ServiceCollection().AddDbContext<GameContext>(o => o.UseSqlite(connection)).BuildServiceProvider();
int passed = 0, failed = 0;

// variant conversation -> conversation of the original character it waits for
var pairs = new (string Variant, string Base)[]
{
    ("m_ex_quiry_blindrudolph_01", "m_ex_quiry_01"),
    ("m_ex_bready_santastollen_01", "m_ex_bready_01"),
    ("m_ex_brid_silenttrack_01", "m_ex_brid_01"),
    ("m_ex_diesel_wintersweets_01", "m_ex_diesel_01"),
};

await Run("every conversation has one unambiguous final message that is not its opener", () =>
{
    foreach (var condition in data.MessageConditions.Values.Where(c => !string.IsNullOrEmpty(c.Tid)))
    {
        var rows = data.Messages.Values.Where(m => m.ConversationId == condition.Tid).ToArray();
        Check(rows.Length > 1 && finalIds[condition.Tid!] == rows[^1].Id, $"{condition.Tid} has no separate final message");
        Check(!rows[^1].IsOpener && string.IsNullOrEmpty(rows[^1].JumpTarget), $"{condition.Tid} does not end at its last row");
        Check(rows.Select(Number).Max() == Number(rows[^1]), $"{condition.Tid} is not stored in reading order");
    }
    return Task.CompletedTask;
});
foreach (var pair in pairs)
await Run($"finishing {pair.Base} without /enter unlocks {pair.Variant}", async () =>
{
    Own(pair.Base); Own(pair.Variant);
    MessengerMessageCreator.CreateAllEligibleOpeners(Current());
    Check(Has(pair.Base) && !Has(pair.Variant), "fixture did not start with only the original conversation");
    await Read(pair.Base, finish: false);
    Check(Clears(pair.Base) == 0 && !Has(pair.Variant), "an unfinished conversation counted as read");
    await Read(pair.Base, finish: true);
    Check(Clears(pair.Base) == 1 && Has(pair.Variant), "finished conversation did not unlock the variant");
    Reload();
    var inbox = await Send<ResGetMessages>(player, "/messenger/get", new ReqGetMessages());
    Check(inbox.Messages.Count(m => m.ConversationId == pair.Variant) == 1, "the new conversation was not saved and delivered to the game");
});
await Run("the variant stays locked until the variant character is owned", async () =>
{
    Own(pairs[0].Base);
    MessengerMessageCreator.CreateAllEligibleOpeners(Current());
    await Read(pairs[0].Base, finish: true);
    Check(Clears(pairs[0].Base) == 1 && !Has(pairs[0].Variant), "an unowned variant started a conversation");
    Own(pairs[0].Variant);
    MessengerMessageCreator.CreateAllEligibleOpeners(Current());
    Check(Has(pairs[0].Variant), "recruiting after reading did not start the conversation");
});
await Run("repeated and simultaneous final messages record one clear and one opener", async () =>
{
    Own(pairs[0].Base); Own(pairs[0].Variant);
    MessengerMessageCreator.CreateAllEligibleOpeners(Current());
    await Read(pairs[0].Base, finish: true);
    await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Proceed(finalIds[pairs[0].Base]))));
    Check(Clears(pairs[0].Base) == 1 && Current().MessengerData.Count(m => m.ConversationId == pairs[0].Variant) == 1, "retry duplicated progress");
});
await Run("a conversation started through /enter still records exactly one clear", async () =>
{
    Own(pairs[0].Base);
    var condition = Condition(pairs[0].Base);
    await Send<ResEnterMessengerDialog>(player, "/messenger/enter", new ReqEnterMessengerDialog { Tid = condition.Id });
    await Read(pairs[0].Base, finish: true);
    Check(Clears(pairs[0].Base) == 1, "entering and finishing counted twice");
});
await Run("subquest conversations do not create clears", async () =>
{
    var tids = data.MessageConditions.Values.Select(c => c.Tid).ToHashSet();
    var quest = data.Subquests.Values.First(s => !string.IsNullOrEmpty(s.ConversationId) && !tids.Contains(s.ConversationId) && finalIds.ContainsKey(s.ConversationId));
    await Proceed(finalIds[quest.ConversationId!]);
    using var db = GameContext.CreateNew();
    Check(!db.Triggers.Any(t => t.Type == Trigger.MessageClear), "subquest counted as a character conversation");
});
await Run("restore repairs only finished history, keeps its original date and is repeatable", async () =>
{
    var read = new DateTime(2026, 11, 15, 12, 0, 0, DateTimeKind.Utc);
    foreach (var pair in pairs) { Own(pair.Base); Own(pair.Variant); }
    Old(pairs[0].Base, finalIds[pairs[0].Base], read);                        // finished
    Old(pairs[1].Base, Opener(pairs[1].Base), read);                          // never read
    Old(pairs[2].Base, Opener(pairs[2].Base), read);                          // stopped half way
    Old(pairs[2].Base, data.Messages.Values.Where(m => m.ConversationId == pairs[2].Base).ElementAt(1).Id!, read);
    Old(pairs[3].Base, finalIds[pairs[3].Base], read);                        // finished and already recorded
    Current().AddTrigger(Trigger.MessageClear, 1, Condition(pairs[3].Base).Id);
    string before = JsonConvert.SerializeObject(Current().MessengerData.Where(m => pairs.Any(p => p.Base == m.ConversationId)));

    Check(Restore(Current()) == 1 && Restore(Current()) == 0, "restore did not add exactly the one missing clear");
    Check(Clears(pairs[0].Base) == 1 && Clears(pairs[1].Base) == 0 && Clears(pairs[2].Base) == 0 && Clears(pairs[3].Base) == 1, "wrong conversations were completed");
    Check(JsonConvert.SerializeObject(Current().MessengerData.Where(m => pairs.Any(p => p.Base == m.ConversationId))) == before, "restore rewrote saved messages");
    MessengerMessageCreator.CreateAllEligibleOpeners(Current());
    Check(Has(pairs[0].Variant) && !Has(pairs[1].Variant) && !Has(pairs[2].Variant) && Has(pairs[3].Variant), "startup did not unlock exactly the finished variants");

    var sync = await Send<ResSyncTrigger>(player, "/trigger/sync", new ReqSyncTrigger());
    var sent = sync.Triggers.Single(t => t.Trigger == (int)Trigger.MessageClear && t.ConditionId == Condition(pairs[0].Base).Id);
    Check(sent.CreatedAt == read.Ticks, "old reading was dated today and could advance today's missions");
    using var db = GameContext.CreateNew();
    Check(!db.Triggers.Any(t => t.UserId == other), "restore touched another account");
});

Console.WriteLine($"RESULT {passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static int Number(MessengerDialogRecord m) => int.Parse(m.Id![(m.Id!.LastIndexOf('_') + 1)..]);
CoreInfo State() => (CoreInfo)jsonDb.GetProperty("Instance")!.GetValue(null)!;
User Current() => State().Users.Single(u => u.ID == player);
void Reload() => jsonDb.GetMethod("Reload")!.Invoke(null, null);
MessengerConditionTriggerRecord Condition(string tid) => data.MessageConditions.Values.Single(c => c.Tid == tid);
string Opener(string tid) => data.Messages.Values.First(m => m.ConversationId == tid && m.IsOpener).Id!;
bool Has(string tid) => Current().MessengerData.Any(m => m.ConversationId == tid);
int Restore(User user) => (int)completion.GetMethod("RestoreFinished", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [user, finalIds])!;
int Clears(string tid)
{
    int id = Condition(tid).Id;
    using var db = GameContext.CreateNew();
    return db.Triggers.Count(t => t.UserId == player && t.Type == Trigger.MessageClear && t.ConditionId == id);
}
// Grants the characters and real progress a conversation needs, except reading other conversations.
// Rows go straight to the database so that only the code under test creates conversations.
void Own(string tid)
{
    using var db = GameContext.CreateNew();
    foreach (var need in Condition(tid).TriggerList.Where(t => t.Trigger is not (Trigger.None or Trigger.MessageClear)))
    {
        db.Triggers.Add(new TriggerModelNew { UserId = player, Type = need.Trigger, ConditionId = need.ConditionId, Value = need.ConditionValue, CreatedAt = DateTime.UtcNow.AddHours(9).Ticks });
        if (need.Trigger != Trigger.ObtainCharacter) continue;
        var character = data.CharacterTable.Values.First(c => c.NameCode == need.ConditionId);
        Current().Characters.Add(new CharacterModel { Csn = Current().Characters.Count + 1, Tid = character.Id, Level = 1 });
    }
    db.SaveChanges();
}
void Old(string tid, string messageId, DateTime at) => Current().CreateMessage(tid, messageId).CreatedAt = at.Ticks;
Task<ResProceedMessage> Proceed(string messageId) => Send<ResProceedMessage>(player, "/messenger/proceed", new ReqProceedMessage { MessageId = messageId });
async Task Read(string tid, bool finish)
{
    var ids = data.Messages.Values.Where(m => m.ConversationId == tid && !m.IsOpener).Select(m => m.Id!).ToArray();
    foreach (var id in finish ? ids : ids[..^1]) await Proceed(id);
}
void Reset()
{
    var user = new User { ID = player, LastReset = DateTime.UtcNow, LastWeeklyReset = DateTime.UtcNow, TriggerSyncClockVersion = 1 };
    File.WriteAllText(save, JsonConvert.SerializeObject(new CoreInfo { DbVersion = 5, BondRewardLevelsMigrated = true, LauncherTokenKey = new byte[32], EncryptionTokenKey = new byte[32],
        Users = [user, new User { ID = other, TriggerSyncClockVersion = 1 }] }));
    Reload();
    using var db = GameContext.CreateNew(); db.Triggers.RemoveRange(db.Triggers); db.SaveChanges();
}
async Task<T> Send<T>(ulong id, string route, IMessage request) where T : IMessage<T>, new()
{
    using var scope = services.CreateScope();
    var ctx = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
    ctx.Items["UserID"] = id; ctx.Request.Path = "/v1" + route;
    ctx.Request.Body = new MemoryStream(request.ToByteArray()); ctx.Response.Body = new MemoryStream();
    await LobbyHandler.DispatchSingle(ctx);
    return (T)new T().Descriptor.Parser.ParseFrom(((MemoryStream)ctx.Response.Body).ToArray());
}
async Task Run(string name, Func<Task> body)
{
    try { Reset(); await body(); passed++; Console.WriteLine("PASS " + name); }
    catch (Exception ex) { failed++; Console.WriteLine("FAIL " + name + ": " + (ex.InnerException ?? ex).Message); }
}
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

int Preview(string directory)
{
    string root = Path.GetFullPath(workspace).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, target = Path.GetFullPath(directory);
    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase) || target.StartsWith(root + "Server and Server selector", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Preview only runs on a copy inside this isolated workspace.");
    File.Copy(Path.Combine(directory, "db.json"), save, true);
    GameContext.InitializeOptions($"Data Source=\"{Path.Combine(directory, "epinelps.db")}\"", "sqlite");
    Reload();
    foreach (var user in State().Users.Where(u => u.ManagedNpc == null))
    {
        var old = user.MessengerData.Select(m => m.ConversationId).ToHashSet();
        int messages = user.MessengerData.Count;
        Console.WriteLine($"PREVIEW restored={Restore(user)} repeated={Restore(user)}");
        MessengerMessageCreator.CreateAllEligibleOpeners(user, logToConsole: false);
        var added = user.MessengerData.Skip(messages).ToArray();
        Console.WriteLine($"PREVIEW new={added.Length} distinct={added.Select(m => m.ConversationId).Distinct().Count()} reopened={added.Count(m => old.Contains(m.ConversationId))}");
        foreach (var message in added) Console.WriteLine("  " + message.ConversationId);
    }
    return 0;
}
