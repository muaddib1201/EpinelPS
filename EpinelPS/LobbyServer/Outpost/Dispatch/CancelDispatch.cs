using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Outpost.Dispatch;

namespace EpinelPS.LobbyServer.Outpost.Dispatch;

[GameRequest("/outpost/canceldispatch")]
public class CancelDispatch : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqCancelDispatch>();
        var user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            var now = DateTime.UtcNow;
            DispatchRoster.Cancel(user, req.Tid, now);
            return new ResCancelDispatch();
        });
        await WriteDataAsync(response);
    }
}
