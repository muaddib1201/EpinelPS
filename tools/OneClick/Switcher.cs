namespace Nikke.OneClick;

/// <summary>Switches the whole machine between the two modes. Runs elevated. A failed switch is undone.</summary>
internal sealed class Switcher(Installation layout, IMachine machine, Action<string> note)
{
    internal TimeSpan SettleFor { get; init; } = TimeSpan.FromSeconds(12);
    private readonly ClientFiles files = new(layout, note);

    /// <summary>Null when the mode is fully in place; otherwise the first thing that is missing.</summary>
    internal string? Missing(Mode mode)
    {
        var hosts = machine.ReadHosts();
        if (files.Active != mode) return "客户端是另一套";
        if (mode == Mode.Local)
        {
            if (!HostsFile.PointsTo(hosts, layout.ListenAddress)) return "hosts 没有全部指向本地服";
            if (!machine.CaInstalled()) return "本地证书未安装";
            if (!files.IsPatched(layout.Client)) return "客户端缺少本地服补丁";
            if (Installation.LauncherVersion(layout.Client) > ClientFiles.NewestLocalLauncher) return "启动器版本过新";
            if (layout.TargetVersion is { } v && Installation.GameVersion(layout.Client) != v) return "客户端与本地服版本不同";
            return null;
        }
        if (!Directory.Exists(files.Parked(Mode.Local))) return "还没有独立的官服客户端";
        if (HostsFile.HasBlock(hosts) || HostsFile.PointsTo(hosts, layout.ListenAddress)) return "hosts 仍指向本地服";
        if (machine.CaInstalled()) return "本地证书仍在系统中";
        return files.IsClean(layout.Client) ? null : "客户端里还有本地服补丁";
    }

    internal async Task Switch(Mode mode)
    {
        if (machine.RunningClient().Length > 0) throw new InvalidOperationException("请先完全退出游戏和启动器，再切换。");
        machine.StopHelpers();

        var hosts = machine.ReadHosts();
        if (mode == Mode.Local && HostsFile.ForeignLines(hosts) is { Length: > 0 } foreign)
            throw new InvalidOperationException((HostsFile.TouchedByUu(hosts)
                ? "UU 加速器正在接管 NIKKE 的域名。请在 UU 里停止加速 NIKKE 并退出 UU，再试一次。"
                : "hosts 里有其他程序写入的 NIKKE 记录，请先关闭那个程序或删除这些记录：") + Environment.NewLine + foreign[0]);
        var changedHosts = mode == Mode.Local ? HostsFile.WithBlock(hosts, layout.ListenAddress) : HostsFile.WithoutBlock(hosts);

        files.EnsureSet(mode);
        var undo = new Stack<Action>();
        try
        {
            if (files.Activate(mode) is { } back) undo.Push(back);
            if (mode == Mode.Local) files.PrepareLocal(); else files.Clean(layout.Client);

            bool had = machine.CaInstalled();
            if (mode == Mode.Local && !had) { undo.Push(machine.RemoveCa); machine.InstallCa(); }
            if (mode == Mode.Official && had) { undo.Push(machine.InstallCa); machine.RemoveCa(); }

            if (changedHosts != hosts)
            {
                note(mode == Mode.Local ? "正在把游戏域名指向本地服…" : "正在还原 hosts…");
                undo.Push(() => machine.WriteHosts(hosts));
                machine.WriteHosts(changedHosts);
            }
            note("正在核对切换结果…");
            await Settle(() => Verify(mode));
        }
        catch (Exception e)
        {
            var failed = new List<string>();
            while (undo.TryPop(out var step))
                try { step(); } catch (Exception u) { failed.Add(u.Message); }
            throw new InvalidOperationException(e.Message + Environment.NewLine + (failed.Count == 0
                ? "已恢复到切换前的状态。" : "恢复时也遇到问题：" + string.Join("；", failed)), e);
        }
        note($"已切换到{ClientFiles.Name(mode)}。");
    }

    private async Task Verify(Mode mode)
    {
        if (Missing(mode) is { } missing) throw new InvalidOperationException("切换后检查未通过：" + missing + "。");
        var address = layout.ListenAddress;
        if (mode == Mode.Local)
        {
            var wrong = HostsFile.Domains.Where(d => machine.Resolve(d) is var a && (a.Length == 0 || a.Any(x => x != address))).ToArray();
            if (wrong.Length > 0) throw new InvalidOperationException("这些域名还没有指向本地服：" + string.Join("、", wrong));
            await machine.CheckRoute();
        }
        else
        {
            var still = HostsFile.Domains.Where(d => machine.Resolve(d).Contains(address)).ToArray();
            if (still.Length > 0) throw new InvalidOperationException("这些域名仍指向本地服：" + string.Join("、", still));
        }
    }

    // Windows picks up a changed hosts file a moment later; only an error that persists counts.
    private async Task Settle(Func<Task> check)
    {
        var deadline = DateTime.UtcNow + SettleFor;
        while (true)
        {
            try { await check(); return; }
            catch (Exception) when (DateTime.UtcNow < deadline) { }
            await Task.Delay(500);
        }
    }
}
