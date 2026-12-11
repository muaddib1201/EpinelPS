namespace Nikke.OneClick;

/// <summary>
/// Pure text operations on the hosts file. Markers are the ones ServerSelector writes, so either
/// tool recognises the other's block. Text is read and written as Latin-1 by the caller, which
/// keeps every byte of other programs' lines unchanged.
/// </summary>
internal static class HostsFile
{
    private const string Begin = "# begin ServerSelector entries";
    private const string End = "# end ServerSelector entries";

    internal static readonly string[] Domains =
    [
        "global-lobby.nikke-kr.com", "jp-lobby.nikke-kr.com", "us-lobby.nikke-kr.com", "kr-lobby.nikke-kr.com",
        "sea-lobby.nikke-kr.com", "hmt-lobby.nikke-kr.com", "aws-na-dr.intlgame.com", "sg-vas.intlgame.com",
        "aws-na.intlgame.com", "na-community.playerinfinite.com", "common-web.intlgame.com", "li-sg.intlgame.com",
        "www.jupiterlauncher.com", "data-aws-na.intlgame.com"
    ];
    // Telemetry hosts sent to an unreachable address in local mode, as ServerSelector does.
    private static readonly string[] Blocked = ["na.fleetlogd.com", "sentry.io"];

    internal static bool HasBlock(string text) => Lines(text).Any(l => l.Trim() == Begin);

    internal static string WithBlock(string text, string address)
    {
        // First in the file: Windows prefers the first entry for a name. The blank line before the
        // marker belongs to the block; ServerSelector cannot remove a block without it.
        string[] block = [Begin, .. Domains.Select(d => $"{address} {d}"), .. Blocked.Select(d => $"255.255.221.21 {d}"), End];
        return "\r\n" + string.Concat(block.Select(l => l + "\r\n")) + WithoutBlock(text);
    }

    internal static string WithoutBlock(string text)
    {
        var kept = new List<string>();
        bool inside = false;
        foreach (var line in Lines(text))
        {
            if (line.Trim() == Begin)
            {
                inside = true;
                if (kept.Count > 0 && kept[^1].Trim().Length == 0) kept.RemoveAt(kept.Count - 1);
                continue;
            }
            if (inside) { if (line.Trim() == End) inside = false; continue; }
            kept.Add(line);
        }
        // Never guess where a damaged block ends: that could delete someone else's lines.
        if (inside) throw new InvalidDataException("hosts 里的本地服记录缺少结束标记，请先手动检查 hosts 文件。");
        return string.Concat(kept);
    }

    /// <summary>True when every game domain is answered by <paramref name="address"/> and nothing else.</summary>
    internal static bool PointsTo(string text, string address)
    {
        var entries = Entries(text).ToList();
        return Domains.All(d => entries.Any(e => e.Name == d)) && entries.All(e => e.Address == address);
    }

    /// <summary>Active lines for game domains that are not in our block, e.g. those an accelerator added.</summary>
    internal static string[] ForeignLines(string text)
    {
        string rest;
        try { rest = WithoutBlock(text); } catch (InvalidDataException) { rest = text; }
        return Entries(rest).Select(e => e.Line).Distinct().ToArray();
    }

    internal static bool TouchedByUu(string text) => text.Contains("#uu_acc", StringComparison.OrdinalIgnoreCase)
        && Lines(text).Any(l => l.Contains("#uu_acc", StringComparison.OrdinalIgnoreCase) && Domains.Any(d => l.Contains(d, StringComparison.OrdinalIgnoreCase)));

    private static IEnumerable<(string Address, string Name, string Line)> Entries(string text) =>
        from line in Lines(text)
        let parts = line.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
        where parts.Length > 1
        from name in parts.Skip(1)
        let known = Domains.FirstOrDefault(d => d.Equals(name, StringComparison.OrdinalIgnoreCase))
        where known != null
        select (parts[0], known, line.Trim());

    // Lines keep their own terminator, so joining them reproduces the input exactly.
    private static IEnumerable<string> Lines(string text)
    {
        for (int start = 0; start < text.Length;)
        {
            int end = text.IndexOf('\n', start);
            end = end < 0 ? text.Length : end + 1;
            yield return text[start..end];
            start = end;
        }
    }
}
