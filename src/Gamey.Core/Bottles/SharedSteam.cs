using System.Text;
using System.Text.RegularExpressions;

namespace Gamey.Core.Bottles;

/// <summary>
/// One Steam install for every Steam game. The client files (Steam itself, its login and every downloaded game) live in
/// <c>&lt;Home&gt;/shared/steam</c>; each Steam bottle keeps its own prefix, engine and registry and gets that folder
/// linked in as <c>C:\Program Files (x86)\Steam</c>. Only one bottle runs Steam at a time (a lock file says which).
/// </summary>
public static partial class SharedSteam
{
    /// <summary>The feature a recipe uses to opt in.</summary>
    public const string Feature = "steam-client";

    /// <summary>
    /// The bottle for Steam itself (login, settings, downloads, anything not about one game). Games keep running Steam in
    /// their own bottles, since a game and its Steam must share one wineserver; starting one closes this bottle's Steam.
    /// </summary>
    public const string ManagementBottle = "steam";
    public const string ManagementRecipe = "steam";

    public static bool IsManagement(string slug) => string.Equals(slug, ManagementBottle, StringComparison.OrdinalIgnoreCase);

    /// <summary>True while the management bottle's Steam holds the lock (the one a game's Steam may close).</summary>
    public static bool ManagementHolds(string home) => Holder(home) is { } h && IsManagement(h.Bottle);

    public static string Dir(string home) => Path.Combine(home, "shared", "steam");
    public static string LockFile(string home) => OwnFile(home, ".gamey-lock");

    /// <summary>
    /// Gamey's own files about the shared Steam lie next to its folder, not in it: Valve's installer only takes an empty folder.
    /// Gamey 1.0.5 and older kept them inside; such a file is the newest one and moves out, so the login and the lock stay valid.
    /// </summary>
    private static string OwnFile(string home, string name)
    {
        var file = Path.Combine(home, "shared", name);
        var old = Path.Combine(Dir(home), name);
        if (File.Exists(old))
            try { File.Move(old, file, overwrite: true); }
            catch (FileNotFoundException) { /* another Gamey (app or command line) has just moved it */ }
        return file;
    }

    /// <summary>Makes the shared folder ready for Valve's installer: moves Gamey's own files out and removes what the Finder leaves in a folder it showed.</summary>
    public static void PrepareForInstaller(string home)
    {
        _ = (MachineGuidFile(home), LoginStateFile(home), LockFile(home));
        File.Delete(Path.Combine(Dir(home), ".DS_Store"));
    }

    private static string MachineGuidFile(string home) => OwnFile(home, ".machine-guid");

    /// <summary>
    /// Steam encrypts its saved login with the machine id (<c>MachineGuid</c>), and Wine makes a new random one in every
    /// prefix, so a second bottle (or a recreated one) couldn't read the login and asked for it again. One id per Gamey
    /// install, kept next to the shared Steam, is written into every Steam bottle.
    /// </summary>
    public static string MachineGuid(string home)
    {
        var file = MachineGuidFile(home);
        if (File.Exists(file) && Guid.TryParse(File.ReadAllText(file).Trim(), out var existing)) return existing.ToString();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var guid = Guid.NewGuid().ToString();
        File.WriteAllText(file, guid + "\n");
        return guid;
    }

    /// <summary>The registry value that gives a prefix the shared machine id (64-bit view, where Windows keeps it).</summary>
    public static IReadOnlyList<string> MachineGuidArguments(string home) =>
        ["reg", "add", @"HKLM\SOFTWARE\Microsoft\Cryptography", "/v", "MachineGuid", "/t", "REG_SZ", "/d", MachineGuid(home), "/f", "/reg:64"];

    /// <summary>Steam itself, as Windows programs in a Steam bottle see it.</summary>
    public const string SteamExe = @"C:\Program Files (x86)\Steam\steam.exe";

