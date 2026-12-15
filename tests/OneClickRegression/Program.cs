using System.Diagnostics;
using System.Text;
using Nikke.OneClick;

// Runs the real switching code on a synthetic client in a temp folder; Windows itself is faked.
int failures = 0;
async Task Test(string name, Func<Task> body)
{
    try { await body(); Console.WriteLine("PASS " + name); }
    catch (Exception e) { failures++; Console.WriteLine($"FAIL {name}: {e.Message}"); }
}
static void Is(bool ok, string what) { if (!ok) throw new Exception(what); }
static async Task<string> Fails(Func<Task> body)
{
    try { await body(); } catch (Exception e) { return e.Message; }
    throw new Exception("expected a failure");
}

const string Other = "# someone else é\r\n0.0.0.0 insightjs.com\r\n127.0.0.1 mt.bd2.pmang.cloud\r\n";
const string Uu = "43.169.55.10 global-lobby.nikke-kr.com #uu_acc\r\n";

await Test("hosts block round-trips and keeps other lines byte for byte", () =>
{
    foreach (var text in new[] { Other, "", "no newline at end" })
    {
        var with = HostsFile.WithBlock(text, "127.0.0.2");
        Is(HostsFile.PointsTo(with, "127.0.0.2") && HostsFile.HasBlock(with), "not applied");
        Is(HostsFile.WithBlock(with, "127.0.0.2") == with, "not idempotent");
        Is(HostsFile.WithoutBlock(with) == text, "other lines changed");
    }
    // ServerSelector appends its block after one blank line, without a final newline.
    var old = Other + "\r\n" + HostsFile.WithBlock("", "127.0.0.2").Trim();
    Is(HostsFile.PointsTo(old, "127.0.0.2") && HostsFile.WithoutBlock(old) == Other, "ServerSelector block not handled");
    Is(HostsFile.WithBlock(Other, "127.0.0.2").IndexOf("# begin ServerSelector entries") == 2, "ServerSelector could not revert this");
    return Task.CompletedTask;
});
await Test("UU rewriting hosts is detected", () =>
{
    var rewritten = HostsFile.WithBlock(Other, "127.0.0.2").Replace("127.0.0.2 global-lobby", "#uu_acc127.0.0.2 global-lobby") + Uu;
    Is(!HostsFile.PointsTo(rewritten, "127.0.0.2"), "still counted as local");
    Is(HostsFile.TouchedByUu(rewritten) && HostsFile.ForeignLines(rewritten).Single() == Uu.Trim(), "line not reported");
    Is(HostsFile.WithoutBlock(rewritten) == Other + Uu, "UU's own line must stay");
    Is(!HostsFile.TouchedByUu(Other + "1.2.3.4 other.game #uu_acc\r\n"), "another game's UU line is not ours");
    return Task.CompletedTask;
});
await Test("a damaged hosts block is refused", async () =>
{
    using var t = new World();
    t.Machine.Hosts = "# begin ServerSelector entries\r\n127.0.0.2 global-lobby.nikke-kr.com\r\n" + Other;
    var before = t.State();
    await Fails(() => t.Switch(Mode.Official));
    Is(t.State() == before, "state changed");
});
await Test("local to official and back; official set is byte-identical to the original", async () =>
{
    using var t = new World();
    var pristine = t.OfficialFiles;
    await t.Switch(Mode.Local);
    Is(t.Missing(Mode.Local) == null, "local incomplete: " + t.Missing(Mode.Local));
    Is(t.Read(World.Sodium) == "patched" && t.Read(World.Sodium + ".bak") == "official-sodium-462848", "sodium not patched");
    var localState = t.State();
    await t.Switch(Mode.Local);
    Is(t.State() == localState, "second local switch changed something");

    await t.Switch(Mode.Official);
    Is(t.Missing(Mode.Official) == null && t.Missing(Mode.Local) != null, "official incomplete");
    Is(t.Machine.Hosts == Other && !t.Machine.Ca, "system not restored");
    foreach (var (file, content) in pristine) Is(t.Read(file) == content, "differs from official: " + file);
    Is(!File.Exists(Path.Combine(t.Layout.Client, World.Sodium + ".bak")), "backup left in official set");
    Is(Directory.Exists(Path.Combine(t.Layout.Client, "Unity")), "shared resources moved");

    t.Write("NIKKE/game/new-official-file", "x"); // official launcher updates its own set
    await t.Switch(Mode.Local);
    Is(t.State() == localState.Replace("|parked:none", "|parked:official"), "local set not restored as it was");
    Is(!File.Exists(Path.Combine(t.Layout.Client, "NIKKE/game/new-official-file")), "official update leaked into local");
});
await Test("UU active blocks the local switch and changes nothing", async () =>
{
    using var t = new World();
    t.Machine.Hosts = Other + Uu;
    var before = t.State();
    Is((await Fails(() => t.Switch(Mode.Local))).Contains("UU"), "reason missing");
    Is(t.State() == before, "state changed");
});
await Test("a running game blocks switching", async () =>
{
    using var t = new World();
    t.Machine.Running = ["nikke"];
    var before = t.State();
    await Fails(() => t.Switch(Mode.Official));
    Is(t.State() == before, "state changed");
});
foreach (var mode in new[] { Mode.Local, Mode.Official })
    await Test($"failed check after switching to {mode} restores hosts, certificate and client set", async () =>
    {
        using var t = new World();
        await t.Switch(Mode.Local);
        await t.Switch(Mode.Official);
        if (mode == Mode.Official) await t.Switch(Mode.Local);
        var before = t.State();
        t.Machine.BreakCheck = true;
        Is((await Fails(() => t.Switch(mode))).Contains("已恢复到切换前的状态"), "undo not reported");
        Is(t.State() == before, $"not restored:\n{before}\n{t.State()}");
    });
