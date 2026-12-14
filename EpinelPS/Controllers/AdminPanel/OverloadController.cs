using EpinelPS.Data;
using EpinelPS.Database;
using EpinelPS.Services;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users/Equipment/{id}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class OverloadController : Controller
{
    [HttpGet]
    public IActionResult Index(ulong id, string? lang)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (JsonDb.GetUser(id) is not { } user) return NotFound();
        var data = GameData.Instance;
        lock (user)
        lock (JsonDb.SaveLock)
        {
            var counts = user.Items.Where(i => i.Csn > 0 && data.ItemEquipTable.TryGetValue(i.ItemType, out var e)
                && e.ItemRare == EquipmentRarityType.T10).GroupBy(i => i.Csn).ToDictionary(g => g.Key, g => g.Count());
            var characters = user.Characters.Where(c => data.CharacterTable.ContainsKey(c.Tid)).Select(c =>
            {
                var row = data.CharacterTable[c.Tid];
                var key = row.NameLocalkey ?? "";
                var name = LocaleNameResolver.Resolve(key, lang);
                return new { c.Csn, c.Tid, name = name == key ? AdminApiController.LookupRealName(key) : name,
                    level = user.GetCharacterLevel(c.Csn, c.Level), role = row.Class.ToString(),
                    corp = row.Corporation.ToString(), count = counts.GetValueOrDefault(c.Csn) };
            }).OrderByDescending(c => c.level).ThenBy(c => c.name).ToArray();
            return Json(new { characters, effects = OverloadEditor.Effects() });
        }
    }

    [HttpGet("{csn:int}")]
    public IActionResult Get(ulong id, int csn) => Access(id, csn, null);

    [HttpPost("{csn:int}")]
    [ValidateAntiForgeryToken]
    public IActionResult Save(ulong id, int csn, [FromBody] GearPatch patch)
    {
        if (!ModelState.IsValid || patch == null) return BadRequest();
        return Access(id, csn, patch);
    }

    private IActionResult Access(ulong id, int csn, GearPatch? patch)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (JsonDb.GetUser(id) is not { } user) return NotFound();
        try
        {
            return Json(patch == null ? OverloadEditor.Read(user, csn) : OverloadEditor.Save(user, csn, patch));
        }
        catch (BadHttpRequestException ex) { return StatusCode(ex.StatusCode, new { error = ex.Message }); }
    }
}
