using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Nikke.OneClick;

internal sealed partial class MainForm : Form
{
    private readonly Installation layout;
    private readonly Machine machine;
    private readonly ClientFiles files;
    private readonly bool? forceDark;
    private Theme theme;
    private readonly System.Windows.Forms.Timer watch = new() { Interval = 3000 };
    private readonly Icon launcherIcon = new(typeof(MainForm), "Rapi.ico");
    private readonly NotifyIcon tray = new();
    private readonly bool sample;
    private bool busy, checking, alerted;

    internal MainForm(Installation layout, bool? forceDark = null, bool sample = false)
    {
        this.layout = layout;
        this.forceDark = forceDark;
        this.sample = sample;
        machine = new Machine(layout);
        files = new ClientFiles(layout, _ => { });
        theme = Theme.FromSystem(forceDark);
        InitializeLayout();
        tray.Icon = Icon;
        tray.Text = Program.Title;
        tray.BalloonTipClosed += (_, _) => tray.Visible = false;

        local.SelectedChanged += (_, _) => Choose(local, official);
        official.SelectedChanged += (_, _) => Choose(official, local);
        refresh.Click += async (_, _) => { activity.Text = ""; await Check(); };
        switchOnly.Click += async (_, _) => await Run(start: false);
        launch.Click += async (_, _) => await Run(start: true);
        watch.Tick += (_, _) => Watch();
        Shown += async (_, _) => { if (sample) return; Select(files.Active ?? Mode.Local); watch.Start(); await Check(); };
        HandleCreated += (_, _) => Native.StyleWindow(Handle, theme.Dark);
        Microsoft.Win32.SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Disposed += (_, _) =>
        {
            Microsoft.Win32.SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            watch.Dispose();
            tray.Dispose();
            launcherIcon.Dispose();
            tips.Dispose();
        };
        ApplyTheme();
    }

    private Mode Selected => local.Selected ? Mode.Local : Mode.Official;

    private void Select(Mode mode) => (mode == Mode.Local ? local : official).Selected = true;

    private void Choose(ServerCard changed, ServerCard other)
    {
        if (changed.Selected) other.Selected = false;
        else if (!other.Selected) changed.Selected = true;
        ShowMode();
    }

    private void OnPreferenceChanged(object? sender, Microsoft.Win32.UserPreferenceChangedEventArgs e)
    {
        if (IsDisposed || !IsHandleCreated || e.Category is not (Microsoft.Win32.UserPreferenceCategory.General or Microsoft.Win32.UserPreferenceCategory.Color)) return;
        BeginInvoke(() =>
        {
            theme = Theme.FromSystem(forceDark);
            Native.StyleWindow(Handle, theme.Dark);
            ApplyTheme();
        });
    }

    private void ShowMode()
    {
        launch.Text = Selected == Mode.Local ? "启动本地服" : "恢复官服并启动";
        launch.Enabled = switchOnly.Enabled = local.Enabled = official.Enabled = !busy;
        refresh.Enabled = !busy && !checking;
        activityHeading.Visible = busy || activity.Text.Length > 0;
        spinner.Spinning = busy;
        Reflow();
    }

    // ---- switching ------------------------------------------------------------------------

    private async Task Run(bool start)
    {
        if (busy) return;
        busy = true;
        alerted = false;
        var mode = Selected;
        var log = Log.Create(layout);
        void Note(string text) { Log.Append(log, text); SetActivity(text); }
        Note($"{(start ? "启动" : "切换到")}{ClientFiles.Name(mode)}…");
        ShowMode();
        try
        {
            if (machine.RunningClient().Length > 0) throw new InvalidOperationException("NIKKE 或启动器正在运行，请先完全退出再操作。");
            if (mode == Mode.Local) await LocalServer.EnsureRunning(layout, restart: start, Note);
            if (await Task.Run(() => new Switcher(layout, machine, _ => { }).Missing(mode)) is null)
            {
                if (start) await Task.Run(() => Elevated(() => Program.StartLauncher(layout)));
                else Note($"已经是{ClientFiles.Name(mode)}，无需切换。");
            }
            else
            {
                Note("请在弹出的窗口里允许管理员权限…");
                await SwitchElevated(mode, start, log);
            }
            if (start) Note(mode == Mode.Local
                ? "启动器已打开，请用本地账号登录。游玩时不要用 UU 加速 NIKKE；保持本窗口打开，线路被改动时会提醒你。"
                : "启动器已打开，请用官方账号登录。");
            else Note($"当前是{ClientFiles.Name(mode)}，没有启动游戏。");
        }
        catch (Exception e)
        {
            SetActivity(e.Message, StatusKind.Bad);
            Log.Append(log, Log.Failure + e.Message.ReplaceLineEndings(" "));
        }
        finally { busy = false; ShowMode(); await Check(); }
    }

