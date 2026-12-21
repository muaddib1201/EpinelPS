using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.LobbyUser;

[GameRequest("/user/setprofileteam")]
public class SetProfileTeam : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqSetProfileTeam req = await ReadData<ReqSetProfileTeam>();
        User user = GetUser();
        // New accounts have no squad yet, and slots carry their own position.
        long[] squad = new long[5];
        user.RepresentationTeamDataNew.Take(squad.Length).ToArray().CopyTo(squad, 0);
        foreach (NetTeamSlot slot in req.Team?.Slots ?? [])
        {
            if (slot.Slot is < 1 or > 5) continue;
            squad[slot.Slot - 1] = slot.Value;
        }
        user.RepresentationTeamDataNew = squad;

        JsonDb.Save();
        NetWholeUserTeamData team = NetUtils.GetDisplayedTeam(user);
        ResSetProfileTeam response = new() { TeamCombat = team.TeamCombat, Team = team };

        await WriteDataAsync(response);
    }
}
