using EpinelPS.Data;
using System.Numerics;

namespace EpinelPS.Services;

public sealed record GearTarget(int Group, string Name, int Count);
public sealed record GearRecommendation(string Slug, string Date, GearTarget[] Targets, GearChoice[] Slots, string? Blocked);

public static class OverloadRecommendation
{
    public static GearRecommendation? Plan(CharacterRecord character, GearSlot[] worn)
    {
        if (NikkeHubBuild.Find(character) is not { } build) return null;
        var effects = OverloadEditor.Effects();
        var byId = effects.ToDictionary(e => e.Id);
        var top = effects.Where(e => e.Tier == 15).ToDictionary(e => e.Group);
        var targets = NikkeHubBuild.Groups.Zip(build.Counts)
            .Where(p => p.Second > 0)
            .Select(p => new GearTarget(p.First, top[p.First].Name, p.Second)).ToArray();
        GearRecommendation Block(string reason) => new(build.Slug, NikkeHubBuild.Snapshot, targets, [], reason);

        if (worn.Any(s => s.Pending)) return Block("有待确认的洗练，请先在游戏内处理。");
        if (worn.Any(s => s.Overload && s.Effects.Any(id => id != 0 && !byId.ContainsKey(id))))
            return Block("发现无法识别的现有词条，请先核对装备。");

        // Reserve locked effects in their exact row, even if below T15.
        var result = worn.Select(s => new GearChoice(s.Slot, 5, new int[3])).ToArray();
        var needed = targets.ToDictionary(t => t.Group, t => t.Count);
        int Group(int id) => byId.GetValueOrDefault(id)?.Group ?? 0;
        const string conflict = "锁定词条与推荐数量冲突。请手动配置，或在游戏内解锁后重新载入。";
        foreach (var s in worn)
        {
            var row = result[s.Slot].Effects;
            for (int i = 0; i < 3; i++)
            {
                if (!s.Locked[i]) continue;
                int id = s.Effects[i], group = Group(id);
                if (needed.GetValueOrDefault(group) < 1 || row.Any(x => Group(x) == group))
                    return Block(conflict);
                needed[group]--;
                row[i] = id;
            }
        }

        // A bit per piece. A group may occur at most once on a given piece.
        // Try the most constrained groups first, preserving existing positions when possible.
        var pending = needed.Where(p => p.Value > 0).OrderByDescending(p => p.Value).ToArray();
        var pieces = new[] { 0, 1, 2, 3 };
        bool Assign(int index)
        {
            if (index == pending.Length) return result.All(s => s.Effects[0] != 0);
            var (group, count) = pending[index];
            int available = 0;
            var score = new int[4];
            foreach (var slot in pieces)
            {
                var row = result[slot].Effects;
                if (!row.Contains(0) || row.Any(x => Group(x) == group)) continue;
                available |= 1 << slot;
                score[slot] = row.Count(x => x == 0) + (worn[slot].Effects.Any(x => Group(x) == group) ? 10 : 0);
            }
            var choices = Enumerable.Range(1, 15)
                .Where(m => (m & available) == m && BitOperations.PopCount((uint)m) == count)
                .Select(mask => pieces.Where(i => (mask & (1 << i)) != 0).ToArray())
                .OrderByDescending(slots => slots.Sum(i => score[i]));
            foreach (var slots in choices)
            {
                var cells = new int[4];
                foreach (int slot in slots)
                {
                    var row = result[slot].Effects;
                    int old = Array.FindIndex(worn[slot].Effects, id => Group(id) == group);
                    int cell = old >= 0 && row[old] == 0 && row[0] != 0 ? old : Array.IndexOf(row, 0);
                    row[cell] = top[group].Id;
                    cells[slot] = cell;
                }
                if (Assign(index + 1)) return true;
                foreach (int slot in slots) result[slot].Effects[cells[slot]] = 0;
            }
            return false;
        }
        if (!Assign(0)) return Block(conflict);
        foreach (var choice in result)
        {
            var current = worn[choice.Slot];
            var row = choice.Effects;
            // Keep the applied order on reload, including any gap between effects.
            if (current.Overload && current.Effects[0] != 0 &&
                current.Effects.Order().SequenceEqual(row.Order()))
            {
                current.Effects.CopyTo(row, 0);
                continue;
            }
            // Shuffle each piece independently after assigning groups. Never move a lock or an empty row.
            var movable = Enumerable.Range(0, 3).Where(i => row[i] != 0 && !current.Locked[i]).ToArray();
            var ids = movable.Select(i => row[i]).ToArray();
            Random.Shared.Shuffle(ids);
            for (int i = 0; i < ids.Length; i++) row[movable[i]] = ids[i];
        }
        return new(build.Slug, NikkeHubBuild.Snapshot, targets, result, null);
    }

    // A fresh read can produce another order. Accept the preview's permutation only
    // within its own piece, preserving the exact tier IDs, locks and empty positions.
    internal static bool MatchesPreview(GearChoice choice, GearChoice template, GearSlot current) =>
        choice.Level == template.Level &&
        choice.Effects.Order().SequenceEqual(template.Effects.Order()) &&
        Enumerable.Range(0, 3).All(i => (!current.Locked[i] && template.Effects[i] != 0) ||
            choice.Effects[i] == template.Effects[i]);
}
