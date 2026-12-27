using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using EpinelPS;
using EpinelPS.Database;
using EpinelPS.Data;
using EpinelPS.Models;
using EpinelPS.LobbyServer.Arena;
using Paseto;
using Paseto.Builder;

internal static class ChampionAdminChecks
{
    static void CheckFieldSteps(string directory)
    {
        const string integer = "MessagePackSerializationException: Unexpected msgpack code 160 (fixstr) encountered.\n" +
            "  at MessagePack.MessagePackReader.ReadInt32 ()\n" +
            "  at MessagePack.Formatters.NK.Spot.SpotDataTransporterFormatter.Deserialize (MessagePack.MessagePackReader& reader)\n" +
            "  at NK.UI.View.Arena.Champion.BattleLog.ChampionArenaLogData.GoToReplay ()";
        const string scene = "EnterSpotFromChampionArenaReplayUnit\nNK.Spot.ReplayManagement:CheckReplayData(NKSpotDataTransporter)";
        // The client emits these three lines in this order for each rejected recording.
        const string rejected = "[ERR] 리플레이 버전 오류\n" + scene + "\n[ERR] SceneUnit Canceled at : EnterSpotFromChampionArenaReplayUnit";
        var versions = ReplayVersions.From(
            new NetDeviceInfo { ClientVersion = "123.4.5", StaticDataVersion = "data/dev/9123" },
            new NetTLogDeviceInfo { ClientVersion = "1.0", DataPackVersion = "data/812" });
        Check(versions.Client == "123.4.5" && versions.Static == "data/dev/9123" && versions.Pack == "data/812"
            && versions.Revision == "9123", "reported versions");
        var fallback = ReplayVersions.From(new NetDeviceInfo { ClientVersion = "abc\n9", StaticDataVersion = "<5>" },
            new NetTLogDeviceInfo { ClientVersion = "4.5", DataPackVersion = new string('9', 97) });
        Check(fallback.Client == "4.5" && fallback.ReportedStatic == null && fallback.Static == fallback.ConfigStatic &&
            fallback.Pack == fallback.Revision && ReplayVersions.From(null, null).Client == fallback.ConfigClient, "version fallback");
        var version = new ReplayVersionCheck();
        Check(version.Order.Contains("Round,PackVersion,Transporter(") &&
            version.Advance(rejected, versions)!.Order.Contains("),EmptyArray,PackVersion,Units") &&
            version.Advance(scene, versions) == null && version.Advance(integer + rejected, versions) == null &&
            version.Advance(rejected + rejected, versions) == null && version.Advance("", versions) == null &&
            version.Advance(rejected.Replace("Canceled", "Other"), versions) == null, "unverified version transition");
        for (int i = 0; i < version.Count; ++i) version = version.Advance(rejected, versions)!;
        Check(version.Finished && version.Advance(rejected, versions) == null, "version scan completion");
        var same = versions with { ReportedPack = versions.Static };
        var end = new ReplayVersionCheck(3).Advance(rejected, same)!;
        Check(end.Finished && end.Step == 3, "duplicate effective versions");
        var initial = TransporterFieldCheck.First;
        var second = initial.Advance(integer);
        Check(second is { Index: 17 } && second.Order.Contains("+Zero+EmptyString)") && second.History.Contains("16=ReadInt32"), "field 16 integer");
        var third = second!.Advance(integer.Replace("ReadInt32", "ReadSingle"));
        Check(third is { Index: 18 } && third.Order.Contains("+Zero+FloatZero+EmptyString)"), "field 17 float");
        var alternate = initial.Advance(rejected);
        Check(alternate is { Index: 16, Compare: true } && alternate.Advance(scene) == null &&
            alternate.Advance(integer) == null && alternate.Advance(integer.Replace("160", "194").Replace("ReadInt32", "GetStringLengthInBytes")) is { Index: 17 },
            "comparison without evidence");
        var step = initial;
        foreach (var expected in new[] { (16, false), (16, true), (17, false), (17, true), (18, false), (18, true) })
        {
            Check((step.Index, step.Compare) == expected && !step.Finished, "repeated version failure stuck");
            step = step.Advance(rejected)!;
        }
        Check(step.Finished && step.Advance(rejected) == null && step.History == " 16=? 17=? 18=?" &&
            step.UnknownRun == 3 && !step.History.Contains("Read"), "unknown tail limit");
        var afterUnknown = alternate!.Advance(rejected)!;
        Check(afterUnknown.Order.Contains("+EmptyString+EmptyString)") && afterUnknown.Advance(integer) is
            { Index: 18, UnknownRun: 0, History: " 16=? 17=ReadInt32" }, "resume after one unknown");
        Check(initial.Advance(scene) == null && alternate.Advance(rejected + rejected) == null &&
            alternate.Advance(rejected + integer) == null && alternate.Advance("InvalidOperationException: " + rejected) == null,
            "ambiguous version traces");
        Check(initial.Advance(integer + integer) == null && initial.Advance(integer.Replace("Transporter", "Unrelated")) == null &&
            initial.Advance(integer.Replace("GoToReplay", "Other")) == null && initial.Advance(integer.Replace("160", "210")) == null &&
            (initial with { Index = 128 }).Advance(integer) is { Index: 128, Finished: true }, "ambiguous, unrelated or excessive steps");
        string path = Path.Combine(directory, $"test-field-{Guid.NewGuid():N}.log");
        try
        {
            File.WriteAllText(path, "old" + integer);
            var marker = ReplayLogPosition.Mark(path)!;
            Check(marker.ReadNew(path).Length == 0, "stale trace");
            File.AppendAllText(path, integer);
            Check(marker.ReadNew(path) == integer, "log offset");
            File.WriteAllText(path, "new");
            Check(marker.ReadNew(path).Length == 0, "truncated log");
        }
        finally { File.Delete(path); }
    }

