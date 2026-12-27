using EpinelPS.Data;
using EpinelPS.Database;
using Microsoft.EntityFrameworkCore;

namespace EpinelPS.LobbyServer.Mission;

internal static class AliceDiaryProgress
{
    internal const int EventId = 20002;

    internal static bool CanClaim(User user, DailyEventRecord mission, EventMissionData state, TriggerModelNew[] history)
    {
        var claimed = GameData.Instance.DailyEventTable.Values.Where(m =>
            m.EventId == EventId && state.MissionIdList.Contains(m.Id));
        var values = history.Where(t => t.Type == mission.Trigger && t.ConditionId == mission.ConditionId)
            .Select(t => (long)t.Value);
        long progress = mission.Trigger switch
        {
            Trigger.DailyEventClear => claimed.Count(m => !m.IsMain && m.EventPhaseGroupId == mission.ConditionId),
            Trigger.EventPoint => claimed.Sum(m => (long)m.PointValue),
            Trigger.CharacterLevelMax => Math.Max(values.DefaultIfEmpty().Max(),
                user.Characters.Select(c => (long)c.Level).DefaultIfEmpty().Max()),
            Trigger.UserLevel => Math.Max(values.DefaultIfEmpty().Max(), user.userPointData.UserLevel),
            _ => mission.IsStack ? values.Sum() : values.DefaultIfEmpty().Max(),
        };
        return progress >= mission.ConditionValue;
    }

    private const int AliceNameCode = 5004;

    // Awakening clears the manufacturer and level. For new conversions the
    // original equipped T9 is authoritative even if the T10 later changes hands.
    internal static bool IsAliceOverload(User user, DbItemData item)
    {
        if (item.Csn <= 0 || item.Count != 1 || item.Level != 5) return false;
        var data = GameData.Instance;
        var wearer = user.Characters.FirstOrDefault(c => (long)c.Csn == item.Csn);
        return wearer != null && data.CharacterTable.GetValueOrDefault(wearer.Tid) is { NameCode: AliceNameCode } alice &&
            item.Corp == (int)alice.Corporation &&
            data.ItemEquipTable.GetValueOrDefault(item.ItemType) is { ItemRare: EquipmentRarityType.T9 } equip &&
            equip.Class == alice.Class;
    }

    private static bool HasSavedOverload(User user, CharacterModel alice)
    {
        if (alice.Csn <= 0 || user.EquipmentAwakenings.Count == 0) return false;
        var data = GameData.Instance;
        var character = data.CharacterTable[alice.Tid];
        foreach (var item in user.Items)
        {
            if (item.Csn != alice.Csn || item.Count != 1 || item.Isn <= 0 ||
                !data.ItemEquipTable.TryGetValue(item.ItemType, out var gear) ||
                gear.ItemRare != EquipmentRarityType.T10 || gear.Class != character.Class ||
                item.Position != (int)gear.ItemSubType - (int)ItemSubType.ModuleA) continue;

            // Legacy saves have no T9 receipt. Require the applied option on this
            // exact item, not a candidate roll or a bare T10 in the inventory.
            var current = user.EquipmentAwakenings.FirstOrDefault(a => a.Isn == item.Isn && !a.IsNewData);
            if (current is not { AliceDiaryChecked: false, Option: { } option } ||
                user.Items.Any(other => other != item && other.Isn == item.Isn)) continue;
            if (data.EquipmentOptionTable.Values.Any(pool => pool.EquipmentOptionGroupId == 100000 &&
                pool.StateEffectList.Any(effect => effect.StateEffectId > 0 &&
                    (effect.StateEffectId == option.Option1Id || effect.StateEffectId == option.Option2Id ||
                     effect.StateEffectId == option.Option3Id))))
                return true;
        }
        return false;
    }

    internal static int CollectionLevel(User user)
    {
        var alice = user.Characters.Where(c => GameData.Instance.CharacterTable.GetValueOrDefault(c.Tid)?.NameCode == AliceNameCode)
            .Select(c => (long)c.Csn).ToHashSet();
        return user.FavoriteItems.Where(i => i.Csn > 0 && alice.Contains(i.Csn) &&
                GameData.Instance.FavoriteItemTable.GetValueOrDefault(i.Tid) is
                    { FavoriteType: FavoriteItemType.Collection, FavoriteRare: FavoriteItemRare.SR })
            .Select(i => i.Lv).Append(user.AliceBestSrCollectionLevel).Max();
    }

