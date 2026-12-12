using EpinelPS.Database;
using EpinelPS.Utils;
using Google.Protobuf;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    // Extra client pages are exhibitions. Keep one frozen profile per eligible NPC
    // so returning to a group or inspecting a player never rerolls its lineup.
    private List<ChampionSeed> ExhibitionPool(ChampionSeason cup)
    {
        var taken = cup.Players.Select(p => (ulong)p.Id).ToHashSet();
        using var db = GameContext.CreateNew();
        var registered = db.Users.Select(u => u.ID).ToHashSet();
        var pool = new List<ChampionSeed>();
        foreach (var u in JsonDb.Instance.Users.Where(u => !u.IsBanned && u.ManagedNpc is { Enabled: true }
                     && registered.Contains(u.ID) && !taken.Contains(u.ID)).OrderBy(u => u.ID))
        {
            if (AutoLineup(u, cup) is not { } lineup) continue;
            var profile = LobbyHandler.CreateWholeUserDataFromDbUser(u);
            profile.TeamCombat = lineup.Slots.Sum(s => s.Power);
            pool.Add(new() { Id = (long)u.ID, Npc = true, Profile = profile.ToByteArray(), Lineups = [lineup] });
        }
        Logging.WriteLine($"[ChampionArena] exhibition NPCs={pool.Count} phase={Phase(cup, now).Type}");
        return pool;
    }

    private List<ChampionSeed> ExhibitionGroup(int number)
    {
        var pool = Cup.ExhibitionPlayers ??= ExhibitionPool(Cup);
        int rows = pool.Count / 4;
        if (rows == 0) return [];
        // Four separate columns prevent duplicate players in a group. Exhaust
        // the distinct rows first, then rotate columns for higher client pages.
        int page = number - 3;
        var members = new List<ChampionSeed>(4);
        for (int col = 0; col < 4; col++)
        {
            int row = (int)((page % rows + (long)col * (page / rows)) % rows);
            var npc = pool[row * 4 + col];
            members.Add(new() { Id = npc.Id, Group = number, Seed = col + 1, Npc = true,
                Profile = npc.Profile, Lineups = npc.Lineups });
        }
        return members;
    }

    // Recompute the same six matches on demand, isolated from the real bracket.
    private ChampionSeason ExhibitionResults(int number)
    {
        var league = new ChampionSeason { StartUtc = Cup.StartUtc, EndUtc = Cup.EndUtc,
            TeamCount = Cup.TeamCount, Level = Cup.Level, Players = ExhibitionGroup(number) };
        if (now >= At(Cup, 78)) PlayLeague(league);
        return league;
    }
}
