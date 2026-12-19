using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Outpost.Dispatch;

namespace EpinelPS.LobbyServer.Outpost;

[GameRequest("/outpost/rundispatchlist")]
public class RunDispatchList : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqRunDispatchList>();
        var user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            var now = DateTime.UtcNow;
            DispatchHelper.PrepareBoard(user, now);
            var result = new ResRunDispatchList();
            foreach (var item in req.DispatchData.DistinctBy(r => r.Tid))
            {
                DispatchRoster.Start(user, item.Tid, item.SelectSlotId, item.CsnList, now);
                result.SuccessTidList.Add(item.Tid);
            }
            return result;
        });
        await WriteDataAsync(response);
    }
}
