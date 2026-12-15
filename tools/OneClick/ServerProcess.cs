using System.ComponentModel;
using System.Diagnostics;

namespace Nikke.OneClick;

/// <summary>Tells this installation's server apart from a copy started from another folder.</summary>
internal static class ServerProcess
{
    /// <summary>Folder of a running server with the same file name that is not <paramref name="exe"/>, or null.</summary>
    internal static string? OtherFolder(string exe)
    {
        string? other = null;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p)
                if (PathOf(p) is { } path && !Same(path, exe)) other = Path.GetDirectoryName(path);
        return other;
    }

    /// <summary>
    /// Ends every process started from <paramref name="exe"/> and returns how many there were.
    /// It may have no window, so it cannot be asked to close; saves are written to a temp file and then swapped in.
    /// </summary>
    internal static int Stop(string exe)
    {
        int stopped = 0;
        foreach (var p in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe)))
            using (p)
            {
                try
                {
                    if (PathOf(p) is not { } path)
                    {
                        if (p.HasExited) continue;
                        throw new InvalidOperationException($"无法确认 {p.ProcessName}（PID {p.Id}）是从哪里启动的，没有关闭它。请在任务管理器里结束它后再试。");
                    }
                    if (!Same(path, exe)) continue;
                    p.Kill();
                    if (!p.WaitForExit(15_000)) throw new TimeoutException($"本地服（PID {p.Id}）没有在 15 秒内退出。");
                    stopped++;
                }
                catch (Win32Exception e)
                {
                    throw new InvalidOperationException($"无法关闭本地服（PID {p.Id}）：{e.Message}。请在任务管理器里结束它后再试。", e);
                }
            }
        return stopped;
    }

    private static string? PathOf(Process p)
    {
        try { return p.MainModule?.FileName; }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { return null; }
    }

    private static bool Same(string a, string b) => string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
}
