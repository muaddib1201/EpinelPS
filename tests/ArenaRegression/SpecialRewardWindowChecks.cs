using EpinelPS;
using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using Google.Protobuf;
using Google.Protobuf.WellKnownTypes;
using Microsoft.EntityFrameworkCore;
using Newtonsoft.Json;

// Season points run on across claims, so the reward window has to show what was earned since the claim before.
internal static class SpecialRewardWindowChecks
{
    internal static async Task Run(Func<string, Func<Task>, Task> test,
        Func<ulong, string, IMessage, string?, Task<HttpResponseMessage>> send, ArenaClock clock, string save)
    {
        const ulong id = 10_100_001;
        var stateProperty = typeof(User).Assembly.GetType("EpinelPS.Database.JsonDb")!.GetProperty("Instance")!;
        var original = (CoreInfo)stateProperty.GetValue(null)!;
        var template = original.Users.First(u => u.ManagedNpc != null && u.Characters.Count >= 15 && u.UserTeams.ContainsKey(12));
        // The only entrant holds rank one, so every fixture earns at the top tier's rate.
        var rate = GameData.Instance.ArenaTimeRewards[101001].TimeStackReward.Single(r => r.ItemType == RewardType.Point);
        long hourly = (long)(rate.ItemValue / 10000m * 3600 / rate.TimeSec);
        static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }
        async Task<T> Post<T>(string route, IMessage request) where T : IMessage<T>, new()
        {
            using var response = await send(id, "arena/special/" + route, request, null);
            Check(response.IsSuccessStatusCode, route + " returned HTTP " + (int)response.StatusCode);
            return new MessageParser<T>(() => new T()).ParseFrom(await response.Content.ReadAsByteArrayAsync());
        }
        async Task<long> SeasonTotal() => (await Post<ResGetSpecialArena>("get", new ReqGetSpecialArena())).SpecialArenaPoint;
        Task<ResShowSpecialArenaReward> Window() => Post<ResShowSpecialArenaReward>("showreward", new ReqShowSpecialArenaReward());
        Task Claim() => Post<ResObtainSpecialArenaReward>("obtainreward", new ReqObtainSpecialArenaReward());
        static long Waiting(ResShowSpecialArenaReward window)
        {
            Check(window.Reward.Currency.Single().Type == (int)CurrencyType.ArenaChip, "the ticket total is missing");
            Check(window.Reward.Point.Count == 1 && window.Reward.Point[0].Tid == (int)PointType.ArenaSpecialPoint, "the window has no point total");
            return window.Reward.Point[0].Value;
        }
        static string Points(NetSpecialArenaRewardHistory history) => string.Join(", ", history.Logs.Select(l => l.Point));
        async Task Fixture(DateTimeOffset start, Func<Task> body, ArenaWorld? world = null, ArenaPlayer? arena = null)
        {
            var present = clock.Now;
            var viewer = JsonConvert.DeserializeObject<User>(JsonConvert.SerializeObject(template))!;
            viewer.ID = id; viewer.IsBanned = false; viewer.ManagedNpc = null; viewer.Arena = arena;
            var state = new CoreInfo { Arena = world };
            state.Users.Add(viewer);
            using (var db = GameContext.CreateNew())
            {
                db.Users.Add(new GameUser { ID = id, Nickname = "RewardWindow", LastAction = start.UtcDateTime });
                db.SaveChanges();
            }
            stateProperty.SetValue(null, state);
            clock.Now = start;
            try { await SeasonTotal(); await body(); }
            finally
            {
                clock.Now = present;
                stateProperty.SetValue(null, original);
                File.WriteAllText(save, JsonConvert.SerializeObject(original));
                using var db = GameContext.CreateNew();
                db.Users.Where(u => u.ID == id).ExecuteDelete();
            }
        }
        var opening = new DateTimeOffset(2026, 11, 6, 13, 0, 0, TimeSpan.Zero);

