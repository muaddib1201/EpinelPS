using System.Diagnostics;
using System.Net;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace Nikke.OneClick;

internal sealed class Machine(Installation layout) : IMachine
{
    internal static bool IsAdmin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);

    public string ReadHosts() => File.ReadAllText(layout.HostsPath, Encoding.Latin1);

    public void WriteHosts(string text)
    {
        Directory.CreateDirectory(layout.Backups);
        File.Copy(layout.HostsPath, Path.Combine(layout.Backups, "hosts.before-last-switch"), true);
        var info = new FileInfo(layout.HostsPath);
        if (info.IsReadOnly) info.IsReadOnly = false;
        File.WriteAllText(layout.HostsPath, text, Encoding.Latin1);
        using var flush = Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false });
        flush?.WaitForExit(10_000);
    }

    // Public certificate only: the private key has no business in the Windows store.
    private X509Certificate2 Ca() => X509Certificate2.CreateFromPem(File.ReadAllText(Path.Combine(layout.ServerDir, "myCA.pem")));

    public bool CaInstalled()
    {
        using var ca = Ca();
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly);
        return store.Certificates.Find(X509FindType.FindByThumbprint, ca.Thumbprint, false).Count > 0;
    }

    public void InstallCa() { using var ca = Ca(); using var store = Writable(); store.Add(ca); }

    public void RemoveCa()
    {
        using var ca = Ca();
        using var store = Writable();
        foreach (var found in store.Certificates.Find(X509FindType.FindByThumbprint, ca.Thumbprint, false)) store.Remove(found);
    }

    private static X509Store Writable()
    {
        var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        return store;
    }

    public string[] RunningClient() => new[] { "nikke", "nikke_launcher" }.Where(IsRunning).ToArray();

    internal static bool IsRunning(string name)
    {
        var found = Process.GetProcessesByName(name);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    // The launcher's login helper can outlive it and would keep its folder locked.
    public void StopHelpers()
    {
        foreach (var p in Process.GetProcessesByName("intl_service"))
            using (p)
            {
                try
                {
                    if (p.MainModule?.FileName.StartsWith(layout.Client + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) != true) continue;
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
    }

    public string[] Resolve(string domain)
    {
        try { return Dns.GetHostAddresses(domain).Select(a => a.ToString()).ToArray(); }
        catch (System.Net.Sockets.SocketException) { return []; }
    }

    public Task CheckRoute() => LocalServer.CheckRoute();
}
