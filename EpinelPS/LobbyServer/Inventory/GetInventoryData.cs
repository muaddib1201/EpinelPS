using EpinelPS.Data;
using EpinelPS.LobbyServer.Arena;

namespace EpinelPS.LobbyServer.Inventory;

[GameRequest("/inventory/get")]
public class GetInventoryData : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqGetInventoryData req = await ReadData<ReqGetInventoryData>();
        User user = GetUser();

        ResGetInventoryData response = new();
        lock (user)
        lock (Database.JsonDb.SaveLock)
        {
            foreach (DbItemData item in user.Items)
            {

                ItemSubType itemSubType = GameData.Instance.GetItemSubType(item.ItemType);
                if (itemSubType == ItemSubType.HarmonyCube)
                {
                    NetUserHarmonyCubeData harmonyCubeData = new()
                    {
                        Tid = item.ItemType,
                        Lv = item.Level,
                        Isn = item.Isn
                    };
                    harmonyCubeData.CsnList.AddRange(item.CsnList);
                    response.HarmonyCubes.Add(harmonyCubeData);
                }
                response.Items.Add(new NetUserItemData() { Count = item.Count, Tid = item.ItemType, Csn = item.Csn, Lv = item.Level, Exp = item.Exp, Corporation = item.Corp, Isn = item.Isn, Position = item.Position });

            }


            // Add all equipment awakenings
            foreach (EquipmentAwakeningData awakening in user.EquipmentAwakenings.Where(a => !a.IsNewData))
            {
                response.Awakenings.Add(new NetEquipmentAwakening()
                {
                    Isn = awakening.Isn,
                    Option = awakening.Option.Clone()
                });
            }
            // TODO:  UserRedeems
            // Note: HarmonyCubes are now included in the Items list above

            response.ArenaHarmonyCubes.AddRange(ArenaHarmonyCubeService.Get(user));
            Services.GearCombat.Inventory(user);
        }
        await WriteDataAsync(response);
    }
}
