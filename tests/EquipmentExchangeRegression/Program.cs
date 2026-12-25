using LockRequest = global::AwakeningOptionLockReserveRequest;
using System.Reflection;
using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Services;
using EpinelPS.Database;
using EpinelPS.LobbyServer;
using EpinelPS.Models;
using EpinelPS.Utils;
using Google.Protobuf;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Newtonsoft.Json;

// Static data and every save used here belong to this session's workspace.
var root = new DirectoryInfo(AppContext.BaseDirectory);
while (root != null && !Directory.Exists(Path.Combine(root.FullName, "Server and Server selector"))) root = root.Parent;
string workspace = root?.FullName ?? throw new DirectoryNotFoundException();
string pack = Directory.GetFiles(Path.Combine(workspace, "Server and Server selector/cache"), "StaticData.pack", SearchOption.AllDirectories).Single();
var data = new GameData(pack);
typeof(GameData).GetField("_instance", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, data);
await GameDataInitializer.InitializeGameData(new Progress<double>());
var db = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!;
var dbProperty = db.GetProperty("Instance")!;
var save = db.GetMethod("Save")!;
var reload = db.GetMethod("Reload")!;
User Current() => ((CoreInfo)dbProperty.GetValue(null)!).Users.Single();
using var services = new ServiceCollection()
    .AddSingleton(new GameContext(new DbContextOptionsBuilder<GameContext>().Options)).BuildServiceProvider();
int passed = 0;
List<string> failures = [];

foreach (var (tid, position) in new[] { (3110701, 0), (3210701, 1), (3310701, 2), (3410701, 3) })
    await Run($"slot {position}: exchange response immediately clears the previous item in client inventory", async () =>
    {
        Reset(tid, position);
        var client = ClientInventory();
        var response = await Wear(202);
        Apply(client, response);
        Check(client[101].Csn == 0 && client[101].Position == 0, "previous equipment was not cleared by response");
        Check(client[202].Csn == 1001 && client[202].Position == position, "replacement was not equipped by response");
        Check(client.Values.Count(i => i.Csn == 1001 && i.Position == position) == 1, "client still has duplicate equipment in the slot");
        Check(response.Items.Count(i => i.Isn == 101) == 1 && response.Items.Count(i => i.Isn == 202) == 1, "response must contain one final delta per changed item");
        Check(client[303].Csn == 1002, "another character's equipment changed");
        Persisted();
    });

await Run("exchange splits one equipment from a stack and preserves its metadata and total count", async () =>
{
    Reset(3110701, 0, count: 2);
    var client = ClientInventory();
    var response = await Wear(202);
    Apply(client, response);
    Check(client[202].Count == 1 && client[202].Csn == 0, "remaining stack must stay in inventory with one item");
    var equipped = client.Values.Where(i => i.Csn == 1001).ToArray();
    Check(equipped.Length == 1 && equipped[0].Isn != 202 && equipped[0].Count == 1, "equipped item must have its own instance ID and count one");
    Check(equipped[0].Tid == 3110701 && equipped[0].Corporation == 7 && equipped[0].Lv == 3 && equipped[0].Exp == 800, "split lost equipment metadata");
    Check(Current().Items.Sum(i => i.Count) == 4 && client.Values.Sum(i => i.Count) == 4, "exchange changed the total number of items");
    Check(Current().Items.Count == 4 && response.Items.Select(i => i.Isn).Distinct().Count() == response.Items.Count, "split did not create exactly one distinct instance");
    Persisted();
});

await Run("transferring equipment updates both characters through the same response", async () =>
{
    Reset(3110701, 0);
    Current().Items.Single(i => i.Isn == 202).Csn = 1002;
    Current().Items.Single(i => i.Isn == 303).Csn = 0;
    var client = ClientInventory();
    Apply(client, await Wear(202));
    Check(client[101].Csn == 0 && client[202].Csn == 1001, "target character retained its previous equipment");
    Check(!client.Values.Any(i => i.Csn == 1002), "source character still owns transferred equipment");
    Persisted();
});

await Run("selecting an already equipped item returns only its final state", async () =>
{
    Reset(3210701, 1);
    var response = await Wear(101);
    Check(response.Items.Count == 1 && response.Items[0].Isn == 101 && response.Items[0].Csn == 1001 && response.Items[0].Position == 1,
        "reselecting returned intermediate or duplicate equipment state");
    Check(Current().Items.Count == 3 && Current().Items.Sum(i => i.Count) == 3, "reselecting duplicated equipment");
    Persisted();
});

await Run("single-instance awakened equipment keeps its option association", async () =>
{
    Reset(3111001, 0);
    Current().EquipmentAwakenings.Add(new EquipmentAwakeningData
    {
        Isn = 202, Option = new NetEquipmentAwakeningOption { Option1Id = 12345, Option1Lock = true }
    });
    string options = JsonConvert.SerializeObject(Current().EquipmentAwakenings);
    var client = ClientInventory();
    Apply(client, await Wear(202));
    Check(client[101].Csn == 0 && client[202].Csn == 1001 && client[202].Count == 1, "awakened item changed identity or old ownership remained");
    Check(JsonConvert.SerializeObject(Current().EquipmentAwakenings) == options, "awakening options changed during equip");
    Persisted();
});

foreach (bool alreadyEquipped in new[] { false, true })
    await Run($"legacy awakened stack (equipped={alreadyEquipped}) is rejected without losing or duplicating options", async () =>
    {
        Reset(3111001, 0, count: 2);
        if (alreadyEquipped)
        {
            Current().Items.Single(i => i.Isn == 101).Csn = 0;
            Current().Items.Single(i => i.Isn == 202).Csn = 1001;
        }
        Current().EquipmentAwakenings.Add(new EquipmentAwakeningData
        {
            Isn = 202, Option = new NetEquipmentAwakeningOption { Option1Id = 12345, Option1Lock = true }
        });
        string before = Snapshot();
        bool rejected = false;
        try { await Wear(202); }
        catch (BadHttpRequestException) { rejected = true; }
        Check(Snapshot() == before, "ambiguous awakened stack lost its original item/option association");
        Check(rejected, "ambiguous awakened stack was silently split");
    });

foreach (var (isn, csn, count, name) in new[]
{
    (999L, 1001L, 1, "missing item"),
    (202L, 9999L, 1, "unowned character"),
    (202L, 0L, 1, "zero character ID"),
    (202L, 1001L, 0, "empty stack")
})
    await Run($"{name}: invalid exchange cannot silently unequip or modify inventory", async () =>
    {
        Reset(3110701, 0, count);
        string before = Snapshot();
        bool rejected = false;
        try { await Wear(isn, csn); }
        catch (BadHttpRequestException) { rejected = true; }
        Check(Snapshot() == before, "invalid request mutated the inventory");
        Check(rejected, "invalid exchange returned a successful response");
    });

