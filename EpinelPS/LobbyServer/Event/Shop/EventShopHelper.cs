using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.Utils;
using log4net;
using Newtonsoft.Json;

namespace EpinelPS.LobbyServer.Event.Shop;

public static class EventShopHelper
{
    private static readonly ILog log = LogManager.GetLogger(typeof(EventShopHelper));


    public static void BuyShopProduct(User user, ref ResEventShopBuyProduct response, ReqEventShopBuyProduct req)
    {
        var purchase = ExecuteBuyProduct(user, req.EventId,
            [new() { ShopProductTid = req.ShopProductTid, Quantity = req.Quantity, Order = req.Order }]);
        response.Result = purchase.Result;
        if (purchase.Product == null) return;

        // Update currency data
        if (purchase.Currencies.Count > 0)
            response.Currencies.AddRange(purchase.Currencies);

        // Update item data
        if (purchase.Items.Count > 0)
            response.Item = purchase.Items[0];

        // Update product data
        response.Product = new();
        if (purchase.Product.UserItems.Count > 0) response.Product.UserItems.AddRange(purchase.Product.UserItems);

        if (purchase.Product.Item.Count > 0) response.Product.Item.AddRange(purchase.Product.Item);

        if (purchase.Product.Currency.Count > 0) response.Product.Currency.AddRange(purchase.Product.Currency);

        if (purchase.Product.BuyCounts.Count > 0) response.Product.BuyCount = purchase.Product.BuyCounts[0].BuyCount;

        if (purchase.Product.Character.Count > 0) response.Product.Character.AddRange(purchase.Product.Character);

        if (purchase.Product.UserCharacters.Count > 0) response.Product.UserCharacters.AddRange(purchase.Product.UserCharacters);

        if (purchase.Product.AutoCharge.Count > 0) response.Product.AutoCharge.AddRange(purchase.Product.AutoCharge);

        if (purchase.Product.UserTitleList.Count > 0) response.Product.UserTitleList.AddRange(purchase.Product.UserTitleList);

        if (purchase.Product.SdLobbyIdList.Count > 0) response.Product.SdLobbyIdList.AddRange(purchase.Product.SdLobbyIdList);

        if (purchase.Product.LiveWallPapers.Count > 0) response.Product.LiveWallPapers.AddRange(purchase.Product.LiveWallPapers);
    }

    public static void BuyShopMultipleProduct(User user, ref ResEventShopMultipleBuyProduct response, ReqEventShopMultipleBuyProduct req)
    {
        response = ExecuteBuyProduct(user, req.EventId, req.Products);
    }

    private static void AddEventShopBuyCount(User user, ref ResEventShopMultipleBuyProduct response, int eventId, int productTid, int quantity, int order)
    {
        if (!user.EventShopBuyCountInfo.TryGetValue(eventId, out var buyCountInfo))
        {
            buyCountInfo = new() { EventId = eventId, datas = [] };
            user.EventShopBuyCountInfo.TryAdd(eventId, buyCountInfo);
        }

        var index = buyCountInfo.datas.FindIndex(x => x.ProductTid == productTid);
        if (index >= 0)
        {
            buyCountInfo.datas[index].BuyCount = checked(buyCountInfo.datas[index].BuyCount + quantity);
            response.Product.BuyCounts.Add(new NetBuyCountData { Order = order, BuyCount = buyCountInfo.datas[index].BuyCount });
        }
        else
        {
            buyCountInfo.datas.Add(new() { ProductTid = productTid, BuyCount = quantity });
            response.Product.BuyCounts.Add(new NetBuyCountData { Order = order, BuyCount = quantity });
        }
        user.EventShopBuyCountInfo[eventId] = buyCountInfo;
    }

