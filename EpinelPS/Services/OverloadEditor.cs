using System.Security.Cryptography;
using System.Text;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using Newtonsoft.Json;

namespace EpinelPS.Services;

public sealed record GearPatch(string Revision, GearChoice[] Slots, bool UseRecommendation = false);
public sealed record GearChoice(int Slot, int Level, int[] Effects);
public sealed record GearEffect(int Id, int Group, string Name, int Tier, decimal Percent);
public sealed record GearSlot(int Slot, int Tid, int Level, bool Overload, int[] Effects, bool[] Locked, bool Pending, string Rarity = "");
public sealed record GearView(int Csn, int Tid, string Revision, GearSlot[] Slots, GearReading? Reading, GearRecommendation? Recommendation);
public sealed record GearReading(long Combat, int Level, string Mode, DateTimeOffset At);

public static class OverloadEditor
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [100100] = "优越代码伤害", [100200] = "命中率", [100300] = "最大装弹数",
        [100400] = "攻击力", [100500] = "蓄力伤害", [100600] = "蓄力速度",
        [100700] = "暴击率", [100800] = "暴击伤害", [100900] = "防御力"
    };

    // Match the same option pool used by AwakeningEquipment. Never trust a client-supplied percent.
    public static GearEffect[] Effects()
    {
        var data = GameData.Instance;
        return (from pool in data.EquipmentOptionTable.Values
                where pool.EquipmentOptionGroupId == 100000 && Names.ContainsKey(pool.StateEffectGroupId)
                from effect in pool.StateEffectList
                let state = data.StateEffects[effect.StateEffectId]
                let function = data.FunctionRecords[state.Functions.Single(f => f.Function != 0).Function]
                orderby pool.StateEffectGroupId, effect.StateEffectLevel
                select new GearEffect(effect.StateEffectId, pool.StateEffectGroupId, Names[pool.StateEffectGroupId],
                    effect.StateEffectLevel, Math.Abs(function.FunctionValue) / 100m)).ToArray();
    }

    internal static IEnumerable<DbItemData> Worn(User user, int csn) =>
        user.Items.Where(i => i.Csn == csn && GameData.Instance.ItemEquipTable.ContainsKey(i.ItemType));

    private static int Position(ItemEquipRecord equip) => (int)equip.ItemSubType - (int)ItemSubType.ModuleA;

    internal static CharacterModel Owned(User user, int csn)
    {
        if (!ReferenceEquals(JsonDb.GetUser(user.ID), user))
            throw new BadHttpRequestException("账号数据已变更，请刷新。", 409);
        return csn > 0 && user.Characters.FirstOrDefault(c => c.Csn == csn) is { } character &&
               GameData.Instance.CharacterTable.ContainsKey(character.Tid)
            ? character : throw new BadHttpRequestException("找不到该账号的角色。", 404);
    }

    internal static string Revision(User user, CharacterModel character)
    {
        var gear = Worn(user, character.Csn).OrderBy(i => i.Isn).ToArray();
        var options = user.EquipmentAwakenings.Where(a => gear.Any(i => i.Isn == a.Isn)).OrderBy(a => a.Isn);
        var json = JsonConvert.SerializeObject(new { user.ID, character.Csn, character.Tid, gear, options });
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    public static GearView Read(User user, int csn)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var character = Owned(user, csn);
            var data = GameData.Instance;
            var slots = Enumerable.Range(0, 4).Select(slot =>
            {
                var gear = Worn(user, csn).Where(i => Position(data.ItemEquipTable[i.ItemType]) == slot).ToArray();
                if (gear.Length > 1) throw new BadHttpRequestException("同一部位穿戴了多件装备，请先在游戏内整理。", 409);
                var item = gear.SingleOrDefault();
                var records = user.EquipmentAwakenings.Where(a => a.Isn == item?.Isn).ToArray();
                var opt = records.FirstOrDefault(a => !a.IsNewData)?.Option ?? new();
                return new GearSlot(slot, item?.ItemType ?? 0, item?.Level ?? 0,
                    item != null && data.ItemEquipTable[item.ItemType].ItemRare == EquipmentRarityType.T10,
                    [opt.Option1Id, opt.Option2Id, opt.Option3Id],
                    [opt.Option1Lock || opt.IsOption1DisposableLock, opt.Option2Lock || opt.IsOption2DisposableLock,
                        opt.Option3Lock || opt.IsOption3DisposableLock],
                    records.Any(a => a.IsNewData) || records.Length > 1,
                    item == null ? "" : data.ItemEquipTable[item.ItemType].ItemRare.ToString());
            }).ToArray();
            return new(csn, character.Tid, Revision(user, character), slots, GearCombat.Read(user, character),
                OverloadRecommendation.Plan(data.CharacterTable[character.Tid], slots));
        }
    }

    public static GearView Save(User user, int csn, GearPatch patch)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var character = Owned(user, csn);
            var before = Read(user, csn);
            if (patch.Revision != before.Revision) throw new BadHttpRequestException("装备已变更，请重新载入。", 409);
            if (patch.Slots is not { Length: >= 1 and <= 4 } choices ||
                choices.Any(s => s == null || s.Slot is < 0 or > 3 || s.Level is < 0 or > 5 || s.Effects?.Length != 3) ||
                choices.DistinctBy(s => s.Slot).Count() != choices.Length)
                throw new BadHttpRequestException("请检查部位、装备等级和词条数量。");

            if (patch.UseRecommendation)
            {
                if (before.Recommendation is not { Blocked: null, Slots.Length: 4 } plan ||
                    choices.Length != 4 || choices.Any(c => !OverloadRecommendation.MatchesPreview(
                        c, plan.Slots[c.Slot], before.Slots[c.Slot])))
                    throw new BadHttpRequestException("推荐配置已变更或无法应用，请重新载入。", 409);
            }

            var data = GameData.Instance;
            var cls = data.CharacterTable[character.Tid].Class;
            var effects = Effects().ToDictionary(e => e.Id);
            // Build replacement objects first. Preserve unrelated inventory instances, including cubes.
            var oldItems = user.Items;
            var oldOptions = user.EquipmentAwakenings;
            var items = oldItems.ToList();
            var options = oldOptions.ToList();
            foreach (var choice in choices)
            {
                var old = before.Slots[choice.Slot];
                if (old.Pending) throw new BadHttpRequestException("该部位有待确认的洗练，请先在游戏内处理。", 409);
                var target = data.ItemEquipTable.Values.SingleOrDefault(e => e.Class == cls &&
                    e.ItemRare == EquipmentRarityType.T10 && Position(e) == choice.Slot);
                if (target == null || target.OptionSlot.Count != 3 || target.OptionSlot.Any(s => s._OptionSlot != 100000))
                    throw new BadHttpRequestException("当前数据表没有匹配的超载装备。", 409);
                var ids = choice.Effects;
                var selected = ids.Where(i => i != 0).ToArray();
                if (ids[0] == 0 || selected.Any(id => !effects.ContainsKey(id)) ||
                    selected.Select(id => effects[id].Group).Distinct().Count() != selected.Length)
                    throw new BadHttpRequestException("首条不能为空，同件装备不能重复选择同类词条。");
                var worn = Worn(user, csn).SingleOrDefault(i => Position(data.ItemEquipTable[i.ItemType]) == choice.Slot);
                if (worn != null && (worn.Count != 1 || oldItems.Count(i => i.Isn == worn.Isn) != 1))
                    throw new BadHttpRequestException("原装备实例异常，已取消保存。", 409);

                var equipped = new DbItemData { Count = 1, Csn = csn, ItemType = target.Id,
                    Level = choice.Level, Position = choice.Slot };
                NetEquipmentAwakeningOption option = new();
                bool diaryChecked = false;
                if (old.Overload)
                {
                    if (worn!.ItemType != target.Id) throw new BadHttpRequestException("角色与装备职业不符。", 409);
                    equipped.Isn = worn.Isn;
                    if (worn.Level == choice.Level) equipped.Exp = worn.Exp;
                    items[items.IndexOf(worn)] = equipped;
                    var current = options.SingleOrDefault(a => a.Isn == worn.Isn);
                    if (current != null)
                    {
                        option = current.Option.Clone();
                        diaryChecked = current.AliceDiaryChecked;
                        options.Remove(current);
                    }
                    if (Enumerable.Range(0, 3).Any(i => old.Locked[i] && old.Effects[i] != ids[i]))
                        throw new BadHttpRequestException("已锁定的词条需先在游戏中解锁。", 409);
                }
                else
                {
                    if (worn != null)
                    {
                        if (options.Any(a => a.Isn == worn.Isn)) throw new BadHttpRequestException("原装备的觉醒数据异常。", 409);
                        items[items.IndexOf(worn)] = new DbItemData { ItemType = worn.ItemType, Isn = worn.Isn,
                            Count = worn.Count, Level = worn.Level, Exp = worn.Exp, Corp = worn.Corp, CsnList = worn.CsnList };
                    }
                    do { equipped.Isn = user.GenerateUniqueItemId(); }
                    while (equipped.Isn <= 0 || items.Any(i => i.Isn == equipped.Isn) || options.Any(a => a.Isn == equipped.Isn));
                    items.Add(equipped);
                }
                (option.Option1Id, option.Option2Id, option.Option3Id) = (ids[0], ids[1], ids[2]);
                options.Add(new EquipmentAwakeningData { Isn = equipped.Isn, Option = option, AliceDiaryChecked = diaryChecked });
            }
            try
            {
                user.Items = items;
                user.EquipmentAwakenings = options;
                JsonDb.Save();
            }
            catch
            {
                user.Items = oldItems;
                user.EquipmentAwakenings = oldOptions;
                throw;
            }
            GearCombat.Invalidate(user, csn);
            return Read(user, csn);
        }
    }
}
