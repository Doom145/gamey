using System.Globalization;
using Gamey.Core.Util;

namespace Gamey.Core.Bottles;

/// <summary>
/// Which bottles have Wine running right now. Every Wine prefix has one wineserver, and it works inside
/// /tmp/.wine-&lt;uid&gt;/server-&lt;dev&gt;-&lt;inode&gt; (device and inode of the prefix folder, in hex). Those folders, and
/// even their sockets, stay behind when a wineserver is killed, so the only reliable sign is a live wineserver process
/// whose working folder is the prefix's server folder.
/// </summary>
public static class RunningBottles
{
    public static string ServerDirName(ulong device, ulong inode) => $"server-{device:x}-{inode:x}";

    /// <summary>The slugs of the bottles whose wineserver, or whose Mac app, is running.</summary>
    public static async Task<IReadOnlySet<string>> FindAsync(IEnumerable<Bottle> bottles, CancellationToken ct = default, Native.NativeApps? apps = null)
    {
        var all = bottles.ToList();
        var mac = all.Where(b => b.Config.Settings.IsMacOS).ToList();
        var windows = await FindWineAsync(all.Except(mac), ct).ConfigureAwait(false);
        return mac.Count == 0 ? windows : windows.Concat(await FindMacAsync(mac, apps ?? Native.NativeApps.Shared, ct).ConfigureAwait(false)).ToHashSet();
    }

    private static async Task<List<string>> FindMacAsync(List<Bottle> bottles, Native.NativeApps apps, CancellationToken ct)
    {
        var on = new List<string>();
        foreach (var b in bottles)
            if (b.Config.Settings.MacAppKey is { } id && await apps.FindAsync(id, ct).ConfigureAwait(false) is { } app
                && (await apps.PidsAsync(app, ct).ConfigureAwait(false)).Count > 0) on.Add(b.Slug);
        return on;
    }

    private static async Task<IReadOnlySet<string>> FindWineAsync(IEnumerable<Bottle> bottles, CancellationToken ct)
    {
        var list = bottles.Where(b => Directory.Exists(b.Layout.Prefix)).ToList();
        if (list.Count == 0) return new HashSet<string>();
        var live = await LiveServerDirsAsync(ct).ConfigureAwait(false);
        if (live.Count == 0) return new HashSet<string>();
        var ids = await IdsAsync(list.Select(b => b.Layout.Prefix), ct).ConfigureAwait(false);
        return Running(list.Select(b => (b.Slug, ids.GetValueOrDefault(b.Layout.Prefix))), live);
    }

    /// <summary>Bottles (slug, device and inode of the prefix) whose server folder is one a live wineserver works in.</summary>
    public static IReadOnlySet<string> Running(IEnumerable<(string Slug, (ulong Dev, ulong Ino)? Id)> prefixes, IReadOnlySet<string> liveServerDirs) =>
        prefixes.Where(p => p.Id is { } id && liveServerDirs.Contains(ServerDirName(id.Dev, id.Ino))).Select(p => p.Slug).ToHashSet();

    /// <summary>The folder names (server-…) the running wineserver processes work in.</summary>
    private static async Task<HashSet<string>> LiveServerDirsAsync(CancellationToken ct)
    {
        var pg = await Proc.RunAsync("/usr/bin/pgrep", ["-x", "wineserver"], ct: ct).ConfigureAwait(false);
        var pids = pg.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (pids.Length == 0) return [];
        var lsof = await Proc.RunAsync("/usr/sbin/lsof", ["-a", "-p", string.Join(',', pids), "-d", "cwd", "-Fn"], ct: ct).ConfigureAwait(false);
        return lsof.Stdout.Split('\n').Where(l => l.StartsWith('n')).Select(l => Path.GetFileName(l[1..].TrimEnd('/'))).Where(n => n.StartsWith("server-")).ToHashSet();
    }

    /// <summary>Device and inode of folders, with one call to stat.</summary>
    internal static async Task<Dictionary<string, (ulong, ulong)?>> IdsAsync(IEnumerable<string> folders, CancellationToken ct)
    {
        var paths = folders.ToList();
        var r = await Proc.RunAsync("/usr/bin/stat", ["-f", "%d %i", .. paths], ct: ct).ConfigureAwait(false);
        var lines = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var map = new Dictionary<string, (ulong, ulong)?>();
        for (var i = 0; i < paths.Count && i < lines.Length; i++)
        {
            var parts = lines[i].Split(' ');
            map[paths[i]] = parts.Length == 2 && ulong.TryParse(parts[0], CultureInfo.InvariantCulture, out var d) && ulong.TryParse(parts[1], CultureInfo.InvariantCulture, out var n)
                ? (d, n) : null;
        }
        return map;
    }
}