    static void CheckRounds(ChampionSeason cup)
    {
        int rounds = 0, size = 0, bursts = 0, total = 0;
        foreach (var match in cup.Matches)
        foreach (var r in match.Rounds)
        {
            var payload = r.Recording ?? throw new Exception("No recording");
            var fight = CupReplay.Unpack(payload);
            size += payload.Length;
            rounds++;
            total += fight.Events.Count;
            Check(fight.Round == r.Round && fight.RedWon == (r.Winner == match.Red) &&
                fight.Units.Take(5).Sum(u => u.Power) == r.RedPower && fight.Units.Skip(5).Sum(u => u.Power) == r.BluePower,
                "stored lineup or winner differs from recording");
            var hp = fight.Units.Select(u => u.Hp).ToArray();
            var max = hp.ToArray();
            int t = 0;
            foreach (var e in fight.Events)
            {
                Check(e.Ms >= t && e.Ms <= fight.Duration, "bad event time");
                t = e.Ms;
                if (e.Kind == CupAction.Burst)
                {
                    bursts++;
                    var unit = fight.Units[e.Source];
                    Check(hp[e.Source] > 0 && (unit.Burst == e.Amount || unit.Burst == 5 || GameData.Instance.CharacterTable[unit.Tid].ResourceId == 16 && e.Amount == 1), "invalid burst step");
                }
                if (e.Kind is CupAction.Hit or CupAction.Critical or CupAction.Skill or CupAction.HpCost or CupAction.Counter) hp[e.Target] -= e.Amount;
                if (e.Kind is CupAction.Heal or CupAction.Revive) hp[e.Target] += e.Amount;
                if (e.Kind == CupAction.MaxHp)
                {
                    max[e.Target] = e.Amount;
                    hp[e.Target] = Math.Min(hp[e.Target], e.Amount);
                }
                Check(hp[e.Target] >= 0 && hp[e.Target] <= max[e.Target], "HP out of range");
                if (e.Kind == CupAction.Down) Check(hp[e.Target] == 0, "down without lethal damage");
            }
            int delta = hp.Take(5).Count(x => x > 0) - hp.Skip(5).Count(x => x > 0);
            if (delta != 0) Check((delta > 0) == fight.RedWon, "wrong winner after playback");
            else
            {
                var ratios = hp.Select((v,i) => (double)v / max[i]).ToArray();
                if (ratios.Take(5).Sum() != ratios.Skip(5).Sum())
                    Check((ratios.Take(5).Sum() > ratios.Skip(5).Sum()) == fight.RedWon, "timeout winner mismatch");
            }
        }
        Check(rounds >= 159*3 && bursts > 0, "incomplete season or burst never triggered");
        Console.WriteLine($"PASS: champion playback verified {rounds} rounds, {total} events, {bursts} burst steps, {size} bytes");
    }

