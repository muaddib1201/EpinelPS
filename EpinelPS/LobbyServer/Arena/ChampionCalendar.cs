using EpinelPS.Utils;
using Google.Protobuf.WellKnownTypes;
using PhaseType = ChampionArenaScheduleType;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    private static readonly DateTime FirstCalendarCup = new(2026, 12, 17, 2, 0, 0, DateTimeKind.Utc);
    private readonly record struct CupWindow(DateTime Anchor)
    {
        public DateTime Start => Anchor.AddHours(Math.Clamp(GameConfig.Root.ChampionOpeningDelayHours?
            .GetValueOrDefault(Anchor.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) ?? 0, 0, 48));
        public DateTime End => Anchor.AddHours(253);
        public CupWindow Next => new(Anchor.AddDays(14));
        public NetChampionArenaSchedule Schedule => Calendar(PhaseType.Season, Start, End);
    }

    private static CupWindow Window(DateTime utc) =>
        new(FirstCalendarCup.AddDays(14 * Math.Max(0, (utc - FirstCalendarCup).Days / 14)));

    // EndUtc closes reward collection. Keep the final bracket available until
    // the following season actually opens, including any maintenance delay.
    private static DateTime ResultsEnd(ChampionSeason cup) =>
        cup.CalendarAnchorUtc is { } anchor ? new CupWindow(anchor).Next.Start : cup.EndUtc;

    // Published UTC+8 cheer windows: D+2/3/4/6/7/9 23:00 through next day 20:59.
    // Local defaults for unlisted phases: one hour each for combat and results,
    // two hours between roster lock and the first cheer after a knockout roster edit.
    private static int CalendarHour(int key) => key switch
    {
        72 => 55, 78 => 57, 96 => 59,
        100 => 61, 116 => 83, 117 => 84,
        124 => 85, 140 => 107, 141 => 108,
        148 => 109, 164 => 131, 165 => 132,
        168 => 133, 186 => 155,
        190 => 157, 206 => 179, 207 => 180,
        216 => 181, 240 => 203, 241 => 204,
        264 => 205, 288 => 227,
        294 => 229, 312 => 251, 313 => 252,
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };

    private static bool SwitchLegacy(ChampionSeason cup, DateTime utc) =>
        cup.CalendarAnchorUtc == null && cup.Settled && cup.StartUtc < FirstCalendarCup && utc >= Window(utc).Start;

    // Run inside ArenaTransaction, after accrual and before any special points reset.
    private void AdvanceCalendar(DateTime at)
    {
        if (at < FirstCalendarCup) return;
        var window = Window(at);
        if (World.Championship is { } previous)
        {
            AdvanceChampionship(World, at);
            if (at < previous.EndUtc && !SwitchLegacy(previous, at)) return;
            MailUnclaimedCheers(at < previous.EndUtc ? at : previous.EndUtc);
            if (at < ResultsEnd(previous) && previous.CalendarAnchorUtc != null) return;
            World.Championship = null;
        }
        if (at < window.Start || at >= window.End) return;
        World.Championship = SeedChampionship(window.Start, window.End, window.Anchor);
        AdvanceChampionship(World, at);
    }

    private static ResGetChampionArena Intermission(DateTime utc)
    {
        var window = Window(utc);
        var next = utc < window.Start ? window : window.Next;
        var badge = new NetChampionArenaBadgeData
        {
            ChampionArenaContentsState = ChampionArenaContentsState.SeasonClosed,
            Schedule = new(), NextSchedule = next.Schedule,
            CurrentOrLastSeasonStartAt = Timestamp.FromDateTime(next.Anchor.AddDays(-14))
        };
        return new() { ChampionArenaContentsState = badge.ChampionArenaContentsState,
            Schedule = badge.Schedule.Clone(), BadgeData = badge };
    }
}
