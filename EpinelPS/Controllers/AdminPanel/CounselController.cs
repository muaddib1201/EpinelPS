using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Models;
using EpinelPS.Services;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users/{id}/Counsel")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CounselController : Controller
{
    [HttpGet]
    public IActionResult Options(ulong id, int? nameCode, string? lang)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();
        lock (user)
        {
            var consultable = GameData.Instance.AttractiveCounselTable.Values
                .Where(r => !string.IsNullOrEmpty(r.CounselGroupId)).Select(r => r.NameCode).ToHashSet();
            var owned = user.Characters.Select(c => GameData.Instance.CharacterTable.GetValueOrDefault(c.Tid))
                .Where(r => r != null && consultable.Contains(r.NameCode)).Select(r => r!)
                .DistinctBy(r => r.NameCode).ToArray();
            if (nameCode.HasValue && !owned.Any(r => r.NameCode == nameCode.Value)) return BadRequest();
            var characters = owned.Select(r => new
            {
                nameCode = r.NameCode,
                name = LocaleNameResolver.Resolve(r.NameLocalkey ?? "", lang)
            }).OrderBy(r => r.name).ToArray();
            return Json(new { characters, dialogues = Dialogues(user, nameCode ?? 0) });
        }
    }

    private static object[] Dialogues(User user, int nameCode)
    {
        var complete = user.BondInfo.FirstOrDefault(b => b.NameCode == nameCode)?.CounselDialogCompleteIds.ToHashSet() ?? [];
        return Rows(nameCode).Select((r, i) => new
        {
            id = r.Id,
            number = Number(r, i + 1),
            unlocked = complete.Contains(r.Id)
        }).ToArray();
    }

    private enum ProgressAction { Read, MaxBond, MaxSkills }

    [HttpGet("character/{csn:int}")]
    public IActionResult Progress(ulong id, int csn) => CharacterProgress(id, csn, ProgressAction.Read);

    [HttpPost("character/{csn:int}/max-bond")]
    [ValidateAntiForgeryToken]
    public IActionResult MaxBond(ulong id, int csn, [FromForm] int nameCode) =>
        CharacterProgress(id, csn, ProgressAction.MaxBond, nameCode);

    [HttpPost("character/{csn:int}/max-skills")]
    [ValidateAntiForgeryToken]
    public IActionResult MaxSkills(ulong id, int csn, [FromForm] int nameCode) =>
        CharacterProgress(id, csn, ProgressAction.MaxSkills, nameCode);

    private IActionResult CharacterProgress(ulong id, int csn, ProgressAction action, int? nameCode = null)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (!ModelState.IsValid || csn <= 0) return BadRequest();
        if (JsonDb.GetUser(id) is not { } user) return NotFound();
        lock (user)
        lock (JsonDb.SaveLock)
        {
            if (!JsonDb.Instance.Users.Contains(user)) return Conflict();
            var character = user.Characters.FirstOrDefault(c => c.Csn == csn);
            if (character == null || !GameData.Instance.CharacterTable.TryGetValue(character.Tid, out var row))
                return BadRequest();

            int code = row.NameCode;
            if (action != ProgressAction.Read && (code <= 0 || nameCode != code)) return BadRequest();
            int cap = row.OriginalRare == OriginalRareType.R ? 0 : user.GetMaxAttractiveLevel(code);
            var bond = user.BondInfo.FirstOrDefault(b => b.NameCode == code);
            if (action == ProgressAction.MaxBond)
            {
                if (cap == 0) return BadRequest();
                // Keep progress above the current limit in older or manually edited saves.
                if (bond == null || bond.Lv < cap)
                {
                    var previous = bond;
                    int index = previous == null ? -1 : user.BondInfo.IndexOf(previous);
                    bond = previous?.Clone() ?? new NetUserAttractiveData { NameCode = code, CanCounselToday = true };
                    bond.Lv = cap;
                    bond.Exp = 0;
                    if (previous == null) user.BondInfo.Add(bond);
                    else user.BondInfo[index] = bond;
                    try { JsonDb.Save(); }
                    catch
                    {
                        if (previous == null) user.BondInfo.Remove(bond);
                        else user.BondInfo[index] = previous;
                        throw;
                    }
                    GearCombat.Invalidate(user, csn);
                }
            }
            // SkillLevelUpHelper uses base ID + level - 1. Never populate a missing skill slot.
            bool HasLevelTen(int skillId) => skillId > 0 &&
                GameData.Instance.skillInfoTable.TryGetValue(skillId + 9, out var info) && info.SkillLevel == 10;
            bool first = HasLevelTen(row.Skill1Id), second = HasLevelTen(row.Skill2Id), burst = HasLevelTen(row.UltiSkillId);
            if (action == ProgressAction.MaxSkills)
            {
                if (!first && !second && !burst) return BadRequest();
                var before = (character.Skill1Lvl, character.Skill2Lvl, character.UltimateLevel);
                if (first) character.Skill1Lvl = Math.Max(10, character.Skill1Lvl);
                if (second) character.Skill2Lvl = Math.Max(10, character.Skill2Lvl);
                if (burst) character.UltimateLevel = Math.Max(10, character.UltimateLevel);
                if (before != (character.Skill1Lvl, character.Skill2Lvl, character.UltimateLevel))
                {
                    try { JsonDb.Save(); }
                    catch
                    {
                        (character.Skill1Lvl, character.Skill2Lvl, character.UltimateLevel) = before;
                        throw;
                    }
                    GearCombat.Invalidate(user, csn);
                }
            }
            int?[] skills = [first ? character.Skill1Lvl : null, second ? character.Skill2Lvl : null,
                burst ? character.UltimateLevel : null];
            return Json(new { nameCode = code, level = bond?.Lv ?? 1, cap, skills, dialogues = Dialogues(user, code) });
        }
    }

    [HttpPost("unlock")]
    [ValidateAntiForgeryToken]
    public IActionResult Unlock(ulong id, int nameCode, int counselTid) => UnlockEntries(id, nameCode, counselTid);

    [HttpPost("unlock-all")]
    [ValidateAntiForgeryToken]
    public IActionResult UnlockAll(ulong id, int nameCode) => UnlockEntries(id, nameCode, null);

    private IActionResult UnlockEntries(ulong id, int nameCode, int? counselTid)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (!ModelState.IsValid) return BadRequest();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();
        lock (user)
        lock (JsonDb.SaveLock)
        {
            if (!JsonDb.Instance.Users.Contains(user)) return Conflict();
            if (!user.Characters.Any(c => GameData.Instance.CharacterTable.TryGetValue(c.Tid, out var r) && r.NameCode == nameCode))
                return BadRequest();
            var rows = Rows(nameCode);
            if (rows.Length == 0 || (counselTid.HasValue && !rows.Any(r => r.Id == counselTid))) return BadRequest();

            var bond = user.BondInfo.FirstOrDefault(b => b.NameCode == nameCode);
            var complete = bond?.CounselDialogCompleteIds.ToHashSet() ?? [];
            int collected = rows.Count(r => complete.Contains(r.Id));
            var missing = rows.Where(r => (!counselTid.HasValue || r.Id == counselTid) && !complete.Contains(r.Id))
                .Select(r => r.Id).ToArray();
            if (missing.Length > 0)
            {
                bool created = bond == null;
                if (bond == null)
                {
                    bond = new NetUserAttractiveData { NameCode = nameCode, Lv = 1, CanCounselToday = true };
                    user.BondInfo.Add(bond);
                }
                try
                {
                    bond.CounselDialogCompleteIds.AddRange(missing);
                    JsonDb.Save();
                }
                catch
                {
                    if (created) user.BondInfo.Remove(bond);
                    else
                    {
                        foreach (int entry in missing) bond.CounselDialogCompleteIds.Remove(entry);
                    }
                    throw;
                }
            }
            return Json(new { counselTid, alreadyUnlocked = missing.Length == 0, added = missing.Length,
                collected = collected + missing.Length, total = rows.Length });
        }
    }

    private static AttractiveCounselRecord[] Rows(int nameCode) => GameData.Instance.AttractiveCounselTable.Values
        .Where(r => r.NameCode == nameCode && !string.IsNullOrEmpty(r.CounselGroupId)).OrderBy(r => r.Id).ToArray();

    private static int Number(AttractiveCounselRecord row, int fallback)
    {
        string? suffix = row.CounselGroupId?[(row.CounselGroupId.LastIndexOf('_') + 1)..];
        return int.TryParse(suffix, out int number) && number > 0 ? number : fallback;
    }
}
