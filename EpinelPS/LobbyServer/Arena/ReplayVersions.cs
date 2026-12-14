using System.Runtime.CompilerServices;
using EpinelPS.Database;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Arena;

// Only in memory for the authenticated local player. Never retain the request or device identifiers.
internal sealed record ReplayVersions(string? ReportedClient, string? ReportedStatic, string? ReportedPack,
    string ConfigClient, string ConfigStatic)
{
    private static readonly ConditionalWeakTable<User, ReplayVersions> Reports = new();

    private static string? Safe(string? value) => value is { Length: > 0 and <= 96 } &&
        value.Any(char.IsAsciiDigit) && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '/' or '-' or '_')
        ? value : null;

    internal static ReplayVersions From(NetDeviceInfo? device, NetTLogDeviceInfo? log) => new(
        Safe(device?.ClientVersion) ?? Safe(log?.ClientVersion),
        Safe(device?.StaticDataVersion) ?? Safe(log?.StaticDataVersion),
        Safe(log?.DataPackVersion), GameConfig.Root.TargetVersion, GameConfig.Root.StaticDataMpk.Version);

    internal static void Observe(User player, ReqAuthIntl request) =>
        Reports.AddOrUpdate(player, From(request.DeviceInfo, request.TlogDeviceInfo));

    internal static ReplayVersions For(User player) =>
        Reports.TryGetValue(player, out var versions) ? versions : From(null, null);

    internal string Client => ReportedClient ?? ConfigClient;
    internal string Static => ReportedStatic ?? ConfigStatic;
    internal string Revision => Static[(Static.LastIndexOf('/') + 1)..];
    internal string Pack => ReportedPack ?? Revision;
    internal string Resolve(string field) => field switch
    {
        "ClientVersion" => Client,
        "StaticVersion" => Static,
        "PackVersion" => Pack,
        "StaticRevision" => Revision,
        "ConfigClient" => ConfigClient,
        "ConfigStatic" => ConfigStatic,
        _ => throw new InvalidDataException("Unknown replay version")
    };
}

// Compare a single formerly empty string against the same baseline. This protocol is
// not documented: an explicit version error rules out a candidate, silence proves nothing.
internal sealed record ReplayVersionCheck(int Step = 0, bool Finished = false)
{
    private static readonly (int Slot, string Value)[] Cases = [
        (4, "PackVersion"), (7, "PackVersion"),
        (4, "ClientVersion"), (7, "ClientVersion"),
        (4, "StaticVersion"), (7, "StaticVersion")
    ];
    internal int Count => Cases.Length;
    private (int Slot, string Value) Current => Cases[Step];
    internal string Label => $"#{Current.Slot}={Current.Value}";
    internal string Order => Wrap(TransporterFieldCheck.BasePrefix);
    internal string Wrap(string inner)
    {
        var (slot, value) = Current;
        return $"StaticVersion,ClientVersion,Round,{(slot == 4 ? value : "EmptyString")},Transporter({inner}),EmptyArray,{(slot == 7 ? value : "EmptyString")},Units,Duration";
    }

    internal ReplayVersionCheck? Advance(string text, ReplayVersions versions)
    {
        if (Finished || !VersionRejected(text)) return null;
        // Two labels can resolve to the same bytes (e.g. pack and static version).
        int next = Step + 1;
        while (next < Count && Cases.Take(next).Any(c => c.Slot == Cases[next].Slot &&
               versions.Resolve(c.Value) == versions.Resolve(Cases[next].Value))) next++;
        return next >= Count ? this with { Finished = true } : new(next);
    }

    internal static bool VersionRejected(string text)
    {
        const string failure = "[ERR] 리플레이 버전 오류";
        const string check = "NK.Spot.ReplayManagement:CheckReplayData(NKSpotDataTransporter)";
        const string cancel = "SceneUnit Canceled at : EnterSpotFromChampionArenaReplayUnit";
        int a = text.IndexOf(failure, StringComparison.Ordinal);
        int b = text.IndexOf(check, StringComparison.Ordinal);
        int c = text.IndexOf(cancel, StringComparison.Ordinal);
        return a >= 0 && b > a && c > b && c - a < 8192 &&
            a == text.LastIndexOf(failure, StringComparison.Ordinal) &&
            b == text.LastIndexOf(check, StringComparison.Ordinal) &&
            c == text.LastIndexOf(cancel, StringComparison.Ordinal) &&
            !text.Contains("MessagePackSerializationException") && !text.Contains("InvalidOperationException:");
    }
}
