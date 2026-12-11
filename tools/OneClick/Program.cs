using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nikke.OneClick;

internal static class Program
{
    internal const string Title = "NIKKE 一键启动";

    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            var layout = Installation.Find(AppContext.BaseDirectory);
            switch (args)
            {
                case []:
                    using (var single = new Mutex(true, @"Local\NIKKE-OneClick", out bool first))
                    {
                        if (!first) { ShowExisting(); return 0; }
                        ApplicationConfiguration.Initialize();
                        Application.Run(new MainForm(layout));
                        return 0;
                    }
                // Elevated child started by MainForm; reports through the log file.
                case ["--switch", "local" or "official", "start" or "stay", _]:
                    return RunSwitch(layout, args[1] == "local" ? Mode.Local : Mode.Official, args[2] == "start", args[3]);
                // One-time setup: builds the official set, optionally with a newer launcher folder.
                case ["--prepare-official", .. var rest] when rest.Length <= 1:
                    new ClientFiles(layout, _ => { }).EnsureSet(Mode.Official, rest.FirstOrDefault());
                    return 0;
                // Read-only summary for troubleshooting.
                case ["--status"]:
                    var switcher = new Switcher(layout, new Machine(layout), _ => { });
                    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
                    {
                        active = new ClientFiles(layout, _ => { }).Active?.ToString(),
                        missingForLocal = switcher.Missing(Mode.Local), missingForOfficial = switcher.Missing(Mode.Official),
                        server = LocalServer.State(layout.ListenAddress).GetAwaiter().GetResult().ToString(),
                        listen = layout.ListenAddress, target = layout.TargetVersion, game = Installation.GameVersion(layout.Client),
                        launcher = Installation.LauncherVersion(layout.Client)?.ToString()
                    }, new System.Text.Json.JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
                    return 0;
#if DEBUG
                case ["--render", var folder]:
                    ApplicationConfiguration.Initialize();
                    MainForm.Render(layout, folder);
                    return 0;
#endif
                default: return 2;
            }
        }
        catch (Exception e)
        {
            if (args.Length == 0) MessageBox.Show(e.Message, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
            else Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    private static int RunSwitch(Installation layout, Mode mode, bool start, string log)
    {
        // Only append to our own log folder, whatever the command line says.
        log = Path.Combine(layout.Logs, Path.GetFileName(log));
        void Note(string text) => Log.Append(log, text);
        try
        {
            new Switcher(layout, new Machine(layout), Note).Switch(mode).GetAwaiter().GetResult();
            if (start) StartLauncher(layout);
            return 0;
        }
        catch (Exception e) { Note(Log.Failure + e.Message.ReplaceLineEndings(" ")); return 1; }
    }

    // The launcher asks for administrator rights itself; from the elevated child it needs no second prompt.
    internal static void StartLauncher(Installation layout)
    {
        using var _ = Process.Start(new ProcessStartInfo(layout.LauncherExe)
        { WorkingDirectory = Path.GetDirectoryName(layout.LauncherExe)!, UseShellExecute = true });
    }

    private static void ShowExisting()
    {
        var window = FindWindow(null, Title);
        if (window == IntPtr.Zero) return;
        ShowWindow(window, 9); // SW_RESTORE
        SetForegroundWindow(window);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string? type, string title);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
}

/// <summary>One file per button press, shared by the window and its elevated child.</summary>
internal static class Log
{
    internal const string Failure = "失败：";

    internal static string Create(Installation layout)
    {
        Directory.CreateDirectory(layout.Logs);
        return Path.Combine(layout.Logs, $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.log");
    }

    internal static void Append(string file, string text)
    {
        for (int i = 0; i < 5; i++)
            try { File.AppendAllText(file, $"{DateTime.Now:HH:mm:ss} {text}{Environment.NewLine}"); return; }
            catch (IOException) { Thread.Sleep(50); }
    }

    /// <summary>Latest message without its time stamp, or null.</summary>
    internal static string? Last(string file)
    {
        try
        {
            using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var lines = new StreamReader(stream).ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return lines.Length == 0 ? null : lines[^1].Trim()[9..];
        }
        catch (IOException) { return null; }
    }
}
