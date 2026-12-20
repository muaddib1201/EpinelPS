using EpinelPS.Data;
using EpinelPS.Database;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    // Resolve inside the save lock, then decode/simulate and look up names outside it.
    // Old rounds deliberately have no recording. A new simulation is read-only and explicitly labelled.
    internal static CupReplayPage? ReadCupReplay(string matchId, int round)
    {
        ChampionMatch match;
        ChampionRound result;
        ChampionLineup a, b;
        string red, blue;
        int level, rules;
        lock (JsonDb.SaveLock)
        {
            var cup = JsonDb.Instance.Arena?.Championship;
            if (cup == null || matchId.Length != 32 || round < 1 || round > cup.TeamCount ||
                cup.Matches.Find(m => m.Winner != 0 && Convert.ToHexString(m.Id).Equals(matchId, StringComparison.OrdinalIgnoreCase)) is not { } m ||
                m.Rounds.Find(r => r.Round == round) is not { } r) return null;
            match = m;
            result = r;
            level = cup.Level;
            rules = cup.Rules;
            var left = Seed(cup, m.Red);
            var right = Seed(cup, m.Blue);
            a = Lineup(left, StageFor(m));
            b = Lineup(right, StageFor(m));
            red = NetWholeUserData.Parser.ParseFrom(left.Profile).Nickname;
            blue = NetWholeUserData.Parser.ParseFrom(right.Profile).Nickname;
        }
        bool won = result.Winner == match.Red;
        var fight = result.Recording == null
            ? ChampionBattle.Run(match.Id, round, level, a, b, null, rules)
            : CupReplay.Unpack(result.Recording);
        if (fight.Round != round || (result.Recording != null && fight.RedWon != won))
            throw new InvalidDataException("Replay disagrees with stored result");
        string Name(CupUnit unit)
        {
            string? key = GameData.Instance.CharacterTable.GetValueOrDefault(unit.Tid)?.NameLocalkey;
            var name = LocaleNameResolver.Resolve(key, "zh");
            return string.IsNullOrWhiteSpace(name) || name == key ? $"#{unit.Tid}" : name;
        }
        return new(fight, fight.Units.Select(Name).ToArray(), red, blue,
            result.Recording == null, won, match.Size, match.Index, Convert.ToHexString(match.Id));
    }
}
