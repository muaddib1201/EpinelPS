using EpinelPS.Database;
using EpinelPS.Services;
using Microsoft.AspNetCore.Mvc;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users/Collection/{id}/{csn:int}")]
[ResponseCache(NoStore = true, Location = ResponseCacheLocation.None)]
public class CollectionController : Controller
{
    [HttpGet]
    public IActionResult Get(ulong id, int csn, string? lang) => Access(id, csn, null, lang);

    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult Maximize(ulong id, int csn, [FromBody] CollectionPatch patch, string? lang)
    {
        if (!ModelState.IsValid || patch == null) return BadRequest();
        return Access(id, csn, patch, lang);
    }

    private IActionResult Access(ulong id, int csn, CollectionPatch? patch, string? lang)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        if (JsonDb.GetUser(id) is not { } user) return NotFound();
        try
        {
            return Json(patch == null ? CollectionEditor.Read(user, csn, lang) : CollectionEditor.Maximize(user, csn, patch, lang));
        }
        catch (BadHttpRequestException ex) { return StatusCode(ex.StatusCode, new { error = ex.Message }); }
    }
}
