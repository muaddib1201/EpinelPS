using EpinelPS.LobbyServer.Arena;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

public partial class AdminController
{
    [HttpGet("ChampionArena"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult ChampionArena()
    {
        if (!CheckAuth(HttpContext)) return Redirect("/admin/");
        return View(ArenaService.ChampionDashboard(ScheduleNowUtc));
    }

    [HttpGet("ChampionArena/Replay/{matchId}/{round:int}"), ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult ChampionReplay(string matchId, int round)
    {
        if (!CheckAuth(HttpContext)) return Unauthorized();
        try
        {
            var replay = ArenaService.ReadCupReplay(matchId, round);
            if (ChampionReplayTrial.Inspect(matchId.ToUpperInvariant(), round) is { } layout)
            {
                ViewData["Order"] = layout.Order;
                ViewData["Revision"] = layout.Revision;
                ViewData["Hits"] = layout.Hits;
                ViewData["Scan"] = layout.Scan;
                ViewData["Probe"] = layout.Probe;
                ViewData["Versions"] = layout.Versions;
                ViewData["Rejected"] = layout.Rejected;
            }
            ViewData["Downloads"] = ChampionReplayTrial.Downloads(matchId.ToUpperInvariant(), round);
            return replay == null ? NotFound() : View(replay);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            _logger.LogWarning(ex, "Invalid champion recording {MatchId} round {Round}", matchId, round);
            return Conflict("Unable to decode the recorded round.");
        }
    }

    [HttpPost("ChampionArena/Replay/{matchId}/{round:int}/Trial"), ValidateAntiForgeryToken]
    public IActionResult Trial(string matchId, int round)
    {
        if (!CheckAuth(HttpContext) || !ChampionReplayTrial.Local(HttpContext.Connection)) return Unauthorized();
        try
        {
            var page = ArenaService.ReadCupReplay(matchId, round);
            if (page == null) return NotFound();
            if (!ChampionReplayTrial.Start(page, Request)) return Conflict();
            return Redirect($"/admin/ChampionArena/Replay/{page.MatchId}/{round}");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
        {
            return Conflict();
        }
    }

    [HttpPost("ChampionArena/Replay/{matchId}/{round:int}/Layout"), ValidateAntiForgeryToken]
    public IActionResult ChangeReplayLayout(string matchId, int round, [FromForm] Guid revision, [FromForm] string? order, [FromForm] bool scan = false, [FromForm] bool probe = false)
    {
        if (!CheckAuth(HttpContext) || !ChampionReplayTrial.Local(HttpContext.Connection)) return Unauthorized();
        if (order == null || !ChampionReplayTrial.Switch(matchId.ToUpperInvariant(), round, revision, order, scan, probe))
            return Conflict("Invalid fields or expired revision. Refresh the replay page.");
        return Redirect($"/admin/ChampionArena/Replay/{matchId}/{round}#layout");
    }

    [HttpPost("ChampionArena/Advance"), ValidateAntiForgeryToken]
    public IActionResult AdvanceChampionArena([FromForm] long? season, [FromForm] int? current, [FromForm] int? target, [FromForm] int? phaseCount)
    {
        if (!CheckAuth(HttpContext)) return Unauthorized();
        if (!ModelState.IsValid || season == null || current == null || target == null) return BadRequest();
        try
        {
            if (phaseCount != ArenaService.ChampionPhaseCount || !ArenaService.StepChampionship(ScheduleNowUtc, season.Value, current.Value, target.Value))
            {
                Response.StatusCode = StatusCodes.Status409Conflict;
                ViewData["StepError"] = "赛程已变化或目标节点无效。本次操作未执行，请核对当前进度。";
                return View("ChampionArena", ArenaService.ChampionDashboard(ScheduleNowUtc));
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Champion arena step failed for season {Season} from {Current} to {Target}", season, current, target);
            Response.StatusCode = StatusCodes.Status500InternalServerError;
            ViewData["StepError"] = "未能保存赛程，已撤销本次操作。请检查服务端日志。";
            return View("ChampionArena", ArenaService.ChampionDashboard(ScheduleNowUtc));
        }
        _logger.LogInformation("Champion arena season {Season} advanced from {Current} to {Target}", season, current, target);
        TempData["ChampionNotice"] = current == target ? "已按当前时间补齐战况。" : "已推进一个节点。";
        return RedirectToAction(nameof(ChampionArena));
    }
}
