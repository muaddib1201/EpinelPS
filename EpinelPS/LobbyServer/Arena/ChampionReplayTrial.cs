using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using EpinelPS.Utils;
using EpinelPS.Database;

namespace EpinelPS.LobbyServer.Arena;

// One explicit local compatibility trial. Never persist experimental bytes in the save.
internal sealed class ChampionReplayTrial
{
    private static volatile ChampionReplayTrial? active;
    private readonly Guid[] tokens = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
    private readonly DateTime until = DateTime.UtcNow.AddHours(2);
    private readonly string match;
    private readonly Uri origin;
    private readonly int[] downloads = new int[5];
    private readonly CupReplayPage selected;
    internal const int MaxFields = 128;
    internal const int MaxOrderLength = 4096;
    public const string DefaultOrder = "ClientVersion,Round,Level,Seed,Duration,IsRedWin,Units,Events";
    // A diagnostic candidate only. The client confirmed the container, not its field order.
    private const string Inner = "RedTeam,BlueTeam,Level,Seed,Round,Units,Duration,ClientVersion,StaticVersion";
    private const string Constants = "PackVersion,StaticRevision,ConfigClient,ConfigStatic,ClientVersion,StaticVersion,EmptyString,EmptyArray,EmptyMap,EmptyBinary,Zero,FloatZero,DoubleZero,False,Nil";
    private static bool Valid(string[] fields, string names)
    {
        var repeatable = Constants.Split(',');
        var allowed = names.Split(',');
        var seen = new HashSet<string>();
        return fields.Length is > 0 and <= MaxFields && fields.All(f =>
            repeatable.Contains(f) || (allowed.Contains(f) && seen.Add(f)));
    }

    private ReplayVersions? versions;
    private Layout? lastServed;
    private ReplayLogPosition? logPosition;
    private sealed record Layout(string Order, Guid Revision, TransporterFieldCheck? Scan = null, ReplayVersionCheck? Probe = null)
    {
        public int Hits;
    }
    private readonly Layout[] layouts = Enumerable.Range(0, 5).Select(_ => new Layout(DefaultOrder, Guid.NewGuid())).ToArray();

    public static (string Order, Guid Revision, int Hits, TransporterFieldCheck? Scan, ReplayVersionCheck? Probe, ReplayVersions? Versions, bool Rejected)? Inspect(string id, int round)
    {
        if (Current is not { } t || t.match != id || round is < 1 or > 5) return null;
        lock (t.layouts)
        {
            var layout = t.layouts[round - 1];
            bool rejected = layout == t.lastServed && t.logPosition != null &&
                ReplayVersionCheck.VersionRejected(t.logPosition.ReadNew());
            return (layout.Order, layout.Revision, Volatile.Read(ref layout.Hits), layout.Scan, layout.Probe,
                Volatile.Read(ref t.versions), rejected);
        }
    }