        await test("special reward window totals the points earned since the last claim", () => Fixture(opening, async () =>
        {
            Check(Waiting(await Window()) == 0, "a new entrant already has points waiting");
            clock.Now = clock.Now.AddHours(2);
            Check(Waiting(await Window()) == 2 * hourly, "two hours of points are not shown");
            await Claim();
            Check(Waiting(await Window()) == 0, "claimed points are still shown as waiting");
            clock.Now = clock.Now.AddMinutes(30);
            Check(Waiting(await Window()) == hourly / 2, "the window does not start again after a claim");
            Check(await SeasonTotal() == 2 * hourly + hourly / 2, "the reward window changed the season total");
        }));
        await test("special reward records list what each claim earned and add up to the season total", () => Fixture(opening, async () =>
        {
            // The ticket box is full after 24 hours, but points keep coming until the claim.
            foreach (double hours in new[] { 2, 0.5, 30 })
            {
                clock.Now = clock.Now.AddHours(hours);
                await Claim();
            }
            var history = (await Window()).History;
            Check(history.Logs.Select(l => l.Point).SequenceEqual([30 * hourly, hourly / 2, 2 * hourly]), "records show " + Points(history));
            Check(history.Logs.Sum(l => l.Point) == await SeasonTotal(), "records do not add up to the season total");
            var older = (await Post<ResGetSpecialArenaRewardHistory>("getrewardhistory",
                new ReqGetSpecialArenaRewardHistory { LastSeq = history.Logs[0].Seq })).History;
            Check(older.TotalLogCount == 3 && older.Logs.SequenceEqual(history.Logs.Skip(1)), "an older page disagrees with the window");
        }));
        await test("special reward points restart with the season even after overtaking the last claimed total", () => Fixture(opening, async () =>
        {
            clock.Now = clock.Now.AddHours(1);
            await Claim();
            clock.Now = new DateTimeOffset(2026, 11, 21, 20, 0, 0, TimeSpan.Zero); // Two days into the next season.
            Check(await SeasonTotal() == 48 * hourly, "the fixture did not cross the season boundary");
            long waiting = Waiting(await Window());
            Check(waiting == 48 * hourly, $"the new season shows {waiting} points");
            await Claim();
            var history = (await Window()).History;
            Check(history.Logs.Select(l => l.Point).SequenceEqual([48 * hourly, hourly]), "records show " + Points(history));
        }));
        await test("special reward records saved with season totals are shown per claim", () =>
        {
            // Totals and claim times reported by a player, moved back by exactly two seasons.
            (long Total, DateTime At)[] saved =
            [
                (69390, new(2026, 11, 24, 15, 39, 0, DateTimeKind.Utc)), (55058, new(2026, 11, 23, 15, 45, 0, DateTimeKind.Utc)),
                (27769, new(2026, 11, 21, 18, 16, 0, DateTimeKind.Utc)), (14073, new(2026, 11, 20, 19, 27, 0, DateTimeKind.Utc)),
                (12998, new(2026, 11, 20, 17, 39, 0, DateTimeKind.Utc)), (198844, new(2026, 11, 19, 15, 24, 0, DateTimeKind.Utc)),
            ];
            var last = saved[0].At;
            var arena = new ArenaPlayer { RookieJoinedUtc = last, SpecialJoinedUtc = last, SpecialRank = 1, AccruedUtc = last,
                PointScaled = saved[0].Total * 10000m, RewardSequence = saved.Length };
            for (int i = 0; i < saved.Length; i++)
                arena.RewardHistory.Add(new NetSpecialArenaRewardHistoryLog { Seq = saved.Length - i, Tier = 101001, SpecialArenaTicket = 9999, Point = saved[i].Total,
                    AccumulateStartAt = Timestamp.FromDateTime(saved[i].At.AddDays(-1)), AccumulateEndAt = Timestamp.FromDateTime(saved[i].At) }.ToByteArray());
            var world = new ArenaWorld { LastUtc = last, NextDayUtc = last.Date.AddHours(20), Season = 1 };
            return Fixture(new DateTimeOffset(last), async () =>
            {
                clock.Now = clock.Now.AddHours(27);
                var window = await Window();
                Check(window.History.Logs.Select(l => l.Point).SequenceEqual([14332, 27289, 13696, 1075, 12998, 198844]), "records show " + Points(window.History));
                Check(Waiting(window) == 27 * hourly, $"the window shows {Waiting(window)} points");
            }, world, arena);
        });
        await test("special reward window lists fifty claims and the oldest one still shows its own points", () => Fixture(opening, async () =>
        {
            for (int i = 0; i < 55; i++)
            {
                clock.Now = clock.Now.AddHours(1);
                await Claim();
            }
            var history = (await Window()).History;
            Check(history.TotalLogCount == 50 && history.Logs.Count == 50, $"{history.Logs.Count} of {history.TotalLogCount} claims listed");
            Check(history.Logs.All(l => l.Point == hourly), "records show " + Points(history));
        }));
    }
}
