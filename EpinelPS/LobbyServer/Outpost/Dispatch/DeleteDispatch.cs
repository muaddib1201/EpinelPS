using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Outpost.Dispatch;

namespace EpinelPS.LobbyServer.Outpost.Dispatch;

[GameRequest("/outpost/dispatch/deleteselect")]
public class DeleteDispatch : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqDeleteDispatchSelection>();
        var user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            var now = DateTime.UtcNow;
            DispatchHelper.PrepareBoard(user, now);
            foreach (var entry in req.SelectableDispatchList)
                DispatchRoster.DeleteSelection(user, entry.DispatchGroupId, entry.SlotId, now);
            return new ResDeleteDispatchSelection();
        });
        await WriteDataAsync(response);
    }
}
