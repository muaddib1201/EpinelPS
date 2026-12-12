using EpinelPS.LobbyServer.Arena;
using EpinelPS.Utils;
using System.Text.Json;

namespace EpinelPS.LobbyServer.Badge;

[GameRequest("/badge/sync")]
public class SyncBadge : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqSyncBadge req = await ReadData<ReqSyncBadge>();
        User user = GetUser();

        ResSyncBadge response = new();

        foreach (BadgeModel item in user.Badges)
        {
            response.BadgeList.Add(item.ToNet());
        }

        // LobbyMessage skips raw ReqSyncBadge dumps. Keep empty lists visible for
        // before/after comparisons and exclude badge GUIDs from this trace.
        const int limit = 32;
        static object Item(long seq, BadgeContents content, string location) => new
        {
            Seq = seq, Type = (int)content, Name = content.ToString(),
            Location = location.Length <= 96 ? location : location[..96] + "..."
        };
        var trace = new
        {
            ArenaEnteredUtc = ArenaService.ArenaBadgeEntry(user)?.EnteredAt?.ToDateTime(),
            req.LastBadgeSeq, req.LastUniqueBadgeSeq,
            ClientCount = req.NewClientBadgeList.Count, UniqueCount = req.NewUniqueBadgeList.Count,
            NewClientBadgeList = req.NewClientBadgeList.Take(limit).Select(b => Item(b.Seq, b.BadgeContent, b.Location)),
            NewUniqueBadgeList = req.NewUniqueBadgeList.Take(limit).Select(b => Item(b.Seq, b.BadgeContent, b.Location)),
            ReturnedCount = response.BadgeList.Count, ReturnedUniqueCount = response.UniqueBadgeList.Count
        };
        Logging.WriteLine("[ArenaBadgeSync] " + JsonSerializer.Serialize(trace), LogType.Debug);

        await WriteDataAsync(response);
    }
}
