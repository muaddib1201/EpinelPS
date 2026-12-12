namespace EpinelPS.LobbyServer.Badge;

[GameRequest("/badge/delete")]
public class DeleteBadge : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqDeleteBadge req = await ReadData<ReqDeleteBadge>();
        User user = GetUser();

        ArenaUnlockBadges.Delete(user, req);
        await WriteDataAsync(new ResDeleteBadge());
    }
}
