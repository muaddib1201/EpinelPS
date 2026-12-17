using EpinelPS;
using EpinelPS.Data;

internal static class MuseumRankChecks
{
    // Compare every field, including IDs, names, cosmetics and guild, after the wire round trip.
    public static bool Vacant(int stageId, NetSoloRaidMuseumRankerRankingData row)
    {
        var data = GameData.Instance;
        var stage = data.MuseumStageTable[stageId];
        long hp = data.MuseumCommonStageHpGroupTable.Values
            .Where(h => h.Group == stage.SoloRaidStageHpGroup).Sum(h => h.HpValue);
        var missions = data.MuseumMissionTable.Values.Where(m =>
            m.StageId == stageId && m.ModeType == MuseumStageModeType.Challenge).ToArray();
        var ranks = missions.Where(m => m.ConditionType == MuseumMissionConditionType.GetTotalDamageRanker)
            .Select(m => m.ConditionValue).Order().ToList();
        long target = missions.Where(m => m.ConditionType == MuseumMissionConditionType.GetTotalDamage)
            .Select(m => m.ConditionValue).OrderDescending().ElementAt(ranks.IndexOf(row.Ranking));
        return target > 0 && row.Damage - hp == target &&
            new NetPastWholeUserData { UserTitleDisplayData = new() }.Equals(row.PastUserData) &&
            new NetWholeUserData { UserTitleDisplayData = new() }.Equals(row.CurrentUserData);
    }
}
