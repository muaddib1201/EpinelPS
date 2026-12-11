using EpinelPS.Data;
using EpinelPS.Models;
using Google.Protobuf;

namespace EpinelPS.LobbyServer.Event.Minigame.Mpd;

public abstract class MpdMessage<TRequest, TResponse> : LobbyMessage
    where TRequest : IMessage<TRequest>, new() where TResponse : IMessage<TResponse>, new()
{
    protected virtual bool Saves => true;
    internal abstract TResponse Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, TRequest request, DateTime nowUtc);

    protected override async Task HandleAsync()
    {
        var request = await ReadData<TRequest>();
        var user = GetUser(UserId);
        if (user == null)
        {
            ctx!.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        DateTime now = RequestUtcNow;
        var response = MpdService.Execute(user, (state, manager) => Process(user, state, manager, request, now), Saves);
        await WriteDataAsync(response);
    }
}

// Paths seen from the 154 client: enter and red-dot. The others follow the same naming;
// MpdRoutes maps any other spelling under /event/minigame/mpd/ to the matching handler.

[GameRequest("/event/minigame/mpd/enter")]
public class EnterMpd : MpdMessage<ReqEnterMpdTitle, ResEnterMpdTitle>
{
    protected override bool Saves => false;
    internal override ResEnterMpdTitle Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqEnterMpdTitle req, DateTime now) =>
        MpdService.Enter(user, state, manager, now);
}

[GameRequest("/event/minigame/mpd/red-dot")]
public class GetMpdRedDot : MpdMessage<ReqGetMpdRedDotData, ResGetMpdRedDotData>
{
    protected override bool Saves => false;
    internal override ResGetMpdRedDotData Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqGetMpdRedDotData req, DateTime now) =>
        MpdService.RedDot(state, manager, now);
}

[GameRequest("/event/minigame/mpd/finish")]
public class FinishMpd : MpdMessage<ReqFinishMpd, ResFinishMpd>
{
    internal override ResFinishMpd Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqFinishMpd req, DateTime now) =>
        MpdService.Finish(user, state, manager, req, now);
}

[GameRequest("/event/minigame/mpd/mission/obtain-reward")]
public class ObtainMpdMissionReward : MpdMessage<ReqObtainMpdMissionReward, ResObtainMpdMissionReward>
{
    internal override ResObtainMpdMissionReward Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqObtainMpdMissionReward req, DateTime now) =>
        MpdService.ObtainMissionReward(user, state, manager, req.MissionIdList, now);
}

[GameRequest("/event/minigame/mpd/skill/upgrade")]
public class UpgradeMpdSkill : MpdMessage<ReqUpgradeMpdSkill, ResUpgradeMpdSkill>
{
    internal override ResUpgradeMpdSkill Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqUpgradeMpdSkill req, DateTime now) =>
        MpdService.UpgradeSkill(state, manager, req.SkillType, now);
}

[GameRequest("/event/minigame/mpd/skill/reset")]
public class ResetMpdSkill : MpdMessage<ReqResetMpdSkill, ResResetMpdSkill>
{
    internal override ResResetMpdSkill Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqResetMpdSkill req, DateTime now) =>
        MpdService.ResetSkills(state);
}

[GameRequest("/event/minigame/mpd/union-ranking")]
public class GetMpdUnionRanking : MpdMessage<ReqGetMpdUnionRanking, ResGetMpdUnionRanking>
{
    protected override bool Saves => false;
    internal override ResGetMpdUnionRanking Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqGetMpdUnionRanking req, DateTime now) =>
        MpdService.UnionRanking(user, manager);
}

[GameRequest("/event/minigame/mpd/cutscene/set-seen")]
public class SetMpdCutsceneAsSeen : MpdMessage<ReqSetMpdCutsceneAsSeen, ResSetMpdCutsceneAsSeen>
{
    internal override ResSetMpdCutsceneAsSeen Process(User user, MpdData state, EventMPDManagerRecord_Raw manager, ReqSetMpdCutsceneAsSeen req, DateTime now)
    {
        MpdService.SetCutscenesSeen(state, req.CutsceneIdList);
        return new();
    }
}

/// <summary>
/// Only enter and red-dot have been observed from the client. When the client uses another
/// spelling for the remaining calls, pick the handler by the words in the path.
/// </summary>
public static class MpdRoutes
{
    public const string Prefix = "/event/minigame/mpd/";

    public static Type? Resolve(string path)
    {
        if (!path.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string tail = new(path[Prefix.Length..].ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        bool Has(params string[] words) => words.Any(tail.Contains);

        // Developer-only cheat calls (reset all, set coins/progress/levels/score, grant cutscene).
        if (Has("resetall", "allreset") ||
            (Has("set", "cheat") && Has("upgradecoin", "dailyprogress", "missionprogress", "skilllevel", "highscore")) ||
            (Has("cutscene") && Has("obtain", "acquire", "unlock"))) return null;
        if (Has("finish", "result", "complete", "clear", "gameover")) return typeof(FinishMpd);
        if (Has("mission")) return typeof(ObtainMpdMissionReward);
        if (Has("skill")) return Has("reset") ? typeof(ResetMpdSkill) : typeof(UpgradeMpdSkill);
        if (Has("rank")) return typeof(GetMpdUnionRanking);
        if (Has("cutscene", "seen")) return typeof(SetMpdCutsceneAsSeen);
        if (Has("reddot", "badge")) return typeof(GetMpdRedDot);
        if (Has("enter", "title", "get", "info")) return typeof(EnterMpd);
        return null;
    }
}
