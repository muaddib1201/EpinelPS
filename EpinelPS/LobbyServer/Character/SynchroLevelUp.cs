using EpinelPS.Data;
using EpinelPS.Database;

namespace EpinelPS.LobbyServer.Character;

[GameRequest("/character/SynchroDevice/LevelUp")]
public class SynchroLevelUp : LobbyMessage
{
    // Amplification charges the level being left. The next row must still exist
    // so that the last table entry cannot be used to buy an unsupported level.
    internal static CharacterLevelRecord? GetStepCost(int currentLevel)
    {
        var levels = GameData.Instance.GetCharacterLevelUpData();
        return levels.ContainsKey(currentLevel + 1) ? levels.GetValueOrDefault(currentLevel) : null;
    }

    protected override async Task HandleAsync()
    {
        ReqSynchroLevelUp req = await ReadData<ReqSynchroLevelUp>();
        User user = GetUser();

        ResSynchroLevelUp response = new();
        var levelUpData = GetStepCost(user.SynchroDeviceLevel);
        if (levelUpData == null) return;
        int requiredCredit = levelUpData.Gold;
        int requiredBattleData = levelUpData.CharacterExp;
        int requiredCoreDust = levelUpData.CharacterExp2;

        if (user.CanSubtractCurrency(CurrencyType.Gold, requiredCredit) &&
            user.CanSubtractCurrency(CurrencyType.CharacterExp, requiredBattleData) &&
            user.CanSubtractCurrency(CurrencyType.CharacterExp2, requiredCoreDust))
        {
            user.SubtractCurrency(CurrencyType.Gold, requiredCredit);
            user.SubtractCurrency(CurrencyType.CharacterExp, requiredBattleData);
            user.SubtractCurrency(CurrencyType.CharacterExp2, requiredCoreDust);
            user.SynchroDeviceLevel++;
        }
        else
        {
            // TOOD: log this
            Console.WriteLine("ERROR: Not enough currency for upgrade");
            return;
        }


        foreach (KeyValuePair<CurrencyType, long> currency in user.Currency)
        {
            response.Currencies.Add(new NetUserCurrencyData() { Type = (int)currency.Key, Value = currency.Value });
        }
        response.SynchroLv = user.SynchroDeviceLevel;

        user.AddTrigger(Trigger.CharacterLevelUpCount, 1);

        JsonDb.Save();
        await WriteDataAsync(response);
    }
}
