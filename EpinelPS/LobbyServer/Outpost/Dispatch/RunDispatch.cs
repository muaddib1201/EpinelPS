using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Outpost.Dispatch;

namespace EpinelPS.LobbyServer.Outpost;

[GameRequest("/outpost/rundispatch")]
public class RunDispatch : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqRunDispatch>();
        var user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            var now = DateTime.UtcNow;
            DispatchHelper.PrepareBoard(user, now);
            return new ResRunDispatch { DispatchData = DispatchRoster.Start(user, req.Tid, req.SelectSlotId, req.CsnList, now) };
        });
        await WriteDataAsync(response);
    }
}
