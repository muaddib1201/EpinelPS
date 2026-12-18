using EpinelPS.Data;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Character;

[GameRequest("/character/synchrodevice/addslotbyitem")]
public class SynchroAddSlotByItem : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var request = await ReadData<ReqSynchroAddSlotByItem>();
        var user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            var stack = user.Items.FirstOrDefault(item => item.Isn == request.Isn);
            if (request.Isn <= 0 || stack == null || stack.Count <= 0 ||
                !GameData.Instance.itemMaterialTable.TryGetValue(stack.ItemType, out var definition) ||
                definition.ItemSubType != ItemSubType.SynchroSlotOpenMaterial)
                throw new BadHttpRequestException("Invalid synchro expansion item.");

            stack.Count--;
            if (stack.Count == 0) user.Items.Remove(stack);
            var slot = SynchroAddSlot.AppendSlot(user);
            user.SynchroSlotsFromItems++;
            return new ResSynchroAddSlotByItem
            {
                Slot = new NetSynchroSlot { Slot = slot.Slot, Csn = slot.CharacterSerialNumber, AvailableRegisterAt = slot.AvailableAt },
                Item = NetUtils.UserItemDataToNet(stack)
            };
        });
        await WriteDataAsync(response);
    }
}