    public static async Task Run(Uri address, Func<CoreInfo> state, ArenaClock clock, string save,
        Action reload, Func<Task<ResGetChampionArena>> readEntry, Func<byte[],Task<ResGetChampionArenaReplay>> report,
        Func<Task<ResChampionArenaFinalList>> finals, Func<ChampionMatch,Task> rejectChanges)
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
            if (i == 2)
            {
                var m = Cup().Matches.First();
                var round = m.Rounds[0];
                string route = path + "/Replay/" + Convert.ToHexString(m.Id) + "/1";
                Check(page.Contains(route), "missing round replay link");
                http.DefaultRequestHeaders.Authorization = null;
                Check((await http.GetAsync(route)).StatusCode == HttpStatusCode.Unauthorized, "unprotected replay");
                http.DefaultRequestHeaders.Authorization = auth;
                Check((await http.GetAsync(route + "7")).StatusCode == HttpStatusCode.NotFound, "nonexistent round");
                var recording = await http.GetStringAsync(route);
                Check((await report(m.Id)).Replays.All(r => r.DownloadUrl == ""), "trial enabled by default");
                async Task<int> Trial(string tokenValue) => (int)(await http.PostAsync(route + "/Trial",
                    new FormUrlEncodedContent(new Dictionary<string,string> { ["__RequestVerificationToken"] = tokenValue }))).StatusCode;
                Check(await Trial("") == 400, "trial without csrf");
                http.DefaultRequestHeaders.Authorization = null;
                Check(await Trial(csrf) == 401, "trial without admin");
                http.DefaultRequestHeaders.Authorization = auth;
                Check(await Trial(csrf) == 302, "cannot enable trial");
                var rows = (await report(m.Id)).Replays;
                var uri = new Uri(rows.Single(r => r.DownloadUrl.Length > 0 && r.Round == 1).DownloadUrl);
                Check(rows.Select(r => r.DownloadUrl).Distinct().Count() == m.Rounds.Count &&
                    rows.All(r => new Uri(r.DownloadUrl).IsLoopback && new Uri(r.DownloadUrl).Port == address.Port), "missing or duplicate trial URL");
                Check((await report(Cup().Matches[1].Id)).Replays.All(r => r.DownloadUrl == ""), "trial leaked");
                using var viewer = new HttpClient(new HttpClientHandler { UseProxy = false });
                foreach (var row in rows)
                {
                    var file = await viewer.GetByteArrayAsync(row.DownloadUrl);
                    using var inflater = new System.IO.Compression.DeflateStream(new MemoryStream(file),
                        System.IO.Compression.CompressionMode.Decompress);
                    using var decoded = new MemoryStream();
                    inflater.CopyTo(decoded);
                    var raw = decoded.ToArray();
                    var versionBytes = System.Text.Encoding.UTF8.GetBytes(EpinelPS.Utils.GameConfig.Root.TargetVersion);
                    Check(raw.Length > 200 && raw[0] == 0x98 && raw[1] == 0xa0 + versionBytes.Length &&
                        raw.Skip(2).Take(versionBytes.Length).SequenceEqual(versionBytes) &&
                        raw[2 + versionBytes.Length] == row.Round, "wrong version or round");
                }
                var data = await viewer.GetByteArrayAsync(uri);
                Check(data.Length > 0 &&
                    Enumerable.SequenceEqual(data, await viewer.GetByteArrayAsync(uri)), "invalid trial or retry");
                var html = await http.GetStringAsync(route);
                string revision = Regex.Match(html, "name=\"revision\" value=\"([^\"]+)\"").Groups[1].Value;
                async Task<int> Change(string order, string proof, bool scan = false, bool probe = false) => (int)(await http.PostAsync(route + "/Layout",
                    new FormUrlEncodedContent(new Dictionary<string,string> { ["__RequestVerificationToken"] = proof,
                        ["revision"] = revision, ["order"] = order, ["scan"] = scan.ToString(), ["probe"] = probe.ToString() }))).StatusCode;
                Check(await Change("Round", csrf, true, true) == 409 && await Change("Round", "", probe:true) == 400 && await Change("Round", "") == 400, "layout without csrf");
                http.DefaultRequestHeaders.Authorization = null;
                Check(await Change("Round", csrf) == 401, "layout without login");
                http.DefaultRequestHeaders.Authorization = auth;
                Check(await Change(string.Join(",", Enumerable.Repeat("Nil", 129)), csrf) == 409, "oversized outer array");
                Check(await Change("Zero,Zero,Zero,Zero,Transporter(" + string.Join("+", Enumerable.Repeat("Nil", 129)) + ")", csrf) == 409, "oversized inner array");
                Check(await Change("Round,Round", csrf) == 409 && await Change("Unknown", csrf) == 409, "unsafe layout");
                const string prefix = "ClientVersion,StaticVersion,Round,EmptyString,";
                Check(await Change(prefix + "Transporter(RedTeam+RedTeam)", csrf) == 409 &&
                    await Change("Transporter(Level)", csrf) == 409 &&
                    await Change(prefix + "Transporter(Unknown)", csrf) == 409, "invalid nested layout");
                Check(await Change("IsRedWin, Round", csrf) == 302 && await Change("Round", csrf) == 409, "layout stale write");
                using var switched = new System.IO.Compression.DeflateStream(new MemoryStream(await viewer.GetByteArrayAsync(uri)),
                    System.IO.Compression.CompressionMode.Decompress);
                Check(switched.ReadByte() == 0x92 && switched.ReadByte() == (round.Winner == m.Red ? 0xc3 : 0xc2) &&
                    switched.ReadByte() == 1 && switched.ReadByte() == -1, "same URL did not reflect new order");
                html = await http.GetStringAsync(route);
                revision = Regex.Match(html, "name=\"revision\" value=\"([^\"]+)\"").Groups[1].Value;
                Check(await Change("Zero,Zero,Zero,Zero,Transporter(RedTeam+BlueTeam+Round),EmptyArray", csrf) == 302, "nested switch");
                using var nested = new System.IO.Compression.DeflateStream(new MemoryStream(await viewer.GetByteArrayAsync(uri)),
                    System.IO.Compression.CompressionMode.Decompress);
                int Value()
                {
                    int tag = nested.ReadByte();
                    if (tag is >= 0 and <= 127) return tag;
                    Check(tag == 0xd2, "expected integer");
                    var word = new byte[4];
                    nested.ReadExactly(word);
                    return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(word);
                }
                Check(nested.ReadByte() == 0x96 && Value() + Value() + Value() + Value() == 0 &&
                    nested.ReadByte() == 0x93, "transporter header");
                var units = CupReplay.Unpack(round.Recording!).Units;
                for (int iSlot = 0; iSlot < 10; iSlot++)
                {
                    if (iSlot % 5 == 0) Check(nested.ReadByte() == 0xdd && Value() + Value() + Value() == 0 &&
                        Value() == 5, "team count");
                    var unit = units[iSlot];
                    Check(nested.ReadByte() == 0x9a && Value() == unit.Tid && Value() == unit.Costume &&
                        Value() == unit.Power && Value() == unit.Burst && Value() == unit.Hp && Value() == unit.Attack &&
                        Value() == unit.Defense && Value() == unit.Skill1 && Value() == unit.Skill2 && Value() == unit.Ultimate,
                        "team slot or unit stats");
                }
                Check(Value() == 1 && nested.ReadByte() == 0x90 && nested.ReadByte() == -1, "nested boundary");
                async Task<byte[]> DownloadLayout(string order, bool scan = false, bool probe = false)
                {
                    html = await http.GetStringAsync(route);
                    revision = Regex.Match(html, "name=\"revision\" value=\"([^\"]+)\"").Groups[1].Value;
                    Check(await Change(order, csrf, scan, probe) == 302, "switch layout");
                    using var unpack = new System.IO.Compression.DeflateStream(new MemoryStream(await viewer.GetByteArrayAsync(uri)),
                        System.IO.Compression.CompressionMode.Decompress);
                    using var output = new MemoryStream();
                    unpack.CopyTo(output);
                    return output.ToArray();
                }

                foreach (int count in new[] { 15, 16, 17, 32, 128 })
                {
                    // Check both boundaries on the same live URL. 128 empty strings also
                    // exceed the original 384-character limit by a wide margin.
                    string inner = string.Join("+", Enumerable.Repeat("EmptyString", count - 1).Append("Round"));
                    string outer = string.Join(",", Enumerable.Repeat("Zero", 4).Append($"Transporter({inner})")
                        .Concat(Enumerable.Repeat("EmptyArray", count - 6)).Append("False"));
                    byte[] raw = await DownloadLayout(outer);
                    byte[] header = count == 15 ? [(byte)0x9f] : [0xdc, 0, (byte)count];
                    var expected = header.Concat(new byte[4]).Concat(header)
                        .Concat(Enumerable.Repeat((byte)0xa0, count - 1)).Append((byte)1)
                        .Concat(Enumerable.Repeat((byte)0x90, count - 6)).Append((byte)0xc2);
                    Check(raw.SequenceEqual(expected), $"wrong MessagePack array header or field alignment at {count}");
                }
                byte[] floats = await DownloadLayout("FloatZero,DoubleZero");
                Check(floats.Length == 15 && floats[0] == 0x92 && floats[1] == 0xca && floats[6] == 0xcb, "float tags");
                var versionCase = await DownloadLayout("Zero", probe: true);
                var versionPage = await http.GetStringAsync(route);
                Check(versionPage.Contains("name=\"probe\"") && versionPage.Contains("Round,PackVersion,Transporter(")
                    && versionCase[0] == 0x99 && versionCase.AsSpan().IndexOf(new byte[] { 0x9f, 0x90, 0x90, 0x90, 0x90, 0x80 }) > 0,
                    "version diagnostics or changed inner prefix");
                var manualVersion = await DownloadLayout("StaticVersion,ClientVersion,Round,PackVersion,Transporter(" +
                    TransporterFieldCheck.BasePrefix + "),EmptyArray,EmptyString,Units,Duration");
                Check(versionCase.SequenceEqual(manualVersion), "inconsistent version layout");
                byte[] candidate = await DownloadLayout("Zero", true);
                Check(candidate[0] == 0x99 && candidate.AsSpan().IndexOf(new byte[] {0xdc,0,16,0x90,0x90,0x90,0x90,0x80}) > 0,
                    "missing first diagnostic field");
                Check((await http.GetStringAsync(route)).Contains("name=\"scan\""), "missing field check control");
                CheckFieldSteps(Path.GetDirectoryName(save)!);
                Console.WriteLine("PASS: replay 15/16/17/32/128 fields, exact payloads, log correlation and controlled progression");
                Check(await Trial(csrf) == 302 && (await viewer.GetAsync(uri)).StatusCode == HttpStatusCode.NotFound, "old URL active");
                Console.WriteLine("PASS: per-round replay downloads, access, retry and replacement");
                Check(recording.Contains("\"Preview\":false") && recording.Contains("\"Events\":[{") &&
                    recording.Contains("id=\"seek\"") && !recording.Contains("Csn"), "recording not rendered or private identifier exposed");
                try
                {
                    m.Rounds[0] = round with { Recording = null };
                    var preview = await http.GetStringAsync(route);
                    Check(preview.Contains("\"Preview\":true") && preview.Split("<form")[0] == (await http.GetStringAsync(route)).Split("<form")[0] &&
                        m.Rounds[0].Recording == null && m.Rounds[0].Winner == round.Winner, "legacy preview mutated result or rerolled");
                    m.Rounds[0] = round with { Recording = [1,2,3] };
                    Check((await http.GetAsync(route)).StatusCode == HttpStatusCode.Conflict, "corrupt record accepted");
                }
                finally { m.Rounds[0] = round; }
                Console.WriteLine("PASS: champion recording authorization, missing, corrupt, legacy and deterministic preview");
            }
            if (i == 24) CheckRounds(Cup());
            if (i == 1) Check(page.Contains("触发小组赛"), "missing trigger");
            if (i == 2) Check(page.Contains("公布小组赛结果") && Cup().Matches.Count == 96, "league battle produced premature bracket");
            if (i == 3) Check(page.Contains("开放 64 强应援") && Cup().Matches.Count == 128, "league draw");
            if (i == 25) Check(page.Contains("本届冠军") && await Step(i, i+1) == 409, "last phase not final");
        }
        Check(World().ChampionResults.Count == seasons + 1 && Cup().Settled && World().ChampionResults.Last().Standings.Count == 64,
            "manual settlement duplicated or incomplete");
        DateTime opening = new(2026,12,17,2,0,0,DateTimeKind.Utc);
        Check(end == opening.AddHours(18), "legacy fixture reset moved");
        clock.Now = new DateTimeOffset(opening.AddHours(13));
        var migrated = await readEntry();
        Check(Cup().StartUtc == opening && Cup().EndUtc == opening.AddHours(253) &&
            migrated.Schedule.ScheduleType == ChampionArenaScheduleType.TeamSet &&
            Cup().Players.Count == 64 && Cup().Matches.Count == 0, "legacy result did not switch before reset");
        reload();
        clock.Now = new DateTimeOffset(end);
        Check(await Step(25, 26) == 409, "expired season accepted");
        await readEntry();
        Check(World().ChampionResults.Count == seasons + 1 && Cup().StartUtc == opening && Cup().EarlyStartsUtc == null,
            "manual times leaked into next season or repeat settlement");

        // A new cup advances on the wall clock while the game is closed.
        start = Cup().StartUtc;
        clock.Now = new DateTimeOffset(start.AddHours(58));
        var delayed = await Page(2);
        Check(delayed.Contains("同步本阶段战况") && Cup().Matches.Count == 0, "dashboard must be read-only at a missed battle");
        Check(await Step(2, 3) == 409 && await Step(2, 2) == 302 && await Step(2, 2) == 409, "stale sync or unintended advance");
        Check(Cup().Matches.Count == 96 && Cup().Matches.All(m => m.Winner > 0) && Cup().EarlyStartsUtc == null,
            "synchronizing a due battle must not change the next deadline or draw early");
        var synced = await readEntry();
        Check(synced.Schedule.ScheduleType == ChampionArenaScheduleType.LeagueBattle &&
            synced.Schedule.Schedules.Single().OnlyOnce.EndAt == start.AddHours(59).Ticks, "natural clock after sync");
        Console.WriteLine("PASS: read-only admin refresh and explicit catch-up process only due championship matches");
        foreach (var (day, size) in new[] { (19,64), (20,32), (21,16), (23,8), (24,4), (26,2) })
        {
            var from = new DateTimeOffset(2026,12,day,23,0,0,TimeSpan.FromHours(8));
            clock.Now = from.AddSeconds(-1);
            Check((await readEntry()).Schedule.ScheduleType.ToString() != $"Betting{size}", "early cheer");
            clock.Now = from;
            var current = (await readEntry()).Schedule;
            var span = current.Schedules.Single().OnlyOnce;
            Check(current.ScheduleType.ToString() == $"Betting{size}" && span.StartAt == from.UtcTicks &&
                span.EndAt == from.AddHours(22).UtcTicks && Cup().Matches.Count(m => m.Size == size && m.Winner == 0) == size/2,
                $"wrong cheer window or draw {size}");
            clock.Now = from.AddHours(22);
            Check((await readEntry()).Schedule.ScheduleType.ToString() == $"Battle{size}" &&
                Cup().Matches.Where(m => m.Size == size).All(m => m.Winner != 0), $"late close {size}");
        }
        var championship = Cup().Matches.Single(m => m.Size == 2);
        Check((await readEntry()).BadgeData.NextSchedule.Schedules.Single().OnlyOnce.EndAt == opening.AddDays(14).Ticks,
            "battle screen ended the result display before next opening");
        Cup().Cheers.Add(new((long)adminId, championship.Id, championship.Winner));
        int RewardMails() => state().Users.Single(u => u.ID == adminId).MailDatas.Values.Count(m =>
            m.Title?.Str == "冠军竞技场 · 应援奖励");
        int prior = RewardMails();
        clock.Now = new DateTimeOffset(opening.AddHours(252));
        var final = await readEntry();
        Check(final.BadgeData.NextSchedule.Schedules.Single().OnlyOnce.StartAt == opening.AddDays(14).Ticks &&
            Cup().Settled && Cup().Matches.Count == 159, "final standings or next opening");
        clock.Now = clock.Now.AddHours(1);
        var gap = await readEntry();
        Check(gap.ChampionArenaContentsState == ChampionArenaContentsState.Success &&
            gap.Schedule.ScheduleType == ChampionArenaScheduleType.Battle2Result &&
            gap.Schedule.Schedules.Single().OnlyOnce.EndAt == opening.AddDays(14).Ticks &&
            !gap.BadgeData.CanTeamSet && !gap.BadgeData.HasUncheckedBetting &&
            RewardMails() == prior + 1 && Cup().Cheers.All(c => c.Claimed), "result display or cheer expiry");
        var bracket = await finals();
        var winner = bracket.Matches.Single(m => m.Type == ChampionArenaBattleType.Battle2);
        Check(bracket.Matches.Count == 7 && winner.IsMatch && winner.WinnerUsn == championship.Winner &&
            winner.WinnerUsn == World().ChampionResults.Last().Standings.Single(r => r.Place == 1).Id &&
            bracket.BettingHistory == null && bracket.NonReceivedBettingHistory == null, "missing winner or stale cheer");
        var rounds = await report(championship.Id);
        Check(rounds.Replays.Count >= 3, "settlement dropped final rounds");
        await rejectChanges(championship);
        reload();
        Check(bracket.Equals(await finals()) && rounds.Equals(await report(championship.Id)) &&
            RewardMails() == prior + 1 && World().ChampionResults.Count == seasons + 2,
            "results changed, disappeared or paid twice on reload");
        Console.WriteLine("PASS: champion remains visible with unchanged reports and closed rewards after restart");
        // A recovered winner without a recording must never be simulated again.
        Cup().Matches.Single(m => m.Size == 2).Rounds.Clear();
        EpinelPS.Utils.GameConfig.Root.ChampionOpeningDelayHours["2026-12-31"] = 3;
        clock.Now = new DateTimeOffset(opening.AddDays(14));
        var delayedResult = await readEntry();
        Check(delayedResult.BadgeData.NextSchedule.Schedules.Single().OnlyOnce.StartAt == clock.Now.AddHours(3).UtcTicks &&
            delayedResult.Schedule.Schedules.Single().OnlyOnce.EndAt == clock.Now.AddHours(3).UtcTicks &&
            bracket.Equals(await finals()) && (await report(championship.Id)).Replays.Count == 0 &&
            RewardMails() == prior + 1, "delayed opening or unavailable final recording");
        Console.WriteLine("PASS: standings-only final preserves the winner without inventing rounds during maintenance");
        clock.Now = clock.Now.AddHours(3);
        var nextCup = await readEntry();
        Check(Cup().StartUtc == clock.Now.UtcDateTime && Cup().EndUtc == opening.AddDays(14).AddHours(253) &&
            nextCup.Schedule.Schedules.Single().OnlyOnce.EndAt == opening.AddDays(14).AddHours(55).Ticks &&
            Cup().Matches.Count == 0 && RewardMails() == prior + 1 &&
            World().ChampionResults.Count == seasons + 2, "rollover or duplicate settlement");
        Console.WriteLine("PASS: legacy migration, six local cheer windows, break, restart and delayed opening");
    }

    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
}
