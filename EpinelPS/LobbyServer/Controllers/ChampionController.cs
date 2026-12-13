using Microsoft.AspNetCore.Mvc;
using EpinelPS.LobbyServer.Arena;

namespace EpinelPS.LobbyServer.Controllers;

public sealed partial class ArenaController
{
    [HttpPost("champion/group")]
    [HttpPost("champion/getgrouplist")]
    [HttpPost("champion/group/list")]
    [HttpPost("champion/getgroup")]
    public ActionResult<ResGetChampionArenaGroupList> GetChampionArenaGroupList([FromBodyProtobuf] ReqGetChampionArenaGroupList req) =>
        Run(s => s.Groups(req.Group));

    [HttpPost("champion/groupresult")]
    [HttpPost("champion/getgroupresult")]
    [HttpPost("champion/group/result")]
    [HttpPost("champion/getgroupresultlist")]
    [HttpPost("champion/group/result/list")]
    [HttpPost("champion/groupresultlist")]
    public ActionResult<ResGetChampionArenaGroupResultList> GetChampionArenaGroupResultList([FromBodyProtobuf] ReqGetChampionArenaGroupResultList req) =>
        Run(s => s.GroupResult(req.Group));

    [HttpPost("champion/profile")]
    [HttpPost("champion/getprofile")]
    [HttpPost("champion/profile/get")]
    public ActionResult<ResGetChampionArenaProfile> GetChampionArenaProfile([FromBodyProtobuf] ReqGetChampionArenaProfile req) =>
        Run(s => s.ChampionProfile(req));

    [HttpPost("champion/setteam")]
    [HttpPost("champion/team/set")]
    public ActionResult<ResSetChampionArenaTeam> SetChampionArenaTeam([FromBodyProtobuf] ReqSetChampionArenaTeam req) =>
        Run(s => s.SetChampionTeams(req));

    [HttpPost("champion/toprank")]
    [HttpPost("champion/gettoprank")]
    public ActionResult<ResTopRankChampionArena> TopRankChampionArena([FromBodyProtobuf] ReqTopRankChampionArena req) =>
        Run(s => s.ChampionRanking());

    [HttpPost("champion/match")]
    [HttpPost("champion/getmatch")]
    [HttpPost("champion/matchlist")]
    [HttpPost("champion/match/list")]
    [HttpPost("champion/getmatchlist")]
    public ActionResult<ResChampionArenaMatchList> ChampionArenaMatchList([FromBodyProtobuf] ReqChampionArenaMatchList req) =>
        Run(s => s.Knockout(req.Group));

    [HttpPost("champion/final")]
    [HttpPost("champion/getfinal")]
    [HttpPost("champion/finallist")]
    [HttpPost("champion/final/list")]
    [HttpPost("champion/getfinallist")]
    public ActionResult<ResChampionArenaFinalList> ChampionArenaFinalList([FromBodyProtobuf] ReqChampionArenaFinalList req) =>
        Run(s => s.Finals());

    [HttpPost("champion/last/match")]
    [HttpPost("champion/lastmatch")]
    [HttpPost("champion/getlastmatch")]
    public ActionResult<ResChampionArenaLastMatch> ChampionArenaLastMatch([FromBodyProtobuf] ReqChampionArenaLastMatch req) =>
        Run(s => s.LastChampionMatch());

    [HttpGet("/champion-recordings/{key:guid}"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Recording(Guid key)
    {
        if (!ChampionReplayTrial.Local(HttpContext.Connection) || ChampionReplayTrial.Fetch(key) is not { } bytes)
            return NotFound();
        return File(bytes, "application/octet-stream");
    }

    [HttpPost("champion/getreplay")]
    [HttpPost("champion/replay")]
    public ActionResult<ResGetChampionArenaReplay> GetChampionArenaReplay([FromBodyProtobuf] ReqGetChampionArenaReplay req) =>
        Run(s => s.RoundResults(req.MatchId));

    [HttpPost("champion/getgroupreplay")]
    [HttpPost("champion/groupreplay")]
    [HttpPost("champion/group/replay")]
    public ActionResult<ResGetChampionArenaGroupReplay> GetChampionArenaGroupReplay([FromBodyProtobuf] ReqGetChampionArenaGroupReplay req) =>
        Run(s => s.LeagueResults());

    [HttpPost("champion/betting")]
    public ActionResult<ResChampionArenaBetting> ChampionArenaBetting([FromBodyProtobuf] ReqChampionArenaBetting req) =>
        Run(s => s.Cheer(req));

    [HttpPost("champion/getbetting")]
    [HttpPost("champion/bettinginfo")]
    [HttpPost("champion/betting/get")]
    public ActionResult<ResGetChampionArenaBetting> GetChampionArenaBetting([FromBodyProtobuf] ReqGetChampionArenaBetting req) =>
        Run(s => s.GetCheer(req.MatchId));

    [HttpPost("champion/bettinghistory")]
    [HttpPost("champion/betting/history")]
    [HttpPost("champion/getbettinghistory")]
    public ActionResult<ResChampionArenaBettingHistory> ChampionArenaBettingHistory([FromBodyProtobuf] ReqChampionArenaBettingHistory req) =>
        Run(s => s.CheerHistory());

    [HttpPost("champion/obtainbettingreward")]
    [HttpPost("champion/betting/reward/obtain")]
    [HttpPost("champion/betting/obtainreward")]
    public ActionResult<ResObtainChampionArenaBettingReward> ObtainChampionArenaBettingReward([FromBodyProtobuf] ReqObtainChampionArenaBettingReward req) =>
        Run(s => s.ClaimCheer(req));
}