    private async Task SwitchElevated(Mode mode, bool start, string log)
    {
        using var child = await Task.Run(() => Elevated(() => Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList = { "--switch", mode == Mode.Local ? "local" : "official", start ? "start" : "stay", Path.GetFileName(log) }
        }))) ?? throw new InvalidOperationException("切换程序没有启动。");
        while (!child.HasExited)
        {
            await Task.Delay(250);
            if (Log.Last(log) is { } text && !text.StartsWith(Log.Failure) && text != activity.Text) SetActivity(text);
        }
        if (child.ExitCode == 0) return;
        var last = Log.Last(log);
        throw new InvalidOperationException(last?.StartsWith(Log.Failure) == true ? last[Log.Failure.Length..] : "切换没有完成，详情见日志：" + log);
    }

    private static T Elevated<T>(Func<T> start)
    {
        try { return start(); }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { throw new OperationCanceledException("你取消了管理员授权，没有做任何改动。"); }
    }
    private static void Elevated(Action start) => Elevated(() => { start(); return 0; });

    // ---- status ---------------------------------------------------------------------------

    private sealed record Snapshot(Mode? Active, string? MissingLocal, string? MissingOfficial, ServerState Server, string? Target,
        string? LocalVersion, string? OfficialVersion, Version? LocalLauncher, Version? OfficialLauncher, bool UuInHosts, bool UuRunning, string? OtherServer = null);

    private Snapshot Inspect()
    {
        var active = files.Active;
        string Dir(Mode m) => active == m ? layout.Client : files.Parked(m);
        var switcher = new Switcher(layout, machine, _ => { });
        return new Snapshot(active, switcher.Missing(Mode.Local), switcher.Missing(Mode.Official),
            LocalServer.State(layout.ListenAddress).GetAwaiter().GetResult(), layout.TargetVersion,
            Installation.GameVersion(Dir(Mode.Local)), Installation.GameVersion(Dir(Mode.Official)),
            Installation.LauncherVersion(Dir(Mode.Local)), Installation.LauncherVersion(Dir(Mode.Official)),
            HostsFile.TouchedByUu(machine.ReadHosts()), Machine.IsRunning("uu"),
            Path.GetFileName(ServerProcess.OtherFolder(layout.ServerExe)));
    }

    private async Task Check()
    {
        if (checking || IsDisposed) return;
        checking = true;
        refresh.Enabled = false;
        try { Show(await Task.Run(Inspect)); }
        catch (Exception e) { SetValue(routeValue, "检查失败：" + e.Message, StatusKind.Bad); }
        finally { checking = false; if (!IsDisposed) refresh.Enabled = !busy; }
    }

    private void Show(Snapshot s)
    {
        bool onLocal = s.MissingLocal == null, onOfficial = s.MissingOfficial == null;
        if (onLocal) SetValue(routeValue, "本地服", StatusKind.Good);
        else if (onOfficial) SetValue(routeValue, "官服", StatusKind.Good);
        else SetValue(routeValue, s.Active == Mode.Official ? $"官服，未完全就绪：{s.MissingOfficial}" : $"本地服，未完全就绪：{s.MissingLocal}", StatusKind.Warning);

        var (serverText, serverKind) = s.Server switch
        {
            ServerState.Online when s.OtherServer != null => ($"运行中 · 另一份服务端（{s.OtherServer}）", StatusKind.Warning),
            ServerState.Online => ($"运行中 · 支持客户端 {s.Target ?? "未知"}", StatusKind.Good),
            ServerState.Stopped => ("未运行，启动本地服时会自动打开", StatusKind.Neutral),
            _ => ($"{layout.ListenAddress}:443 有程序占用，但不是可用的本地服", StatusKind.Bad)
        };
        SetValue(serverValue, serverText, serverKind);

        bool match = s.LocalVersion != null && s.LocalVersion == s.Target;
        bool canUpdate = !match && s.OfficialVersion != null && s.OfficialVersion == s.Target;
        SetValue(localClientValue, $"游戏 {s.LocalVersion ?? "未知"} · 启动器 {s.LocalLauncher?.ToString() ?? "未知"}"
            + (match ? "" : canUpdate ? "，下次启动时自动更新" : $"，与本地服需要的 {s.Target} 不同"), match ? StatusKind.Neutral : StatusKind.Warning);
        SetValue(officialClientValue, s.OfficialVersion == null ? "首次恢复官服时自动准备" : $"游戏 {s.OfficialVersion} · 启动器 {s.OfficialLauncher?.ToString() ?? "未知"}");
        SetValue(uuValue, s.UuInHosts ? "UU 正在接管 NIKKE 域名，请先停止加速" : s.UuRunning ? "UU 在运行，没有影响 NIKKE" : "没有影响",
            s.UuInHosts && s.Active != Mode.Official ? StatusKind.Bad : StatusKind.Neutral);

        local.SetStatus(onLocal ? "正在使用" : match || canUpdate ? "可以切换" : "版本不匹配", onLocal ? StatusKind.Good : match || canUpdate ? StatusKind.Neutral : StatusKind.Warning);
        official.SetStatus(onOfficial ? "正在使用" : "可以切换", onOfficial ? StatusKind.Good : StatusKind.Neutral);
    }

    /// <summary>
    /// An accelerator that rewrites hosts during play sends the login to the official service,
    /// which the game reports only as "Login failed".
    /// </summary>
    private void Watch()
    {
        if (busy || files.Active != Mode.Local) return;
        bool broken;
        try { broken = !HostsFile.PointsTo(machine.ReadHosts(), layout.ListenAddress); }
        catch (IOException) { return; }
        if (!broken)
        {
            if (alerted) { alerted = false; SetActivity("线路已恢复到本地服。完全退出游戏和启动器后重新启动即可。", StatusKind.Good); _ = Check(); }
            return;
        }
        if (alerted || machine.RunningClient().Length == 0) return;
        alerted = true;
        const string text = "游戏域名刚被其他程序改走（通常是 UU 加速器），现在登录会失败。请退出 UU，再重启游戏。";
        SetActivity(text, StatusKind.Bad);
        tray.Visible = true;
        tray.ShowBalloonTip(10_000, Program.Title, text, ToolTipIcon.Warning);
        Native.Flash(Handle);
        _ = Check();
    }

