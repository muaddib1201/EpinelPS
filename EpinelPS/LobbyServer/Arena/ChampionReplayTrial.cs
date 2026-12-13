using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Text;
using EpinelPS.Utils;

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

    public static NetChampionArenaReplay Attach(ChampionMatch m, NetChampionArenaReplay row)
    {
        if (Current is { } t && row.Round is >= 1 and <= 5 && t.match == Convert.ToHexString(m.Id))
        {
            row.DownloadUrl = new Uri(t.origin, $"/champion-recordings/{t.tokens[row.Round - 1]:N}").AbsoluteUri;
            row.ClientVersion = GameConfig.Root.TargetVersion;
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
        return Encode(page.Battle);
    }

    // Candidate MessagePack map. Field names/layout still require client verification.
    // Fixed integer tuples keep event order and omit all account/profile metadata.
    private static byte[] Encode(CupReplay f)
    {
        // The client calls UnZipData before deserialization. Compress the file itself,
        // independently of HTTP content negotiation, and finish the stream before reading.
        using var output = new MemoryStream();
        using (var compressor = new DeflateStream(output, CompressionLevel.Fastest, leaveOpen: true))
            WritePayload(compressor, f);
        return output.ToArray();
    }

    private static void WritePayload(Stream stream, CupReplay f)
    {
        void Tag(byte b) => stream.WriteByte(b);
        void Key(string key)
        {
            Tag(checked((byte)(0xa0 + key.Length)));
            stream.Write(Encoding.ASCII.GetBytes(key));
        }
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
        Tag(0x87);
        Key("Round"); Number(f.Round);
        Key("Level"); Number(f.Level);
        Key("Seed"); Tag(0xce); Word(f.Seed);
        Key("Duration"); Number(f.Duration);
        Key("IsRedWin"); Tag(f.RedWon ? (byte)0xc3 : (byte)0xc2);
        Key("Units"); Tag(0xdd); Word((uint)f.Units.Length);
        foreach (var u in f.Units)
        {
            Tag(0x9a);
            Number(u.Tid); Number(u.Costume); Number(u.Power); Number(u.Burst); Number(u.Hp);
            Number(u.Attack); Number(u.Defense); Number(u.Skill1); Number(u.Skill2); Number(u.Ultimate);
        }
        Key("Events"); Tag(0xdd); Word((uint)f.Events.Count);
        foreach (var e in f.Events)
        {
            Tag(0x95);
            Number(e.Ms); Number((int)e.Kind); Number(e.Source); Number(e.Target); Number(e.Amount);
        }
    }
}
