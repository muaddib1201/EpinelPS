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

        ResSyncBadge response = ArenaUnlockBadges.Sync(user, req);

        var trace = new
        {
            Version = 2,
            ArenaEnteredUtc = ArenaService.ArenaBadgeEntry(user)?.EnteredAt?.ToDateTime(),
            req.LastBadgeSeq, req.LastUniqueBadgeSeq,
            ClientCount = req.NewClientBadgeList.Count, UniqueCount = req.NewUniqueBadgeList.Count,
            NewClientBadgeList = BadgeSyncTrace.Summarize(req.NewClientBadgeList.Select(b => (b.Seq, b.BadgeContent, b.Location))),
            NewUniqueBadgeList = BadgeSyncTrace.Summarize(req.NewUniqueBadgeList.Select(b => (b.Seq, b.BadgeContent, b.Location))),
            ArenaReplies = response.BadgeList.Where(b => ArenaUnlockBadges.Matches(b.BadgeContent, b.Location))
                .Select(b => new { b.Location, b.Seq }),
            ArenaUniqueReplies = response.UniqueBadgeList.Select(b => new { b.Location, b.Seq }),
            ReturnedCount = response.BadgeList.Count, ReturnedUniqueCount = response.UniqueBadgeList.Count
        };
        Logging.WriteLine("[ArenaBadgeSync] " + JsonSerializer.Serialize(trace), LogType.Debug);

        await WriteDataAsync(response);
    }
}
