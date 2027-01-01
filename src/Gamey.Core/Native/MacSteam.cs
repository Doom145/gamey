using System.Text.RegularExpressions;
using Gamey.Core.Bottles;

namespace Gamey.Core.Native;

/// <summary>What Gamey shows about Steam for Mac.</summary>
public sealed record MacSteamState(bool Installed, bool SignedIn, bool Open, IReadOnlyList<SteamApp> Games)
{
    public static readonly MacSteamState None = new(false, false, false, []);
    /// <summary>Changes whenever something shown changes.</summary>
    public string Signature => $"{Installed}{SignedIn}{Open}" + string.Join(",", Games.Select(g => g.AppId));
}

/// <summary>
/// Steam for Mac (`platform: macos` with `store: steam`): which games it has, and its links. It belongs to the person and
/// has nothing to do with the shared Windows Steam in Wine; Gamey only reads its files.
/// </summary>
public sealed partial class MacSteam
{
    public const string BundleId = "com.valvesoftware.steam";
    public const string DownloadPage = "https://store.steampowered.com/about/";

    /// <summary>Steam's own folder. Replaceable for tests.</summary>
    public string Dir { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "Steam");

    /// <summary>Opens Steam's question whether and where to install the game.</summary>
    public static string InstallLink(string appId) => $"steam://install/{Checked(appId)}";
    /// <summary>Opens Steam's question whether to uninstall the game.</summary>
    public static string UninstallLink(string appId) => $"steam://uninstall/{Checked(appId)}";
    /// <summary>Has Steam check the game's files.</summary>
    public static string RepairLink(string appId) => $"steam://validate/{Checked(appId)}";
    private static string Checked(string appId) => Regex.IsMatch(appId, "^[0-9]{1,12}$") ? appId : throw new BottleException($"'{appId}' is not a Steam app id.");

    /// <summary>The folders with games: Steam's own and those on other drives.</summary>
    private IEnumerable<string> Libraries()
    {
        var list = Path.Combine(Dir, "steamapps", "libraryfolders.vdf");
        var more = File.Exists(list) ? LibraryPath().Matches(File.ReadAllText(list)).Select(m => m.Groups[1].Value.Replace(@"\\", @"\")) : [];
        return more.Prepend(Dir).Distinct();
    }

    /// <summary>Somebody has signed in here.</summary>
    public bool SignedIn
    {
        get
        {
            var users = Path.Combine(Dir, "config", "loginusers.vdf");
            try { return File.Exists(users) && Regex.IsMatch(File.ReadAllText(users), "\"[0-9]{17}\""); }
            catch (IOException) { return false; }
        }
    }

    /// <summary>The games that are fully downloaded, from every library.</summary>
    public IReadOnlyList<SteamApp> Installed()
    {
        var list = new List<SteamApp>();
        foreach (var dir in Libraries().Select(l => Path.Combine(l, "steamapps")).Where(Directory.Exists))
            try { list.AddRange(Directory.EnumerateFiles(dir, "appmanifest_*.acf").Select(f => SteamApps.Parse(File.ReadAllText(f))).OfType<SteamApp>().Where(a => a.Installed)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return list.DistinctBy(a => a.AppId).ToList();
    }

    /// <summary>What Steam knows about the game, and its folder; null while Steam doesn't have it.</summary>
    public (SteamApp App, string Folder)? Find(string appId)
    {
        try
        {
            foreach (var library in Libraries())
            {
                var manifest = Path.Combine(library, "steamapps", $"appmanifest_{Checked(appId)}.acf");
                if (!File.Exists(manifest) || SteamApps.Parse(File.ReadAllText(manifest)) is not { InstallDir: { Length: > 0 } dir } app) continue;
                if (dir is "." or ".." || dir.Contains('/')) continue;
                return (app, Path.Combine(library, "steamapps", "common", dir));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>
    /// The game's app once it is fully downloaded. It is found by its Steam number, because many games kept the bundle id
    /// their game engine starts with (com.Company.ProductName); <paramref name="bundleId"/> picks one when a game has several.
    /// </summary>
    public NativeApp? App(string appId, string? bundleId = null)
    {
        if (Find(appId) is not { App.Installed: true } game || !Directory.Exists(game.Folder)) return null;
        try { return Directory.GetDirectories(game.Folder, "*.app").Order(StringComparer.Ordinal).Select(p => NativeApps.Read(p, bundleId)).FirstOrDefault(a => a is not null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private string SignInLog => Path.Combine(Dir, "logs", "connection_log.txt");
    /// <summary>How often Steam has signed in, from its own log: it grows by one when a Steam that was just opened is ready.</summary>
    internal int SignIns()
    {
        try
        {
            if (!File.Exists(SignInLog)) return 0;
            using var f = new StreamReader(new FileStream(SignInLog, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return Regex.Count(f.ReadToEnd(), @"\[Logged On,.*LogOnResponse\(\)");
        }
        catch (IOException) { return 0; }
    }

    /// <summary>Whether ps shows Steam's own program.</summary>
    public static bool Runs(string ps) => ps.Split('\n').Any(l => l.TrimEnd().EndsWith("/Contents/MacOS/steam_osx", StringComparison.Ordinal));

    [GeneratedRegex("\"path\"\\s+\"([^\"]+)\"")]
    private static partial Regex LibraryPath();
}
