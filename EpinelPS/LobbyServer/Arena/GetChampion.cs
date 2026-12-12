namespace EpinelPS.LobbyServer.Arena;

[GameRequest("/arena/champion/get")]
public class GetChampion : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqGetChampionArena req = await ReadData<ReqGetChampionArena>();

        await WriteDataAsync(ArenaService.ReadChampion(GetUser(), RequestUtcNow));
    }
}