    /// <summary>
    /// The bottle to open the shared Steam in (without a game): the management bottle when it exists, else the one Steam already runs in, else <paramref name="wanted"/>,
    /// else the ready Steam bottle used last (newest log). Null when there is no Steam bottle.
    /// </summary>
    public static Bottle? BottleToOpen(string home, IReadOnlyList<Bottle> bottles, string? wanted = null)
    {
        var steam = bottles.Where(b => Uses(b.Config.Settings)).ToList();
        if (wanted is null && steam.FirstOrDefault(b => IsManagement(b.Slug)) is { } management) return management;
        if (Holder(home) is { } h && steam.FirstOrDefault(b => b.Slug == h.Bottle) is { } running) return running;
        if (wanted is not null) return steam.FirstOrDefault(b => b.Slug == wanted)
            ?? throw new BottleException($"'{wanted}' isn't a Steam bottle (its recipe doesn't use the steam-client feature).");
        DateTime LastUsed(Bottle b) => Directory.Exists(b.Layout.Logs)
            ? Directory.EnumerateFiles(b.Layout.Logs).Select(File.GetLastWriteTimeUtc).DefaultIfEmpty(DateTime.MinValue).Max() : DateTime.MinValue;
        return steam.Where(b => b.Status == BottleStatus.Ready).OrderByDescending(LastUsed).FirstOrDefault();
    }

    /// <summary>Where the link sits inside a prefix.</summary>
    public static string LinkPath(BottleLayout layout) => Path.Combine(layout.DriveC, "Program Files (x86)", "Steam");

    public static bool Uses(BottleSettings settings) => settings.Features.Any(f => f.Name == Feature);

    /// <summary>True while Steam isn't installed in the shared folder yet.</summary>
    public static bool NeedsInstall(string home) => !File.Exists(Path.Combine(Dir(home), "steam.exe"));

    /// <summary>
    /// Links the shared folder into the prefix. Safe to repeat. A real folder already there is left alone and reported,
    /// so nothing a user put in the prefix is thrown away.
    /// </summary>
    public static void LinkInto(string home, BottleLayout layout)
    {
        Directory.CreateDirectory(Dir(home));
        var link = LinkPath(layout);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var info = new DirectoryInfo(link);
        if (info.LinkTarget is not null)
        {
            if (Path.GetFullPath(info.LinkTarget) == Path.GetFullPath(Dir(home))) { LinkAppData(home, layout); return; }
            info.Delete();   // a link to somewhere else: replace it
        }
        else if (info.Exists)
        {
            if (info.EnumerateFileSystemInfos().Any())
                throw new BottleException($"'{link}' is a real folder with files in it. Move it away so the shared Steam can be linked in.");
            info.Delete();   // an empty folder (the installer's leftovers): fine to replace
        }
        Directory.CreateSymbolicLink(link, Dir(home));
        LinkAppData(home, layout);
    }

    // ---------------------------------------------------------------- the login lives outside the prefix

    /// <summary>Steam's per-user files (local.vdf with the saved login, the web cache): shared like the client itself.</summary>
    public static string AppDataDir(string home) => Path.Combine(home, "shared", "steam-appdata");

    /// <summary>Where Steam keeps them inside a prefix: drive_c/users/&lt;wine user&gt;/AppData/Local/Steam, or null before the user folder exists.</summary>
    public static string? AppDataLink(BottleLayout layout)
    {
        var users = Path.Combine(layout.DriveC, "users");
        if (!Directory.Exists(users)) return null;
        var user = Directory.EnumerateDirectories(users).Select(Path.GetFileName)
            .FirstOrDefault(n => n is not null && !n.Equals("Public", StringComparison.OrdinalIgnoreCase));
        return user is null ? null : Path.Combine(users, user, "AppData", "Local", "Steam");
    }

    private static void LinkAppData(string home, BottleLayout layout)
    {
        if (AppDataLink(layout) is not { } link) return;
        var shared = AppDataDir(home);
        Directory.CreateDirectory(shared);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        var info = new DirectoryInfo(link);
        if (info.LinkTarget is not null)
        {
            if (Path.GetFullPath(info.LinkTarget) == Path.GetFullPath(shared)) return;
            info.Delete();
        }
        else if (info.Exists)
        {
            // what this prefix made on its own: the shared copy wins, but an empty shared folder takes it over (first bottle)
            if (!Directory.EnumerateFileSystemEntries(shared).Any())
                foreach (var entry in info.EnumerateFileSystemInfos())
                    Directory.Move(entry.FullName, Path.Combine(shared, entry.Name));
            info.Delete(true);
        }
        Directory.CreateSymbolicLink(link, shared);
    }

