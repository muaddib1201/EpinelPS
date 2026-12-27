using EpinelPS.Data;
using EpinelPS.Database;
using Google.Protobuf;

namespace EpinelPS.LobbyServer.Arena;

internal sealed partial class ArenaService
{
    private static long CheerCredits
    {
        get
        {
            var id = GameData.Instance.ChampionRules.Values.FirstOrDefault()?.BettingRewardId ?? 0;
            var reward = GameData.Instance.RewardDataRecords.GetValueOrDefault(id)?.Rewards
                .FirstOrDefault(r => r.RewardType == RewardType.Currency && r.RewardId == (int)CurrencyType.Gold);
            return reward?.RewardValue is > 0 ? reward.RewardValue : 10000;
        }
    }

    private ChampionMatch FindMatch(ByteString id) =>
        Cup.Matches.Find(m => id.Span.SequenceEqual(m.Id)) ?? throw new BadHttpRequestException("Unknown match.", 404);
    private ChampionCheer? MyCheer(ChampionMatch m) => Cup.Cheers.Find(b => b.User == Viewer && b.Match.SequenceEqual(m.Id));
    private ChampionMatch? PendingMatch() => Cup.Matches.Find(m => m.Size > 0 && m.Winner != 0 && MyCheer(m) is { Claimed: false });
    private NetChampionArenaBettingHistory? PendingCheer() => PendingMatch() is { } m ? History(m) : null;

    private ChampionMatch? VotedMatch(int size) =>
        Cup.Matches.Find(m => m.Size == size && MyCheer(m) != null);

    // The PC client reads BettingHistory.MatchId to open the dialog before a side
    // has been chosen. Offer an actual unplayed match without creating a vote.
    // A null section denotes the final bracket (8, 4, 2).
    private ChampionMatch? CheerTarget(int? section)
    {
        int size = CheerSize(Phase(Cup, now).Type);
        if (size == 0 || (size >= 16) != section.HasValue) return null;
        if (VotedMatch(size) is { } voted) return voted;

        var matches = Cup.Matches.Where(m => m.Size == size && m.Winner == 0 && m.Id.Length > 0 &&
            (!section.HasValue || Section(m) == section.Value)).OrderBy(m => m.Index).ToArray();
        if (matches.Length == 0) return null;
        // Independent of the page being viewed, process lifetime and match results.
        ulong offset = user.ID + (ulong)DateOnly.FromDateTime(Cup.StartUtc).DayNumber;
        return matches[(int)(offset % (ulong)matches.Length)];
    }

    private NetChampionArenaMatchBetting? CheerInfo(ChampionMatch? match) => match == null ? null : new()
    {
        MatchId = ByteString.CopyFrom(match.Id),
        BettingUsn = MyCheer(match)?.Pick ?? 0
    };

    internal ResChampionArenaBetting Cheer(ReqChampionArenaBetting req)
    {
        var m = FindMatch(req.MatchId);
        if (MyCheer(m)?.Pick == req.BettingUsn) return new();
        if (m.Size == 0 || m.Size != CheerSize(Phase(Cup,now).Type) || m.Winner != 0 ||
            (req.BettingUsn != m.Red && req.BettingUsn != m.Blue) || VotedMatch(m.Size) != null)
            throw new BadHttpRequestException("Pick one participant in the current cheer window.", 409);
        Cup.Cheers.Add(new(Viewer, m.Id, req.BettingUsn));
        return new();
    }

    private NetChampionArenaBettingHistory History(ChampionMatch m) => new()
    {
        MatchId = ByteString.CopyFrom(m.Id), MatchType = MatchType(m.Size), RedUsn = m.Red, BlueUsn = m.Blue,
        Winner = ChampionUser(Seed(Cup,m.Winner), StageFor(m)), Loser = ChampionUser(Seed(Cup,m.Winner == m.Red ? m.Blue : m.Red), StageFor(m)),
        HasJoinedBetting = MyCheer(m) != null, IsBettingSuccess = MyCheer(m)?.Pick == m.Winner
    };
    internal ResChampionArenaBettingHistory CheerHistory() => new()
    {
        History = { Cup.Matches.Where(m => m.Size > 0 && m.Winner != 0 && MyCheer(m) != null).Select(History) }
    };

    internal ResGetChampionArenaBetting GetCheer(ByteString id)
    {
        var m = FindMatch(id);
        EpinelPS.Utils.Logging.WriteLine($"[ChampionArena] cheer details round={m.Size} match={m.Index} voted={MyCheer(m) != null}");
        NetChampionArenaBettingInfo Side(long side) => new()
        {
            UserWithLastSeasonRankCondition = ChampionUser(Seed(Cup,side), StageFor(m)),
            BettingCount = Cup.Cheers.Count(b => b.Pick == side && b.Match.SequenceEqual(m.Id))
        };
        var reply = new ResGetChampionArenaBetting { RedUser = Side(m.Red), BlueUser = Side(m.Blue), BettingUsn = MyCheer(m)?.Pick ?? 0 };
        if (m.Winner != 0 && MyCheer(m) is { Claimed: false } cheer)
        {
            reply.BettingReward = new() { BettingHistory = History(m), Reward = new() };
            if (cheer.Pick == m.Winner) reply.BettingReward.Reward.Currency.Add(new NetCurrencyData
                { Type = (int)CurrencyType.Gold, Value = CheerCredits });
        }
        return reply;
    }

    internal ResObtainChampionArenaBettingReward ClaimCheer(ReqObtainChampionArenaBettingReward req)
    {
        var key = user.Arena == null ? null : Key("champion/cheer", req);
        if (Replay<ResObtainChampionArenaBettingReward>(key) is { } replay) return replay;
        var result = new ResObtainChampionArenaBettingReward { Reward = new() };
        if (PendingMatch() is { } m)
        {
            var pick = MyCheer(m)!;
            result.BettingHistory = History(m);
            if (pick.Pick == m.Winner) AddCurrencyReward(result.Reward, CurrencyType.Gold, CheerCredits);
            Cup.Cheers[Cup.Cheers.IndexOf(pick)] = pick with { Claimed = true };
        }
        return Remember(key, result);
    }

    private void MailUnclaimedCheers(DateTime boundary)
    {
        // The same cup remains readable after this deadline. Close losing
        // picks too so a later visit cannot reopen a settled reward dialog.
        for (int i = 0; i < Cup.Cheers.Count; i++)
        {
            var b = Cup.Cheers[i];
            if (b.Claimed) continue;
            if (Cup.Matches.Any(m => m.Id.SequenceEqual(b.Match) && m.Winner == b.Pick) &&
                JsonDb.GetUser((ulong)b.User) is { ManagedNpc: null } target)
                ChampionMail(target, "冠军竞技场 · 应援奖励", CheerCredits, boundary);
            Cup.Cheers[i] = b with { Claimed = true };
        }
    }

    private static void ChampionMail(User target, string title, long amount, DateTime at)
    {
        long id = User.GenerateMsn();
        while (target.MailDatas.ContainsKey(id)) id++;
        target.MailDatas.Add(id, new NetUserMailData { Msn = id, Sender = 1, CreatedAt = at.Ticks, HasReward = true,
            Title = new() { IsPlain = true, Str = title }, Text = new() { IsPlain = true, Str = "本服冠军竞技场赛季奖励" },
            Nickname = "", State = 1, Type = 1, Period = 90,
            Items = { new NetMailRewardItem { RewardType = (int)RewardType.Currency, RewardId = (int)CurrencyType.Gold,
                RewardValue = checked((int)amount), ExpiredAt = at.AddDays(90).Ticks } } });
    }
}