    internal static void Reconcile(User user)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            if (!ReferenceEquals(JsonDb.GetUser(user.ID), user)) return;
            var characters = user.Characters.Where(c =>
                GameData.Instance.CharacterTable.TryGetValue(c.Tid, out var record) &&
                record.NameCode == AliceNameCode).ToArray();
            var intercept = Intercept.InterceptionService.DiaryStages(user.Interception);
            int collection = CollectionLevel(user);

            // These diary missions stack over the account's entire history. A
            // current level is evidence for that level, not another full grant
            // on every login. Keep old rows and append only the missing amount.
            List<(Trigger Type, int Condition, int Level)> levels = new()
            {
                (Type: Trigger.AliceSkill1Level, Condition: 0, Level: characters.Select(c => c.Skill1Lvl).DefaultIfEmpty().Max()),
                (Type: Trigger.AliceSkillBurstLevel, Condition: 0, Level: characters.Select(c => c.UltimateLevel).DefaultIfEmpty().Max()),
                (Type: Trigger.CharacterAttractiveLevelMax, Condition: AliceNameCode,
                    Level: characters.Length == 0 ? 0 : user.BondInfo.FirstOrDefault(b => b.NameCode == AliceNameCode)?.Lv ?? 0),
                (Type: Trigger.InterceptNormalClearWithCondition, Condition: 0, Level: intercept.Normal),
                (Type: Trigger.InterceptSpecialClearWithCondition, Condition: 0, Level: intercept.Special),
                (Trigger.TacticAcademyFinish94, 0, user.CompletedTacticAcademyLessons.Contains(9004) ? 1 : 0),
                (Trigger.AliceEquipItemOverload, 0,
                    user.AliceOverloadedEquipment || characters.Any(c => HasSavedOverload(user, c)) ? 1 : 0),
                (Type: Trigger.AliceEquipCollectionItemSR, Condition: 0, Level: collection >= 0 ? 1 : 0),
                (Type: Trigger.AliceEquipCollectionItemLevel, Condition: 0, Level: Math.Max(0, collection))
            };
            if (user.BestRewardedSimulationChapter() is { } best)
            {
                // A higher difficulty covers all earlier chapters, including 4-C before 5-A.
                foreach (var mission in GameData.Instance.DailyEventTable.Values.Where(m =>
                    m.EventId == EventId && m.Trigger == Trigger.SimulationRoomClearCount1Only).DistinctBy(m => m.ConditionId))
                {
                    if (GameData.Instance.SimulationRoomChapterTable.GetValueOrDefault(mission.ConditionId) is { } target &&
                        (best.DifficultyId > target.DifficultyId ||
                         best.DifficultyId == target.DifficultyId && best.Chapter >= target.Chapter))
                        levels.Add((mission.Trigger, mission.ConditionId, 1));
                }
            }
            foreach (var mission in GameData.Instance.DailyEventTable.Values.Where(m =>
                m.EventId == EventId && m.Trigger == Trigger.AliceAccessAttractiveScenario).DistinctBy(m => m.ConditionId))
            {
                if (GameData.Instance.AttractiveLevelReward.GetValueOrDefault(mission.ConditionId) is
                    { NameCode: AliceNameCode, AttractiveScenarioGroupId: { Length: > 0 } scene } &&
                    user.CompletedScenarios.Contains(scene))
                    levels.Add((mission.Trigger, mission.ConditionId, 1));
            }
            using var db = GameContext.CreateNew();
            using var transaction = db.Database.BeginTransaction();
            var types = levels.Select(x => x.Type).ToArray();
            var history = db.Triggers.Where(t => t.UserId == user.ID && types.Contains(t.Type)).ToArray();
            long createdAt = DateTime.UtcNow.AddHours(9).Ticks;
            foreach (var level in levels)
            {
                long recorded = history.Where(t => t.Type == level.Type && t.ConditionId == level.Condition)
                    .Sum(t => (long)t.Value);
                if (level.Level <= recorded) continue;
                // Persist only protocol history: reconciliation never changes
                // characters, reward claims, currencies or messenger state.
                db.Triggers.Add(new TriggerModelNew
                {
                    UserId = user.ID, Type = level.Type, ConditionId = level.Condition,
                    Value = checked((int)(level.Level - recorded)), CreatedAt = createdAt
                });
            }
            db.SaveChanges();
            transaction.Commit();
        }
    }
}