    /// <summary>Removes only the link, never what it points to. Call before deleting a prefix.</summary>
    public static void Unlink(BottleLayout layout)
    {
        foreach (var path in new[] { LinkPath(layout), AppDataLink(layout) })
        {
            if (path is null) continue;
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is not null) info.Delete();
        }
    }

    // ---------------------------------------------------------------- Steam's saved login (registry part)

    // The saved login has two halves. The encrypted token is in AppData\Local\Steam\local.vdf (shared above). Steam only
    // uses it when the registry says whom to log in: AutoLoginUser, RememberPassword (and CompletedOOBEStage1, so the
    // first-run screens don't come back). A new or recreated prefix has none of that, so Steam asked for the login again.
    // Those values are read out of the prefix's user.reg and kept next to the shared Steam; a prefix without them gets them back.

    public static string LoginStateFile(string home) => OwnFile(home, ".gamey-login.reg");

    private const string SteamKey = @"Software\\Valve\\Steam";   // user.reg writes every backslash twice
    private static readonly string[] KeptTopValues = ["AutoLoginUser", "RememberPassword", "CompletedOOBEStage1"];

    [GeneratedRegex(@"^\[(?<key>.+?)\](?: \d+)?\s*$")]
    private static partial Regex SectionHeader();

    [GeneratedRegex(@"^""(?<name>(?:[^""\\]|\\.)*)""=")]
    private static partial Regex ValueName();

    /// <summary>
    /// From the text of a prefix's user.reg: Steam's saved login as a .reg file that Wine's reg.exe can import, or null when
    /// the prefix holds no saved login (no AutoLoginUser).
    /// </summary>
    public static string? LoginStateFrom(string userRegText)
    {
        var top = new List<string>();
        var cache = new List<string>();
        List<string>? into = null;
        var keepOnly = false;
        var continued = false;
        var keepThis = true;
        foreach (var raw in userRegText.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (continued)
            {
                if (keepThis) into?.Add(line);
                continued = line.EndsWith('\\');
                continue;
            }
            if (SectionHeader().Match(line) is { Success: true } m)
            {
                var key = m.Groups["key"].Value;
                into = null; keepOnly = false;
                if (string.Equals(key, SteamKey, StringComparison.OrdinalIgnoreCase)) { into = top; keepOnly = true; }
                else if (string.Equals(key, SteamKey + @"\\ConnectCache", StringComparison.OrdinalIgnoreCase)) into = cache;
                continue;
            }
            if (into is null || line.Length == 0 || line[0] == '#' || line[0] == ';') continue;
            keepThis = true;
            if (keepOnly)
            {
                var name = ValueName().Match(line) is { Success: true } vm ? vm.Groups["name"].Value : "";
                keepThis = KeptTopValues.Contains(name, StringComparer.OrdinalIgnoreCase);
            }
            if (keepThis) into.Add(line);
            continued = line.EndsWith('\\');
        }
        if (!top.Any(l => l.StartsWith("\"AutoLoginUser\"=", StringComparison.OrdinalIgnoreCase))) return null;
        var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n\r\n");
        sb.Append("[HKEY_CURRENT_USER\\Software\\Valve\\Steam]\r\n").AppendJoin("\r\n", top).Append("\r\n");
        if (cache.Count > 0) sb.Append("\r\n[HKEY_CURRENT_USER\\Software\\Valve\\Steam\\ConnectCache]\r\n").AppendJoin("\r\n", cache).Append("\r\n");
        return sb.ToString();
    }

    /// <summary>Saves the prefix's Steam login for the other bottles. Returns true when this prefix has one (and it is saved).</summary>
    public static bool CaptureLogin(string home, BottleLayout layout)
    {
        var userReg = Path.Combine(layout.Prefix, "user.reg");
        if (!File.Exists(userReg)) return false;
        string? state;
        try { state = LoginStateFrom(File.ReadAllText(userReg)); }
        catch (IOException) { return false; }
        if (state is null) return false;
        var file = LoginStateFile(home);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        if (File.Exists(file) && File.ReadAllText(file) == state) return true;
        var temp = file + ".tmp";
        File.WriteAllText(temp, state);
        File.Move(temp, file, overwrite: true);
        return true;
    }

    /// <summary>The reg.exe arguments that put the saved login into a prefix (Z: is the Mac's root), or null when none is saved.</summary>
    public static IReadOnlyList<string>? RestoreLoginArguments(string home)
    {
        var file = LoginStateFile(home);
        return File.Exists(file) ? ["reg", "import", "Z:" + Path.GetFullPath(file).Replace('/', '\\')] : null;
    }

    /// <summary>
    /// Somebody has signed in to the shared Steam: Steam's own list of accounts names one (it is written at sign-in), or a
    /// bottle's login was saved. Steam may still ask again when the login has expired.
    /// </summary>
    public static bool SignedIn(string home)
    {
        if (File.Exists(LoginStateFile(home))) return true;
        var users = Path.Combine(Dir(home), "config", "loginusers.vdf");
        try { return File.Exists(users) && Regex.IsMatch(File.ReadAllText(users), @"""7656\d{13}"""); }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// The bottle for Steam itself, made on first use and ready to run. It has no page with updates like a game, so it takes
    /// newer recipes in here, unless it is running or they need something that isn't on this Mac yet: then it opens as it is.
    /// </summary>
    public static async Task<Bottle> EnsureManagementAsync(BottleService service, IProgress<Games.EngineBuildUpdate>? progress = null, Action<string>? say = null, CancellationToken ct = default)
    {
        var bottle = service.List().FirstOrDefault(b => IsManagement(b.Slug)) ?? await service.CreateAsync("Steam", ManagementRecipe, ct).ConfigureAwait(false);
        if (bottle.Status == BottleStatus.Ready && Holder(service.Home) is null && service.CanApplyRecipeNow(bottle.Slug))
        {
            say?.Invoke("Updating Steam’s settings…");
            bottle = await service.ApplyRecipeAsync(bottle.Slug, ct).ConfigureAwait(false);
        }
        return bottle.Status == BottleStatus.Ready ? bottle : await Games.Library.FinishAsync(service, bottle, progress, say, ct).ConfigureAwait(false);
    }

    // ---------------------------------------------------------------- one Steam at a time

    /// <summary>Who holds the lock: (bottle, pid), or null when free or when the holder is gone.</summary>
    public static (string Bottle, int Pid)? Holder(string home)
    {
        var file = LockFile(home);
        if (!File.Exists(file)) return null;
        var parts = File.ReadAllText(file).Trim().Split(' ', 2);
        if (parts.Length != 2 || !int.TryParse(parts[0], out var pid)) return null;
        return Alive(pid) ? (parts[1], pid) : null;
    }

    /// <summary>Takes the lock for <paramref name="bottle"/>. Throws when another bottle's Steam is still running.</summary>
    public static void Acquire(string home, string bottle)
    {
        if (Holder(home) is { } h && h.Bottle != bottle)
            throw new BottleException($"Steam is running in bottle '{h.Bottle}'. Stop that one first, because all Steam games share one Steam.");
        var file = LockFile(home);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        // The Wine process id isn't known yet; Gamey's own is enough to tell a live lock from a stale one while it runs.
        File.WriteAllText(file, $"{Environment.ProcessId} {bottle}");
    }

    /// <summary>Records the started program's pid, so the lock outlives the Gamey process that started it.</summary>
    public static void Bind(string home, string bottle, int pid)
    {
        if (pid > 0) File.WriteAllText(LockFile(home), $"{pid} {bottle}");
    }

    public static void Release(string home, string bottle)
    {
        var file = LockFile(home);
        if (!File.Exists(file)) return;
        var parts = File.ReadAllText(file).Trim().Split(' ', 2);
        if (parts.Length == 2 && parts[1] == bottle) File.Delete(file);
    }

    private static bool Alive(int pid)
    {
        try { System.Diagnostics.Process.GetProcessById(pid); return true; }
        catch (ArgumentException) { return false; }
    }
}
