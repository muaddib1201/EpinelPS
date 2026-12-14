using System.Text;

namespace EpinelPS.LobbyServer.Arena;

// Local, opt-in, one step per distinct client result. No background log watcher.
// These values reproduce the last readable prefix, not the original battle state.
internal sealed record TransporterFieldCheck(string Prefix, int Index, bool Compare, string History,
    int UnknownRun = 0, bool Finished = false)
{
    public const int UnknownLimit = 3;
    internal const string BasePrefix =
        "EmptyArray+EmptyArray+EmptyArray+EmptyArray+EmptyMap+ClientVersion+Round+Zero+Zero+Zero+Zero+Zero+False+Zero+False";
    public static readonly TransporterFieldCheck First = new(BasePrefix, 16, false, "");

    public string Order => $"StaticVersion,ClientVersion,Round,EmptyString,Transporter({Prefix}+{(Compare ? "False" : "EmptyString")}),EmptyArray,EmptyString,Units,Duration";

    // Never infer a field type from success alone. Unknown trailing fields may be skipped.
    internal TransporterFieldCheck? Advance(string text)
    {
        if (Finished) return null;
        const string error = "MessagePackSerializationException: Unexpected msgpack code ";
        const string formatter = "MessagePack.Formatters.NK.Spot.SpotDataTransporterFormatter.Deserialize";
        const string scene = "NK.Spot.ReplayManagement:CheckReplayData(NKSpotDataTransporter)";
        int start = text.IndexOf(error, StringComparison.Ordinal);
        if (start < 0)
        {
            // Both wire types reached the same later failure. A skipped tail is
            // possible; keep the previously accepted string without claiming its type.
            if (!ReplayVersionCheck.VersionRejected(text)) return null;
            if (!Compare) return this with { Compare = true };
            string history = History + $" {Index}=?";
            if (UnknownRun + 1 >= UnknownLimit || Index >= ChampionReplayTrial.MaxFields)
                return this with { History = history, UnknownRun = UnknownRun + 1, Finished = true };
            return new(Prefix + "+EmptyString", Index + 1, false, history, UnknownRun + 1);
        }
        if (text.Contains(scene) || text.Contains("InvalidOperationException:") || start != text.LastIndexOf(error, StringComparison.Ordinal) ||
            !text.AsSpan(start + error.Length).StartsWith(Compare ? "194 " : "160 ", StringComparison.Ordinal))
            return null;
        int end = text.IndexOf(formatter, start, StringComparison.Ordinal);
        if (end < 0 || end - start > 4096 ||
            !text.AsSpan(end).Contains("ChampionArenaLogData.GoToReplay", StringComparison.Ordinal)) return null;
        string stack = text[start..end];
        // Restrict results to known reader calls. Never copy client-supplied text to
        // the layout, the admin page or the server log.
        (string reader, string token)[] types =
        [
            ("ReadInt32", "Zero"), ("ReadInt64", "Zero"), ("ReadUInt32", "Zero"), ("ReadUInt64", "Zero"),
            ("ReadSingle", "FloatZero"), ("ReadDouble", "DoubleZero"), ("ReadBoolean", "False"),
            ("ReadMapHeader", "EmptyMap"), ("ReadArrayHeader", "EmptyArray"),
            ("GetStringLengthInBytes", "EmptyString"), ("ReadString", "EmptyString"), ("ReadBytes", "EmptyBinary")
        ];
        foreach (var (reader, token) in types)
        {
            if (!stack.Contains("MessagePackReader." + reader + " (")) continue;
            if (token == (Compare ? "False" : "EmptyString")) return null;
            string history = History + $" {Index}={reader}";
            if (Index >= ChampionReplayTrial.MaxFields)
                return this with { History = history, Finished = true };
            return new(Prefix + "+" + token, Index + 1, false, history);
        }
        return null;
    }
}

// The only input is a bounded suffix of this Windows user's game log. A restart,
// truncation, long gap, missing file or access failure leaves the layout unchanged.
internal sealed record ReplayLogPosition(long Offset, DateTime Created, DateTime Started)
{
    private static readonly string PlayerLog = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow", "com.proximabeta", "NIKKE", "Player.log");

    internal static ReplayLogPosition? Mark() => Mark(PlayerLog);
    internal static ReplayLogPosition? Mark(string path)
    {
        try
        {
            var file = new FileInfo(path);
            return file.Exists ? new(file.Length, file.CreationTimeUtc, DateTime.UtcNow) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    internal string ReadNew() => ReadNew(PlayerLog);
    internal string ReadNew(string path)
    {
        try
        {
            if (DateTime.UtcNow - Started > TimeSpan.FromMinutes(10) || File.GetCreationTimeUtc(path) != Created)
                return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            long added = stream.Length - Offset;
            if (added is <= 0 or > 131072) return "";
            stream.Position = Offset;
            byte[] buffer = new byte[(int)added];
            stream.ReadExactly(buffer);
            return Encoding.UTF8.GetString(buffer);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
}
