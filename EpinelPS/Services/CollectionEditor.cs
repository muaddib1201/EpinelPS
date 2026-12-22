using System.Security.Cryptography;
using System.Text;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.Models;
using Newtonsoft.Json;

namespace EpinelPS.Services;

public sealed record CollectionPatch(string Revision);
public sealed record CollectionPiece(int Tid, string Name, string Rarity, int Level, int MaxLevel);
// Source tells where the SR comes from: the worn piece, an idle one in the bag, or a new instance.
public sealed record CollectionView(int Csn, string Revision, CollectionPiece? Worn, CollectionPiece? Target,
    string Source, bool Done, string? Blocked);

public static class CollectionEditor
{
    private sealed record Plan(CharacterModel Character, NetUserFavoriteItemData? Worn, FavoriteItemRecord? Target,
        NetUserFavoriteItemData? Source, string? Blocked);

    private static Plan Resolve(User user, int csn)
    {
        var data = GameData.Instance;
        var character = OverloadEditor.Owned(user, csn);
        var worn = user.FavoriteItems.Where(f => f.Csn == csn).ToArray();
        if (worn.Length > 1) return new(character, worn[0], null, null, "该角色装备了多件收藏品，请先在游戏内整理。");
        var current = worn.SingleOrDefault();
        if (current != null && data.FavoriteItemTable.GetValueOrDefault(current.Tid) is not
                { FavoriteType: FavoriteItemType.Collection, FavoriteRare: FavoriteItemRare.R or FavoriteItemRare.SR })
            return new(character, current, null, null, "该角色已装备 SSR 珍藏品，不会替换。");

        // A collection fits a weapon type, the same rule the combat calculation uses.
        var weapon = data.CharacterShots.GetValueOrDefault(data.CharacterTable[character.Tid].ShotId)?.WeaponType;
        var fits = data.FavoriteItemTable.Values.Where(f => f.FavoriteType == FavoriteItemType.Collection &&
            f.FavoriteRare == FavoriteItemRare.SR && f.WeaponType == weapon).ToArray();
        if (weapon is null or WeaponType.None || fits.Length != 1 || !data.FavoriteItemLevelTable.Values.Any(l =>
                l.LevelEnhanceId == fits[0].LevelEnhanceId && l.Level == fits[0].MaxLevel))
            return new(character, current, null, null, "当前数据表没有适合该角色武器的 SR 收藏品。");
        var target = fits[0];
        var source = current?.Tid == target.Id ? current : user.FavoriteItems
            .Where(f => f.Csn == 0 && f.Tid == target.Id).OrderByDescending(f => f.Lv).ThenByDescending(f => f.Exp).FirstOrDefault();
        return new(character, current, target, source, null);
    }

    private static bool Finished(Plan plan) => plan.Target != null && plan.Worn != null &&
        ReferenceEquals(plan.Source, plan.Worn) && plan.Worn.Lv >= plan.Target.MaxLevel;

    // The server's name table may not include items, so fall back to a plain description instead of a raw key.
    private static string Describe(FavoriteItemRecord row) => row.FavoriteType == FavoriteItemType.Favorite ? "角色专属珍藏品" :
        row.WeaponType switch
        {
            WeaponType.AR => "突击步枪", WeaponType.SMG => "冲锋枪", WeaponType.SG => "霰弹枪",
            WeaponType.SR => "狙击步枪", WeaponType.RL => "火箭筒", WeaponType.MG => "机枪", _ => row.WeaponType.ToString()
        } + "用收藏品";

    private static CollectionPiece Piece(int tid, int level, string? lang)
    {
        var row = GameData.Instance.FavoriteItemTable.GetValueOrDefault(tid);
        if (row == null) return new(tid, tid.ToString(), "", level, level);
        var key = row.NameLocalkey ?? "";
        var name = LocaleNameResolver.Resolve(key, lang);
        return new(tid, name == key ? Describe(row) : name,
            row.FavoriteRare.ToString(), level, row.MaxLevel);
    }

    private static CollectionView View(User user, Plan plan, string? lang)
    {
        var json = JsonConvert.SerializeObject(new { user.ID, plan.Character.Csn, plan.Character.Tid,
            Worn = user.FavoriteItems.Where(f => f.Csn == plan.Character.Csn), plan.Source, Target = plan.Target?.Id });
        return new(plan.Character.Csn, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))),
            plan.Worn == null ? null : Piece(plan.Worn.Tid, plan.Worn.Lv, lang),
            plan.Target == null ? null : Piece(plan.Target.Id, plan.Target.MaxLevel, lang),
            plan.Source == null ? "new" : ReferenceEquals(plan.Source, plan.Worn) ? "worn" : "bag",
            Finished(plan), plan.Blocked);
    }

    public static CollectionView Read(User user, int csn, string? lang)
    {
        lock (user)
        lock (JsonDb.SaveLock)
            return View(user, Resolve(user, csn), lang);
    }

    public static CollectionView Maximize(User user, int csn, CollectionPatch patch, string? lang)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var plan = Resolve(user, csn);
            if (patch.Revision != View(user, plan, lang).Revision)
                throw new BadHttpRequestException("收藏品已变更，请重新载入。", 409);
            if (plan.Blocked != null) throw new BadHttpRequestException(plan.Blocked, 409);
            if (Finished(plan)) return View(user, plan, lang);

            // Swap in replacement objects so a failed save can restore the exact original list.
            var oldItems = user.FavoriteItems;
            var oldBest = user.AliceBestSrCollectionLevel;
            var items = oldItems.ToList();
            var equipped = plan.Source?.Clone() ?? new NetUserFavoriteItemData { Tid = plan.Target!.Id };
            if (plan.Source != null) items[items.IndexOf(plan.Source)] = equipped;
            else
            {
                do { equipped.FavoriteItemId = user.GenerateUniqueItemId(); }
                while (equipped.FavoriteItemId <= 0 || items.Any(f => f.FavoriteItemId == equipped.FavoriteItemId));
                items.Add(equipped);
            }
            if (plan.Worn != null && !ReferenceEquals(plan.Worn, plan.Source))
            {
                var returned = plan.Worn.Clone();
                returned.Csn = 0;
                items[items.IndexOf(plan.Worn)] = returned;
            }
            (equipped.Csn, equipped.Lv, equipped.Exp) = (csn, plan.Target!.MaxLevel, 0);
            try
            {
                user.AliceBestSrCollectionLevel = AliceDiaryProgress.CollectionLevel(user);
                user.FavoriteItems = items;
                user.AliceBestSrCollectionLevel = AliceDiaryProgress.CollectionLevel(user);
                JsonDb.Save();
            }
            catch
            {
                user.FavoriteItems = oldItems;
                user.AliceBestSrCollectionLevel = oldBest;
                throw;
            }
            GearCombat.Invalidate(user, csn);
            return View(user, Resolve(user, csn), lang);
        }
    }
}
