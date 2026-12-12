using System.Reflection;
using EpinelPS;
using EpinelPS.Commands.Core;
using EpinelPS.Commands.Handler;
using EpinelPS.Controllers;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

void Check(bool condition, string test)
{
    if (!condition) throw new InvalidOperationException(test);
    Console.WriteLine($"PASS {test}");
}

var workspace = Environment.GetEnvironmentVariable("NIKKE_WORKSPACE_ROOT")!;
var pack = Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"),
    "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());
using var db = new GameContext(new DbContextOptionsBuilder<GameContext>().Options);
var api = new AdminApiController(db);
JArray Find(string query, string lang = "zh") =>
    JArray.FromObject(((OkObjectResult)api.SearchGameData(5, query, lang)).Value!);

var all = Find("");
Check(all.Count == data.itemMaterialTable.Count + data.ItemEquipTable.Count + data.ConsumableItems.Count +
    data.PieceItems.Count + data.ItemHarmonyCubeTable.Count, "All item sources are searchable");
string? Icon(int id) => (string?)all.Single(i => (int)i["id"]! == id)["icon"];
Check(Icon(7091001) == "material_characterskill_a_r" && Icon(7091002) == "material_characterskill_a_sr" &&
    Icon(7092001) == "icn_material_characterskill_b_r", "Skill and burst manuals use their own sprites");
Check(Icon(9110001) == "icn_consume_gold_r" && Icon(3110101) == "icn_equipment_head_attacker_t1" &&
    Icon(1000301) == "ie_10001", "Box, equipment and cube icons use the right table");
Check(Icon(5100010) == "si_c010_00_s" && Icon(5310301) == "im_59002", "Character and generic pieces use different sprites");
Check(all.All(i => !string.IsNullOrWhiteSpace((string?)i["icon"])), "Every item has an icon key");
var manual = Find("技能手册").Single(i => (int)i["id"]! == 7091001);
Check((string?)manual["name"] == "技能手册 I" && manual["aliases"]!.Values<string>().Contains("技能手冊 I"),
    "Simplified and traditional names resolve without a locale cache");
Check(Find("技能手冊").Any(i => (int)i["id"]! == 7091001) &&
    (string?)Find("7091001", "en").Single()!["name"] == "Skill Manual I", "Aliases and numeric lookup");
Check(Find("信用点盒").Any(i => (string?)i["name"] == "信用点盒 1h") &&
    Find("信用点盒").Any(i => (string?)i["name"] == "信用点盒 24h"), "Time boxes are distinguishable");
Check(Find("material_characterskill_a_r").Any(i => (int)i["id"]! == 7091001), "Internal keys still searchable");
File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "mail-items.json"), all.ToString(Formatting.None));

var state = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
var file = Path.Combine(AppContext.BaseDirectory, "db.json");
File.WriteAllText(file, JsonConvert.SerializeObject(new CoreInfo { DbVersion = 5, BondRewardLevelsMigrated = true,
    LauncherTokenKey = new byte[32], EncryptionTokenKey = new byte[32], Users = [new User { ID = 1501 }] }));
state.GetMethod("Reload")!.Invoke(null, null);
var user = ((CoreInfo)state.GetProperty("Instance")!.GetValue(null)!).Users.Single();
var handler = new SendMailHandler(new CliContext { SelectedUser = user });
async Task<bool> Send(string attachments) =>
    (await handler.ExecuteAsync(["1", "Test", "Test message", "30", attachments])).Result;

Check(!await Send("5-7091001-1,5-技能手册-2") && !await Send("5-0-2") && !await Send("5-7091001-0")
    && user.MailDatas.Count == 0, "Unresolved and malformed attachments fail as a whole");
Check(await Send("5-7091001-20000,5-7092001-2"), "Numeric mail command accepted");
var mail = user.MailDatas.Values.Single();
Check(mail.Items.Count == 2 && mail.Items[0].RewardType == 5 && mail.Items[0].RewardId == 7091001 &&
    mail.Items[0].RewardValue == 20000 && mail.Items[1].RewardId == 7092001, "Both attachments persisted with exact IDs and counts");
