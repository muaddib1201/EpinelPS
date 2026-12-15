using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;

namespace Nikke.OneClick;

internal enum ServerState { Online, Stopped, OtherProgram }

internal static class LocalServer
{
    // EpinelPS echoes the sig of this login-SDK call; the official service answers differently.
    private const string Probe = "https://aws-na.intlgame.com/v2/conf/get_conf?sig=";

    /// <summary>Asks the server directly on its own address, without relying on hosts or certificates.</summary>
    internal static async Task<ServerState> State(string address)
    {
        bool connected = false;
        using var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            ConnectCallback = async (_, cancel) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try { await socket.ConnectAsync(IPAddress.Parse(address), 443, cancel); }
                catch { socket.Dispose(); throw; }
                connected = true;
                return new NetworkStream(socket, true);
            },
            SslOptions = new SslClientAuthenticationOptions { RemoteCertificateValidationCallback = (_, _, _, _) => true }
        };
        try { if (await Echoes(handler)) return ServerState.Online; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { if (!connected) return ServerState.Stopped; }
        return Taken(address) ? ServerState.OtherProgram : ServerState.Stopped;
    }

    // A program listening on every address (the BD2 server does) also answers here, but does not stop EpinelPS from taking its own address.
    private static bool Taken(string address) =>
        IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpListeners().Contains(new IPEndPoint(IPAddress.Parse(address), 443));

    /// <summary>The game's own path: system DNS, port 443, certificate trusted by Windows. Call only after the names resolve locally.</summary>
    internal static async Task CheckRoute()
    {
        using var handler = new SocketsHttpHandler { UseProxy = false };
        bool ok;
        try { ok = await Echoes(handler); }
        catch (HttpRequestException e) { throw new InvalidOperationException("通过游戏域名连接本地服失败：" + (e.InnerException?.Message ?? e.Message), e); }
        catch (TaskCanceledException e) { throw new InvalidOperationException("通过游戏域名连接本地服超时。", e); }
        if (!ok) throw new InvalidOperationException("游戏域名的应答不是来自本地服。");
    }

    private static async Task<bool> Echoes(HttpMessageHandler handler)
    {
        using var http = new HttpClient(handler, false) { Timeout = TimeSpan.FromSeconds(5) };
        var nonce = Guid.NewGuid().ToString("N");
        using var response = await http.PostAsync(Probe + nonce, null);
        return response.IsSuccessStatusCode && (await response.Content.ReadAsStringAsync()).Contains($"\"seq\":\"{nonce}\"");
    }

    /// <summary>
    /// Starts EpinelPS when it is not running and waits until it answers. Runs unelevated.
    /// With <paramref name="restart"/>, this installation's server is ended first; one started from another folder is kept.
    /// </summary>
    internal static async Task EnsureRunning(Installation layout, bool restart, Action<string> note)
    {
        using var hold = restart ? HoldDeployments(layout) : null;
        var address = layout.ListenAddress;
        if (restart)
        {
            if (ServerProcess.OtherFolder(layout.ServerExe) is { } other) note($"正在运行的是另一份服务端（{Path.GetFileName(other)}），保留它，不重启。");
            else
            {
                note("正在重启本地服…");
                await Task.Run(() => ServerProcess.Stop(layout.ServerExe));
            }
        }
        var state = await State(address);
        if (state == ServerState.Online) return;
        bool running = Machine.IsRunning("EpinelPS");
        if (state == ServerState.OtherProgram && !running)
            throw new InvalidOperationException($"{address}:443 被其他程序占用，本地服无法启动。");
        Process? started = null;
        if (!running)
        {
            if (!File.Exists(layout.ServerExe)) throw new FileNotFoundException("找不到本地服程序：" + layout.ServerExe);
            note("正在启动本地服…");
            // Without --headless it first offers the upstream release, and waits for an answer in its minimized window.
            started = Process.Start(new ProcessStartInfo(layout.ServerExe, "--headless")
            { WorkingDirectory = layout.ServerDir, UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized });
        }
        else note("本地服正在启动，等待就绪…");
        using (started)
        {
            var deadline = DateTime.UtcNow.AddSeconds(90);
            while (await State(address) != ServerState.Online)
            {
                if (started is { HasExited: true })
                    throw new InvalidOperationException($"本地服启动后就退出了（代码 {started.ExitCode}）。日志在 {Path.Combine(layout.ServerDir, "logs")}。");
                if (DateTime.UtcNow > deadline) throw new TimeoutException($"本地服 90 秒内没有就绪。日志在 {Path.Combine(layout.ServerDir, "logs")}。");
                await Task.Delay(700);
            }
        }
        note("本地服已就绪。");
    }

    /// <summary>Keeps a server update from starting during a restart, and refuses to restart during an update.</summary>
    private static FileStream? HoldDeployments(Installation layout)
    {
        if (!File.Exists(layout.DeploymentLock)) return null;
        try { return new FileStream(layout.DeploymentLock, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new InvalidOperationException("本地服正在安装更新，请等更新完成后再启动。", e); }
    }
}