    private static ResEventShopMultipleBuyProduct ExecuteBuyProduct(User user, int eventId, IList<NetBuyProductRequestData> requests)
    {
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var data = GameData.Instance;
            var unavailable = new ResEventShopMultipleBuyProduct { Result = EventShopBuyProductResult.Expired };
            if (requests.Count == 0 || !data.ContentsShopTable.TryGetValue(GetEventShopId(eventId), out var shop))
                return unavailable;

            List<(ContentsShopProductRecord Product, NetBuyProductRequestData Request)> order = [];
            HashSet<int> productIds = [];
            HashSet<int> costumeIds = [];
            user.EventShopBuyCountInfo.TryGetValue(eventId, out var history);
            foreach (var request in requests)
            {
                if (!data.ContentsShopProductTable.TryGetValue(request.ShopProductTid, out var product)
                    || product.BundleId != shop.BundleId || request.Quantity <= 0 || !productIds.Add(product.Id)
                    || product.PriceValue < 0 || product.PriceType is not (PriceType.Currency or PriceType.Item))
                    return unavailable;
                int purchased = history?.datas.FirstOrDefault(x => x.ProductTid == product.Id)?.BuyCount ?? 0;
                if (product.IsLimit && (long)purchased + request.Quantity > product.BuyLimitCount)
                    return unavailable;
                if (product.GoodsType == RewardType.CharacterCostume &&
                    (request.Quantity != 1 || product.GoodsValue != 1 || !data.CharacterCostumeTable.ContainsKey(product.GoodsId)
                    || user.OwnsCostume(product.GoodsId) || !costumeIds.Add(product.GoodsId)))
                    return unavailable;
                order.Add((product, request));
            }

            if (!CheckUserCurrencyAndItemBalance(user, order, out var currencyPrices, out var itemPrices))
                return unavailable;

            return MissionProgressDelivery.Apply(user, () =>
            {
                var result = new ResEventShopMultipleBuyProduct { Product = new(), Result = EventShopBuyProductResult.Success };
                DeductUserCurrencyAndItems(user, currencyPrices, itemPrices, ref result);
                foreach (var (product, request) in order)
                {
                    GrantProduct(user, ref result, product, request.Quantity, request.Order);
                    AddEventShopBuyCount(user, ref result, eventId, product.Id, request.Quantity, request.Order);
                }
                return result;
            });
        }
    }

    private static void GrantProduct(User user, ref ResEventShopMultipleBuyProduct response, ContentsShopProductRecord shopProduct, int quantity, int order)
    {
        if (shopProduct.GoodsType == RewardType.Item || shopProduct.GoodsType.ToString().StartsWith("Equipment"))
        {
            AddItemById(user, ref response, itemId: shopProduct.GoodsId, RewardType.Item, shopProduct.GoodsValue, quantity, order);
        }
        else if (shopProduct.GoodsType == RewardType.Currency)
        {
            long val = (long)shopProduct.GoodsValue * quantity;
            user.AddCurrency((CurrencyType)shopProduct.GoodsId, val);
            // buyCounts.Add(new() { Order = order, BuyCount = quantity });
            response.Product.Currency.Add(new NetCurrencyData() { Type = shopProduct.GoodsId, Value = val, FinalValue = user.GetCurrencyVal((CurrencyType)shopProduct.GoodsId) });
        }
        else if (shopProduct.GoodsType == RewardType.Character)
        {
            AddCharacterByCharacterTid(user, ref response, shopProduct.GoodsId, shopProduct.GoodsValue, quantity, order);
        }
        else if (shopProduct.GoodsType == RewardType.CharacterCostume)
        {
            // Shop receipts have no costume field. The wardrobe reads this entitlement.
            user.GrantCostume(shopProduct.GoodsId);
        }
        else if (shopProduct.GoodsType == RewardType.UserTitle)
        {
            if (!user.TitleList.Contains(shopProduct.GoodsId))
                user.TitleList.Add(shopProduct.GoodsId);
            response.Product.UserTitleList.Add(shopProduct.GoodsId);
        }
        else if (shopProduct.GoodsType == RewardType.SDLobby)
        {
            if (!user.SdLobbyList.Contains(shopProduct.GoodsId))
                user.SdLobbyList.Add(shopProduct.GoodsId);
            response.Product.SdLobbyIdList.Add(shopProduct.GoodsId);
        }
        else if (shopProduct.GoodsType == RewardType.LiveWallpaper)
        {
            response.Product.LiveWallPapers.Add(shopProduct.GoodsId);
        }
        else
        {
            throw new InvalidOperationException($"Unsupported event shop goods type: {shopProduct.GoodsType}");
        }
    }

    private static void DeductUserCurrencyAndItems(User user, Dictionary<int, int> totalCurrencyPrice, Dictionary<int, int> totalItemPrice,
        ref ResEventShopMultipleBuyProduct response)
    {
        foreach (int key in totalCurrencyPrice.Keys)
        {
            CurrencyType currencyType = (CurrencyType)key;
            if (!user.SubtractCurrency(currencyType, totalCurrencyPrice[key]))
                throw new InvalidOperationException("Event shop currency deduction failed");
            response.Currencies.Add(new NetUserCurrencyData() { Type = key, Value = user.GetCurrencyVal(currencyType) });
        }
        foreach (int tid in totalItemPrice.Keys)
        {
            var item = user.Items.FirstOrDefault(i => i.ItemType == tid);
            user.RemoveItemBySerialNumber(item.Isn, totalItemPrice[tid]);
            response.Items.Add(new NetUserItemData() { Tid = tid, Count = item.Count, Isn = item.Isn });
        }
    }

    private static bool CheckUserCurrencyAndItemBalance(User user,
        List<(ContentsShopProductRecord Product, NetBuyProductRequestData Request)> order,
        out Dictionary<int, int> totalCurrencyPrices, out Dictionary<int, int> totalItemPrices)
    {
        totalCurrencyPrices = Totals(PriceType.Currency);
        totalItemPrices = Totals(PriceType.Item);

        Dictionary<int, int> Totals(PriceType type) => order
            .Where(row => row.Product.PriceType == type && row.Product.PriceValue > 0)
            .GroupBy(row => row.Product.PriceId)
            .ToDictionary(g => g.Key, g => g.Sum(row => checked(row.Product.PriceValue * row.Request.Quantity)));

        Logging.WriteLine($"totalCurrencyPrice: {JsonConvert.SerializeObject(totalCurrencyPrices)}", LogType.Debug);
        foreach (int currencyType in totalCurrencyPrices.Keys)
        {
            var userCurrency = user.Currency.FirstOrDefault(x => x.Key == (CurrencyType)currencyType).Value;
            if (userCurrency < totalCurrencyPrices[currencyType])
            {
                Logging.WriteLine($"Insufficient funds: Have {userCurrency}, need {totalCurrencyPrices[currencyType]}");
                return false;
            }
        }

        Logging.WriteLine($"totalItemPrice: {JsonConvert.SerializeObject(totalItemPrices)}", LogType.Debug);
        foreach (int tid in totalItemPrices.Keys)
        {
            var item = user.Items.FirstOrDefault(i => i.ItemType == tid);
            if (item == null || item.Count < totalItemPrices[tid])
            {
                Logging.WriteLine($"Insufficient item funds: Have {item?.Count ?? 0}, need {totalItemPrices[tid]}");
                return false;
            }
        }
        return true;
    }


    public static int GetEventShopId(int eventId)
    {
        if (eventId <= 0) return 0;

        var data = GameData.Instance;
        if (data.eventManagers.TryGetValue(eventId, out var eventRecord))
        {
            if (eventRecord.EventSystemType == EventSystemType.StoryEvent)
            {
                // A story's shortcut opens its event screen. Its shop is linked by EventId.
                var story = data.EventStoryTable.Values.FirstOrDefault(row => row.EventId == eventId);
                if (story is { ContentsShopId: > 0 }) return story.ContentsShopId;
            }
            else if (int.TryParse(eventRecord.EventShortcutId, out int shopId) && shopId > 0)
            {
                return shopId;
            }
        }

        log.Warn($"No valid shop mapping for event {eventId}");
        return 0;
    }

    /// <summary>Lists the products of the shop referenced by the event.</summary>
    public static NetEventShopProductData InitShopData(User user, int eventId)
    {
        NetEventShopProductData shop = new();

        var shopId = GetEventShopId(eventId);
        if (shopId <= 0) return shop;

        try
        {
            if (!GameData.Instance.ContentsShopTable.TryGetValue(shopId, out var tableShop) || tableShop?.Id != shopId)
            {
                Logging.WriteLine($"Shop {shopId} mapped by event {eventId} was not found", LogType.Warning);
                return shop;
            }

            var userBuyCounts = new List<EventShopProductData>();
            if (user.EventShopBuyCountInfo.TryGetValue(eventId, out var userBuyCountInfo)) userBuyCounts = userBuyCountInfo.datas;

            shop.ShopTid = tableShop.Id;
            shop.ShopCategory = (int)tableShop.ShopCategory;
            GameData.Instance.ContentsShopProductTable.Values
                .Where(csp => csp.BundleId == tableShop.BundleId).ToList().ForEach(csp =>
                {
                    var buyCount = userBuyCounts.FirstOrDefault(x => x.ProductTid == csp.Id)?.BuyCount ?? 0;
                    shop.List.Add(new NetShopProductInfoData
                    {
                        Order = csp.ProductOrder,
                        ProductId = csp.Id,
                        BuyLimitCount = csp.BuyLimitCount,
                        BuyCount = buyCount,
                        // Discount = csp.DiscountProbId,
                    });
                });

            return shop;
        }
        catch (Exception ex)
        {
            Logging.WriteLine($"Error in InitShopData: {ex}");
            return shop;
        }
    }

    public static List<string> GetShopIds()
    {
        List<string> shopIds = [];
        var ContentsShopTable = GameData.Instance.ContentsShopTable;
        var eventShops = ContentsShopTable.Values.Where(s => s.ShopCategory == ShopCategoryType.ShopStoryEvent || s.ShopType == ShopType.EventShop).ToList();
        foreach (var shop in eventShops)
        {
            shopIds.Add(shop.Id.ToString());
        }
        log.Debug($"Final list of shop IDs: {JsonConvert.SerializeObject(shopIds)}");
        return shopIds;
    }

    public static bool UpdateCurrency(User user, int priceId, int priceValue, int quantity, ref ResEventShopBuyProduct response)
    {
        long totalPrice = priceValue * quantity;
        if (!user.Currency.TryGetValue((CurrencyType)priceId, out var currentAmount))
        {
            Logging.WriteLine($"Insufficient funds: Have {currentAmount}, need {totalPrice}");
            return false;
        }

        if (currentAmount < totalPrice)
        {
            Logging.WriteLine($"Insufficient funds: Have {currentAmount}, need {totalPrice}");
            return false;
        }
        CurrencyType currencyType = (CurrencyType)priceId; // Assuming PriceId maps directly to CurrencyType
        long newAmount = currentAmount - totalPrice; // calculate new amount
        user.Currency[currencyType] = newAmount; // update user currency
        response.Currencies.Add(new NetUserCurrencyData // Update response currency
        {
            Type = (int)currencyType,
            Value = newAmount
        });
        return true;
    }

    public static bool UpdateItem(User user, int priceId, int priceValue, int quantity, ref ResEventShopBuyProduct response)
    {
        var item = user.Items.FirstOrDefault(i => i.ItemType == priceId);
        if (item == null || item.Count < quantity)
        {
            Logging.WriteLine($"Insufficient item funds: Have {item?.Count ?? 0}, need {priceValue * quantity}");
            return false; // Not enough items
        }
        else
        {
            item.Count -= priceValue * quantity; // Deduct the item cost
            if (item.Count <= 0)
            {
                user.Items.Remove(item); // Remove item if count is zero or less
            }
            // Update response items
            response.Item = new()
            {
                Tid = item.ItemType,
                Count = item.Count,
                Isn = item.Isn
            };
        }
        return true;
    }

    public static void AddCharacterByCharacterTid(User user, ref ResEventShopMultipleBuyProduct response, int characterTid, int goodsValue, int quantity, int order)
    {
        if (!GameData.Instance.CharacterTable.TryGetValue(characterTid, out var character))
            throw new InvalidOperationException($"Unknown character reward {characterTid}");
        ApplyCharacterReward(user, ref response,
            CharacterRewardHelper.GrantCharacter(user, character, checked(goodsValue * quantity)));
    }

    private static void ApplyCharacterReward(User user, ref ResEventShopMultipleBuyProduct response, NetRewardData reward)
    {
        response.Product.Character.AddRange(reward.Character);
        response.Product.UserCharacters.AddRange(reward.UserCharacters);
        response.Product.Item.AddRange(reward.Item);
        response.Product.UserItems.AddRange(reward.UserItems);
        response.Product.Currency.AddRange(reward.Currency);
        foreach (var currency in reward.Currency)
            response.Currencies.Add(new NetUserCurrencyData { Type = currency.Type, Value = currency.FinalValue });
    }

    public static void AddItemById(User user, ref ResEventShopMultipleBuyProduct response,
        int itemId, RewardType itemType, int goodsValue, int quantity, int order)
    {
        if (CharacterRewardHelper.TryGrantSpareBody(user, itemId, checked(goodsValue * quantity), out var spareReward))
        {
            ApplyCharacterReward(user, ref response, spareReward);
            return;
        }
        var userItemIndex = user.Items.FindIndex(i => i.ItemType == itemId);
        var isEquip = GameData.Instance.ItemEquipTable.TryGetValue(itemId, out var equip);
        if (userItemIndex >= 0)
        {
            if (isEquip)
            {
                // the item is not stackable, we need to create new entries for each quantity
                for (int i = 0; i < goodsValue * quantity; i++)
                {
                    var (tid, pos, isn) = (itemId, GetItemPos(equip.ItemSubType), user.GenerateUniqueItemId());
                    DbItemData newItem = new() { ItemType = tid, Count = 1, Position = pos, Isn = isn, Corp = GetEquipCorp(itemType) };
                    user.Items.Add(newItem);
                    response.Product.Item.Add(NetUtils.ItemDataToNet(newItem));
                    response.Product.UserItems.Add(NetUtils.UserItemDataToNet(newItem));
                }
            }
            else
            {
                user.Items[userItemIndex].Count += goodsValue * quantity;
                response.Product.UserItems.Add(NetUtils.UserItemDataToNet(user.Items[userItemIndex]));
                var (tid, count, isn) = (itemId, goodsValue * quantity, user.Items[userItemIndex].Isn);
                bool isAddAutoCharge = AddAutoChargeByTid(ref response, itemId: itemId, value: count, finalValue: user.Items[userItemIndex].Count);
                if (!isAddAutoCharge)
                {
                    response.Product.Item.Add(new NetItemData() { Tid = tid, Count = count, Isn = isn });
                }
            }
        }
        else
        {
            var (tid, count, isn) = (itemId, goodsValue * quantity, user.GenerateUniqueItemId());
            DbItemData itemData = new() { ItemType = tid, Count = count, Isn = isn };
            user.Items.Add(itemData);
            response.Product.UserItems.Add(NetUtils.UserItemDataToNet(itemData));
            bool isAddAutoCharge = AddAutoChargeByTid(ref response, itemId: itemId, value: count, finalValue: count);
            if (!isAddAutoCharge)
            {
                response.Product.Item.Add(NetUtils.ItemDataToNet(itemData));
            }
        }
    }

    public static bool AddAutoChargeByTid(ref ResEventShopMultipleBuyProduct response, int itemId, int value, int finalValue)
    {
        var autoCharge = GameData.Instance.AutoChargeTable.Values.FirstOrDefault(x => x.ItemId == itemId);
        if (autoCharge is null) return false;
        response.Product.AutoCharge.Add(new NetAutoChargeData() { AutoChargeId = autoCharge.Id, Value = value, FinalValue = finalValue });
        return true;
    }

    public static int GetItemPos(ItemSubType subType)
    {
        return subType switch
        {
            ItemSubType.ModuleA => 0,
            ItemSubType.ModuleB => 1,
            ItemSubType.ModuleC => 2,
            ItemSubType.ModuleD => 3,
            _ => 0,
        };
    }

    public static int GetEquipCorp(RewardType subType)
    {
        return subType switch
        {
            RewardType.EquipmentELYSION => 1,
            RewardType.EquipmentMISSILIS => 2,
            RewardType.EquipmentTETRA => 3,
            RewardType.EquipmentPILGRIM => 4,
            RewardType.EquipmentABNORMAL => 7,
            _ => 0,
        };
    }

    public static NetUserCharacterDefaultData ToNetUserCharacter(CharacterModel character)
    {
        return new()
        {
            CostumeId = character.CostumeId,
            Csn = character.Csn,
            Grade = character.Grade,
            Lv = character.Level,
            UltiSkillLv = character.UltimateLevel,
            Skill1Lv = character.Skill1Lvl,
            Skill2Lv = character.Skill2Lvl,
            Tid = character.Tid,
        };
    }
}