const int chargeEffect = 7000904, critEffect = 7001204; // Screenshot: 6.88% and 9.58%.
const int module = 7080001, key = 7080002;
foreach (bool valuesOnly in new[] { false, true })
foreach (bool accept in new[] { false, true })
    await Run($"one-shot slot 2: valuesOnly={valuesOnly}, accept={accept}, reconnect and retry", async () =>
    {
        PrepareRoll();
        var result = await RollSecond(valuesOnly);
        Check(result.Option.Option2Id == critEffect, "one-shot lock lost the exact 9.58% effect ID");
        Check(!result.Option.Option2Lock && !result.Option.IsOption2DisposableLock, "one-shot lock survived its roll");
        var critGroup = data.EquipmentOptionTable.Values.Where(r => r.StateEffectList.Any(s => s.StateEffectId == critEffect))
            .Select(r => r.StateEffectGroupId).First();
        var critIds = data.EquipmentOptionTable.Values.Where(r => r.StateEffectGroupId == critGroup)
            .SelectMany(r => r.StateEffectList).Select(s => s.StateEffectId).ToHashSet();
        Check(!critIds.Contains(result.Option.Option1Id) && !critIds.Contains(result.Option.Option3Id),
            "an unlocked slot duplicated the locked effect group");
        Check(Balance(module) == 8 && Balance(key) == 80 && result.Items.Count == 2, "wrong material charge or missing client deltas");
        Persisted();
        var detail = await Send("equipment/getawakeningdetail", new ReqGetAwakeningDetail { Isn = 202 }, ResGetAwakeningDetail.Parser);
        Check(detail.NewOption.Equals(result.Option) && detail.CurrentOption.Option2Id == critEffect, "reconnect lost the pending comparison");
        var retry = await RollSecond(valuesOnly);
        Check(result.Option.Equals(retry.Option) && Balance(module) == 8 && Balance(key) == 80, "retry rerolled or charged twice");
        var chosen = await Choose(accept);
        Check(chosen.Awakening.Option.Equals(accept ? result.Option : detail.CurrentOption), "keep/apply chose the wrong options");
        Persisted();
        Check(Current().EquipmentAwakenings.Count == 1 && Current().EquipmentAwakenings[0].Option.Option2Id == critEffect,
            "saved equipment lost the selected effect");
        await Send("equipment/upgradeoption", new ReqAwakeningUpgradeOption { Isn = 202 }, ResAwakeningUpgradeOption.Parser);
        Check(Balance(module) == 7 && Balance(key) == 80, "one-shot lock incorrectly charged on the next roll");
    });

await Run("permanent and disposable reservations protect two slots at their configured rates", async () =>
{
    PrepareRoll();
    var r = await Send("equipment/resetoption", new ReqAwakeningResetOption
    {
        Isn = 202, Slot1 = LockRequest.ReservePermanentLock, Slot2 = LockRequest.ReserveDisposableLock
    }, ResAwakeningResetOption.Parser);
    Check(r.ResetOption.Option1Id == chargeEffect && r.ResetOption.Option1Lock &&
        r.ResetOption.Option2Id == critEffect && !r.ResetOption.Option2Lock, "mixed lock types did not preserve the chosen slots");
    Check(Balance(module) == 5 && Balance(key) == 70, "mixed lock pricing should be 2+3 modules and 30 keys");
    await Choose(false);
    var next = await Send("equipment/resetoption", new ReqAwakeningResetOption { Isn = 202 }, ResAwakeningResetOption.Parser);
    Check(next.ResetOption.Option1Lock && next.ResetOption.Option1Id == chargeEffect &&
        Balance(module) == 3 && Balance(key) == 70, "existing permanent lock was lost or charged a second setup fee");
});

await Run("two disposable locks use successive key prices and aggregate split stacks", async () =>
{
    PrepareRoll();
    Current().Items.Single(x => x.ItemType == key).Count = 10;
    Current().Items.Add(new DbItemData { Isn = 606, ItemType = key, Count = 40 });
    var r = await Send("equipment/resetoption", new ReqAwakeningResetOption
    {
        Isn = 202, Slot1 = LockRequest.ReserveDisposableLock, Slot2 = LockRequest.ReserveDisposableLock
    }, ResAwakeningResetOption.Parser);
    Check(r.ResetOption.Option1Id == chargeEffect && r.ResetOption.Option2Id == critEffect, "multiple protected slots changed");
    Check(Balance(key) == 0 && Balance(module) == 7 && r.Items.Count(x => x.Count == 0 && x.Tid == key) == 2,
        "20+30 keys or split stack deltas were wrong");
});

foreach (bool shortOfKeys in new[] { true, false })
    await Run($"insufficient {(shortOfKeys ? "keys" : "modules")} leaves options and both materials intact", async () =>
    {
        PrepareRoll();
        Current().Items.Single(x => x.ItemType == (shortOfKeys ? key : module)).Count = shortOfKeys ? 19 : 1;
        string before = Snapshot();
        var result = await RollSecond(false);
        Check(result.Option == null && result.Items.Count == 0 && Snapshot() == before, "partial charge or pending candidate on refusal");
    });

await Run("old one-shot flags on slot 3 protect the first roll and then clear", async () =>
{
    PrepareRoll();
    var option = Current().EquipmentAwakenings.Single().Option;
    option.Option3Id = critEffect;
    option.Option2Id = 0;
    option.IsOption3DisposableLock = true;
    var result = await Send("equipment/resetoption", new ReqAwakeningResetOption { Isn = 202 }, ResAwakeningResetOption.Parser);
    Check(result.ResetOption.Option3Id == critEffect && !result.ResetOption.IsOption3DisposableLock, "legacy lock rerolled");
    await Choose(false);
    Check(!Current().EquipmentAwakenings.Single().Option.IsOption3DisposableLock, "keep retained a spent legacy lock");
});

await Run("reserve on an empty slot cannot consume currency or roll the equipment", async () =>
{
    PrepareRoll();
    string before = Snapshot();
    var r = await Send("equipment/upgradeoption", new ReqAwakeningUpgradeOption { Isn = 202, Slot3 = LockRequest.ReserveDisposableLock },
        ResAwakeningUpgradeOption.Parser);
    Check(r.ResetOption == null && Snapshot() == before, "empty lock request mutated state");
});

