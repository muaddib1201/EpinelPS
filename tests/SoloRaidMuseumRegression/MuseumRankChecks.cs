internal static class MuseumRankChecks
{
    // Compare every field, including IDs, names, cosmetics and guild, after the wire round trip.
    public static bool Vacant(NetSoloRaidMuseumRankerRankingData row) =>
        row.Damage == 0 &&
        new NetPastWholeUserData { UserTitleDisplayData = new() }.Equals(row.PastUserData) &&
        new NetWholeUserData { UserTitleDisplayData = new() }.Equals(row.CurrentUserData);
}
