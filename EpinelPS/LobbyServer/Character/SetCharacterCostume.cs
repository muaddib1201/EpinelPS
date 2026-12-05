using EpinelPS.Data;
using EpinelPS.Database;

namespace EpinelPS.LobbyServer.Character;

[GameRequest("/character/costume/set")]
public class SetCharacterCostume : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqSetCharacterCostume req = await ReadData<ReqSetCharacterCostume>();
        User user = GetUser();

        CharacterModel character = user.GetCharacterBySerialNumber(req.Csn)
            ?? throw new BadHttpRequestException("Character not found", StatusCodes.Status404NotFound);

        // Zero selects the character's original outfit and requires no grant.
        if (req.CostumeId != 0)
        {
            var data = GameData.Instance;
            if (!user.OwnsCostume(req.CostumeId))
                throw new BadHttpRequestException("Costume is not owned", StatusCodes.Status403Forbidden);
            if (!data.CharacterCostumeTable.TryGetValue(req.CostumeId, out var costume)
                || !data.CharacterTable.TryGetValue(character.Tid, out var definition)
                || costume.ResourceId != definition.ResourceId)
                throw new BadHttpRequestException("Costume does not match this character");
        }

        if (character.CostumeId != req.CostumeId)
        {
            character.CostumeId = req.CostumeId;
            JsonDb.Save();
        }
        await WriteDataAsync(new ResSetCharacterCostume());
    }
}
