using EpinelPS.Data;
using EpinelPS.Database;
using Timestamp = Google.Protobuf.WellKnownTypes.Timestamp;

namespace EpinelPS.LobbyServer.LobbyUser;

internal static class ProfileFrameHistory
{
    // The legacy selector lists many free choices. It is not an acquisition log.
    private static IEnumerable<int> Frames(User user) => user.FrameList
        .Concat(user.ProfileFrame > 1 ? [user.ProfileFrame] : Array.Empty<int>())
        .Where(GameData.Instance.userFrameTable.ContainsKey).Distinct();

    internal static void Populate(User user, NetProfileData profile)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            // Legacy saves only retain insertion order. Keep undated entries behind timed rewards.
            var frames = Frames(user).ToArray();
            profile.ProfileFrames.AddRange(frames.Reverse()
                .OrderByDescending(id => user.FrameAcquiredUtc.GetValueOrDefault(id))
                .Select(id => new NetProfileFrameData
                {
                    FrameTid = id,
                    AcquiredAt = Timestamp.FromDateTime(user.FrameAcquiredUtc.GetValueOrDefault(id, DateTime.UnixEpoch))
                }));
            profile.ProfileFrameHistoryType = user.FrameHistoryType;
            profile.RecentAcquireFilterTypes.AddRange(user.RecentFrameFilters);
            foreach (var (slot, id) in user.RepresentativeFrames.OrderBy(pair => pair.Key))
                if (frames.Contains(id))
                    profile.RepresentativeProfileFrames.Add(new NetProfileRepresentativeFrame { Slot = slot, FrameTableId = id });
        }
    }

    internal static void Save(User user, ReqSetProfileRepresentativeFrame request)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var owned = Frames(user).ToHashSet();
            var slots = new Dictionary<int, int>();
            foreach (var frame in request.UserProfileRepresentativeFrames.Where(f => f.FrameTableId != 0))
            {
                if (!owned.Contains(frame.FrameTableId) || slots.ContainsValue(frame.FrameTableId) ||
                    !slots.TryAdd(frame.Slot, frame.FrameTableId))
                    throw new BadHttpRequestException("Invalid representative frame.");
            }
            // Accept both zero-based and one-based client layouts, preserving the wire slot.
            if (!Enum.IsDefined(request.ProfileFrameHistoryType) || slots.Count > 5 ||
                slots.Keys.Any(slot => slot < 0 || slot > 5) || slots.ContainsKey(0) && slots.ContainsKey(5) ||
                request.RecentAcquireFilterTypes.Any(filter => !Enum.IsDefined((UserFrameFilterType)filter)))
                throw new BadHttpRequestException("Invalid profile frame settings.");

            var before = (user.FrameHistoryType, user.RepresentativeFrames, user.RecentFrameFilters);
            try
            {
                user.FrameHistoryType = request.ProfileFrameHistoryType;
                user.RepresentativeFrames = slots;
                user.RecentFrameFilters = request.RecentAcquireFilterTypes.Distinct().ToList();
                JsonDb.Save();
            }
            catch
            {
                (user.FrameHistoryType, user.RepresentativeFrames, user.RecentFrameFilters) = before;
                throw;
            }
        }
    }
}

[GameRequest("/User/SetProfileRepresentativeFrame")]
public class SetProfileRepresentativeFrame : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var request = await ReadData<ReqSetProfileRepresentativeFrame>();
        ProfileFrameHistory.Save(GetUser(), request);
        await WriteDataAsync(new ResSetProfileRepresentativeFrame());
    }
}
