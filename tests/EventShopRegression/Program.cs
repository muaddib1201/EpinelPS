using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.LobbyServer.Shop;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

var cache = Path.Combine(AppContext.BaseDirectory, "../../../../../../../../Server and Server selector/cache");
var pack = new Uri(GameConfig.Root.StaticDataMpk.Url).AbsolutePath.TrimStart('/');
var data = new GameData(Path.Combine(cache, pack));
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
var progress = new Progress<double>();
foreach (var row in await data.LoadZip<EventManagerRecord>("EventManagerTable.json", progress)) data.eventManagers.Add(row.Id, row);
foreach (var row in await data.LoadZip<EventStoryRecord>("EventStoryTable.json", progress)) data.EventStoryTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<ContentsShopRecord>("ContentsShopTable.json", progress)) data.ContentsShopTable.Add(row.Id, row);
foreach (var row in await data.LoadZip<ContentsShopProductRecord>("ContentsShopProductTable.json", progress)) data.ContentsShopProductTable.Add(row.Id, row);

var user = new User { ID = 1 };
typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb", true)!.GetProperty("Instance")!
    .SetValue(null, new CoreInfo { Users = [user] });
GameContext.InitializeOptions("Data Source=:memory:", "sqlite");
using var db = GameContext.CreateNew();
using var services = new ServiceCollection().AddSingleton(db).BuildServiceProvider();

var events = data.eventManagers.Values.Where(e => e.EventSystemType is EventSystemType.ShopEvent or EventSystemType.StoryEvent).ToList();
var storyShops = data.EventStoryTable.Values.ToDictionary(s => s.EventId, s => s.ContentsShopId);
if (events.Count == 0 || data.ContentsShopTable.Count == 0 || data.ContentsShopProductTable.Count == 0)
    throw new Exception("Missing shop fixtures");
var failures = new List<string>();
int mapped = 0, mappedStories = 0;
foreach (var entry in events)
{
    int id;
    if (entry.EventSystemType == EventSystemType.StoryEvent) id = storyShops.GetValueOrDefault(entry.Id);
    else int.TryParse(entry.EventShortcutId, out id);
    if (id <= 0 || !data.ContentsShopTable.TryGetValue(id, out var expected))
    {
        await ExpectEmpty(entry.Id, $"event {entry.Id} without a mapped shop");
        continue;
    }
    var products = data.ContentsShopProductTable.Values.Where(p => p.BundleId == expected.BundleId).Select(p => p.Id).Order();
    var shop = await ListShop(entry.Id);
    if (shop.ShopTid != expected.Id || shop.ShopCategory != (int)expected.ShopCategory ||
        !shop.List.Select(p => p.ProductId).Order().SequenceEqual(products))
        throw new Exception($"Event {entry.Id} returned the wrong shop or products");
    foreach (var offer in shop.List) ExpectOffer(offer, $"event {entry.Id}");
    mapped++;
    if (entry.EventSystemType == EventSystemType.StoryEvent) mappedStories++;
    if (entry.Id is 40126 or 83502 or 83602) Console.WriteLine($"Event {entry.Id} -> shop {shop.ShopTid}, {shop.List.Count} products");
}
if (mappedStories == 0 || mapped == mappedStories) throw new Exception("Missing mapped story or standalone shop fixtures");
Console.WriteLine($"PASS: {mappedStories} story shops and {mapped - mappedStories} standalone shops returned their own catalog");

// The main shops use the same product message.
var mainShops = NormalShopHelper.GetAllShopData(user);
if (mainShops.Count == 0) throw new Exception("Missing main shop fixtures");
foreach (var shop in mainShops)
    foreach (var offer in shop.List) ExpectOffer(offer, $"main shop {shop.ShopTid}");
Console.WriteLine($"PASS: event shops and {mainShops.Count} main shops describe the goods and price of every offer");

// Sky on the Rock opens the shop with the story EventId. Use two real token-priced offers.
const int sky = 40126;
var story = data.EventStoryTable.Values.Single(s => s.EventId == sky);
var first = data.ContentsShopProductTable[9012607];
var second = data.ContentsShopProductTable[9012608];
if (first.PriceId != story.EventItemId || second.PriceId != story.EventItemId)
    throw new Exception("Expected both shop offers to use the story token");
int budget = 10 * (first.PriceValue + second.PriceValue);
user.Items.Add(new() { ItemType = story.EventItemId, Isn = 1, Count = budget });
var single = await Buy(first);
if (single.Result != EventShopBuyProductResult.Success || single.Product?.BuyCount != 1 ||
    Balance(story.EventItemId) != budget - first.PriceValue || Balance(first.GoodsId) != first.GoodsValue)
    throw new Exception("Single story purchase did not settle its token cost, reward and count");

