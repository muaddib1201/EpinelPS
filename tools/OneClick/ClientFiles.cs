using System.Security.Cryptography;

namespace Nikke.OneClick;

/// <summary>
/// The client exists twice: one set in Clients\NIKKE (active) and the other parked in
/// profile-local or profile-official next to it. The launcher registers one fixed path, so
/// switching renames folders instead of changing the path. Game resources (Unity) are shared.
/// </summary>
internal sealed class ClientFiles(Installation layout, Action<string> note)
{
    internal static readonly string[] Items = ["Launcher", "NIKKE", "sail_files", ".tiny_cache"];
    /// <summary>Newer launchers reject the local certificate (file check, and login error 4/60).</summary>
    internal static readonly Version NewestLocalLauncher = new(0, 0, 6, 858);
    private static readonly byte[] CaMarker = "\nGood SSL Ca"u8.ToArray();

    internal string Parked(Mode mode) => Path.Combine(layout.Client, mode == Mode.Local ? "profile-local" : "profile-official");
    private static Mode Other(Mode mode) => mode == Mode.Local ? Mode.Official : Mode.Local;

    /// <summary>
    /// The parked set is the one not in use; before the first split the client is the local one.
    /// Null when a switch was interrupted half-way; Activate then finishes it.
    /// </summary>
    internal Mode? Active => (Directory.Exists(Parked(Mode.Local)), Directory.Exists(Parked(Mode.Official))) switch
    {
        (true, true) => null,
        (true, false) => Mode.Official,
        _ => Mode.Local
    };

    private static string Plugins(string dir) => Path.Combine(dir, "NIKKE", "game", "nikke_Data", "Plugins", "x86_64");
    private static string Sodium(string dir) => Path.Combine(Plugins(dir), "sodium.dll");
    private static string[] CertLists(string dir) =>
        [Path.Combine(Plugins(dir), "intl_cacert.pem"), Path.Combine(dir, "Launcher", "intl_service", "intl_cacert.pem")];

    // ---- two sets -------------------------------------------------------------------------

    /// <summary>Creates the missing set as a copy of the active one. Built in a temp folder, so an interrupted copy is never used.</summary>
    internal void EnsureSet(Mode mode, string? launcherSource = null)
    {
        if (Active == mode || Directory.Exists(Parked(mode))) return;
        note($"首次使用：正在为{Name(mode)}准备一套独立的客户端（约 1.7 GB）…");
        var temp = Parked(mode) + ".tmp";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        foreach (var item in Items)
        {
            var source = item == "Launcher" && launcherSource != null ? launcherSource : Path.Combine(layout.Client, item);
            if (Directory.Exists(source)) CopyTree(source, Path.Combine(temp, item));
        }
        if (mode == Mode.Official) Clean(temp);
        Directory.Move(temp, Parked(mode));
    }

    /// <summary>Makes the given set active. Returns an undo action, or null when nothing moved.</summary>
    internal Action? Activate(Mode mode)
    {
        if (Active == mode) return null;
        note($"正在换入{Name(mode)}客户端…");
        var incoming = Parked(mode);
        var outgoing = Parked(Other(mode));
        bool created = !Directory.Exists(outgoing);
        var moved = new Stack<(string From, string To)>();
        void Back()
        {
            Directory.CreateDirectory(incoming);
            while (moved.TryPop(out var m)) Move(m.To, m.From);
            if (created) Directory.Delete(outgoing); // empty again
        }
        Directory.CreateDirectory(outgoing);
        try
        {
            // One item at a time: whatever is still in "incoming" has not been swapped yet, which
            // is also what makes an interrupted switch resumable.
            foreach (var item in Items)
            {
                var live = Path.Combine(layout.Client, item);
                var next = Path.Combine(incoming, item);
                if (!Directory.Exists(next)) continue;
                if (Directory.Exists(live)) Step(live, Path.Combine(outgoing, item));
                Step(next, live);
            }
            if (!File.Exists(layout.LauncherExe) || !File.Exists(Sodium(layout.Client)))
                throw new DirectoryNotFoundException($"{Name(mode)}客户端不完整。");
            Directory.Delete(incoming); // refuses when anything unexpected is left
        }
        catch { Back(); throw; }
        return Back;

        void Step(string from, string to)
        {
            Move(from, to);
            moved.Push((from, to));
        }
    }

