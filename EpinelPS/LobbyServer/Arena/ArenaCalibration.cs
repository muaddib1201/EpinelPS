using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EpinelPS.LobbyServer.Arena;

/// <summary>
/// Saves client rookie-arena battle reports next to our own predictions, to check the server battle formulas.
/// Off unless NIKKE_ARENA_CALIBRATION names a folder; only the separate calibration server sets it.
/// Reports are written to files and never feed results, ratings or saves.
/// </summary>
internal static class ArenaCalibration
{
    internal const string Variable = "NIKKE_ARENA_CALIBRATION";
    private static readonly JsonFormatter Json = new(JsonFormatter.Settings.Default.WithFormatDefaultValues(false));

    internal static bool Active => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable));

    /// <summary>The next three rivals in the order they were set up, those fought least first, so nobody is missed or repeated.</summary>
    internal static User[] Rivals(User user, IEnumerable<User> rivals)
    {
        var order = JsonDb.Instance.Users.Select((u, i) => (u.ID, i)).ToDictionary(x => x.ID, x => x.i);
        var fought = user.Arena!.RookieRecords.Select(NetRookieArenaRecordData.Parser.ParseFrom).Where(r => r.IsAttack)
            .CountBy(r => (ulong)r.User.Usn).ToDictionary(x => x.Key, x => x.Value);
        return rivals.OrderBy(u => fought.GetValueOrDefault(u.ID)).ThenBy(u => order[u.ID]).Take(3).ToArray();
    }

    internal static void Record(User user, ArenaBattle battle, ReqArenaResult req, DateTime now)
    {
        string? folder = Environment.GetEnvironmentVariable(Variable);
        if (string.IsNullOrWhiteSpace(folder) || user.ManagedNpc != null) return;
        try
        {
            Directory.CreateDirectory(folder);
            var document = Describe(user, battle, req, now);
            string path = Path.Combine(folder, $"{now:yyyyMMdd-HHmmss}-{battle.MatchId}.json");
            File.WriteAllText(path, document.ToString(Formatting.Indented));
            Logging.WriteLine($"[Calibration] saved {Path.GetFileName(path)}, reported units: {document["units"]!.Count()}");
        }
        catch (Exception e) { Logging.Warn("[Calibration] report not saved: " + e); }
    }

    internal static JObject Describe(User user, ArenaBattle battle, ReqArenaResult req, DateTime now)
    {
        var enemy = JsonDb.GetUser(battle.EnemyId);
        var report = req.AntiCheatBattleData;
        var own = user.UserTeams[ArenaTeams.Type(false, true)].Teams.Where(t => t.TeamNumber == req.TeamNumber);
        var units = new JArray();
        void Side(string side, User? owner, IEnumerable<NetAntiCheatCharacter> characters)
        {
            if (owner == null) return;
            var inventory = new CombatBuild.Inventory(owner);
            foreach (var c in characters)
            {
                var model = owner.GetCharacterBySerialNumber(c.Csn);
                var entry = new JObject { ["side"] = side, ["csn"] = c.Csn, ["tid"] = c.Tid, ["slot"] = c.Slot };
                units.Add(entry);
                if (model == null || !GameData.Instance.CharacterTable.TryGetValue(model.Tid, out var row)) continue;
                int level = owner.GetCharacterLevel(model.Csn, model.Level);
                var training = new CupTraining(model.Grade, model.Skill1Lvl, model.Skill2Lvl, model.UltimateLevel);
                var build = inventory.Freeze(model);
                entry["level"] = level;
                entry["training"] = JObject.FromObject(training);
                entry["build"] = JObject.FromObject(build);
                entry["reported"] = new JObject { ["hp"] = c.CharacterStat?.Hp, ["attack"] = c.CharacterStat?.Attack,
                    ["defense"] = c.CharacterStat?.Defence, ["power"] = c.CharacterSpec?.Combat };
                if (CombatBuild.LevelStats(row, level) == null) continue;
                var stats = CombatBuild.Stats(row, level, training, build);
                entry["predicted"] = new JObject { ["hp"] = stats.Hp, ["attack"] = stats.Attack,
                    ["defense"] = stats.Defense, ["power"] = stats.Power };
            }
        }
        if (report != null)
        {
            Side("own", user, report.Characters);
            Side("enemy", enemy, report.EnemyCharacters);
        }
        return new JObject
        {
            ["utc"] = now, ["matchId"] = battle.MatchId, ["nonce"] = battle.Nonce, ["isWin"] = req.IsWin,
            ["hasReport"] = report != null, ["units"] = units,
            ["own"] = JObject.Parse(Json.Format(ArenaTeams.Snapshot(user, own))),
            ["enemy"] = JObject.Parse(Json.Format(NetArenaEnemyData.Parser.ParseFrom(battle.Enemy))),
            ["request"] = JObject.Parse(Json.Format(req))
        };
    }
}
