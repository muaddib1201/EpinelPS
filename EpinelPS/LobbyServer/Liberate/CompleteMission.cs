using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Liberate;

[GameRequest("/liberate/completemission")]
public class CompleteMission : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqCompleteLiberateMission req = await ReadData<ReqCompleteLiberateMission>();
        User user = GetUser();
        ResCompleteLiberateMission response = new();

        lock (user)
        {
            LiberateMissionRecord? mission = GameData.Instance.LiberateMissionTable.Values
                .Where(x => x.Id == req.MissionId).FirstOrDefault();

            if (user.LiberateDatas.TryGetValue(user.CurCharacterIdId, out var liberateData))
            {
                NetLiberateMissionData? missionState = liberateData.MissionData.FirstOrDefault(x => x.Id == req.MissionId);
                if (liberateData.IsCompleted)
                {
                    response.Data = liberateData;
                    response.Error = LiberateDataExpiredError.Expired;
                }
                else if (LiberateHelper.IsExpired(liberateData))
                {
                    // The screen was left open past the daily reset; hand back today's missions.
                    response.Data = user.LiberateDatas[user.CurCharacterIdId] = LiberateHelper.ReconcileMissions(liberateData);
                    response.Error = LiberateDataExpiredError.Expired;
                }
                else
                {
                    missionState.MissionState = LiberateMissionState.Rewarded;
                    liberateData.ProgressPoint += mission.MissionPointValue;
                    liberateData.RewardedCount += 1;
                    response.Data = liberateData;
                    response.Error = LiberateDataExpiredError.Success;
                }
            }

            JsonDb.Save();
            // TODO
            response.Data = response.Data?.Clone();
        }
        await WriteDataAsync(response);
    }
}
