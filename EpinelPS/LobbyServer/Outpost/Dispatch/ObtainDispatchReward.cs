using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Pass;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Outpost.Dispatch;

[GameRequest("/outpost/obtaindispatchreward")]
public class ObtainDispatchReward : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqObtainDispatchReward req = await ReadData<ReqObtainDispatchReward>();

        User user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () => Obtain(user, req));
        await WriteDataAsync(response);
    }

    private static ResObtainDispatchReward Obtain(User user, ReqObtainDispatchReward req)
    {
        var utc = DateTime.UtcNow;
        DispatchHelper.AdvanceDay(user, utc);
        ResObtainDispatchReward response = new();
        NetRewardData rewardData = new();
        List<NetUserDispatchData> dispatchDatas = user.UserDispatchData.dispatchDatas ??= [];
        var completed = new List<DispatchRecord>();
        long now = utc.Ticks;

        foreach (var item in req.TidList.Distinct())
        {
            if (!GameData.Instance.DispatchTable.TryGetValue(item, out var dispatch))
                throw new BadHttpRequestException("Unknown dispatch.", 400);
            var running = dispatchDatas.FirstOrDefault(d => d.Tid == item);
            if (user.DispatchClearList.Contains(item) ||
                (user.DispatchCarryClaims.Contains(item) && (running == null || running.IsRun != 1 || running.EndAt > now))) continue;
            if (running == null || running.IsRun != 1 || running.EndAt <= 0 || running.EndAt > now)
                throw new BadHttpRequestException("Dispatch is not complete.", 400);
            completed.Add(dispatch);
        }
        foreach (var dispatch in completed)
        {
            int item = dispatch.Id;
            int rewardid = dispatch.RewardId;
            PassHelper.RewardsForUser(user, ref rewardData, rewardid);
            var row = dispatchDatas.First(r => r.Tid == item);
            // A carried task earns its reward once without consuming today's quota.
            user.AddUnique(DispatchHelper.PreviousDay(row, utc) ? user.DispatchCarryClaims : user.DispatchClearList, item);
            user.DispatchTeams.Remove(item);
            user.SelectableDispatchData.RemoveAll(s => s.SelectTid == item);
            dispatchDatas.RemoveAll(x => x.Tid == item);

            user.AddTrigger(Trigger.SendDispatch, 1, 0);
            user.AddTrigger(Trigger.SendDispatchGrade, 1, dispatch.DispatchGradeId);
        }


        DispatchHelper.PrepareBoard(user, utc);
        response.Reward = rewardData;
        response.DispatchList.AddRange(user.UserDispatchData.dispatchDatas.Select(r => r.Clone()));
        response.SelectableDispatchList.AddRange(DispatchRoster.Selections(user));

        return response;
    }

}
