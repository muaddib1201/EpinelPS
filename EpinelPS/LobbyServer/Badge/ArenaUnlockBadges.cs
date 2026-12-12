using EpinelPS.LobbyServer.Arena;
using EpinelPS.Database;
using EpinelPS.Utils;
using Google.Protobuf;

namespace EpinelPS.LobbyServer.Badge;

internal static class ArenaUnlockBadges
{
    // Match the exact wire values. Frame IDs, Arena quick battle, and other unlocks stay untouched.
    internal static bool Matches(BadgeContents type, string location) =>
        type == BadgeContents.ContentsOpen && location is "10" or "11" or "12" or "13";

    internal static ResSyncBadge Sync(User user, ReqSyncBadge req)
    {
        var candidates = req.NewClientBadgeList
            .Where(b => b.Seq == -1 && Matches(b.BadgeContent, b.Location))
            .Select(b => (b.Location, b.BadgeGuid, Unique: false))
            .Concat(req.NewUniqueBadgeList.Where(b => b.Seq == -1 && Matches(b.BadgeContent, b.Location))
                .Select(b => (b.Location, b.BadgeGuid, Unique: true)))
            .Where(b => b.BadgeGuid.Length <= 64)
            .DistinctBy(b => (b.Location, b.Unique)).ToArray();

        lock (user)
        lock (JsonDb.SaveLock)
        {
            var response = new ResSyncBadge();
            response.BadgeList.AddRange(user.Badges.Select(b => b.ToNet()));
            if (user.Arena is not { } arena || user.ManagedNpc != null || JsonDb.GetUser(user.ID) != user)
                return response;

            var previous = arena.UnlockBadgeReceipts;
            List<ArenaUnlockReceipt> receipts = previous == null ? [] : [.. previous];
            var oldNext = user.LastBadgeSeq;
            long next = Math.Max(oldNext, 1);
            foreach (var (location, guid, unique) in candidates)
            {
                if (receipts.Any(b => b.Location == location && b.Unique == unique)) continue;
                if (user.ContentsOpenUnlocked.GetValueOrDefault(int.Parse(location)) is not
                    { ButtonAnimationPlayed: true, PopupAnimationPlayed: true }) continue;

                // Share the server sequence allocator, never the client-provided cursor.
                while (user.Badges.Any(b => b.Seq == next) || receipts.Any(b => b.Seq == next)) next++;
                var bytes = guid.IsEmpty ? Guid.NewGuid().ToByteArray() : guid.ToByteArray();
                receipts.Add(new(next++, location, bytes, unique));
            }
            if (receipts.Count != (previous?.Count ?? 0))
            {
                arena.UnlockBadgeReceipts = receipts;
                user.LastBadgeSeq = next;
                try { JsonDb.Save(); }
                catch { arena.UnlockBadgeReceipts = previous; user.LastBadgeSeq = oldNext; throw; }
            }

            foreach (var badge in receipts)
            {
                if (badge.Deleted || badge.Seq <= (badge.Unique ? req.LastUniqueBadgeSeq : req.LastBadgeSeq)) continue;
                // An upload still needs its sequence. On subsequent full syncs a banned
                // tournament cannot be opened to dismiss its ordinary unlock reminder.
                // Keep the unique history and saved receipt intact for a future reopening.
                if (!badge.Unique && badge.Location == "13" &&
                    !candidates.Any(b => !b.Unique && b.Location == badge.Location) &&
                    JsonDb.Instance.Arena?.Championship == null)
                {
                    Logging.WriteLine($"[ArenaBadgeWithheld] withheld banned Champion Arena unlock seq={badge.Seq}", LogType.Debug);
                    continue;
                }
                var guid = ByteString.CopyFrom(badge.GuidBytes);
                if (badge.Unique)
                    response.UniqueBadgeList.Add(new NetUniqueBadge { Seq = badge.Seq, BadgeGuid = guid,
                        BadgeContent = BadgeContents.ContentsOpen, Location = badge.Location });
                else
                    response.BadgeList.Add(new NetBadge { Seq = badge.Seq, BadgeGuid = guid,
                        BadgeContent = BadgeContents.ContentsOpen, Location = badge.Location });
            }
            return response;
        }
    }

    internal static void Delete(User user, ReqDeleteBadge req)
    {
        // ReqDeleteBadge addresses the ordinary stream only. Leave the unique history intact.
        var ids = req.BadgeSeqList.ToHashSet();
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var previous = user.Arena?.UnlockBadgeReceipts;
            var cleared = previous?.Where(b => !b.Unique && !b.Deleted && ids.Contains(b.Seq)).ToArray() ?? [];
            var original = user.Badges.ToList();
            user.Badges.RemoveAll(b => ids.Contains(b.Seq));
            if (cleared.Length > 0)
                user.Arena!.UnlockBadgeReceipts = previous!.Select(b => cleared.Contains(b) ? b with { Deleted = true } : b).ToList();
            if (cleared.Length == 0 && original.Count == user.Badges.Count) return;
            try { JsonDb.Save(); }
            catch
            {
                user.Badges.Clear();
                user.Badges.AddRange(original);
                if (user.Arena != null) user.Arena.UnlockBadgeReceipts = previous;
                throw;
            }
            foreach (var b in cleared)
                Logging.WriteLine($"[ArenaBadgeDelete] location={b.Location} seq={b.Seq}", LogType.Debug);
        }
    }
}
