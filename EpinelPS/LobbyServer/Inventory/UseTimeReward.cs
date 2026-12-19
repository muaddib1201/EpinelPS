using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Inventory;

[GameRequest("/inventory/usetimereward")]
public class UseTimeReward : LobbyMessage
{
    internal static bool TryQuote(User user, DbItemData item, out CurrencyType type, out long unit)
    {
        type = default;
        unit = 0;
        if (!GameData.Instance.ConsumableItems.TryGetValue(item.ItemType, out var box) ||
            box.UseType != ItemUseType.CurrencyTimeReward || box.UseValue <= 0) return false;
        switch (box.UseId)
        {
            case 1: type = CurrencyType.Gold; break;
            case 2: type = CurrencyType.CharacterExp; break;
            case 4: type = CurrencyType.CharacterExp2; break;
            default: return false;
        }
        // The client selects cases from the boosted rate (1/10000 per minute).
        // Round each case down before multiplying by the selected stack count.
        long rate = NetUtils.GetOutpostTimeReward(user).Single(r => r.UseId == box.UseId).ValuePerMinAfterBuff;
        unit = (long)((decimal)rate * box.UseValue / 600_000m);
        return unit > 0;
    }

    protected override async Task HandleAsync()
    {
        /*
         * Req Contains:
         * Isn: long value
         * Count: int value, how many items to use
        */
        ReqUseTimeReward req = await ReadData<ReqUseTimeReward>();
        User user = GetUser();
        ResUseTimeReward response = new();

        DbItemData timeReward = user.Items.Where(x => x.Isn == req.Isn).FirstOrDefault() ?? throw new InvalidDataException("cannot find time reward with isn " + req.Isn);
        if (req.Count <= 0 || req.Count > timeReward.Count || !TryQuote(user, timeReward, out var itemType, out long amount))
            throw new BadHttpRequestException("Invalid time reward selection.");

        timeReward.Count -= req.Count;
        if (timeReward.Count == 0) user.Items.Remove(timeReward);

        NetRewardData reward = new();
        RewardUtils.AddSingleCurrencyObject(user, ref reward, itemType, amount * req.Count);

        response.Reward = reward;
        // update client sIde item count
        response.Reward.UserItems.Add(NetUtils.UserItemDataToNet(timeReward));

        JsonDb.Save();

        await WriteDataAsync(response);
    }
}
