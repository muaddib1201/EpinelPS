namespace EpinelPS.LobbyServer.Character;

[GameRequest("/character/costume/get")]
public class GetCharacterCostume : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        await ReadData<ReqGetCharacterCostumeData>();

        ResGetCharacterCostumeData response = new();

        response.CostumeIds.AddRange(GetUser().GetOwnedCostumeIds());

        await WriteDataAsync(response);
    }
}
