using Newtonsoft.Json;
using System.Diagnostics;
using System.Net;

namespace EpinelPS.Utils;

public class GameConfigRoot
{
    public StaticData StaticDataMpk { get; set; } = new();
    public string ResourceBaseURL { get; set; } = "";
    public string GameMinVer { get; set; } = "";
    public string GameMaxVer { get; set; } = "";
    /// <summary>
    /// Development-only switch that grants in-app products.
    /// </summary>
    public bool EnablePurchaseSimulation { get; set; }
    /// <summary>
    /// When true, all archive records are returned as unlocked. When omitted or false,
    /// archive unlocks are determined from the user's archive progress.
    /// </summary>
    public bool? ArchiveUnlockAll { get; set; }
    /// <summary>Fixed solo raid manager and UTC season dates. Update explicitly for each new season.</summary>
    public EpinelPS.LobbyServer.Soloraid.SoloRaidSeasonConfig SoloRaidSeason { get; set; } = new();
    /// <summary>Automatically read NikkeHub seasons at startup and hourly; false keeps the explicit fixed configuration.</summary>
    public bool SoloRaidAutoSync { get; set; } = true;
    /// <summary>UTC+8 opening date (yyyy-MM-dd) to maintenance delay (0..48 hours).
    /// Delays only initial team editing. Published cheer deadlines stay fixed.</summary>
    public Dictionary<string, int> ChampionOpeningDelayHours { get; set; } = new();
    /// <summary>
    /// Loopback address the server listens on (ports 443 and 80). Each local game server uses its own
    /// 127.x.x.x address so several can run at once; the hosts entries written by the server selector must match.
    /// </summary>
    public string ListenAddress { get; set; } = GameConfig.DefaultListenAddress;
    /// <summary>
    /// this is only for displaying the target version in admin console or cli
    /// </summary>
    public string TargetVersion { get; set; } = "";
}

public class StaticData
{
    public string Url { get; set; } = "";
    /// <summary>
    /// Optional download URL sent to the client instead of <see cref="Url"/>. The server always loads
    /// its own copy from <see cref="Url"/>. Use a host the client resolves to this server (for example a
    /// redirected lobby host with the same /prdenv/... path) to serve the locally cached pack.
    /// </summary>
    public string? ClientUrl { get; set; }
    public string Version { get; set; } = "";
    public string Salt1 { get; set; } = "";
    public string Salt2 { get; set; } = "";


    public byte[] GetSalt1Bytes()
    {
        return Convert.FromBase64String(Salt1);
    }
    public byte[] GetSalt2Bytes()
    {
        return Convert.FromBase64String(Salt2);
    }
}

public static class GameConfig
{
    public const string DefaultListenAddress = "127.0.0.2";

    /// <summary>Parsed <see cref="GameConfigRoot.ListenAddress"/>.</summary>
    public static IPAddress ListenIPAddress => ParseListenAddress(Root.ListenAddress);

    /// <summary>Plain HTTP base URL of this server, for internal calls and pages opened by the client.</summary>
    public static string LocalHttpBaseUrl => "http://" + ListenIPAddress;

    public static IPAddress ParseListenAddress(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return IPAddress.Parse(DefaultListenAddress);
        string text = value.Trim();
        if (text.Split('.').Length != 4 || !IPAddress.TryParse(text, out IPAddress? address) || address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
            throw new FormatException($"gameconfig.json ListenAddress \"{value}\" is not an IPv4 address");
        return address;
    }

    private static GameConfigRoot? _root;
    public static GameConfigRoot Root
    {
        get
        {
            if (_root == null)
            {
                Load();

                if (_root == null)
                    throw new Exception("Failed to read gameconfig.json");
            }

            return _root;
        }
    }

    private static string GetConfigPath()
    {
        // write to project root if running under debugger
        return Debugger.IsAttached ?
            AppDomain.CurrentDomain.BaseDirectory + "/../../../../gameconfig.json" :
        AppDomain.CurrentDomain.BaseDirectory + "/gameconfig.json";
    }

    public static void Load()
    {
        string configPath = GetConfigPath();
        if (!File.Exists(configPath))
        {
            Console.WriteLine("Gameconfig.json is not found, the game WILL NOT work!");
            _root = new GameConfigRoot();
        }
        Console.WriteLine("Loaded game config");
        _root = JsonConvert.DeserializeObject<GameConfigRoot>(File.ReadAllText(configPath));
    }

    internal static void Save()
    {
        if (Root != null)
        {
            File.WriteAllText(GetConfigPath(), JsonConvert.SerializeObject(Root, Formatting.Indented));
        }
    }
}
