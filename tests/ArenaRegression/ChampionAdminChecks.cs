using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using EpinelPS;
using EpinelPS.Database;
using EpinelPS.Models;
using Paseto;
using Paseto.Builder;

internal static class ChampionAdminChecks
{
    public static async Task Run(Uri address, Func<CoreInfo> state, ArenaClock clock, string save,
        Action reload, Func<Task<ResGetChampionArena>> readEntry)
    {
        const string path = "/admin/ChampionArena";
        const ulong adminId = 7018;
        ArenaWorld World() => state().Arena!;
        ChampionSeason Cup() => World().Championship!;
        var start = Cup().StartUtc;
        var end = Cup().EndUtc;
        int seasons = World().ChampionResults.Count;
        clock.Now = new DateTimeOffset(start.AddMinutes(1));
        state().LauncherTokenKey = RandomNumberGenerator.GetBytes(32);
        using (var db = GameContext.CreateNew())
        {
            var admin = db.SdkUsers.Find(adminId);
            if (admin == null)
                db.SdkUsers.Add(new SdkUser { ID = adminId, IsAdmin = true, PlayerName = "Admin", Email = "test-admin.invalid", PasswordHash = "unused" });
            else admin.IsAdmin = true;
            db.SaveChanges();
        }
        using var http = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false }) { BaseAddress = address };
        Check((await http.GetAsync(path)).StatusCode == HttpStatusCode.Found, "unauthorized admin GET");
        var token = new PasetoBuilder().Use(ProtocolVersion.V4, Purpose.Local).WithKey(state().LauncherTokenKey, Encryption.SymmetricKey)
            .AddClaim("userId", adminId).IssuedAt(DateTime.UtcNow).Expiration(DateTime.UtcNow.AddHours(1)).Encode();
        var auth = new AuthenticationHeaderValue("Bearer", token);
        http.DefaultRequestHeaders.Authorization = auth;
        string csrf = "";
        async Task<string> Page(int index)
        {
            string html = await http.GetStringAsync(path);
            string Value(string name) => WebUtility.HtmlDecode(Regex.Match(html, $"name=\"{name}\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
            Check(Regex.Matches(html, "class=\"cup-time\"").Count == 26, "schedule length");
            if (index < 25)
            {
                csrf = Value("__RequestVerificationToken");
                Check(csrf.Length != 0 && Value("season") == start.Ticks.ToString() && Value("current") == index.ToString()
                    && html.Contains($"action=\"{path}/Advance\""), $"invalid form at {index}");
            }
            else Check(!html.Contains("name=\"target\""), "last step can advance");
            if (index is 1 or 3 or 4 or 25 && Environment.GetEnvironmentVariable("NIKKE_CHAMPION_PREVIEW") == "1")
            {
                var preview = Regex.Replace(html, "<form .*?</form>", "", RegexOptions.Singleline);
                File.WriteAllText(Path.Combine(AppContext.BaseDirectory, $"preview-{index}.html"), preview);
            }
            return WebUtility.HtmlDecode(html);
        }
        async Task<int> Step(int current, int target, long? season = null, bool verify = true)
        {
            var fields = new Dictionary<string,string> { ["season"] = (season ?? start.Ticks).ToString(),
                ["phaseCount"] = "26", ["current"] = current.ToString(), ["target"] = target.ToString() };
            if (verify) fields["__RequestVerificationToken"] = csrf;
            using var reply = await http.PostAsync(path + "/Advance", new FormUrlEncodedContent(fields));
            if (reply.StatusCode == HttpStatusCode.Found) Check(reply.Headers.Location?.ToString() == path, "wrong redirect");
            return (int)reply.StatusCode;
        }

        await Page(0);
        Check(await Step(0, 1, verify:false) == 400, "missing verification accepted");
        http.DefaultRequestHeaders.Authorization = null;
        Check(await Step(0, 1) == 401, "anonymous POST accepted");
        http.DefaultRequestHeaders.Authorization = auth;
        Check(await Step(0, 1, start.Ticks-1) == 409 && await Step(0, 3) == 409, "wrong season or jump accepted");
        Check(Cup().Matches.Count == 0 && Cup().LeagueLockedUtc == null, "reading the page or rejected step mutated the cup");
        var types = new[] { "TeamSet", "LeagueWait", "LeagueBattle", "LeagueResult",
            "Betting64", "Battle64", "Battle64Result", "Betting32", "Battle32", "Battle32Result",
            "Betting16", "Battle16", "Battle16Result", "TeamSet8", "BattleWait8",
            "Betting8", "Battle8", "Battle8Result", "Betting4", "Battle4", "Battle4Result",
            "TeamSet2", "BattleWait2", "Betting2", "Battle2", "Battle2Result" };
        for (int i = 1; i < types.Length; i++)
        {
            clock.Now = clock.Now.AddMinutes(1);
            var worldTime = World().LastUtc;
            if (i == 24)
            {
                Directory.CreateDirectory(save + ".tmp");
                try { Check(await Step(23, 24) == 500, "failed write not reported"); }
                finally { Directory.Delete(save + ".tmp"); }
                Check(!Cup().Settled && World().ChampionResults.Count == seasons && !Cup().EarlyStartsUtc!.ContainsKey(312)
                    && Cup().Matches.Count(m => m.Winner > 0) == 158, "failed final not rolled back");
            }
            Check(await Step(i-1, i) == 302, $"step to {types[i]}");
            Check(World().LastUtc == worldTime && Cup().StartUtc == start && Cup().EndUtc == end, "admin changed shared arena clock");
            if (i is 2 or 24)
            {
                reload();
                Check(await Step(i-1, i) == 409, "duplicate step accepted after restart");
            }
            var entry = await readEntry();
            Check(entry.Schedule.ScheduleType.ToString() == types[i] && entry.Schedule.Schedules.Single().OnlyOnce.StartAt == clock.Now.UtcTicks,
                $"client and admin differ at {types[i]}");
            int played = i switch { < 2 => 0, < 5 => 96, < 8 => 128, < 11 => 144, < 16 => 152, < 19 => 156, < 24 => 158, _ => 159 };
            Check(Cup().Matches.Count(m => m.Winner != 0) == played, $"wrong winners at {types[i]}");
            string page = await Page(i);
            if (i == 1) Check(page.Contains("触发小组赛"), "missing trigger");
            if (i == 2) Check(page.Contains("公布小组赛结果") && Cup().Matches.Count == 96, "league battle produced premature bracket");
            if (i == 3) Check(page.Contains("开放 64 强应援") && Cup().Matches.Count == 128, "league draw");
            if (i == 25) Check(page.Contains("本届冠军") && await Step(i, i+1) == 409, "last phase not final");
        }
        Check(World().ChampionResults.Count == seasons + 1 && Cup().Settled && World().ChampionResults.Last().Standings.Count == 64,
            "manual settlement duplicated or incomplete");
        clock.Now = new DateTimeOffset(end);
        Check(await Step(25, 26) == 409, "expired season accepted");
        await readEntry();
        Check(World().ChampionResults.Count == seasons + 1 && World().Championship?.EarlyStartsUtc == null,
            "manual times leaked into next season or repeat settlement");

        // A new cup advances on the wall clock while the game is closed.
        start = Cup().StartUtc;
        clock.Now = new DateTimeOffset(start.AddHours(80));
        var delayed = await Page(2);
        Check(delayed.Contains("同步本阶段战况") && Cup().Matches.Count == 0, "dashboard must be read-only at a missed battle");
        Check(await Step(2, 3) == 409 && await Step(2, 2) == 302 && await Step(2, 2) == 409, "stale sync or unintended advance");
        Check(Cup().Matches.Count == 96 && Cup().Matches.All(m => m.Winner > 0) && Cup().EarlyStartsUtc == null,
            "synchronizing a due battle must not change the next deadline or draw early");
        var synced = await readEntry();
        Check(synced.Schedule.ScheduleType == ChampionArenaScheduleType.LeagueBattle &&
            synced.Schedule.Schedules.Single().OnlyOnce.EndAt == start.AddHours(96).Ticks, "natural clock after sync");
        Console.WriteLine("PASS: read-only admin refresh and explicit catch-up process only due championship matches");
    }

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
