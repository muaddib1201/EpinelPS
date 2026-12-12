using EpinelPS.Data;
using System.Text.Json;

namespace EpinelPS.LobbyServer.Badge;

internal static class BadgeSyncTrace
{
    // Count the entire request, including unknown protocol values. Never log badge GUIDs.
    internal static object Summarize(IEnumerable<(long Seq, BadgeContents Type, string Location)> badges)
    {
        Dictionary<BadgeContents, int> types = [];
        Dictionary<ContentsOpen, int> unlocks = [];
        Dictionary<(BadgeContents Type, string Location), (int Count, long First, long Last)> details = [];
        int arena = 0, unparsed = 0, omitted = 0;
        foreach (var (seq, type, location) in badges)
        {
            types[type] = types.GetValueOrDefault(type) + 1;
            ContentsOpen? feature = null;
            if (type == BadgeContents.ContentsOpen)
            {
                feature = ReadFeature(location);
                if (feature is { } id) unlocks[id] = unlocks.GetValueOrDefault(id) + 1;
                else unparsed++;
            }

            // Numeric locations are feature IDs only for ContentsOpen (e.g. frame 11 is unrelated).
            bool isArena = type == BadgeContents.ChampionArenaParticipating ||
                feature is ContentsOpen.Arena or ContentsOpen.SpecialArena or ContentsOpen.ChampionArena or
                    ContentsOpen.ArenaShop or ContentsOpen.ArenaQuickBattle or ContentsOpen.SpecialArenaQuickBattle ||
                location.Contains("arena", StringComparison.OrdinalIgnoreCase) ||
                location.Contains("pvp", StringComparison.OrdinalIgnoreCase) || location.Contains("\u7ade\u6280\u573a");
            if (isArena) arena++;
            if (!isArena && type != BadgeContents.ContentsOpen && !IsUnlockType(type) &&
                !location.Contains("ContentsOpen", StringComparison.OrdinalIgnoreCase)) continue;

            // Bound only the location examples. Full type and unlock counts above are never sampled.
            var key = (type, location);
            if (details.TryGetValue(key, out var previous))
                details[key] = (previous.Count + 1, previous.First, seq);
            else if (details.Count < (isArena ? 160 : 128))
                details.Add(key, (1, seq, seq));
            else omitted++;
        }
        return new
        {
            Types = types.OrderBy(p => p.Key).Select(p => new { Type = (int)p.Key, Name = p.Key.ToString(), Count = p.Value }),
            ArenaMatches = arena,
            Unlocks = unlocks.OrderBy(p => p.Key).Select(p => new { Id = (int)p.Key, Name = p.Key.ToString(), Count = p.Value }),
            UnparsedUnlocks = unparsed,
            Focus = details.Select(p => new
            {
                Type = (int)p.Key.Type, Name = p.Key.Type.ToString(),
                Location = p.Key.Location.Length <= 160 ? p.Key.Location : p.Key.Location[..160] + "...",
                p.Value.Count, FirstSeq = p.Value.First, LastSeq = p.Value.Last
            }),
            OmittedFocusRecords = omitted
        };
    }

    private static bool IsUnlockType(BadgeContents type) => type is BadgeContents.StoryEventHardContentsOpen
        or BadgeContents.MiniGameDessertRushUnlock or BadgeContents.MiniGamePirateCafeUnlock
        or BadgeContents.ArcadePirateCafeUnlock or BadgeContents.ItabagOpen or BadgeContents.SideStoryUnlockPart;

    private static ContentsOpen? ReadFeature(string location)
    {
        var value = location.Trim();
        if (!value.StartsWith('{')) return ParseId(value);
        try
        {
            using var doc = JsonDocument.Parse(value);
            ContentsOpen? fallback = null;
            foreach (var property in doc.RootElement.EnumerateObject())
            {
                string key = property.Name.Replace("_", "").ToLowerInvariant();
                if (key is "contentsopentableid" or "contentsopenid" or "contentsopen" or "contentid")
                    return ParseId(property.Value.ToString());
                if (key == "id") fallback = ParseId(property.Value.ToString());
            }
            return fallback;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Retain unfamiliar or malformed location formats as unparsed samples.
            return null;
        }

        static ContentsOpen? ParseId(string text) =>
            !text.Contains(',') && Enum.TryParse<ContentsOpen>(text, true, out var id) ? id : null;
    }
}
