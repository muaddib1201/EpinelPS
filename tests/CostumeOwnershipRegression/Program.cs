using System.Reflection;
using System.Text.Json;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

var cache = Path.Combine(AppContext.BaseDirectory, "../../../../../../../../Server and Server selector/cache");
var pack = new Uri(GameConfig.Root.StaticDataMpk.Url).AbsolutePath.TrimStart('/');
var game = new GameData(Path.Combine(cache, pack));
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, game);
var progress = new Progress<double>();
foreach (var row in await game.LoadZip<CharacterRecord>("CharacterTable.json", progress))
    game.CharacterTable.Add(row.Id, row);
foreach (var row in await game.LoadZip<CharacterCostumeRecord>("CharacterCostumeTable.json", progress))
    game.CharacterCostumeTable.Add(row.Id, row);

var baseline = game.CharacterCostumeTable.Keys.Order().ToArray();
Check(baseline.Length > 0 && baseline.All(id => id > 0), "static catalog contains grantable IDs");
var character = game.CharacterTable.Values.First(c => game.CharacterCostumeTable.Values.Any(s => s.ResourceId == c.ResourceId));
var outfit = game.CharacterCostumeTable.Values.First(s => s.ResourceId == character.ResourceId);
var wrongOutfit = game.CharacterCostumeTable.Values.First(s => s.ResourceId != character.ResourceId);
var first = new User { ID = 901, Characters = [new() { Csn = 1, Tid = character.Id, CostumeId = outfit.Id }] };
var second = new User { ID = 902, Characters = [new() { Csn = 1, Tid = character.Id, CostumeId = outfit.Id }] };
var database = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!;
var instance = database.GetProperty("Instance")!;
instance.SetValue(null, new CoreInfo { Users = [first, second], BondRewardLevelsMigrated = true });
using var services = new ServiceCollection().AddSingleton(new GameContext(new DbContextOptionsBuilder<GameContext>().Options)).BuildServiceProvider();
foreach (int id in baseline) first.GrantCostume(id);
first.GrantCostume(outfit.Id);
database.GetMethod("Save")!.Invoke(null, null);
Reload();
Check(first.Characters.Single().CostumeId == outfit.Id && second.Characters.Single().CostumeId == 0,
    "legacy equipped outfits survive for their owner and reset for an unentitled account");
Check((await List(first)).CostumeIds.Order().SequenceEqual(baseline) && (await List(second)).CostumeIds.Count == 0,
    "one-time baseline is durable and belongs only to its recipient");

var later = new CharacterCostumeRecord { Id = checked(baseline.Max() + 1), ResourceId = character.ResourceId };
game.CharacterCostumeTable.Add(later.Id, later);
Check(!(await List(first)).CostumeIds.Contains(later.Id) && (await List(second)).CostumeIds.Count == 0,
    "adding a catalog row grants it to neither account");
await Set(first, outfit.Id);
await Reject(() => Set(first, later.Id), 403);
await Reject(() => Set(second, outfit.Id), 403);
await Reject(() => Set(first, wrongOutfit.Id), 400);
await Reject(() => Set(first, 0, 9999), 404);
Check(first.Characters.Single().CostumeId == outfit.Id && second.Characters.Single().CostumeId == 0,
    "unowned costumes, mismatched characters and missing characters cannot change the equipped outfit");
await Set(first, 0);
Reload();
Check(first.Characters.Single().CostumeId == 0 && (await List(first)).CostumeIds.Contains(outfit.Id),
    "switching to the original outfit persists without losing the owned costume");
await Set(first, outfit.Id);
await Set(first, outfit.Id);
await Set(second, 0);
Reload();
Check(first.Characters.Single().CostumeId == outfit.Id && second.Characters.Single().CostumeId == 0,
    "an owned outfit and the original outfit can be equipped and restored");