await Test("a locked folder undoes the half-finished swap", async () =>
{
    using var t = new World();
    await t.Switch(Mode.Local);
    await t.Switch(Mode.Official);
    var before = t.State();
    using (File.Open(Path.Combine(t.Layout.Client, "NIKKE/game/nikke.exe"), FileMode.Open, FileAccess.Read, FileShare.None))
        await Fails(() => t.Switch(Mode.Local));
    Is(t.State() == before, "not restored");
});
await Test("an interrupted swap is finished next time, in either direction", async () =>
{
    foreach (var mode in new[] { Mode.Local, Mode.Official })
    {
        using var t = new World();
        await t.Switch(Mode.Local);
        await t.Switch(Mode.Official);
        // Power loss after the launcher was swapped but before the game was.
        var c = t.Layout.Client;
        Directory.CreateDirectory(Path.Combine(c, "profile-official"));
        Directory.Move(Path.Combine(c, "Launcher"), Path.Combine(c, "profile-official/Launcher"));
        Directory.Move(Path.Combine(c, "profile-local/Launcher"), Path.Combine(c, "Launcher"));
        await t.Switch(mode);
        Is(t.Missing(mode) == null, $"{mode}: {t.Missing(mode)}");
    }
});
await Test("local client follows the server version from the official set, keeping the old one", async () =>
{
    using var t = new World();
    await t.Switch(Mode.Local);
    await t.Switch(Mode.Official);
    t.Write(World.Version, "header 155.8.2 tail");
    t.Config("155.8.2");
    await t.Switch(Mode.Local);
    Is(Installation.GameVersion(t.Layout.Client) == "155.8.2" && t.Missing(Mode.Local) == null, "not updated");
    Is(Directory.GetDirectories(t.Layout.Backups, "client-154.8.6-*").Length == 1, "old client not kept");
});
await Test("a launcher that updated itself is put back to the supported version", async () =>
{
    using var t = new World();
    var exe = Path.Combine(t.Layout.Client, "Launcher/nikke_launcher.exe");
    File.Copy(Environment.ProcessPath!, exe, true);
    Is(t.Missing(Mode.Local) != null && Installation.LauncherVersion(t.Layout.Client)! > ClientFiles.NewestLocalLauncher, "setup");
    Is((await Fails(() => t.Switch(Mode.Local))).Contains("0.0.6.903"), "missing backup not reported");
    Directory.CreateDirectory(Path.Combine(t.Layout.LauncherSeed, "intl_service"));
    File.WriteAllText(Path.Combine(t.Layout.LauncherSeed, "nikke_launcher.exe"), "launcher");
    File.WriteAllText(Path.Combine(t.Layout.LauncherSeed, "intl_service/intl_cacert.pem"), "launcher roots\n");
    await t.Switch(Mode.Local);
    Is(File.ReadAllText(exe) == "launcher" && t.Missing(Mode.Local) == null, "not restored");
});
await Test("a version nobody has is refused with both versions named", async () =>
{
    using var t = new World();
    await t.Switch(Mode.Local);
    await t.Switch(Mode.Official);
    t.Config("156.1.1");
    var before = t.State();
    var message = await Fails(() => t.Switch(Mode.Local));
    Is(message.Contains("156.1.1") && message.Contains("154.8.6"), message);
    Is(t.State() == before, "state changed");
});
await Test("restart ends only this installation's server", async () =>
{
    using var t = new World();
    var name = "OneClickServer" + Guid.NewGuid().ToString("N")[..8] + ".exe";
    string Copy(string folder)
    {
        var path = Path.Combine(t.Layout.Root, folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Path.Combine(Environment.SystemDirectory, "ping.exe"), path);
        return path;
    }
    static Process Run(string exe) => Process.Start(new ProcessStartInfo(exe, "-n 60 127.0.0.1") { CreateNoWindow = true, UseShellExecute = false })!;
    string mine = Copy("live"), theirs = Copy("calibration-server");
    Is(ServerProcess.Stop(mine) == 0 && ServerProcess.OtherFolder(mine) == null, "found a server that is not running");
    using var a = Run(mine);
    using var b = Run(theirs);
    try
    {
        await Task.Delay(500);
        Is(!a.HasExited && !b.HasExited, "stand-ins did not stay up");
        Is(ServerProcess.OtherFolder(mine) == Path.GetDirectoryName(theirs), "other copy not recognized");
        Is(ServerProcess.Stop(mine) == 1 && a.HasExited, "own server not ended");
        Is(!b.HasExited, "the other copy was ended");
    }
    finally
    {
        foreach (var p in new[] { a, b }) if (!p.HasExited) { p.Kill(); p.WaitForExit(); }
    }
    Is(ServerProcess.OtherFolder(mine) == null, "still reported after exit");
});
return failures == 0 ? 0 : 1;

