using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Character.Counsel;

internal static class CounselHistory
{
    // Only project the temporary history onto outgoing messages. The client selects the dialog.
    internal static NetUserAttractiveData ForClient(NetUserAttractiveData bond)
    {
        var result = bond.Clone();
        result.FlushableWatchedDialogIds.Clear();
        if (bond.CounselDialogCompleteIds.Count == 0) return result;

        var completed = bond.CounselDialogCompleteIds.ToHashSet();
        bool unseen = false;
        foreach (var row in GameData.Instance.AttractiveCounselTable.Values)
        {
            if (row.NameCode != bond.NameCode || string.IsNullOrEmpty(row.CounselGroupId) ||
                bond.Lv < row.AttractiveLevelMin || bond.Lv > row.AttractiveLevelMax) continue;
            if (completed.Contains(row.Id)) result.FlushableWatchedDialogIds.Add(row.Id);
            else unseen = true;
        }
        if (!unseen) result.FlushableWatchedDialogIds.Clear();
        return result;
    }
}