// The three effect IDs match the reported helmet. Force tier 8 so every actual draw is observable.
const int critChance14 = 7001114, attack15 = 7000815, element3 = 7000503;
for (int mask = 0; mask < 8; mask++)
{
    await Run($"saved unlocks, module price and every eligible value with lock mask {mask}", async () =>
    {
        PrepareLockedHelmet();
        bool first = (mask & 1) != 0, second = (mask & 2) != 0, third = (mask & 4) != 0;
        int locked = 0;
        for (int slot = 1; slot <= 3; slot++)
        {
            if ((mask & (1 << (slot - 1))) != 0) { locked++; continue; }
            await Unlock(slot);
            await Unlock(slot); // Retry after an unacknowledged response.
        }
        Persisted();
        var detail = await Detail();
        var expected = new NetEquipmentAwakeningOption
        {
            Option1Id = critChance14, Option2Id = attack15, Option3Id = element3,
            Option1Lock = first, Option2Lock = second, Option3Lock = third
        };
        Check(detail.CurrentOption.Equals(expected) && detail.NewOption == null && Balance(module) == 10,
            "unlock changed values, affected another slot, or charged a material");

        var state = Snapshot();
        var roll = await ResetValues();
        if (locked == 3)
        {
            Check(roll.ResetOption == null && roll.Items.Count == 0, "all-locked value reset returned a candidate or charge");
            var effectRoll = await Send("equipment/resetoption", new ReqAwakeningResetOption { Isn = 202 }, ResAwakeningResetOption.Parser);
            Check(effectRoll.ResetOption == null && effectRoll.Items.Count == 0 && Snapshot() == state,
                "rolling all-locked equipment changed stored data or materials");
            return;
        }
        if (!first) expected.Option1Id = 7001108;
        if (!second) expected.Option2Id = 7000808;
        if (!third) expected.Option3Id = 7000508;
        int remaining = 10 - (1 + locked);
        Check(roll.ResetOption.Equals(expected) && roll.Items.Single().Count == remaining &&
            Balance(module) == remaining && Balance(key) == 100, "wrong candidate, client balance, or server charge");
        var retry = await ResetValues();
        Check(retry.ResetOption.Equals(expected) && retry.Items.Count == 0 && Balance(module) == remaining,
            "replaying the comparison charged or rolled again");
        await Choose(true);
        Persisted();
        Check((await Detail()).CurrentOption.Equals(expected), "confirmed locks or drawn values did not persist");
    });
}

foreach (bool apply in new[] { false, true })
    await Run($"unlock during a comparison survives reload and apply={apply}", async () =>
    {
        PrepareLockedHelmet();
        await Unlock(3);
        var candidate = (await ResetValues()).ResetOption;
        await Unlock(2);
        Persisted();
        var detail = await Detail();
        Check(!detail.CurrentOption.Option2Lock && !detail.NewOption.Option2Lock &&
            detail.CurrentOption.Option1Lock && detail.NewOption.Option1Lock &&
            detail.CurrentOption.Option3Id == element3 && detail.NewOption.Option3Id == candidate.Option3Id,
            "unlock did not update both snapshots while preserving the pending draw");
        await Choose(apply);
        Persisted();
        var chosen = (await Detail()).CurrentOption;
        Check(chosen.Equals(apply ? detail.NewOption : detail.CurrentOption) && Balance(module) == 7,
            "deciding a comparison restored a cleared lock or changed the charge");
    });

await Run("legacy disposable lock can be cleared and invalid unlocks leave equipment untouched", async () =>
{
    PrepareLockedHelmet();
    var option = Current().EquipmentAwakenings.Single().Option;
    option.IsOption3DisposableLock = true;
    foreach (var (isn, slot, status) in new[] { (202L, -1, 400), (202L, 0, 400), (202L, 4, 400), (999L, 3, 404) })
    {
        string before = Snapshot();
        bool rejected = false;
        try { await Unlock(slot, isn); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == status) { rejected = true; }
        Check(rejected && Snapshot() == before, "invalid unlock was acknowledged or modified inventory");
    }
    await Unlock(3);
    var cleared = (await Detail()).CurrentOption;
    Check(!cleared.Option3Lock && !cleared.IsOption3DisposableLock, "legacy lock was not fully cleared");
    var roll = await ResetValues();
    Check(roll.ResetOption.Option3Id == 7000508 && Balance(module) == 7 && Balance(key) == 100,
        "a cleared legacy reservation still affected price or draw");
});

await Run("value reset cannot charge for an empty slot when every existing value is protected", async () =>
{
    PrepareRoll();
    var option = Current().EquipmentAwakenings.Single().Option;
    option.Option1Lock = true;
    var before = Snapshot();
    var result = await RollSecond(true);
    Check(result.Option == null && result.Items.Count == 0 && Snapshot() == before,
        "spent a one-shot key or modules with no value available to redraw");
});

