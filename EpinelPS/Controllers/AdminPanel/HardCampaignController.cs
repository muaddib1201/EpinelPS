using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.LobbyServer.Mission;
using EpinelPS.LobbyServer.Stage;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users")]
public class HardCampaignController : Controller
{
    private sealed record Target(int StageId, string Label, bool Boss, string? BossLabel, int Remaining);
    private sealed record Plan(Target Next, int[] BeforeBoss);

    // The saved high-water mark can predate detailed field history. Never replay
    // older stages, and never filter out a boss when looking for the next stage.
    private static Plan? BuildPlan(User user)
    {
        var stages = GameData.Instance.StageDataRecords.Values
            .Where(s => s.ChapterMod == ChapterMod.Hard && s.StageType == StageType.Main &&
                        s.Id > user.LastHardStageCleared)
            .OrderBy(s => s.Id);
        var stage = stages.FirstOrDefault(s => !user.IsStageCompleted(s.Id));
        if (stage == null) return null;

        int chapter = stage.ChapterId - 1;
        // Keep cleared stages in the numbering. The first boss in this chapter
        // is a hard boundary, even if field history contains gaps.
        var ids = GameData.Instance.GetStageIdsForChapter(chapter, normal: false).Order().ToArray();
        int start = Array.IndexOf(ids, stage.Id);
        int boss = Array.FindIndex(ids, start, id => GameData.Instance.StageDataRecords[id].StageCategory == StageCategory.Boss);
        bool reachable = boss > start && !user.IsStageCompleted(ids[boss]);
        int[] beforeBoss = reachable ? ids[start..boss].Where(id => !user.IsStageCompleted(id)).ToArray() : [];
        var target = new Target(stage.Id, $"{chapter}-{start + 1}", boss == start,
            reachable ? $"{chapter}-{boss + 1}" : null, beforeBoss.Length);
        return new(target, beforeBoss);
    }

    [HttpGet("HardQuickBattle/{id}")]
    [ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
    public IActionResult Preview(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();
        lock (user) return Json(new { next = BuildPlan(user)?.Next });
    }

    [HttpPost("HardQuickBattle/{id}")]
    [ValidateAntiForgeryToken]
    public IActionResult HardQuickBattle(ulong id, [FromForm] int stageId, [FromForm] bool toBoss = false)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();

        lock (user)
        {
            var plan = BuildPlan(user);
            if (!ModelState.IsValid || plan == null || plan.Next.Boss || plan.Next.StageId != stageId ||
                (toBoss && plan.BeforeBoss.Length == 0))
                return Conflict(new { next = plan?.Next });

            // Administrative clears do not enter a squad or spend support uses.
            // Commit the mission triggers, rewards and hard map together.
            int[] stages = toBoss ? plan.BeforeBoss : [stageId];
            int count = MissionProgressDelivery.Apply(user, () =>
            {
                foreach (int stage in stages)
                {
                    var result = ClearStage.CompleteStage(user, stage, save: false);
                    if (result.StageClearReward == null)
                        throw new InvalidDataException($"Missing reward for hard stage {stage}.");
                }
                return stages.Length;
            });
            return Json(new { cleared = plan.Next.Label, count, next = BuildPlan(user)?.Next });
        }
    }
}