var batch = await Send<ResEventShopMultipleBuyProduct>("shopmultiplebuyproduct", new ReqEventShopMultipleBuyProduct
{
    EventId = sky, Products = {
        new NetBuyProductRequestData { ShopProductTid = first.Id, Order = first.ProductOrder, Quantity = 1 },
        new NetBuyProductRequestData { ShopProductTid = second.Id, Order = second.ProductOrder, Quantity = 1 }
    }
});
var refreshed = await ListShop(sky);
int remaining = budget - 2 * first.PriceValue - second.PriceValue;
if (batch.Result != EventShopBuyProductResult.Success || Balance(story.EventItemId) != remaining ||
    Balance(first.GoodsId) != 2 * first.GoodsValue || Balance(second.GoodsId) != second.GoodsValue ||
    refreshed.List.Single(p => p.ProductId == first.Id).BuyCount != 2 ||
    refreshed.List.Single(p => p.ProductId == second.Id).BuyCount != 1)
    throw new Exception("Batch purchase and the refreshed story catalog disagree on settlement");
Console.WriteLine("PASS: story single and batch purchases charge tokens, grant goods and refresh buy counts");

// A real shop ID in the shortcut must never substitute for a missing story mapping.
data.eventManagers[sky].EventShortcutId = story.ContentsShopId.ToString();
story.ContentsShopId = 0;
await ExpectEmpty(sky, "story with an unset shop and a valid shortcut");
if ((await Buy(first)).Result == EventShopBuyProductResult.Success || Balance(story.EventItemId) != remaining)
    throw new Exception("An unmapped story purchase used the shortcut shop");
data.EventStoryTable.Remove(story.Id);
await ExpectEmpty(sky, "missing story record with a valid shortcut");

// Since 154 the client draws and buys offers from these fields, not from its own table.
void ExpectOffer(NetShopProductInfoData offer, string source)
{
    var product = data.ContentsShopProductTable[offer.ProductId];
    if (offer.Order != product.ProductOrder || offer.BundleId != product.BundleId || offer.IsLimit != product.IsLimit ||
        offer.GoodsType != (int)product.GoodsType || offer.GoodsId != product.GoodsId || offer.GoodsValue != product.GoodsValue ||
        offer.PriceType != (int)product.PriceType || offer.PriceId != product.PriceId || offer.PriceValue != product.PriceValue ||
        offer.DiscountedPrice != product.PriceValue || offer.ProductProb != product.ProductProb ||
        offer.DiscountProbId != product.DiscountProbId || offer.AddMark != (int)product.AddMark)
        throw new Exception($"{source} sent incomplete goods or price data for product {product.Id}: {offer}");
}

int Balance(int itemId) => user.Items.Where(item => item.ItemType == itemId).Sum(item => item.Count);

Task<ResEventShopBuyProduct> Buy(ContentsShopProductRecord product) =>
    Send<ResEventShopBuyProduct>("shopbuyproduct", new ReqEventShopBuyProduct {
        EventId = sky, ShopProductTid = product.Id, Quantity = 1, Order = product.ProductOrder
    });

// Reproduce an absent target with another shop that matches only the event ID's suffix.
var fixture = new EventManagerRecord { Id = 80104, EventSystemType = EventSystemType.ShopEvent, EventShortcutId = "9000301" };
data.eventManagers[fixture.Id] = fixture;
data.ContentsShopTable.Clear();
data.ContentsShopTable.Add(9010401, new() { Id = 9010401, BundleId = 90104 });
await ExpectEmpty(fixture.Id, "missing mapped shop with a matching bundle suffix");

// Even an exact shop key equal to the event ID cannot substitute for the shortcut.
data.ContentsShopTable.Add(fixture.Id, new() { Id = fixture.Id, BundleId = 90104 });
foreach (var shortcut in new string?[] { "9000301", null, "", "shop", "2147483648", "0", "-1" })
{
    fixture.EventShortcutId = shortcut;
    await ExpectEmpty(fixture.Id, $"unresolved shortcut '{shortcut ?? "<null>"}' with event-ID collision");
}
if (failures.Count > 0)
{
    foreach (var failure in failures) Console.Error.WriteLine($"FAIL: {failure}");
    Environment.ExitCode = 1;
    return;
}
Console.WriteLine("PASS: missing and invalid mappings returned an empty event shop");

async Task ExpectEmpty(int eventId, string scenario)
{
    var shop = await ListShop(eventId);
    if (shop.ShopTid != 0 || shop.List.Count != 0)
        failures.Add($"{scenario}: returned shop {shop.ShopTid} with {shop.List.Count} products");
}

async Task<NetEventShopProductData> ListShop(int eventId)
{
    var result = await Send<ResEventShopProductList>("shopproductlist", new ReqEventShopProductList { EventId = eventId });
    return result.Shops[0];
}

async Task<T> Send<T>(string route, IMessage message) where T : IMessage<T>, new()
{
    var context = new DefaultHttpContext { RequestServices = services };
    context.Items["UserID"] = user.ID;
    context.Request.Path = "/v1/event/" + route;
    using var request = new MemoryStream(message.ToByteArray());
    using var response = new MemoryStream();
    context.Request.Body = request;
    context.Response.Body = response;
    await LobbyHandler.DispatchSingle(context);
    var result = new T();
    result.MergeFrom(response.ToArray());
    return result;
}