await Run("effect change uses the global tier bands and preserves a one-shot lock", async () =>
{
    PrepareRoll();
    var state = (CoreInfo)dbProperty.GetValue(null)!;
    state.ValueResetTierRates = [100, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
    Check(state.EffectChangeBands == null, "a legacy save should use the static data");
    state.EffectChangeBands = new EffectChangeBands { LowEnd = 1, MiddleEnd = 14, LowPercent = 0, MiddlePercent = 0, HighPercent = 100 };
    save.Invoke(null, null);
    reload.Invoke(null, null);
    var response = await RollSecond(false);
    var maximumIds = data.EquipmentOptionTable.Values.Where(x => x.EquipmentOptionGroupId == 100000)
        .SelectMany(x => x.StateEffectList).Where(x => x.StateEffectLevel == 15).Select(x => x.StateEffectId).ToHashSet();
    Check(maximumIds.Contains(response.Option.Option1Id) && response.Option.Option2Id == critEffect &&
        (response.Option.Option3Id == 0 || maximumIds.Contains(response.Option.Option3Id)), "custom bands or the protected slot were ignored");
    await Choose(false);
});

await Run("all probability tickets follow custom boundaries including zero and fractional rates", () =>
{
    var bands = new EffectChangeBands { LowEnd = 2, MiddleEnd = 13, LowPercent = 0.01m, MiddlePercent = 49.99m, HighPercent = 50m };
    for (int ticket = 0; ticket < 10000; ticket++)
    {
        int first = bands.DrawLevel(new BandTicket(ticket, false));
        int last = bands.DrawLevel(new BandTicket(ticket, true));
        var expected = ticket == 0 ? (1, 2) : ticket < 5000 ? (3, 13) : (14, 15);
        Check((first, last) == expected, "wrong tier boundaries at ticket " + ticket);
    }
    return Task.CompletedTask;
});

await Run("all 15 value-reset tiers preserve effect type, locked value and empty slot", async () =>
{
    for (int level = 1; level <= ValueResetTiers.Count; level++)
    {
        PrepareRoll();
        var state = (CoreInfo)dbProperty.GetValue(null)!;
        var rates = new decimal[ValueResetTiers.Count];
        rates[level - 1] = 100;
        state.ValueResetTierRates = rates;
        state.EffectChangeBands = new EffectChangeBands { LowEnd = 1, MiddleEnd = 2, LowPercent = 100, MiddlePercent = 0, HighPercent = 0 };
        var result = await RollSecond(true);
        Check(result.Option.Option1Id == 7000900 + level && result.Option.Option2Id == critEffect && result.Option.Option3Id == 0,
            "unexpected effect, tier, locked slot or empty slot at level " + level);
        Check(Balance(module) == 8 && Balance(key) == 80, "custom tier changed the lock charge");
    }
});
await Run("value-reset tier weights allocate exactly 10000 probability tickets", () =>
{
    decimal[] rates = [0, 0.01m, 0, 20, 0, 0, 0, 35.50m, 0, 0, 0, 0, 0, 0, 44.49m];
    var counts = new int[15];
    for (int ticket = 0; ticket < 10000; ticket++)
        counts[ValueResetTiers.DrawLevel(rates, new BandTicket(ticket, false)) - 1]++;
    Check(counts.Select(x => x / 100m).SequenceEqual(rates), "zero or fractional weights were sampled incorrectly");
    return Task.CompletedTask;
});

await Run("default effect-change slots match the active static pack and each percentage ticket", () =>
{
    var rates = EffectChangeSlotRates.Defaults();
    int[] expectedGroups = [100100, 100200, 100300, 100400, 100500, 100600, 100700, 100800, 100900];
    decimal[] expectedWeights = [10, 12, 12, 10, 12, 12, 12, 10, 10];
    Check(rates.IsValid() && rates.Appearance.SequenceEqual(new decimal[] { 100, 50, 30 }), "wrong default slot chances");
    Check(EffectChangeSlotRates.EffectTypes.Select(x => x.GroupId).SequenceEqual(expectedGroups), "effect order changed");
    var excluded = new HashSet<int>();
    for (int slot = 0; slot < 3; slot++)
    {
        var counts = expectedGroups.ToDictionary(group => group, _ => 0);
        int hits = 0;
        for (int ticket = 0; ticket < 10000; ticket++)
        {
            var random = new BandTicket(ticket, false);
            if (rates.Appears(slot, random)) hits++;
            counts[rates.DrawGroup(slot, excluded, random)]++;
        }
        Check(hits == rates.Appearance[slot] * 100 && rates.Effects[slot].SequenceEqual(expectedWeights), "default rate mismatch");
        Check(expectedGroups.Select(group => counts[group]).SequenceEqual(expectedWeights.Select(p => (int)(p * 100))), "effect weights lost tickets");
    }
    return Task.CompletedTask;
});

await Run("fractional slot chances and conditional group weights preserve exact ticket boundaries", () =>
{
    var rates = EffectChangeSlotRates.Defaults();
    rates.Appearance = [0, 0.01m, 100];
    rates.Effects[1] = [80m, 0.01m, 19.99m, 0, 0, 0, 0, 0, 0];
    var excluded = new HashSet<int> { 100100 };
    Check(rates.IsValid() && rates.Appears(1, new BandTicket(0, false)) && !rates.Appears(1, new BandTicket(1, false)), "fractional appearance boundary");
    Check(!rates.Appears(0, new BandTicket(0, false)) && rates.Appears(2, new BandTicket(9999, false)), "zero and full appearance boundary");
    int hit = 0, ammo = 0;
    for (int ticket = 0; ticket < 2000; ticket++)
    {
        int group = rates.DrawGroup(1, excluded, new BandTicket(ticket, false));
        if (group == 100200) hit++;
        if (group == 100300) ammo++;
    }
    Check(hit == 1 && ammo == 1999, "remaining groups must split the original 2000 tickets proportionally");
    return Task.CompletedTask;
});

await Run("effect change reopens a missing slot, respects each column and the saved level settings", async () =>
{
    PrepareRoll();
    var state = (CoreInfo)dbProperty.GetValue(null)!;
    var rates = state.EffectChangeSlotRates = EffectChangeSlotRates.Defaults();
    rates.Appearance = [0, 100, 100];
    rates.Effects[1] = [0, 0, 0, 100, 0, 0, 0, 0, 0];
    rates.Effects[2] = [0, 0, 0, 0, 0, 0, 100, 0, 0];
    state.EffectChangeBands = new() { LowEnd = 1, MiddleEnd = 14, LowPercent = 0, MiddlePercent = 0, HighPercent = 100 };
    save.Invoke(null, null);
    reload.Invoke(null, null);
    var first = (await ChangeEffects()).ResetOption;
    Check(first.Option1Id == 0 && first.Option2Id == attack15 && first.Option3Id == 7001115, "slot-specific chances, groups or levels were ignored after reload");
    state = (CoreInfo)dbProperty.GetValue(null)!;
    state.EffectChangeSlotRates!.Appearance = [0, 0, 0];
    var retry = await ChangeEffects();
    Check(first.Equals(retry.ResetOption) && retry.Items.Count == 0 && Balance(module) == 9, "a settings change rerolled a pending result or charged twice");
    await Choose(true);
    var next = (await ChangeEffects()).ResetOption;
    Check(next.Option1Id == 0 && next.Option2Id == 0 && next.Option3Id == 0 && Balance(module) == 8, "new chances were not picked up on the next roll");
    await Choose(true);
    Persisted();
    Check(Current().EquipmentAwakenings.Single().Option.Equals(next), "all-empty configuration could not be accepted");
});

await Run("later fixed and disposable locks exclude their group even from a guaranteed first slot", async () =>
{
    foreach (bool disposable in new[] { false, true })
    {
        PrepareRoll();
        var rates = ((CoreInfo)dbProperty.GetValue(null)!).EffectChangeSlotRates = EffectChangeSlotRates.Defaults();
        rates.Appearance = [100, 100, 0];
        rates.Effects[0] = [0, 0, 0, 100, 0, 0, 0, 0, 0];
        rates.Effects[1] = [0.01m, 0, 0, 99.99m, 0, 0, 0, 0, 0];
        var current = Current().EquipmentAwakenings.Single().Option;
        current.Option3Id = attack15;
        current.Option3Lock = !disposable;
        var roll = await ChangeEffects(disposable ? LockRequest.ReserveDisposableLock : LockRequest.NoReserve);
        var result = roll.ResetOption;
        Check(result.Option1Id == 0 && result.Option2Id / 100 == element3 / 100 && result.Option3Id == attack15, "locked group was duplicated or a zero-weight group was selected");
        Check(result.Option3Lock == !disposable && !result.IsOption3DisposableLock && Balance(module) == 8, "lock flags or actual roll cost changed");
    }
});

await Run("newly drawn groups are excluded from successive columns without filling zero-weight alternatives", async () =>
{
    PrepareRoll();
    var rates = ((CoreInfo)dbProperty.GetValue(null)!).EffectChangeSlotRates = EffectChangeSlotRates.Defaults();
    rates.Appearance = [100, 100, 100];
    rates.Effects[0] = [100, 0, 0, 0, 0, 0, 0, 0, 0];
    rates.Effects[1] = [99.99m, 0.01m, 0, 0, 0, 0, 0, 0, 0];
    rates.Effects[2] = [50, 50, 0, 0, 0, 0, 0, 0, 0];
    var result = (await ChangeEffects()).ResetOption;
    Check(result.Option1Id / 100 == 70005 && result.Option2Id / 100 == 70006 && result.Option3Id == 0, "later slots did not exclude earlier outcomes");
});

await Run("slot configuration leaves numeric resets and initial awakening independent", async () =>
{
    PrepareRoll();
    var state = (CoreInfo)dbProperty.GetValue(null)!;
    state.EffectChangeSlotRates = EffectChangeSlotRates.Defaults();
    state.EffectChangeSlotRates.Appearance = [0, 0, 0];
    state.ValueResetTierRates = new decimal[15];
    state.ValueResetTierRates[14] = 100;
    var reset = (await ResetValues()).ResetOption;
    Check(reset.Option1Id == 7000915 && reset.Option2Id == 7001215 && reset.Option3Id == 0, "effect settings leaked into numeric resets");
    Current().Items.Add(new DbItemData { Isn = 606, ItemType = 3110901, Count = 1, Level = 5 });
    var awaken = await Send("equipment/awakening", new ReqEquipmentAwakening { Isn = 606 }, ResEquipmentAwakening.Parser);
    Check(awaken.Awakening?.Option.Option1Id > 0, "effect-change chances leaked into initial awakening");
});

await Run("slot settings reject incomplete, oversized and malformed percentage tables", () =>
{
    var rates = EffectChangeSlotRates.Defaults();
    rates.Appearance[1] = -1;
    Check(!rates.IsValid(), "negative appearance accepted");
    rates.Appearance = [100, 50];
    Check(!rates.IsValid(), "missing appearance accepted");
    rates.Appearance = [0, 0, 0];
    Check(rates.IsValid(), "independent appearance values were summed");
    rates.Effects[0] = [99.999m, 0.001m, 0, 0, 0, 0, 0, 0, 0];
    Check(!rates.IsValid(), "out-of-precision percentages accepted");
    rates.Effects[0] = [decimal.MaxValue, 1, 0, 0, 0, 0, 0, 0, 0];
    Check(!rates.IsValid(), "out-of-range weights accepted");
    rates.Effects[0] = [11, 12, 12, 10, 12, 12, 12, 10, 10];
    Check(!rates.IsValid(), "wrong total accepted");
    rates.Effects[0] = [100];
    Check(!rates.IsValid(), "incomplete group table accepted");
    rates.Effects = [[100], [100], [100], [100]];
    Check(!rates.IsValid(), "extra slot accepted");
    return Task.CompletedTask;
});

await Run("admin OL reads all 135 choices from the static effect and function tables", () =>
{
    var effects = OverloadEditor.Effects();
    Check(effects.Select(x => x.Id).Distinct().Count() == 135 && effects.GroupBy(x => x.Group).Count() == 9 &&
        effects.GroupBy(x => x.Group).All(g => g.Select(x => x.Tier).SequenceEqual(Enumerable.Range(1, 15))), "incomplete OL effect catalog");
    Check(effects.Single(x => x.Id == 7000515).Percent == 29.16m && effects.Single(x => x.Id == 7000715).Percent == 85.37m,
        "static effect values differ");
    return Task.CompletedTask;
});

foreach (var role in new[] { CharacterClassType.Attacker, CharacterClassType.Defender, CharacterClassType.Supporter })
    await Run($"admin OL equips four real {role} items, returns old item, round trips inventory and does not duplicate", async () =>
    {
        Reset(3110701, 0);
        var user = Current();
        user.Characters[0].Tid = data.CharacterTable.Values.First(c => c.Class == role).Id;
        var old = user.Items.First();
        old.Exp = 90; old.Level = 1;
        var choices = Enumerable.Range(0,4).Select(slot => new GearChoice(slot,5,[7000815,7000515,7000715])).ToArray();
        var start = OverloadEditor.Read(user,1001);
        var view = OverloadEditor.Save(user,1001,new(start.Revision,choices));
        Check(view.Slots.All(x => x.Overload && x.Level == 5 && data.ItemEquipTable[x.Tid].Class == role), "wrong class or level");
        Check(user.Items.Single(i => i.Isn == 101) is { Csn: 0, Position: 0, Level: 1, Exp: 90, Corp: 2 } &&
            user.Items.Single(i => i.Isn == 303).Csn == 1002, "previous inventory changed");
        OverloadEditor.Save(user,1001,new(view.Revision,choices));
        Check(user.Items.Count == 7 && user.EquipmentAwakenings.Count == 4, "duplicated OL");
        Persisted();
        var inventory = await Send("get",new ReqGetInventoryData(),ResGetInventoryData.Parser);
        var items = inventory.Items.Where(i => i.Csn == 1001).ToArray();
        Check(items.Length == 4 && items.Select(x=>x.Position).Order().SequenceEqual(new[]{0,1,2,3}) &&
            items.All(i => i.Lv == 5 && i.Count == 1 && i.Corporation == 0 &&
                inventory.Awakenings.Single(a => a.Isn == i.Isn).Option is { Option1Id:7000815,Option2Id:7000515,Option3Id:7000715 }),
            "client inventory missing an option");
    });

await Run("admin OL rejects stale, pending, locked, malformed and duplicate effects atomically", () =>
{
    Reset(3110701,0);
    var user = Current();
    user.Characters[0].Tid = data.CharacterTable.Keys.First();
    string revision = OverloadEditor.Read(user,1001).Revision;
    GearChoice head = new(0,3,[7000501,0,7000715]);
    var updated = OverloadEditor.Save(user,1001,new(revision,[head]));
    void Reject(GearPatch patch)
    {
        string before = Snapshot();
        try { OverloadEditor.Save(user,1001,patch); throw new Exception("bad request applied"); }
        catch (BadHttpRequestException) { Check(before == Snapshot(), "rejected changes mutated inventory"); }
    }
    Reject(new(revision,[head]));
    Reject(new(updated.Revision,[head,head]));
    Reject(new(updated.Revision,[head with { Level=6 }]));
    Reject(new(updated.Revision,[head with { Effects=[7000515,7000503,0] }]));
    Reject(new(updated.Revision,[head with { Effects=[7,0,0] }]));
    user.EquipmentAwakenings.Single().Option.Option1Lock = true;
    var current = OverloadEditor.Read(user,1001);
    Reject(new(current.Revision,[head with { Slot=1 },head with { Effects=[7000515,0,0] }]));
    user.EquipmentAwakenings.Add(new EquipmentAwakeningData { Isn=user.EquipmentAwakenings.Single().Isn, IsNewData=true });
    current = OverloadEditor.Read(user,1001);
    Check(current.Slots[0].Pending, "pending roll was not identified");
    Reject(new(current.Revision,[head]));
    return Task.CompletedTask;
});

await Run("combat requires a matching game report after inventory refresh and expires on an option-only edit", async () =>
{
    Reset(3110701,0);
    var user = Current();
    var c = user.Characters.First();
    c.Tid = data.CharacterTable.Values.First(x => x.Class == CharacterClassType.Attacker).Id;
    GearView Read() => OverloadEditor.Read(user,1001);
    GearChoice head = new(0,5,[7000801,0,0]);
    OverloadEditor.Save(user,1001,new(Read().Revision,[head]));
    var item = user.Items.Single(x => x.Csn == 1001);
    NetAntiCheatCharacter character = new() { Tid=c.Tid,Csn=c.Csn,CharacterSpec=new(){Level=400,Combat=195321},
        Equipment = { new NetAntiCheatItemData {Isn=item.Isn,Tid=item.ItemType,Level=4} } };
    var observe = typeof(OverloadEditor).Assembly.GetType("EpinelPS.Services.GearCombat")!.GetMethod("Observe")!;
    void Report() => observe.Invoke(null,[user,new NetAntiCheatBattleData {Characters={character}},"test"]);
    await Send("get",new ReqGetInventoryData(),ResGetInventoryData.Parser);
    Report(); Check(Read().Reading == null, "wrong equipment level accepted");
    character.Equipment[0].Level=5;
    Report(); Check(Read().Reading is {Combat:195321,Level:400}, "matching game result not recognized");
    OverloadEditor.Save(user,1001,new(Read().Revision,[head with {Effects=[7000815,0,0]}]));
    Report(); Check(Read().Reading == null, "outdated game result survived edit");
    await Send("get",new ReqGetInventoryData(),ResGetInventoryData.Parser);
    Report(); Check(Read().Reading?.Combat==195321,"fresh sync failed");
    c.Skill1Lvl++;
    Check(Read().Reading == null,"skill change left an old power reading");
});

await Run("all 208 NIKKE Hub builds respect slot and group limits, fill all 12 rows and never guess variants", () =>
{
    var empty = Enumerable.Range(0,4).Select(i => new EpinelPS.Services.GearSlot(i,0,0,false,new int[3],new bool[3],false,"")).ToArray();
    var catalog = OverloadEditor.Effects().ToDictionary(x => x.Id);
    var slugs = new HashSet<string>();
    // The default character-page pick differs from per-option ideal counts for these builds.
    // Each has four elemental damage and four attack lines, plus the following four lines.
    const int ammo = 100300, critDamage = 100800, critRate = 100700, chargeDamage = 100500,
        chargeSpeed = 100600, hitRate = 100200;
    var picks = new Dictionary<string, int[]>
    {
        ["neon"] = [critDamage, critDamage, critDamage, critRate],
        ["signal"] = [ammo, ammo, critDamage, critRate],
        ["vesti"] = [ammo, chargeDamage, chargeDamage, chargeSpeed],
        ["eunhwa"] = [chargeSpeed, chargeSpeed, chargeSpeed, chargeSpeed],
        ["dolla"] = [ammo, chargeDamage, chargeDamage, chargeDamage],
        ["epinel"] = [hitRate, hitRate, hitRate, hitRate],
        ["harran"] = [chargeSpeed, chargeSpeed, chargeSpeed, chargeSpeed],
        ["rouge"] = [chargeSpeed, chargeSpeed, chargeSpeed, chargeSpeed],
        ["nihilister"] = [ammo, chargeDamage, chargeDamage, chargeSpeed],
        ["mary-bay-goddess"] = [chargeDamage, chargeDamage, chargeDamage, chargeSpeed],
        ["volume"] = [ammo, critDamage, critDamage, critRate],
        ["a2"] = [chargeDamage, chargeDamage, chargeDamage, chargeSpeed],
        ["naga"] = [ammo, critDamage, critRate, critRate],
        ["d-killer-wife"] = [chargeDamage, chargeDamage, chargeDamage, chargeSpeed],
        ["mast-romantic-maid"] = [ammo, ammo, ammo, critDamage],
        ["milk-blooming-bunny"] = [ammo, chargeSpeed, chargeSpeed, chargeSpeed],
        ["velvet"] = [ammo, chargeDamage, chargeDamage, chargeDamage],
        ["bready-santa-stollen"] = [ammo, chargeDamage, chargeDamage, chargeDamage],
    };
    foreach (var character in data.CharacterTable.Values.Where(c => c.IsVisible).DistinctBy(c => c.NameCode))
    {
        var plan = OverloadRecommendation.Plan(character, empty);
        if (plan == null) continue;
        Check(slugs.Add(plan.Slug) && plan.Blocked == null && plan.Slots.Length == 4, "invalid plan " + plan.Slug);
        var actual = plan.Slots.SelectMany(s => s.Effects).Where(id => id != 0).Select(id => catalog[id]).ToArray();
        foreach (var s in plan.Slots)
        {
            var groups = s.Effects.Where(id => id != 0).Select(id => catalog[id].Group).ToArray();
            Check(s.Level == 5 && s.Effects.Length == 3 && s.Effects[0] != 0 &&
                groups.Distinct().Count() == groups.Length, "illegal group or position in " + plan.Slug);
        }
        Check(plan.Targets.Sum(t => t.Count) == actual.Length && actual.All(e => e.Tier == 15) &&
            plan.Targets.All(t => actual.Count(e => e.Group == t.Group) == t.Count), "wrong totals " + plan.Slug);
        Check(actual.Length == 12, "missing lines for " + plan.Slug);
        if (picks.TryGetValue(plan.Slug, out var extra))
        {
            int[] expected = [100100, 100100, 100100, 100100, 100400, 100400, 100400, 100400, .. extra];
            Check(actual.Select(e => e.Group).Order().SequenceEqual(expected.Order()), "wrong character-page pick for " + plan.Slug);
        }
    }
    Check(slugs.Count == 208 && slugs.IsSupersetOf(picks.Keys), "incomplete snapshot");
    Check(OverloadRecommendation.Plan(data.CharacterTable.Values.First(c => c.NameCode == 3015),empty) == null, "Sakura variant borrowed a recommendation");
    Check(OverloadRecommendation.Plan(data.CharacterTable[301707],empty)!.Targets.Select(t=>t.Count).SequenceEqual(new[]{4,4,1,3}), "wrong Anis");
    return Task.CompletedTask;
});

await Run("Quiry Blind Rudolph matches 4/4/2/2, honors locked positions and round trips actual equipment", async () =>
{
    Reset(3110701,0);
    var user = Current();
    user.Characters[0].Tid = 203401;
    GearView View() => OverloadEditor.Read(user,1001);
    var start = View();
    Check(start.Slots.Count(s => s.Tid == 0) == 3 && start.Slots[0].Rarity == "T7", "preview overwrote current gear");
    var plan = start.Recommendation!;
    var tally = plan.Slots.SelectMany(s => s.Effects).Order().ToArray();
    Check(plan.Slug == "quiry-blind-rudolph" && tally.Length == 12 &&
        tally.Count(id => id == 7000515) == 4 && tally.Count(id => id == 7000815) == 4 &&
        tally.Count(id => id == 7000715) == 2 && tally.Count(id => id == 7001215) == 2, "wrong Quiry build");
    var invalid = plan.Slots.Select(c => c.Slot == 2 ? c with {Level=4} : c).ToArray();
    try { OverloadEditor.Save(user,1001,new(start.Revision,invalid,true)); throw new Exception("altered preview accepted"); }
    catch (BadHttpRequestException e) { Check(e.StatusCode == 409 && View().Revision == start.Revision,"unexpected change"); }

    var view = OverloadEditor.Save(user,1001,new(start.Revision,plan.Slots,true));
    Check(view.Slots.All(s => s.Overload && s.Level == 5) && user.Items.Single(i=>i.Isn==101).Csn == 0, "incorrect replacement");
    Persisted();
    var inventory = await Send("get",new ReqGetInventoryData(),ResGetInventoryData.Parser);
    Check(inventory.Awakenings.SelectMany(a => new[]{a.Option.Option1Id,a.Option.Option2Id,a.Option.Option3Id}).Order()
        .SequenceEqual(tally),"inventory missing recommended effects");
    user = Current();
    var option = user.EquipmentAwakenings.Single(a=>a.Isn==user.Items.Single(i=>i.Csn==1001 && i.Position==3).Isn).Option;
    option.Option3Id = 7000702;
    option.Option3Lock = true;
    view = View();
    Check(view.Recommendation!.Slots[3].Effects[2]==7000702, "move or upgrade of lock");
    var applied = OverloadEditor.Save(user,1001,new(view.Revision,view.Recommendation.Slots,true));
    Check(applied.Slots[3].Effects[2]==7000702 && applied.Slots[3].Locked[2] && user.EquipmentAwakenings.Count == 4, "lost lock");
    user.EquipmentAwakenings.Single(a=>a.Option.Option3Lock).Option.Option3Id = 7001315;
    Check(View().Recommendation is { Blocked:not null, Slots.Length:0 }, "incompatible lock ignored");
});

await Run("OL preview permits only in-piece permutations, persists the exact order and protects gaps and locks", () =>
{
    Reset(3110701,0);
    var user = Current();
    user.Characters[0].Tid = 203401;
    GearView View() => OverloadEditor.Read(user,1001);
    GearChoice[] Plan(GearView v) => v.Recommendation!.Slots;
    var start = View();
    var slots = Plan(start).Select(c=> c with {Effects = c.Effects.Reverse().ToArray()}).ToArray();
    void Reject(GearView original, GearChoice[] bad)
    {
        var snapshot = Snapshot();
        try { OverloadEditor.Save(user,1001,new(original.Revision,bad,true)); throw new Exception("illegal permutation"); }
        catch (BadHttpRequestException ex) { Check(ex.StatusCode == 409 && Snapshot() == snapshot, "changed inventory"); }
    }
    // The totals are still correct when the two accessories trade effects, but the pieces are wrong.
    var swapped = slots.Select(c => c with {Effects=c.Effects.Select(id => id switch {
        7000715 => 7001215, 7001215 => 7000715, _ => id }).ToArray()}).ToArray();
    Reject(start,swapped);
    var changedTier = slots.Select(c => c with {Effects=c.Effects.Select(id=>id==7000815 ? 7000814 : id).ToArray()}).ToArray();
    Reject(start,changedTier);
    OverloadEditor.Save(user,1001,new(start.Revision,slots,true));
    Persisted();
    user = Current();
    var saved = View();
    Check(slots.All(c => c.Effects.SequenceEqual(saved.Slots[c.Slot].Effects) &&
        c.Effects.SequenceEqual(Plan(saved)[c.Slot].Effects)), "applied order changed on reload");
    var head = user.Items.Single(i=>i.Csn==1001 && i.Position==0);
    user.EquipmentAwakenings.Single(a=>a.Isn==head.Isn).Option.Option1Lock=true;
    var locked = View();
    var invalid = Plan(locked).ToArray();
    invalid[0] = invalid[0] with { Effects = invalid[0].Effects.Reverse().ToArray() };
    Reject(locked,invalid);
    var reordered = Plan(locked).ToArray();
    var ids = reordered[0].Effects;
    reordered[0] = reordered[0] with { Effects = [ids[0],ids[2],ids[1]] };
    var updated = OverloadEditor.Save(user,1001,new(locked.Revision,reordered,true));
    Check(updated.Slots[0].Locked[0] && updated.Slots[0].Effects.SequenceEqual(reordered[0].Effects), "lock changed on shuffle");
    // All character picks now fill 12 rows. Exercise gap protection with a synthetic preview.
    var matches = typeof(OverloadRecommendation).GetMethod("MatchesPreview", BindingFlags.Static | BindingFlags.NonPublic)!
        .CreateDelegate<Func<GearChoice, GearChoice, EpinelPS.Services.GearSlot, bool>>();
    var piece = start.Slots[0];
    var sparse = new GearChoice(0, 5, [7000515, 7000815, 0]);
    Check(matches(sparse with { Effects = [7000815, 7000515, 0] }, sparse, piece), "valid sparse permutation rejected");
    Check(!matches(sparse with { Effects = [7000515, 0, 7000815] }, sparse, piece), "gap moved on shuffle");
    return Task.CompletedTask;
});

await Run("admin gear page renders and enforces authentication, CSRF and revision checks", async () =>
{
    Reset(3110701,0);
    Current().Characters[0].Tid = 203401;
    Current().Characters[1].Tid = data.CharacterTable.Values.First(x => x.NameCode == 3015).Id;
    await OverloadHttpChecks.Run((CoreInfo)dbProperty.GetValue(null)!);
});

if (failures.Count > 0) throw new Exception($"FAIL: {string.Join("; ", failures)}");
Console.WriteLine($"PASS: {passed} equipment scenarios");

void Reset(int tid, int position, int count = 1)
{
    var user = new User
    {
        ID = 990001, LastReset = DateTime.UtcNow, LastWeeklyReset = DateTime.UtcNow,
        Characters = [new CharacterModel { Csn = 1001 }, new CharacterModel { Csn = 1002 }],
        Items =
        [
            new DbItemData { Isn = 101, ItemType = tid, Count = 1, Csn = 1001, Position = position, Corp = 2 },
            new DbItemData { Isn = 202, ItemType = tid, Count = count, Corp = 7, Level = 3, Exp = 800 },
            new DbItemData { Isn = 303, ItemType = tid, Count = 1, Csn = 1002, Position = position }
        ]
    };
    dbProperty.SetValue(null, new CoreInfo { DbVersion = 5, BondRewardLevelsMigrated = true, Users = [user] });
    save.Invoke(null, null);
}
string Snapshot() => JsonConvert.SerializeObject(Current());
Dictionary<long, NetUserItemData> ClientInventory() => Current().Items.Select(NetUtils.ToNet).ToDictionary(i => i.Isn);
void Apply(Dictionary<long, NetUserItemData> client, ResWearEquipment response)
{
    foreach (var item in response.Items) client[item.Isn] = item.Clone();
}
void Persisted()
{
    string expected = Snapshot();
    reload.Invoke(null, null);
    Check(Snapshot() == expected, "server equipment did not survive save/reload");
}
void PrepareRoll()
{
    Reset(3111001, 0);
    var user = Current();
    user.EquipmentAwakenings.Add(new EquipmentAwakeningData
    {
        Isn = 202, Option = new NetEquipmentAwakeningOption { Option1Id = chargeEffect, Option2Id = critEffect }
    });
    user.Items.Add(new DbItemData { Isn = 404, ItemType = module, Count = 10 });
    user.Items.Add(new DbItemData { Isn = 505, ItemType = key, Count = 100 });
}
void PrepareLockedHelmet()
{
    PrepareRoll();
    var state = (CoreInfo)dbProperty.GetValue(null)!;
    state.ValueResetTierRates = new decimal[ValueResetTiers.Count];
    state.ValueResetTierRates[7] = 100;
    Current().EquipmentAwakenings.Single().Option = new NetEquipmentAwakeningOption
    {
        Option1Id = critChance14, Option1Lock = true, Option2Id = attack15, Option2Lock = true,
        Option3Id = element3, Option3Lock = true
    };
    save.Invoke(null, null);
}
Task<ResAwakeningUnlockOption> Unlock(int slot, long isn = 202) => Send("equipment/unlockoption",
    new ReqAwakeningUnlockOption { Isn = isn, Slot = slot }, ResAwakeningUnlockOption.Parser);
Task<ResGetAwakeningDetail> Detail() => Send("equipment/getawakeningdetail",
    new ReqGetAwakeningDetail { Isn = 202 }, ResGetAwakeningDetail.Parser);
Task<ResAwakeningResetOption> ChangeEffects(LockRequest third = LockRequest.NoReserve) => Send("equipment/resetoption",
    new ReqAwakeningResetOption { Isn = 202, Slot3 = third }, ResAwakeningResetOption.Parser);
Task<ResAwakeningUpgradeOption> ResetValues() => Send("equipment/upgradeoption",
    new ReqAwakeningUpgradeOption { Isn = 202 }, ResAwakeningUpgradeOption.Parser);
int Balance(int tid) => Current().Items.Where(x => x.ItemType == tid).Sum(x => x.Count);
Task<ResAwakeningChangeOption> Choose(bool accept) => Send("equipment/changeoption",
    new ReqAwakeningChangeOption { Isn = 202, IsChanged = accept }, ResAwakeningChangeOption.Parser);
async Task<(NetEquipmentAwakeningOption Option, IList<NetUserItemData> Items)> RollSecond(bool valuesOnly)
{
    if (valuesOnly)
    {
        var r = await Send("equipment/upgradeoption", new ReqAwakeningUpgradeOption { Isn = 202, Slot2 = LockRequest.ReserveDisposableLock },
            ResAwakeningUpgradeOption.Parser);
        return (r.ResetOption, r.Items);
    }
    var reset = await Send("equipment/resetoption", new ReqAwakeningResetOption { Isn = 202, Slot2 = LockRequest.ReserveDisposableLock },
        ResAwakeningResetOption.Parser);
    return (reset.ResetOption, reset.Items);
}

Task<ResWearEquipment> Wear(long isn, long csn = 1001) => Send("wearequipment",
    new ReqWearEquipment { Isn = isn, Csn = csn }, ResWearEquipment.Parser);
async Task<T> Send<T>(string operation, IMessage request, MessageParser<T> parser) where T : IMessage<T>
{
    var context = new DefaultHttpContext { RequestServices = services };
    context.Items["UserID"] = 990001UL;
    context.Request.Path = "/v1/inventory/" + operation;
    context.Request.Body = new MemoryStream(request.ToByteArray());
    context.Response.Body = new MemoryStream();
    await LobbyHandler.DispatchSingle(context);
    return parser.ParseFrom(((MemoryStream)context.Response.Body).ToArray());
}
void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
async Task Run(string name, Func<Task> check)
{
    try { await check(); passed++; Console.WriteLine($"PASS: {name}"); }
    catch (Exception e) { failures.Add($"{name}: {e.Message}"); Console.WriteLine($"FAIL: {name}: {e.Message}"); }
}

sealed class BandTicket(int ticket, bool upper) : Random
{
    public override int Next(int maxValue) => ticket;
    public override int Next(int minValue, int maxValue) => upper ? maxValue - 1 : minValue;
}
