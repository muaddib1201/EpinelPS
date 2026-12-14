using EpinelPS.Data;
using EpinelPS.Models;
using System.Runtime.CompilerServices;
using Newtonsoft.Json;

namespace EpinelPS.Services;

// Client observations are transient and scoped to a player instance. Never write battle
// reports into the server's authoritative combat calculations, saves or rankings.
internal static class GearCombat
{
    private sealed class Session
    {
        internal readonly Dictionary<int, string> Sent = [];
        internal readonly Dictionary<int, (string Key, GearReading Value)> Reports = [];
    }

    private static readonly ConditionalWeakTable<User, Session> Sessions = new();

    public static void Invalidate(User user, int csn)
    {
        if (!Sessions.TryGetValue(user, out var session)) return;
        session.Sent.Remove(csn);
        session.Reports.Remove(csn);
    }

    private static string Key(User user, CharacterModel c)
    {
        var code = GameData.Instance.CharacterTable[c.Tid].NameCode;
        return JsonConvert.SerializeObject(new
        {
            Gear = OverloadEditor.Revision(user, c), Character = c, Level = user.GetCharacterLevel(c.Csn, c.Level),
            Bond = user.BondInfo.FirstOrDefault(b => b.NameCode == code)?.Lv,
            Favorite = user.FavoriteItems.FirstOrDefault(f => f.Csn == c.Csn),
            Cubes = user.Items.Where(i => i.CsnList.Contains(c.Csn)).Select(i => new { i.Isn, i.ItemType, i.Level })
        });
    }

    // Bind options to the inventory sent to the game. Battle reports contain gear IDs and
    // levels but no option IDs, so an older report alone cannot validate a changed roll.
    public static void Inventory(User user)
    {
        var session = Sessions.GetOrCreateValue(user);
        session.Sent.Clear();
        var worn = user.Items.Where(i => i.Csn > 0 && GameData.Instance.ItemEquipTable.ContainsKey(i.ItemType))
            .Select(i => i.Csn).ToHashSet();
        foreach (var c in user.Characters.Where(c => worn.Contains(c.Csn) && GameData.Instance.CharacterTable.ContainsKey(c.Tid)))
            session.Sent[c.Csn] = OverloadEditor.Revision(user, c);
    }

    public static GearReading? Read(User user, CharacterModel c) =>
        Sessions.TryGetValue(user, out var s) && s.Reports.TryGetValue(c.Csn, out var r) && r.Key == Key(user, c)
            ? r.Value : null;

    public static void Observe(User user, NetAntiCheatBattleData? battle, string mode)
    {
        if (battle == null || !Sessions.TryGetValue(user, out var session)) return;
        lock (user)
        lock (Database.JsonDb.SaveLock)
        {
            foreach (var report in battle.Characters)
            {
                var spec = report.CharacterSpec;
                if (report.SupportCharacterId != 0 || spec == null || spec.Combat <= 0 || spec.Level <= 0) continue;
                var c = user.Characters.FirstOrDefault(x => x.Csn == report.Csn && x.Tid == report.Tid);
                if (c == null || !session.Sent.TryGetValue(c.Csn, out var revision) ||
                    revision != OverloadEditor.Revision(user, c)) continue;
                var worn = OverloadEditor.Worn(user, c.Csn).OrderBy(i => i.Isn).ToArray();
                var reported = report.Equipment.Where(i => GameData.Instance.ItemEquipTable.ContainsKey(i.Tid))
                    .OrderBy(i => i.Isn).ToArray();
                if (worn.Length == 0 || reported.Length != worn.Length ||
                    !worn.Zip(reported).All(p => p.First.Isn == p.Second.Isn && p.First.ItemType == p.Second.Tid &&
                        p.First.Level == p.Second.Level)) continue;
                session.Reports[c.Csn] = (Key(user, c), new(spec.Combat, spec.Level, mode, DateTimeOffset.UtcNow));
            }
        }
    }
}