game.EventBoxGachaTable.Add(1, new() { Id = 1, EventId = 1, GachaRewardGroup = 1 });
game.EventBoxGachaRewardTable.Add(1, new() { Id = 1, Group = 1, Order = 1, ItemId = later.Id, ItemType = RewardType.CharacterCostume, ItemCount = 1 });
var drawn = await Draw(first);
Check(drawn.Reward?.CharacterCostume.Single() == later.Id && first.CostumeList.Count(id => id == later.Id) == 1,
    "a future event costume can be won and is recorded once");
await Set(first, later.Id);
Reload();
Check(first.Characters.Single().CostumeId == later.Id && (await List(first)).CostumeIds.Contains(later.Id),
    "the newly won costume is visible and wearable after reload");
var reward = new NetRewardData();
RewardUtils.AddSingleObject(second, ref reward, later.Id, RewardType.CharacterCostume, 1);
RewardUtils.AddSingleObject(second, ref reward, later.Id, RewardType.CharacterCostume, 1);
var alreadyOwned = await Draw(second);
Check(alreadyOwned.Reward == null && alreadyOwned.Ticket == null && alreadyOwned.RewardOrders.SequenceEqual(new[] { 1 })
    && (await List(second)).CostumeIds.SequenceEqual(new[] { later.Id }), "owned box prizes are skipped and repeated grants stay unique");

// Exercise both event token shop routes with a fresh catalog entry and one buyer.
const int shopId = 9001, eventId = 9002, tokenId = 9003, costumeProduct = 9004, otherProduct = 9005;
game.eventManagers[eventId] = new() { Id = eventId, EventShortcutId = shopId.ToString() };
game.ContentsShopTable[shopId] = new() { Id = shopId, BundleId = shopId };
var offer = new ContentsShopProductRecord { Id = costumeProduct, BundleId = shopId, GoodsType = RewardType.CharacterCostume,
    GoodsId = outfit.Id, GoodsValue = 1, PriceType = PriceType.Item, PriceId = tokenId, PriceValue = 5 };
game.ContentsShopProductTable[offer.Id] = offer;
var extra = new ContentsShopProductRecord { Id = otherProduct, BundleId = shopId, GoodsType = RewardType.Currency,
    GoodsId = (int)CurrencyType.Gold, GoodsValue = 7, PriceType = PriceType.Item, PriceId = tokenId, PriceValue = 1 };
game.ContentsShopProductTable[extra.Id] = extra;
second.Items.Add(new() { ItemType = tokenId, Isn = 9006, Count = 4 });
Check((await Buy()).Result != EventShopBuyProductResult.Success && Tokens() == 4 && !second.OwnsCostume(outfit.Id),
    "insufficient tokens preserve balance and ownership");
second.Items.Single(i => i.ItemType == tokenId).Count = 5;
var single = await Buy();
Check(single.Result == EventShopBuyProductResult.Success && single.Item.Count == 0 && single.Product.BuyCount == 1,
    "single costume exchange reports the exact charge and one purchase");
Reload();
Check(Tokens() == 0 && (await List(second)).CostumeIds.Contains(outfit.Id) && Bought() == 1,
    "wardrobe, token balance and shop count agree after reload");
second.Items.Single(i => i.ItemType == tokenId).Count = 20;
Check((await Buy()).Result != EventShopBuyProductResult.Success && Tokens() == 20 && Bought() == 1,
    "an owned costume cannot charge the buyer again");
var gold = second.GetCurrencyVal(CurrencyType.Gold);
var badId = checked(later.Id + 1);
offer.GoodsId = badId;
Check((await BuyBatch()).Result != EventShopBuyProductResult.Success && Tokens() == 20 &&
    !second.OwnsCostume(badId) && second.GetCurrencyVal(CurrencyType.Gold) == gold && Bought() == 1,
    "a missing costume rejects the entire basket before charging");
