using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.Models;
using Google.Protobuf.WellKnownTypes;

namespace EpinelPS.LobbyServer.LobbyUser;

internal static class BirthdayService
{
    internal static bool IsValid(int month, int day) =>
        month is >= 1 and <= 12 && day >= 1 && day <= DateTime.DaysInMonth(2024, month); // 2024 allows Feb 29

    /// <summary>Start of the game day (server reset hour) on the birthday in the given year. Feb 29 falls on Feb 28 otherwise.</summary>
    internal static DateTime DayStartUtc(int year, int month, int day)
    {
        int resetHour = JsonDb.Instance.ResetHourUtcTime;
        var date = new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)), 0, 0, 0, DateTimeKind.Utc);
        // A reset hour of 20 UTC means the day starts at 04:00 UTC+8, i.e. 20:00 UTC on the previous date.
        return date.AddHours(resetHour).AddDays(resetHour >= 12 ? -1 : 0);
    }

    /// <summary>The birthday that is running now or comes next.</summary>
    internal static DateTime NextBirthdayUtc(int month, int day, DateTime nowUtc)
    {
        var start = DayStartUtc(nowUtc.Year, month, day);
        // A day start never lies earlier than the previous date, so this year's or next year's is the one.
        return nowUtc >= start.AddDays(1) ? DayStartUtc(nowUtc.Year + 1, month, day) : start;
    }

    internal static NetUserBirthdayData? ToNet(UserBirthday? birthday, DateTime nowUtc) => birthday == null ? null : new NetUserBirthdayData
    {
        Month = birthday.Month,
        Day = birthday.Day,
        NextBirthdayAt = Timestamp.FromDateTime(NextBirthdayUtc(birthday.Month, birthday.Day, nowUtc)),
        // Local server: the birthday may be changed again at any time.
        ChangeableAt = Timestamp.FromDateTime(new DateTime(Math.Min(birthday.ChangedAt, nowUtc.Ticks), DateTimeKind.Utc)),
    };
}

[GameRequest("/user/birthday/get")]
public class GetBirthday : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        await ReadData<ReqGetBirthday>();
        var user = GetUser();
        DateTime now = RequestUtcNow;
        ResGetBirthday response = new();
        lock (user)
        lock (JsonDb.SaveLock)
            response.Birthday = BirthdayService.ToNet(user.Birthday, now);
        await WriteDataAsync(response);
    }
}

[GameRequest("/user/birthday/set")]
public class SetBirthday : LobbyMessage
{
    protected override async Task HandleAsync()
    {
        var req = await ReadData<ReqSetBirthday>();
        if (!BirthdayService.IsValid(req.Month, req.Day))
            throw new BadHttpRequestException("Invalid birthday", 400);
        var user = GetUser();
        DateTime now = RequestUtcNow;
        var response = MissionProgressDelivery.Apply(user, () =>
        {
            user.Birthday = new UserBirthday { Month = req.Month, Day = req.Day, ChangedAt = now.Ticks };
            return new ResSetBirthday { Birthday = BirthdayService.ToNet(user.Birthday, now) };
        });
        await WriteDataAsync(response);
    }
}
