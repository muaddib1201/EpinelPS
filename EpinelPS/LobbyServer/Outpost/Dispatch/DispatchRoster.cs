using EpinelPS.Data;

namespace EpinelPS.LobbyServer.Outpost.Dispatch;

internal static class DispatchRoster
{
    private static bool Matches(DispatchGrade_Data slot, CharacterRecord hero) =>
        hero.OriginalRare >= slot.Rare && (slot.DispatchSlotType switch
        {
            DispatchSlotType.ALL => true,
            DispatchSlotType.CHARACTER => hero.NameCode == slot.SlotValue,
            DispatchSlotType.ABNORMAL => hero.Corporation == CorporationType.ABNORMAL,
            DispatchSlotType.ELYSION => hero.Corporation == CorporationType.ELYSION,
            DispatchSlotType.MISSILIS => hero.Corporation == CorporationType.MISSILIS,
            DispatchSlotType.TETRA => hero.Corporation == CorporationType.TETRA,
            DispatchSlotType.PILGRIM => hero.Corporation == CorporationType.PILGRIM,
            _ => false
        });

    // Slot order in the packet is not significant. Find a distinct match for each requirement.
    private static void Validate(User user, DispatchRecord task, List<long> team)
    {
        if (team.Count != task.SlotMax || team.Count == 0 || team.Distinct().Count() != team.Count)
            throw new BadHttpRequestException("Invalid dispatch team size or duplicate character.", 400);
        var heroes = new List<CharacterRecord>();
        foreach (long csn in team)
        {
            var owned = user.Characters.FirstOrDefault(c => c.Csn == csn);
            if (owned == null || !GameData.Instance.CharacterTable.TryGetValue(owned.Tid, out var hero) ||
                user.DispatchTeams.Values.Any(busy => busy.Contains(csn)))
                throw new BadHttpRequestException("Dispatch character unavailable.", 400);
            heroes.Add(hero);
        }
        bool Fit(int i, int used)
        {
            if (i == heroes.Count) return true;
            for (int j = 0; j < heroes.Count; j++)
                if ((used & (1 << j)) == 0 && Matches(task.DispatchSlotArray[i], heroes[j]) && Fit(i + 1, used | (1 << j)))
                    return true;
            return false;
        }
        if (!Fit(0, 0)) throw new BadHttpRequestException("Dispatch conditions not met.", 400);
    }

    internal static NetUserDispatchData Start(User user, int tid, int slot, IEnumerable<long> csns, DateTime now)
    {
        var table = GameData.Instance.DispatchTable;
        if (!table.TryGetValue(tid, out var task) || slot < 0)
            throw new BadHttpRequestException("Invalid dispatch.", 400);
        var rows = user.UserDispatchData.dispatchDatas;
        var row = rows.FirstOrDefault(x => x.Tid == tid);
        // A favorite may be changed to a different reward within its one open slot.
        if (row == null && task.SelectType == SelectType.Select)
            row = rows.FirstOrDefault(r => r.IsRun == 0 && table.TryGetValue(r.Tid, out var d) &&
                d.SelectType == SelectType.Select && d.DispatchGroup == task.DispatchGroup && d.DispatchType == task.DispatchType);
        if (row == null) throw new BadHttpRequestException("Dispatch is not available.", 400);
        if (row.IsRun == 1) return row.Clone();
        var team = csns.ToList();
        Validate(user, task, team);
        user.SelectableDispatchData.RemoveAll(s => s.SelectTid == row.Tid || s.SelectTid == tid);
        row.Tid = tid;
        row.IsRun = 1;
        row.StartAt = now.Ticks;
        row.EndAt = now.AddMinutes(task.TimeMin).Ticks;
        user.DispatchTeams[tid] = team;
        if (task.SelectType == SelectType.Select)
            user.SelectableDispatchData.Add(new()
            {
                DispatchGroupId = task.DispatchGroup, SelectTid = tid, SelectSlotId = slot,
                IsRun = true, StartAt = row.StartAt, EndAt = row.EndAt
            });
        return row.Clone();
    }

    internal static void Cancel(User user, int tid, DateTime now)
    {
        DispatchHelper.PrepareBoard(user, now);
        var row = user.UserDispatchData.dispatchDatas.FirstOrDefault(r => r.Tid == tid && r.IsRun == 1);
        if (row == null || row.EndAt <= now.Ticks) return;
        user.DispatchTeams.Remove(tid);
        if (DispatchHelper.PreviousDay(row, now))
        {
            user.UserDispatchData.dispatchDatas.Remove(row);
            user.SelectableDispatchData.RemoveAll(s => s.SelectTid == tid);
            DispatchHelper.PrepareBoard(user, now);
            return;
        }
        row.IsRun = 0;
        row.StartAt = now.Ticks;
        row.EndAt = now.AddMinutes(GameData.Instance.DispatchTable[tid].TimeMin).Ticks;
        foreach (var selection in user.SelectableDispatchData.Where(s => s.SelectTid == tid))
        {
            selection.IsRun = false;
            selection.StartAt = selection.EndAt = 0;
        }
    }

    internal static void DeleteSelection(User user, int group, int slot, DateTime now)
    {
        var table = GameData.Instance.DispatchTable;
        var selection = user.SelectableDispatchData.FirstOrDefault(s => s.DispatchGroupId == group && s.SelectSlotId == slot);
        var row = user.UserDispatchData.dispatchDatas.FirstOrDefault(r => r.IsRun == 0 &&
            table.TryGetValue(r.Tid, out var d) && d.DispatchGroup == group && d.SelectType == SelectType.Select);
        if (row == null || (selection == null ? slot != 0 : selection.SelectTid != row.Tid)) return;
        var initial = table.Values.Where(d => d.DispatchGroup == group && d.SelectType == SelectType.Select).MinBy(d => d.SelectOrder)!;
        user.SelectableDispatchData.RemoveAll(s => s.SelectTid == row.Tid);
        row.Tid = initial.Id;
        row.StartAt = now.Ticks;
        row.EndAt = now.AddMinutes(initial.TimeMin).Ticks;
    }

    internal static IEnumerable<NetSelectableDispatchData> Selections(User user)
    {
        foreach (var row in user.UserDispatchData.dispatchDatas)
        {
            if (!GameData.Instance.DispatchTable.TryGetValue(row.Tid, out var task) || task.SelectType != SelectType.Select) continue;
            var selection = user.SelectableDispatchData.FirstOrDefault(s => s.SelectTid == row.Tid);
            if (selection == null) continue;
            var copy = selection.Clone();
            copy.DispatchGroupId = task.DispatchGroup;
            yield return copy;
        }
    }
}
