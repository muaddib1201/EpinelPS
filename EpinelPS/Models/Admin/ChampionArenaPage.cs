namespace EpinelPS.Models.Admin;

public sealed record ChampionArenaPage(
    DateTime StartUtc, DateTime EndUtc, DateTime NowUtc, int Current, int? Target,
    ChampionStep[] Schedule, ChampionEntrant[] Players, ChampionScore[] Matches, int TeamCount)
{
    public ChampionStep Active => Schedule[Current];
    public bool NeedsSync => Target == Current;
    public int Played => Matches.Count(m => m.Winner != 0);
}

public sealed record ChampionStep(string Round, string Label, string Action, string Effect, DateTime StartUtc, bool Early);
public sealed record ChampionEntrant(long Id, string Name, bool Npc, int Group, int Wins, int Losses, int? Place);
public sealed record ChampionScore(int Size, int Index, long Red, long Blue, long Winner, int RedWins, int BlueWins,
    int RedCheers, int BlueCheers, ChampionRound[] Rounds, string MatchId);