sealed class FakeMachine : IMachine
{
    internal string Hosts = "";
    internal bool Ca, BreakCheck;
    internal string[] Running = [];
    public string ReadHosts() => Hosts;
    public void WriteHosts(string text) => Hosts = text;
    public bool CaInstalled() => Ca;
    public void InstallCa() => Ca = true;
    public void RemoveCa() => Ca = false;
    public string[] RunningClient() => Running;
    public void StopHelpers() { }
    public string[] Resolve(string domain) => BreakCheck ? ["127.0.0.2", "9.9.9.9"] : HostsFile.HasBlock(Hosts) ? ["127.0.0.2"] : ["43.1.1.1"];
    public Task CheckRoute() => Task.CompletedTask;
}

sealed class World : IDisposable
{
    internal const string Plugins = "NIKKE/game/nikke_Data/Plugins/x86_64/", Sodium = Plugins + "sodium.dll", Version = "NIKKE/game/nikke_Data/globalgamemanagers";
    private readonly string root = Path.Combine(AppContext.BaseDirectory, "world-" + Guid.NewGuid().ToString("N")[..8]);
    internal Installation Layout { get; }
    internal FakeMachine Machine { get; } = new() { Hosts = "# someone else é\r\n0.0.0.0 insightjs.com\r\n127.0.0.1 mt.bd2.pmang.cloud\r\n" };
    internal Dictionary<string, string> OfficialFiles { get; } = new()
    {
        [Version] = "2021.3.56f2 header 154.8.6 tail", ["NIKKE/game/nikke.exe"] = "game", [Sodium] = "official-sodium-462848",
        [Plugins + "intl_cacert.pem"] = "public roots\r\nlast line\r\n", ["Launcher/nikke_launcher.exe"] = "launcher",
        ["Launcher/intl_service/intl_cacert.pem"] = "launcher roots\n", ["sail_files/sail_version.dat"] = "75"
    };

    internal World()
    {
        Layout = new Installation(root, Path.Combine(root, "hosts"));
        foreach (var (file, content) in OfficialFiles) Write(file, content);
        Write("Unity/shared.bundle", "resources");
        Directory.CreateDirectory(Layout.ServerDir);
        File.WriteAllText(Path.Combine(Layout.ServerDir, "sodium.dll"), "patched");
        File.WriteAllText(Path.Combine(Layout.ServerDir, "myCA.pem"), "LOCAL CA");
        Config("154.8.6");
    }

    internal void Config(string version) => File.WriteAllText(Path.Combine(Layout.ServerDir, "gameconfig.json"), $"{{\"TargetVersion\":\"{version}\"}}");
    private Switcher New() => new(Layout, Machine, _ => { }) { SettleFor = TimeSpan.Zero };
    internal Task Switch(Mode mode) => New().Switch(mode);
    internal string? Missing(Mode mode) => New().Missing(mode);
    internal string Read(string file) => File.ReadAllText(Path.Combine(Layout.Client, file), Encoding.Latin1);
    internal void Write(string file, string text)
    {
        var path = Path.Combine(Layout.Client, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text, Encoding.Latin1);
    }

    /// <summary>Everything a switch may change in the active set and the system, as one comparable string.</summary>
    internal string State()
    {
        var files = ClientFiles.Items.Select(i => Path.Combine(Layout.Client, i)).Where(Directory.Exists)
            .SelectMany(d => Directory.GetFiles(d, "*", SearchOption.AllDirectories)).Order()
            .Select(f => Path.GetRelativePath(Layout.Client, f) + "=" + File.ReadAllText(f, Encoding.Latin1));
        var parked = string.Join(",", Directory.GetDirectories(Layout.Client, "profile-*").Select(d => Path.GetFileName(d)["profile-".Length..]).Order());
        return $"{Machine.Hosts}|{Machine.Ca}|{string.Join(";", files)}|parked:{(parked.Length == 0 ? "none" : parked)}";
    }

    public void Dispose() => Directory.Delete(root, true);
}
