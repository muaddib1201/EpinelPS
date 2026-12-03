using System.Net;
using System.Net.Sockets;
using System.Reflection;
using EpinelPS.Utils;
using Newtonsoft.Json;

int passed = 0, failed = 0;

Test("missing ListenAddress in an existing gameconfig.json defaults to 127.0.0.2", () =>
{
    var root = JsonConvert.DeserializeObject<GameConfigRoot>("{\"GameMinVer\":\"100.0.1\",\"EnablePurchaseSimulation\":true}")!;
    Check(root.ListenAddress == "127.0.0.2", $"default was {root.ListenAddress}");
    Check(GameConfig.ParseListenAddress(null).Equals(IPAddress.Parse("127.0.0.2")), "null did not fall back");
    Check(GameConfig.ParseListenAddress(" ").Equals(IPAddress.Parse("127.0.0.2")), "blank did not fall back");
});

Test("explicit IPv4 address is honoured and invalid values fail closed", () =>
{
    Check(GameConfig.ParseListenAddress(" 127.0.0.3 ").Equals(IPAddress.Parse("127.0.0.3")), "explicit address changed");
    foreach (string bad in new[] { "localhost", "127.0.0", "::1", "not-an-ip" })
    {
        bool threw = false;
        try { GameConfig.ParseListenAddress(bad); } catch (FormatException) { threw = true; }
        Check(threw, $"'{bad}' was accepted");
    }
});

Test("internal batch calls and the payment page use the configured address", () =>
{
    var field = typeof(GameConfig).GetField("_root", BindingFlags.Static | BindingFlags.NonPublic)!;
    field.SetValue(null, new GameConfigRoot { ListenAddress = "127.0.0.2" });
    Check(GameConfig.LocalHttpBaseUrl == "http://127.0.0.2", GameConfig.LocalHttpBaseUrl);
    field.SetValue(null, new GameConfigRoot { ListenAddress = "127.0.0.5" });
    Check(GameConfig.ListenIPAddress.Equals(IPAddress.Parse("127.0.0.5")) && GameConfig.LocalHttpBaseUrl == "http://127.0.0.5", GameConfig.LocalHttpBaseUrl);
});

Test("two servers can hold the same port on 127.0.0.1 and 127.0.0.2 at once", () =>
{
    // Same shape as BD2 (127.0.0.1:443) and NIKKE (127.0.0.2:443), using a free port and exclusive binds.
    var bd2 = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
    bd2.Start();
    int port = ((IPEndPoint)bd2.LocalEndpoint).Port;
    var nikke = new TcpListener(GameConfig.ParseListenAddress("127.0.0.2"), port) { ExclusiveAddressUse = true };
    nikke.Start();
    try
    {
        Check(Hit(bd2, IPAddress.Loopback, port) && !Hit(nikke, IPAddress.Loopback, port, expectPending: false), "127.0.0.1 did not reach only the first listener");
        Check(Hit(nikke, IPAddress.Parse("127.0.0.2"), port) && !Hit(bd2, IPAddress.Parse("127.0.0.2"), port, expectPending: false), "127.0.0.2 did not reach only the second listener");
    }
    finally { nikke.Stop(); bd2.Stop(); }
});

Console.WriteLine($"{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;

static bool Hit(TcpListener listener, IPAddress target, int port, bool expectPending = true)
{
    if (!expectPending) return listener.Pending();
    using var client = new TcpClient();
    client.Connect(target, port);
    for (int i = 0; i < 50 && !listener.Pending(); i++) Thread.Sleep(20);
    if (!listener.Pending()) return false;
    using var accepted = listener.AcceptTcpClient();
    return ((IPEndPoint)accepted.Client.LocalEndPoint!).Address.Equals(target);
}

void Test(string name, Action body)
{
    try { body(); passed++; Console.WriteLine($"PASS {name}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"FAIL {name}: {ex.Message}"); }
}

static void Check(bool condition, string message)
{
    if (!condition) throw new Exception(message);
}
