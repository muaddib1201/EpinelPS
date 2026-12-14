using EpinelPS.Data;

namespace EpinelPS.Models.Admin;

public class ModUserModel
{
    public string Username { get; set; } = "";
    public string Nickname { get; set; } = "";
    public string Description { get; set; } = "";
    public bool IsAdmin { get; set; }
    // Custom gacha rates in percent, all empty = official rates
    public double? GachaRateSsr { get; set; }
    public double? GachaRateSr { get; set; }
    public double? GachaRateR { get; set; }
    public bool IsBanned { get; set; }
    public ulong ID { get; set; }

}

public class ModUserCurrencyModel
{
    public ulong ID { get; set; }
    public CurrencyType ToModify { get; set; }
    public long Amount { get; set; }
    public Dictionary<CurrencyType, long> Current { get; set; }
}
