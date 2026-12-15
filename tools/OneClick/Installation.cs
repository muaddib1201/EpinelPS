using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nikke.OneClick;

internal enum Mode { Local, Official }

/// <summary>Where everything lives. Only this class knows folder names.</summary>
internal sealed class Installation(string root, string hostsPath)
{
    internal string Root { get; } = root;
    internal string HostsPath { get; } = hostsPath;
    internal string Client => Path.Combine(Root, "Clients", "NIKKE");
    internal string ServerDir => Path.Combine(Root, "Server and Server selector");
    internal string ServerExe => Path.Combine(ServerDir, "EpinelPS.exe");
    internal string LauncherExe => Path.Combine(Client, "Launcher", "nikke_launcher.exe");
    internal string Backups => Path.Combine(Root, "backup", "oneclick");
    /// <summary>Held by the deployment tool while it replaces the server.</summary>
    internal string DeploymentLock => Path.Combine(Root, ".tools", "collaboration", "state", "deployment.lock");
    internal string Logs => Path.Combine(Root, ".tools", "oneclick", "logs");
    /// <summary>Official files of the newest launcher known to accept the local certificate.</summary>
    internal string LauncherSeed => Path.Combine(Root, "backup", "launcher-0.0.6.858-official-files");

    internal static Installation Find(string start)
    {
        for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
        {
            var found = new Installation(dir.FullName, Path.Combine(Environment.SystemDirectory, "drivers", "etc", "hosts"));
            if (Directory.Exists(found.Client) && Directory.Exists(found.ServerDir)) return found;
        }
        throw new DirectoryNotFoundException("请把程序放在含有 Clients 和 Server and Server selector 的 NIKKE 目录里。");
    }

    /// <summary>The local server's address; the server itself defaults to 127.0.0.2.</summary>
    internal string ListenAddress => Config("ListenAddress") is { } a && System.Net.IPAddress.TryParse(a, out _) ? a : "127.0.0.2";
    internal string? TargetVersion => Config("TargetVersion");

    private string? Config(string name)
    {
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(ServerDir, "gameconfig.json")));
            return json.RootElement.TryGetProperty(name, out var v) && v.GetString()?.Trim() is { Length: > 0 } s ? s : null;
        }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    /// <summary>Version the game reports to the server (Unity bundleVersion), or null when unreadable.</summary>
    internal static string? GameVersion(string clientDir)
    {
        try
        {
            using var file = File.OpenRead(Path.Combine(clientDir, "NIKKE", "game", "nikke_Data", "globalgamemanagers"));
            var head = new byte[64 * 1024];
            int read = file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
            var match = Regex.Match(Encoding.Latin1.GetString(head, 0, read), @"(?<![\d.])1\d\d\.\d{1,2}\.\d{1,3}(?![\d.])");
            return match.Success ? match.Value : null;
        }
        catch (IOException) { return null; }
    }

    internal static Version? LauncherVersion(string clientDir)
    {
        var exe = Path.Combine(clientDir, "Launcher", "nikke_launcher.exe");
        if (!File.Exists(exe)) return null;
        var v = FileVersionInfo.GetVersionInfo(exe);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }
}
