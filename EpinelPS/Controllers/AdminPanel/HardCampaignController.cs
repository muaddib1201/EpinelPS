using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Stage;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users")]
public class HardCampaignController : Controller
{
    private sealed record Target(int StageId, string Label, bool Boss);

    // The saved high-water mark can predate detailed field history. Never replay
    // older stages, and never filter out a boss when looking for the next stage.
    private static Target? Next(User user)
    {
        var stages = GameData.Instance.StageDataRecords.Values
            .Where(s => s.ChapterMod == ChapterMod.Hard && s.StageType == StageType.Main &&
                        s.Id > user.LastHardStageCleared)
            .OrderBy(s => s.Id);
        var stage = stages.FirstOrDefault(s => !user.IsStageCompleted(s.Id));
        if (stage == null) return null;

        int chapter = stage.ChapterId - 1;
        int number = GameData.Instance.GetStageIdsForChapter(chapter, false).Count(id => id <= stage.Id);
        return new(stage.Id, $"{chapter}-{number}", stage.StageCategory == StageCategory.Boss);
    }

    [HttpGet("HardQuickBattle/{id}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Preview(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();
        lock (user) return Json(new { next = Next(user) });
    }

    [HttpPost("HardQuickBattle/{id}")]
    [ValidateAntiForgeryToken]
    public IActionResult HardQuickBattle(ulong id, [FromForm] int stageId)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();

        lock (user)
        {
            var target = Next(user);
            if (target == null || target.Boss || target.StageId != stageId)
                return Conflict(new { next = target });

            // Administrative clears do not enter a squad or spend support uses.
            // Commit the mission triggers, rewards and hard map together.
            MissionProgressDelivery.Apply(user, () =>
            {
                var result = ClearStage.CompleteStage(user, stageId, save: false);
                return result.StageClearReward ?? throw new InvalidDataException($"Missing reward for hard stage {stageId}.");
            });
            return Json(new { cleared = target.Label, next = Next(user) });
        }
    }
}
