using EpinelPS.Data;
using EpinelPS.Utils;
using EpinelPS.LobbyServer.Inventory;
using EpinelPS.LobbyServer.Mission;

namespace EpinelPS.LobbyServer.Character;

[GameRequest("/character/synchrodevice/deviceoneclick")]
public class SynchroDeviceOneClick : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        ReqSynchroDeviceOneClick req = await ReadData<ReqSynchroDeviceOneClick>();
        User user = GetUser();
        var response = MissionProgressDelivery.Apply(user, () => Upgrade(user, req));
        await WriteDataAsync(response);
    }

    private static ResSynchroDeviceOneClick Upgrade(User user, ReqSynchroDeviceOneClick request)
    {
        int targetLv = request.SynchroLv;
        ResSynchroDeviceOneClick response = new();

        if (targetLv > user.SynchroDeviceLevel)
        {
            var costs = new Dictionary<CurrencyType, long>
            {
                [CurrencyType.Gold] = 0, [CurrencyType.CharacterExp] = 0, [CurrencyType.CharacterExp2] = 0
            };
            int lv;
            for (lv = user.SynchroDeviceLevel; lv < targetLv; lv++)
            {
                var data = SynchroLevelUp.GetStepCost(lv);
                if (data == null) break;
                costs[CurrencyType.Gold] += data.Gold;
                costs[CurrencyType.CharacterExp] += data.CharacterExp;
                costs[CurrencyType.CharacterExp2] += data.CharacterExp2;
            }

            // A selection only authorizes opening these stacks for this exact upgrade.
            var boxes = new List<(DbItemData Stack, int Count, CurrencyType Type, long Amount)>();
            var balances = new Dictionary<CurrencyType, long>(user.Currency);
            bool valid = lv == targetLv;
            foreach (var group in request.Items.GroupBy(item => item.Isn))
            {
                long count = group.Sum(item => (long)item.Count);
                var stack = user.Items.FirstOrDefault(item => item.Isn == group.Key);
                if (group.Any(item => item.Count <= 0) || stack == null || count > stack.Count ||
                    !UseTimeReward.TryQuote(user, stack, out var type, out long unit) ||
                    unit > (long.MaxValue - balances.GetValueOrDefault(type)) / count)
                {
                    valid = false;
                    break;
                }
                balances[type] = balances.GetValueOrDefault(type) + unit * count;
                boxes.Add((stack, (int)count, type, unit * count));
            }

            if (!valid)
            {
                var reason = lv != targetLv ? "unsupported level" : "invalid item selection";
                Logging.WriteLine($"[Synchro] Rejected {user.SynchroDeviceLevel} -> {targetLv}: {reason}", LogType.Warning);
            }
            else if (costs.Any(pair => balances.GetValueOrDefault(pair.Key) < pair.Value))
            {
                var missing = costs.Where(p => balances.GetValueOrDefault(p.Key) < p.Value)
                    .Select(p => $"{p.Key} short by {p.Value - balances.GetValueOrDefault(p.Key)}");
                Logging.WriteLine($"[Synchro] Rejected {user.SynchroDeviceLevel} -> {targetLv}: {string.Join(", ", missing)}", LogType.Warning);
            }
            else
            {
                if (boxes.Count > 0)
                {
                    var reward = new NetRewardData();
                    foreach (var box in boxes)
                    {
                        box.Stack.Count -= box.Count;
                        if (box.Stack.Count == 0) user.Items.Remove(box.Stack);
                        reward.UserItems.Add(NetUtils.UserItemDataToNet(box.Stack));
                        RewardUtils.AddSingleCurrencyObject(user, ref reward, box.Type, box.Amount);
                    }
                    response.Reward = reward;
                }
                foreach (var (type, amount) in costs)
                    user.SubtractCurrency(type, amount);
                // The client keeps the reward's final values, so report what is left after paying.
                foreach (var currency in response.Reward?.Currency ?? [])
                    currency.FinalValue = user.GetCurrencyVal((CurrencyType)currency.Type);
                user.SynchroDeviceLevel = lv;
                user.SynchroDeviceUpgraded = true;
                user.AddTrigger(Trigger.CharacterLevelUpCount, 1);
            }
        }

        response.SynchroLv = user.SynchroDeviceLevel;
        foreach (var c in user.Currency)
            response.Currencies.Add(new NetUserCurrencyData() { Type = (int)c.Key, Value = c.Value });

        return response;
    }
}
