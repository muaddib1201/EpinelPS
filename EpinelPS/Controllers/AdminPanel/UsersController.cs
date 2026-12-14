using EpinelPS.Database;
using EpinelPS.Models.Admin;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text;
using EpinelPS.Data;
using EpinelPS.Services;

namespace EpinelPS.Controllers.AdminPanel;

[Route("admin/Users")]
public class UsersController(ILogger<UsersController> logger, GameContext dbContext, MessengerAdminService messengerAdminService) : Controller
{
    private readonly ILogger<UsersController> _logger = logger;
    private readonly GameContext _db = dbContext;
    private readonly MessengerAdminService _messengerAdmin = messengerAdminService;
    private static readonly MD5 sha = MD5.Create();
    public IActionResult Index()
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        return View(_db.SdkUsers);
    }

    [Route("Delete/{id}")]
    public IActionResult Delete(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        SdkUser? sdkUser = _db.SdkUsers.Find(id);
        GameUser? gameUser = _db.Users.Find(id);
        User? user = JsonDb.Instance.Users.FirstOrDefault(x => x.ID == id);
        if (sdkUser == null || gameUser == null || user == null)
            return NotFound();

        return View(new DeleteUserModel
        {
            ID = id,
            Email = sdkUser.Email,
            Password = sdkUser.PasswordHash,
            IsAdmin = sdkUser.IsAdmin,
            PlayerName = sdkUser.PlayerName,
            Nickname = gameUser.Nickname,
            IsBanned = user.IsBanned
        });
    }

    [Route("Delete/{id}"), ActionName("Delete")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DeleteConfirmed(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");
        lock (JsonDb.SaveLock)
        {
        SdkUser? sdkUser = _db.SdkUsers.Find(id);
        GameUser? gameUser = _db.Users.Find(id);
        User? user = JsonDb.Instance.Users.FirstOrDefault(x => x.ID == id);
        if (sdkUser == null || gameUser == null || user == null)
            return NotFound();

        // Remove the trigger rows explicitly before deleting the GameUser row.
        // This works regardless of the database provider's cascade configuration.
        List<TriggerModelNew> triggerRows = _db.Triggers.Where(trigger => trigger.UserId == id).ToList();
        _db.Triggers.RemoveRange(triggerRows);
        _db.Users.Remove(gameUser);
        _db.SdkUsers.Remove(sdkUser);
        var previous = JsonDb.Instance.Users;
        using var transaction = _db.Database.BeginTransaction();
        try
        {
            _db.SaveChanges();
            JsonDb.Instance.Users = previous.Where(u => u.ID != id).ToList();
            JsonDb.Save(); transaction.Commit();
        }
        catch { JsonDb.Instance.Users = previous; _db.ChangeTracker.Clear(); JsonDb.Save(); throw; }

        return RedirectToAction(nameof(Index));
        }
    }

    [Route("Modify/{id}")]
    public IActionResult Modify(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        var user = JsonDb.Instance.Users.FirstOrDefault(x => x.ID == id);
        if (user == null)
        {
            return NotFound();
        }
        var sdkUser = _db.SdkUsers.Find(id);
        if (sdkUser == null) return NotFound();

        var gameUser = _db.Users.Find(id);
        if (gameUser == null) return NotFound();

        return View(
            new ModUserModel()
            {
                IsAdmin = sdkUser.IsAdmin,
                IsBanned = user.IsBanned,
                Nickname = gameUser.Nickname ?? "Unknown nickname",
                GachaRateSsr = user.CustomGachaRates?.Ssr,
                GachaRateSr = user.CustomGachaRates?.Sr,
                GachaRateR = user.CustomGachaRates?.R,
                Username = sdkUser.Email ?? "Unknown username",
                ID = user.ID,
            }
        );
    }

    [HttpPost("ResetCounsel/{id}")]
    [ValidateAntiForgeryToken]
    public IActionResult ResetCounsel(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var user = JsonDb.GetUser(id);
        if (user == null) return NotFound();

        lock (user)
        lock (JsonDb.SaveLock)
        {
            var grade = GameData.Instance.GetInfracoreGrade(user.InfraCoreLvl);
            if (Models.User.GetDailyCounselLimit(grade) is not int limit) return Conflict();

            var daily = user.ResetableData;
            bool wasRefilled = daily.CounselRefilledToday;
            bool hadCount = daily.DailyCounselCount.TryGetValue(1, out int before);
            if (!wasRefilled || !hadCount || before != limit)
            {
                daily.DailyCounselCount[1] = limit;
                daily.CounselRefilledToday = true;
                try { JsonDb.Save(); }
                catch
                {
                    daily.CounselRefilledToday = wasRefilled;
                    if (hadCount) daily.DailyCounselCount[1] = before;
                    else daily.DailyCounselCount.Remove(1);
                    throw;
                }
            }
            return Json(new { remaining = limit });
        }
    }

    [Route("Modify/{id}"), ActionName("Modify")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DoModifyUser(ulong id, [FromForm] ModUserModel toSet)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        if (!ModelState.IsValid) throw new Exception("model state invalid");

        User? user = JsonDb.Instance.Users.Where(x => x.ID == id).FirstOrDefault();
        if (user == null)
        {
            return NotFound();
        }

        if (string.IsNullOrEmpty(toSet.Username))
            throw new Exception("username cannot be empty");

        string? ratesError = GachaRates.Validate(toSet.GachaRateSsr, toSet.GachaRateSr, toSet.GachaRateR);
        if (ratesError != null)
        {
            ModelState.AddModelError(string.Empty, ratesError);
            toSet.ID = id;
            return View(toSet);
        }

        var sdkUser = _db.SdkUsers.Find(id);
        if (sdkUser == null) return NotFound();
        var gameUser = _db.Users.Find(id);
        if (gameUser == null) return NotFound();
        sdkUser.Email = toSet.Username;
        sdkUser.IsAdmin = toSet.IsAdmin;
        gameUser.Nickname = toSet.Nickname;
        gameUser.Description = toSet.Description;
        _db.SaveChanges();

        user.CustomGachaRates = toSet.GachaRateSsr == null
            ? null
            : new GachaRates { Ssr = toSet.GachaRateSsr.Value, Sr = toSet.GachaRateSr!.Value, R = toSet.GachaRateR!.Value };
        user.IsBanned = toSet.IsBanned;
        JsonDb.Save();

        return View(new ModUserModel()
        {
            IsAdmin = sdkUser.IsAdmin,
            IsBanned = user.IsBanned,
            Nickname = gameUser.Nickname,
            GachaRateSsr = user.CustomGachaRates?.Ssr,
            GachaRateSr = user.CustomGachaRates?.Sr,
            GachaRateR = user.CustomGachaRates?.R,
            Username = sdkUser.Email,
            ID = user.ID
        });
    }

    [Route("Currency/{id}")]
    public IActionResult Currency(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        User? user = JsonDb.Instance.Users.Where(x => x.ID == id).FirstOrDefault();
        if (user == null)
        {
            return NotFound();
        }

        return View(
            new ModUserCurrencyModel()
            {
                ID = user.ID,
                Current = user.Currency
            }
        );
    }

    [Route("Currency/{id}"), ActionName("Currency")]
    [HttpPost]
    public IActionResult CurrencyModify(ulong id, [FromForm] ModUserCurrencyModel model)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        User? user = JsonDb.Instance.Users.Where(x => x.ID == id).FirstOrDefault();
        if (user == null)
        {
            return NotFound();
        }

        user.AddCurrency(model.ToModify, model.Amount);
        JsonDb.Save();

        return View(
            new ModUserCurrencyModel()
            {
                ID = user.ID,
                Current = user.Currency
            }
        );
    }

    [Route("Messenger/{id}")]
    public IActionResult Messenger(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        User? user = JsonDb.Instance.Users.FirstOrDefault(user => user.ID == id);
        if (user == null) return NotFound();

        return View(_messengerAdmin.BuildModel(user));
    }

    [Route("Messenger/{id}/Create")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult CreateMessengerMessage(ulong id, [FromForm] CreateMessengerMessageModel model)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");
        User? user = JsonDb.Instance.Users.FirstOrDefault(user => user.ID == id);
        if (user == null) return NotFound();

        if (_messengerAdmin.TryCreate(user, model, out string error))
        {
            JsonDb.Save();
            TempData["MessengerSuccess"] = "Message created. No trigger was added.";
        }
        else
        {
            TempData["MessengerError"] = error;
        }

        return RedirectToAction(nameof(Messenger), new { id });
    }

    [Route("Messenger/{id}/Update")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult UpdateMessengerMessage(ulong id, [FromForm] UpdateMessengerMessageModel model)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");
        User? user = JsonDb.Instance.Users.FirstOrDefault(user => user.ID == id);
        if (user == null) return NotFound();

        if (_messengerAdmin.TryUpdateState(user, model, out string error))
        {
            JsonDb.Save();
            TempData["MessengerSuccess"] = "Message state updated. No trigger was changed.";
        }
        else
        {
            TempData["MessengerError"] = error;
        }

        return RedirectToAction(nameof(Messenger), new { id });
    }

    [Route("Messenger/{id}/Delete")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult DeleteMessengerMessage(ulong id, [FromForm] long seq)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");
        User? user = JsonDb.Instance.Users.FirstOrDefault(user => user.ID == id);
        if (user == null) return NotFound();

        if (_messengerAdmin.TryDelete(user, seq, out string error))
        {
            JsonDb.Save();
            TempData["MessengerSuccess"] = "Erroneous opener removed. A restore snapshot was saved.";
        }
        else
        {
            TempData["MessengerError"] = error;
        }

        return RedirectToAction(nameof(Messenger), new { id });
    }

    [Route("Messenger/{id}/Restore")]
    [HttpPost]
    [ValidateAntiForgeryToken]
    public IActionResult RestoreMessengerMessage(ulong id, [FromForm] string auditId)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");
        User? user = JsonDb.Instance.Users.FirstOrDefault(user => user.ID == id);
        if (user == null) return NotFound();

        if (_messengerAdmin.TryRestore(user, auditId, out string error))
        {
            JsonDb.Save();
            TempData["MessengerSuccess"] = "Deleted message restored.";
        }
        else
        {
            TempData["MessengerError"] = error;
        }

        return RedirectToAction(nameof(Messenger), new { id });
    }

    [Route("SetPassword/{id}")]
    public IActionResult SetPassword(ulong id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        SdkUser? user = _db.SdkUsers.Find(id);
        if (user == null) return NotFound();

        return View(new ChangeUserPasswordModel()
        {
            Email = user.Email,
            ID = user.ID
        });
    }


    // To protect from overposting attacks, please enable the specific properties you want to bind to, for 
    // more details see http://go.microsoft.com/fwlink/?LinkId=317598.
    [Route("SetPassword")]
    [HttpPost, ActionName("SetPassword")]
    [ValidateAntiForgeryToken]
    public IActionResult SetPasswordConfirm(ulong? id)
    {
        if (!AdminController.CheckAuth(HttpContext)) return Redirect("/admin/");

        if (id == null)
        {
            return NotFound();
        }

        string? newPw = Request.Form["PasswordHash"];
        if (string.IsNullOrEmpty(newPw))
        {
            return BadRequest();
        }

        // TODO: use bcrypt
        SdkUser? user = _db.SdkUsers.Find(id);
        if (user == null) return NotFound();
        user.PasswordHash = Convert.ToHexString(sha.ComputeHash(Encoding.ASCII.GetBytes(newPw))).ToLower();
        _db.SaveChanges();

        return View(new ChangeUserPasswordModel()
        {
            Email = user.Email,
            ID = user.ID
        });
    }
    [Route("GetUsersList")]
    public IActionResult GetUsersList()
    {
        if (!AdminController.CheckAuth(HttpContext)) return Unauthorized();
        var users = _db.Users
            .Select(u => new { u.ID, u.Nickname })
            .ToList();
        return Ok(users);
    }
}
