using System.Buffers.Binary;
using System.Net;
using System.Text;
using EpinelPS.Utils;

namespace EpinelPS.LobbyServer.Arena;

// One explicit local compatibility trial. Never persist experimental bytes in the save.
internal sealed class ChampionReplayTrial
{
    private static volatile ChampionReplayTrial? active;
    private readonly Guid token = Guid.NewGuid();
    private readonly DateTime until = DateTime.UtcNow.AddHours(2);
    private readonly string match;
    private readonly int round;
    private readonly bool redWon;
    private readonly string url;
    private readonly byte[] payload;
    private int downloads;

    private ChampionReplayTrial(CupReplayPage page, Uri origin)
    {
        match = page.MatchId;
        round = page.Battle.Round;
        redWon = page.OriginalRedWon;
        url = new Uri(origin, $"/champion-recordings/{token:N}").AbsoluteUri;
        payload = Encode(page.Battle);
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
        Current is { } t && t.match == id && t.round == number ? Volatile.Read(ref t.downloads) : null;

    public static NetChampionArenaReplay Attach(ChampionMatch m, NetChampionArenaReplay row)
    {
        if (Current is { } t && t.round == row.Round && t.match == Convert.ToHexString(m.Id)
            && t.redWon == (row.WinnerUsn == m.Red))
        {
            row.DownloadUrl = t.url;
            row.ClientVersion = GameConfig.Root.TargetVersion;
            Logging.WriteLine($"[ChampionReplay] offered match={t.match} round={t.round}");
        }
        return row;
    }

    public static byte[]? Fetch(Guid key)
    {
        if (Current is not { } t || t.token != key) return null;
        Interlocked.Increment(ref t.downloads);
        Logging.WriteLine($"[ChampionReplay] GET match={t.match} round={t.round} bytes={t.payload.Length}");
        return t.payload;
    }

    // Candidate MessagePack map. Field names/layout still require client verification.
    // Fixed integer tuples keep event order and omit all account/profile metadata.
    private static byte[] Encode(CupReplay f)
    {
        using var stream = new MemoryStream();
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
        return stream.ToArray();
    }
}
