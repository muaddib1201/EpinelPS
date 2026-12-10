namespace EpinelPS.LobbyServer.Lostsector;

[GameRequest("/lostsector/savefieldobject")]
public class SaveFieldObject : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqSaveLostSectorFieldObject req = await ReadData<ReqSaveLostSectorFieldObject>();
        User user = GetUser();

        ResSaveLostSectorFieldObject response = new();

        var sector = user.LostSectorData[req.SectorId];
        if (req.Object != null)
            sector.Objects[req.Object.PositionId] = req.Object;
        if (!string.IsNullOrEmpty(req.FieldJson))
            sector.Json = req.FieldJson;

        await WriteDataAsync(response);
    }
}