    public static bool Switch(string id, int round, Guid revision, string order, bool scan = false, bool probe = false)
    {
        if (scan && probe) return false;
        var versionCheck = probe ? new ReplayVersionCheck() : null;
        if (versionCheck != null) order = versionCheck.Order;
        var start = scan ? TransporterFieldCheck.First : null;
        if (start != null) order = start.Order;
        if (Current is not { } t || t.match != id || round is < 1 or > 5 || order.Length > MaxOrderLength) return false;
        var fields = order.Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length >= 5 && fields[4].StartsWith("Transporter(", StringComparison.Ordinal) && fields[4].EndsWith(')'))
        {
            var inner = fields[4][12..^1].Split('+', StringSplitOptions.TrimEntries);
            if (!Valid(inner, Inner)) return false;
            fields[4] = "Transporter(" + string.Join("+", inner) + ")";
            var outer = (string[])fields.Clone();
            outer[4] = "Transporter";
            if (!Valid(outer, DefaultOrder + ",StaticVersion,Transporter")) return false;
        }
        else if (!Valid(fields, DefaultOrder + ",StaticVersion")) return false;
        lock (t.layouts)
        {
            if (Current != t || t.layouts[round - 1].Revision != revision) return false;
            Volatile.Write(ref t.layouts[round - 1], new Layout(string.Join(",", fields), Guid.NewGuid(), start, versionCheck));
            return true;
        }
    }

    // Only the next download of this same layout can consume the previous result.
    // Manual edits and intervening downloads of a different round break the chain.
    private Layout ForDownload(int index)
    {
        lock (layouts)
        {
            var layout = layouts[index];
            if (lastServed == layout && logPosition != null)
            {
                var latest = logPosition.ReadNew();
                if (layout.Scan?.Advance(latest) is { } next)
                    layout = new(next.Order, Guid.NewGuid(), next);
                else if (layout.Probe is { } probe && versions != null && probe.Advance(latest, versions) is { } candidate)
                {
                    Logging.WriteLine($"[ChampionReplay] version rejected round={index + 1} revision={layout.Revision} candidate={probe.Label}");
                    layout = new(candidate.Order, Guid.NewGuid(), Probe: candidate);
                }
                if (lastServed != layout) Volatile.Write(ref layouts[index], layout);
            }
            lastServed = layout;
            logPosition = layout.Scan is { Finished: false } || layout.Probe is { Finished: false } ? ReplayLogPosition.Mark() : null;
            if (layout.Probe is { } test)
                Logging.WriteLine($"[ChampionReplay] version case={test.Label} finished={test.Finished} logReady={logPosition != null} round={index + 1} revision={layout.Revision}");
            if (layout.Scan is { } step)
                Logging.WriteLine($"[ChampionReplay] field={step.Index} compare={step.Compare} finished={step.Finished} logReady={logPosition != null} round={index + 1} revision={layout.Revision} history={step.History}");
            return layout;
        }
    }

    private ChampionReplayTrial(CupReplayPage page, Uri origin)
    {
        match = page.MatchId;
        selected = page;
        this.origin = origin;
    }

    public static bool Local(ConnectionInfo c) => c.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote)
        && c.LocalIpAddress is { } local && IPAddress.IsLoopback(local);

    public static bool Start(CupReplayPage page, HttpRequest request)
    {
        var c = request.HttpContext.Connection;
        if (!Local(c) || page.Battle.RedWon != page.OriginalRedWon) return false;
        var origin = new UriBuilder(request.Scheme, c.LocalIpAddress!.ToString(), c.LocalPort).Uri;
        active = new(page, origin);
        return true;
    }

    private static ChampionReplayTrial? Current => active is { } t && t.until > DateTime.UtcNow ? t : null;

    public static int? Downloads(string id, int number) =>
        Current is { } t && t.match == id && number is >= 1 and <= 5 ? Volatile.Read(ref t.downloads[number - 1]) : null;

    public static NetChampionArenaReplay Attach(User player, ChampionMatch m, NetChampionArenaReplay row)
    {
        if (Current is { } t && row.Round is >= 1 and <= 5 && t.match == Convert.ToHexString(m.Id))
        {
            row.DownloadUrl = new Uri(t.origin, $"/champion-recordings/{t.tokens[row.Round - 1]:N}").AbsoluteUri;
            // Pin once so the report and every retry encode the same versions.
            var reported = ReplayVersions.For(player);
            var pinned = Interlocked.CompareExchange(ref t.versions, reported, null) ?? reported;
            row.ClientVersion = pinned.Client;
            Logging.WriteLine($"[ChampionReplay] offered match={t.match} round={row.Round} origin={t.origin} version={row.ClientVersion}");
        }
        return row;
    }

    public static byte[]? Fetch(Guid key)
    {
        if (Current is not { } t) return null;
        int index = Array.IndexOf(t.tokens, key);
        if (index < 0) return null;
        int round = index + 1;
        Interlocked.Increment(ref t.downloads[index]);
        Logging.WriteLine($"[ChampionReplay] GET match={t.match} round={round}");
        var page = round == t.selected.Battle.Round ? t.selected : ArenaService.ReadCupReplay(t.match, round);
        if (page == null || page.Battle.RedWon != page.OriginalRedWon)
        {
            Logging.WriteLine($"[ChampionReplay] unavailable or different outcome round={round}");
            return null;
        }
        var layout = t.ForDownload(index);
        var bytes = Encode(page.Battle, layout.Order, t.versions ?? ReplayVersions.From(null, null));
        int hit = Interlocked.Increment(ref layout.Hits);
        Logging.WriteLine($"[ChampionReplay] encoded round={round} revision={layout.Revision} hit={hit} order={layout.Order} bytes={bytes.Length}");
        return bytes;
    }

    // Candidate MessagePack array. Field names/layout still require client verification.
    // Fixed integer tuples keep event order and omit all account/profile metadata.
    private static byte[] Encode(CupReplay f, string order, ReplayVersions versions)
    {
        // The client calls UnZipData before deserialization. Compress the file itself,
        // independently of HTTP content negotiation, and finish the stream before reading.
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            WritePayload(compressor, f, order, versions);
        return output.ToArray();
    }

    private static void WritePayload(Stream stream, CupReplay f, string order, ReplayVersions versions)
    {
        void Tag(byte b) => stream.WriteByte(b);
        void Word(uint n)
        {
            Span<byte> bytes = stackalloc byte[4];
            BinaryPrimitives.WriteUInt32BigEndian(bytes, n);
            stream.Write(bytes);
        }
        void Number(int n)
        {
            if (n is >= 0 and <= 127) Tag((byte)n);
            else { Tag(0xd2); Word(unchecked((uint)n)); }
        }
        void Text(string value)
        {
            var utf8 = System.Text.Encoding.UTF8.GetBytes(value);
            if (utf8.Length < 32) Tag((byte)(0xa0 + utf8.Length));
            else if (utf8.Length < 256) { Tag(0xd9); Tag((byte)utf8.Length); }
            else { Tag(0xdb); Word((uint)utf8.Length); }
            stream.Write(utf8);
        }
        void WriteArray(string[] fields)
        {
            // fixarray has a four-bit length. Longer orders use array16 with a big-endian count.
            if (fields.Length <= 15) Tag((byte)(0x90 | fields.Length));
            else
            {
                Tag(0xdc);
                Span<byte> count = stackalloc byte[2];
                BinaryPrimitives.WriteUInt16BigEndian(count, checked((ushort)fields.Length));
                stream.Write(count);
            }
            foreach (var field in fields) WriteField(field);
        }
        void WriteField(string field)
        {
            switch (field)
            {
                // The formatter reads a string first. Its meaning remains unverified.
                case "ClientVersion" or "StaticVersion" or "PackVersion" or "StaticRevision" or "ConfigClient" or "ConfigStatic":
                    Text(versions.Resolve(field)); break;
                case "EmptyString": Text(""); break;
                case "EmptyArray": Tag(0x90); break;
                case "EmptyMap": Tag(0x80); break;
                case "EmptyBinary": Tag(0xc4); Tag(0); break;
                case "Zero": Number(0); break;
                case "FloatZero": Tag(0xca); Word(0); break;
                case "DoubleZero": Tag(0xcb); Word(0); Word(0); break;
                case "False": Tag(0xc2); break;
                case "Nil": Tag(0xc0); break;
                case "Round": Number(f.Round); break;
                case "Level": Number(f.Level); break;
                case "Seed": Tag(0xce); Word(f.Seed); break;
                case "Duration": Number(f.Duration); break;
                case "IsRedWin": Tag(f.RedWon ? (byte)0xc3 : (byte)0xc2); break;
                case var slot when slot.StartsWith("Transporter(", StringComparison.Ordinal):
                    WriteArray(slot[12..^1].Split('+'));
                    break;
                case "RedTeam":
                case "BlueTeam":
                case "Units":
                    int offset = field == "BlueTeam" ? 5 : 0;
                    int count = field == "Units" ? f.Units.Length : 5;
                    Tag(0xdd); Word((uint)count);
                    foreach (var u in f.Units.Skip(offset).Take(count))
                    {
                        Tag(0x9a);
                        Number(u.Tid); Number(u.Costume); Number(u.Power); Number(u.Burst); Number(u.Hp);
                        Number(u.Attack); Number(u.Defense); Number(u.Skill1); Number(u.Skill2); Number(u.Ultimate);
                    }
                    break;
                case "Events":
                    Tag(0xdd); Word((uint)f.Events.Count);
                    foreach (var e in f.Events)
                    {
                        Tag(0x95);
                        Number(e.Ms); Number((int)e.Kind); Number(e.Source); Number(e.Target); Number(e.Amount);
                    }
                    break;
                default: throw new InvalidDataException("Unknown replay field");
            }
        }
        WriteArray(order.Split(','));
    }
}