#if DEBUG
    /// <summary>Renders sample states to PNG without showing a window or touching the system.</summary>
    internal static void Render(Installation layout, string folder)
    {
        Directory.CreateDirectory(folder);
        var v = new Version(0, 0, 6, 858);
        var ok = new Snapshot(Mode.Local, null, "x", ServerState.Online, "154.8.6", "154.8.6", "154.8.6", v, new Version(0, 0, 6, 903), false, false);
        Shot("local-light", false, new Size(720, 540), Mode.Local, ok, null, StatusKind.Neutral, false);
        Shot("official-dark", true, new Size(720, 540), Mode.Official, ok with { Active = Mode.Official, MissingLocal = "x", MissingOfficial = null, OfficialVersion = "155.8.2", Server = ServerState.Stopped }, null, StatusKind.Neutral, false);
        Shot("switching-light", false, new Size(720, 600), Mode.Official, ok, "正在换入官服客户端…", StatusKind.Neutral, true);
        Shot("uu-alert-narrow", true, new Size(400, 760), Mode.Local, ok with { MissingLocal = "hosts 没有全部指向本地服", UuInHosts = true, UuRunning = true },
            "游戏域名刚被其他程序改走（通常是 UU 加速器），现在登录会失败。请退出 UU，再重启游戏。", StatusKind.Bad, false);

        void Shot(string name, bool dark, Size size, Mode mode, Snapshot state, string? message, StatusKind kind, bool working)
        {
            using var form = new MainForm(layout, dark, sample: true) { StartPosition = FormStartPosition.Manual, Location = new Point(-32000, -32000), ShowInTaskbar = false };
            form.Show();
            form.ClientSize = form.LogicalToDeviceUnits(size);
            form.Select(mode);
            form.Show(state);
            form.busy = working;
            if (message != null) form.SetActivity(message, kind);
            form.ShowMode();
            Application.DoEvents();
            using var image = new Bitmap(form.Width, form.Height);
            form.DrawToBitmap(image, new Rectangle(Point.Empty, form.Size));
            image.Save(Path.Combine(folder, name + ".png"));
        }
    }
#endif
}
