using System.IO.Compression;

namespace EpinelPS.Models;

// Local replay v1. Unit indices 0..4 are red, 5..9 blue, in slot order.
// Amount is actual HP lost/restored, absorbed damage, burst step or effect duration (ms).
public enum CupAction : byte
{
    Hit, Critical, Skill, Heal, Shield, Absorb, Revive, Down, Reload, Burst, FullBurst,
    Stun, Taunt, Immune, AttackUp, DefenseUp, Reduction, Immortal, ShieldEnd,
    MaxHp, HpCost, Link, Counter, WeaponChange, WeaponReturn, Stealth, Gauge, Cleanse, Decoy, ActiveSkill, CoverBreak
}

public sealed record CupUnit(int Tid, int Costume, int Power, int Burst, int Hp, int Attack, int Defense,
    int Skill1, int Skill2, int Ultimate);
public readonly record struct CupEvent(int Ms, CupAction Kind, int Source, int Target, int Amount);
public sealed record CupReplay(int Round, int Level, uint Seed, int Duration, bool RedWon, string Reason,
    CupUnit[] Units, List<CupEvent> Events)
{
    public const int ChampionLimitMs = 90_000;
    public int Version { get; init; } = 2;
    // A season has up to 795 rounds. Store the actual event stream once, in the
    // same transaction as the score. Page reads never need to re-run a recorded battle.
    public byte[] Pack()
    {
        using var buffer = new MemoryStream();
        using (var zip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(zip))
        {
            w.Write((byte)Version);
            w.Write(Round); w.Write(Level); w.Write(Seed); w.Write(Duration); w.Write(RedWon); w.Write(Reason);
            foreach (var u in Units)
            {
                w.Write(u.Tid); w.Write(u.Costume); w.Write(u.Power); w.Write(u.Burst);
                w.Write(u.Hp); w.Write(u.Attack); w.Write(u.Defense);
                w.Write(u.Skill1); w.Write(u.Skill2); w.Write(u.Ultimate);
            }
            w.Write(Events.Count);
            int previous = 0;
            foreach (var e in Events)
            {
                w.Write7BitEncodedInt(e.Ms - previous);
                w.Write((byte)e.Kind);
                w.Write((byte)(e.Source * 10 + e.Target));
                w.Write7BitEncodedInt(e.Amount);
                previous = e.Ms;
            }
        }
        return buffer.ToArray();
    }

    public static CupReplay Unpack(byte[] payload)
    {
        using var zip = new GZipStream(new MemoryStream(payload), CompressionMode.Decompress);
        using var r = new BinaryReader(zip);
        int version = r.ReadByte();
        if (version is not (1 or 2)) throw new InvalidDataException("Unknown cup replay version");
        int round = r.ReadInt32(), level = r.ReadInt32();
        uint seed = r.ReadUInt32();
        int duration = r.ReadInt32();
        bool redWon = r.ReadBoolean();
        string reason = r.ReadString();
        var units = new CupUnit[10];
        for (int i = 0; i < units.Length; i++)
            units[i] = new(r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(),
                r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        int count = r.ReadInt32(), ms = 0;
        if (count is < 1 or > 500000 || duration is < 0 or > ChampionLimitMs) throw new InvalidDataException();
        var events = new List<CupEvent>(count);
        for (int i = 0; i < count; i++)
        {
            int delta = r.Read7BitEncodedInt();
            var kind = (CupAction)r.ReadByte();
            int pair = r.ReadByte(), amount = r.Read7BitEncodedInt();
            if (delta < 0 || delta > duration - ms || pair >= 100 || amount < 0 || !Enum.IsDefined(kind))
                throw new InvalidDataException("Invalid cup replay event");
            ms += delta;
            events.Add(new(ms, kind, pair / 10, pair % 10, amount));
        }
        if (zip.ReadByte() != -1) throw new InvalidDataException("Trailing cup replay data");
        return new(round, level, seed, duration, redWon, reason, units, events) { Version = version };
    }
}

public sealed record CupReplayPage(CupReplay Battle, string[] Names, string Red, string Blue,
    bool Preview, bool OriginalRedWon, int Size, int Index, string MatchId);