offer.GoodsId = wrongOutfit.Id;
extra.GoodsType = RewardType.Character;
extra.GoodsId = -1;
var failed = await BuyBatch();
Check(failed.Result != EventShopBuyProductResult.Success && failed.Product == null && Tokens() == 20 &&
    !second.OwnsCostume(wrongOutfit.Id) && Bought() == 1,
    "a later unavailable reward rolls back the costume, tokens and purchase count");
extra.GoodsType = RewardType.Currency;
extra.GoodsId = (int)CurrencyType.Gold;
var results = await Task.WhenAll(Task.Run(BuyBatch), Task.Run(BuyBatch));
Check(results.Count(r => r.Result == EventShopBuyProductResult.Success) == 1,
    "simultaneous requests for the same costume settle once");
Reload();
Check(Tokens() == 14 && second.GetCurrencyVal(CurrencyType.Gold) == gold + 7 && Bought() == 2 &&
    (await List(second)).CostumeIds.Count(id => id == wrongOutfit.Id) == 1,
    "batch costume and ordinary reward persist together with the correct total price");

int Bought() => second.EventShopBuyCountInfo[eventId].datas.Single(x => x.ProductTid == costumeProduct).BuyCount;
int Tokens() => second.Items.Single(i => i.ItemType == tokenId).Count;
Task<ResEventShopBuyProduct> Buy() => Send<ResEventShopBuyProduct>(second, "event/shopbuyproduct",
    new ReqEventShopBuyProduct { EventId = eventId, ShopProductTid = costumeProduct, Quantity = 1, Order = 1 });
Task<ResEventShopMultipleBuyProduct> BuyBatch() => Send<ResEventShopMultipleBuyProduct>(second, "event/shopmultiplebuyproduct",
    new ReqEventShopMultipleBuyProduct { EventId = eventId, Products = {
        new NetBuyProductRequestData { ShopProductTid = costumeProduct, Quantity = 1, Order = 1 },
        new NetBuyProductRequestData { ShopProductTid = otherProduct, Quantity = 1, Order = 2 } } });

// Save the exact pre-update list used by the baseline regression for the one-time deployment.
File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "costume-catalog.json"),
    JsonSerializer.Serialize(new { PackSha256 = Convert.ToHexString(game.MpkHash), CostumeIds = baseline }));

void Reload()
{
    database.GetMethod("Reload")!.Invoke(null, null);
    var users = ((CoreInfo)instance.GetValue(null)!).Users;
    first = users.Single(u => u.ID == 901);
    second = users.Single(u => u.ID == 902);
}
Task<ResGetCharacterCostumeData> List(User user) => Send<ResGetCharacterCostumeData>(user, "character/costume/get", new ReqGetCharacterCostumeData());
Task<ResSetCharacterCostume> Set(User user, int id, long csn = 1) => Send<ResSetCharacterCostume>(user, "character/costume/set",
    new ReqSetCharacterCostume { Csn = csn, CostumeId = id });
Task<ResExecuteEventBoxGacha> Draw(User user) => Send<ResExecuteEventBoxGacha>(user, "event/boxgacha/execute",
    new ReqExecuteEventBoxGacha { EventId = 1 });

async Task<T> Send<T>(User user, string route, IMessage request) where T : IMessage<T>, new()
{
    var ctx = new DefaultHttpContext { RequestServices = services };
    ctx.Items["UserID"] = user.ID;
    ctx.Request.Path = "/v1/" + route;
    using var input = new MemoryStream(request.ToByteArray());
    using var output = new MemoryStream();
    ctx.Request.Body = input;
    ctx.Response.Body = output;
    await LobbyHandler.DispatchSingle(ctx);
    var response = new T();
    response.MergeFrom(output.ToArray());
    return response;
}
static async Task Reject(Func<Task> action, int status)
{
    try { await action(); }
    catch (BadHttpRequestException e) when (e.StatusCode == status) { return; }
    throw new Exception($"Expected request to fail with {status}");
}
static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
    Console.WriteLine("PASS: " + label);
}