    // Antivirus or Explorer may hold a folder for a moment after the launcher exits.
    private static void Move(string from, string to)
    {
        for (int attempt = 1; ; attempt++)
        {
            try { Directory.Move(from, to); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 10) throw new IOException($"无法移动 {from}，可能有程序正在使用它。{e.Message}", e);
                Thread.Sleep(500);
            }
        }
    }

    // ---- local set ------------------------------------------------------------------------

    /// <summary>Brings the active (local) set to the state the local server needs. Safe to repeat.</summary>
    internal void PrepareLocal()
    {
        var target = layout.TargetVersion;
        var current = Installation.GameVersion(layout.Client);
        if (target != null && current != target)
        {
            var official = Parked(Mode.Official);
            var available = Installation.GameVersion(official);
            if (available != target)
                throw new InvalidOperationException($"本地服需要客户端 {target}，现有的是 {current ?? "未知版本"}" +
                    (available == null ? "。" : $"，官服那套是 {available}。") + "需要先让服务端和客户端版本一致。");
            note($"本地服已是 {target}，正在用官服那套客户端更新本地客户端…");
            TakeFromOfficial(official, current);
        }

        if (Installation.LauncherVersion(layout.Client) is { } launcher && launcher > NewestLocalLauncher)
        {
            if (!File.Exists(Path.Combine(layout.LauncherSeed, "nikke_launcher.exe")))
                throw new InvalidOperationException($"本地服用的启动器已升到 {launcher}，本地登录只支持到 {NewestLocalLauncher}，而且找不到备份 {layout.LauncherSeed}。");
            note($"启动器已被升到 {launcher}，正在恢复为 {NewestLocalLauncher}…");
            CopyTree(layout.LauncherSeed, Path.Combine(layout.Client, "Launcher"));
        }
        Patch(layout.Client);
    }

    private void TakeFromOfficial(string official, string? oldVersion)
    {
        string[] items = ["NIKKE", "sail_files"];
        var temp = Path.Combine(layout.Client, "update.tmp");
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        foreach (var item in items) CopyTree(Path.Combine(official, item), Path.Combine(temp, item));
        var keep = Path.Combine(layout.Backups, $"client-{oldVersion ?? "unknown"}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(keep);
        var moved = new Stack<(string From, string To)>();
        try
        {
            foreach (var item in items)
            {
                var live = Path.Combine(layout.Client, item);
                if (Directory.Exists(live)) { Move(live, Path.Combine(keep, item)); moved.Push((live, Path.Combine(keep, item))); }
                Move(Path.Combine(temp, item), live);
                moved.Push((Path.Combine(temp, item), live));
            }
        }
        catch { while (moved.TryPop(out var m)) Move(m.To, m.From); throw; }
        Directory.Delete(temp);
    }

    internal bool IsPatched(string dir)
    {
        try { return SameFile(Sodium(dir), Path.Combine(layout.ServerDir, "sodium.dll")) && CertLists(dir).All(f => Find(File.ReadAllBytes(f), CaMarker) >= 0); }
        catch (IOException) { return false; }
    }

    internal bool IsClean(string dir)
    {
        try { return !SameFile(Sodium(dir), Path.Combine(layout.ServerDir, "sodium.dll")) && CertLists(dir).All(f => Find(File.ReadAllBytes(f), CaMarker) < 0); }
        catch (IOException) { return false; }
    }

    internal void Patch(string dir)
    {
        var sodium = Sodium(dir);
        var patched = Path.Combine(layout.ServerDir, "sodium.dll");
        if (!SameFile(sodium, patched))
        {
            // Whatever is not our patched build came with the client; its size changes between versions.
            File.Copy(sodium, sodium + ".bak", true);
            File.Copy(patched, sodium, true);
        }
        var ca = File.ReadAllBytes(Path.Combine(layout.ServerDir, "myCA.pem"));
        foreach (var list in CertLists(dir))
        {
            var bytes = File.ReadAllBytes(list);
            if (Find(bytes, CaMarker) >= 0) continue;
            File.WriteAllBytes(list, [.. bytes, .. CaMarker, .. "\n===============================\n"u8, .. ca]);
        }
    }

    /// <summary>Removes the local changes byte for byte, so the official launcher's file check passes.</summary>
    internal void Clean(string dir)
    {
        var sodium = Sodium(dir);
        var patched = Path.Combine(layout.ServerDir, "sodium.dll");
        if (SameFile(sodium, patched))
        {
            if (!File.Exists(sodium + ".bak") || SameFile(sodium + ".bak", patched))
                throw new FileNotFoundException("找不到官方 sodium.dll 的备份，请用官方启动器修复游戏。", sodium + ".bak");
            File.Copy(sodium + ".bak", sodium, true);
        }
        File.Delete(sodium + ".bak");
        foreach (var list in CertLists(dir))
        {
            var bytes = File.ReadAllBytes(list);
            int at = Find(bytes, CaMarker);
            if (at >= 0) File.WriteAllBytes(list, bytes[..at]);
        }
    }

    // ---- helpers --------------------------------------------------------------------------

    internal static string Name(Mode mode) => mode == Mode.Local ? "本地服" : "官服";

    private static int Find(byte[] data, byte[] pattern) => data.AsSpan().IndexOf(pattern);

    private static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    internal static void CopyTree(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var dir in Directory.EnumerateDirectories(from, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(to, Path.GetRelativePath(from, dir)));
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(to, Path.GetRelativePath(from, file)), true);
    }
}
