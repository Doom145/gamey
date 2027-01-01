using System.Text.RegularExpressions;
using System.Xml.Linq;
using Gamey.Core.Bottles;
using Gamey.Core.Util;

namespace Gamey.Core.Native;

/// <summary>A Mac app on this Mac: its .app folder, the folder its program lies in, and whether it is an iPad app (which runs on Apple silicon Macs too).</summary>
public sealed record NativeApp(string BundleId, string Path, string Executable, bool FromIPad);

/// <summary>
/// Mac apps by bundle id: where they are, starting them, whether they run, asking them to quit. Gamey never changes
/// them; they belong to the store they came from. Only when the person asks for it does Finder move one to the Trash.
/// </summary>
public class NativeApps
{
    /// <summary>The one Gamey uses: it remembers where apps were found. Replaceable for tests.</summary>
    public static NativeApps Shared { get; set; } = new();

    /// <summary>The folders apps are looked for in when Spotlight doesn't know them (it can be switched off).</summary>
    public IReadOnlyList<string> Folders { get; init; } =
        ["/Applications", System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Applications")];

    /// <summary>Runs a Mac program; replaceable for tests.</summary>
    public Func<string, IReadOnlyList<string>, CancellationToken, Task<ProcResult>> Run { get; init; } =
        (file, args, ct) => Proc.RunAsync(file, args, ct: ct);

    /// <summary>Steam for Mac and its games. Replaceable for tests.</summary>
    public MacSteam Steam { get; init; } = new();

    /// <summary>
    /// What <see cref="FindAsync"/> looks for: the bundle id, or for a game of Steam for Mac "steam:number" (and ":bundle id"
    /// when the recipe names one). Null when a recipe says neither.
    /// </summary>
    public static string? KeyOf(string? store, string? appId, string? bundleId) =>
        store == Recipes.Stores.Steam && appId is not null ? $"{SteamKey}{appId}{(bundleId is null ? "" : ":" + bundleId)}" : bundleId;
    private const string SteamKey = "steam:";

    private static readonly Regex BundleIdPattern = new(@"^[A-Za-z0-9][A-Za-z0-9-]*(\.[A-Za-z0-9_-]+)+$");
    public static bool IsBundleId(string? id) => id is { Length: < 156 } && BundleIdPattern.IsMatch(id);

    private readonly Dictionary<string, string> _known = new();

    /// <summary>The app, or null while it isn't installed. An app the App Store still downloads doesn't count: its program is missing.</summary>
    public async Task<NativeApp?> FindAsync(string bundleId, CancellationToken ct = default)
    {
        if (bundleId.StartsWith(SteamKey, StringComparison.Ordinal))
            return bundleId[SteamKey.Length..].Split(':', 2) is var parts ? Steam.App(parts[0], parts.ElementAtOrDefault(1)) : null;
        if (!IsBundleId(bundleId)) return null;
        string? known;
        lock (_known) known = _known.GetValueOrDefault(bundleId);
        if (known is not null && Read(known, bundleId) is { } same) return same;

        // The folders first: reading them is quicker than asking Spotlight, and it is where nearly every app is.
        var app = Folders.SelectMany(Apps).Select(p => Read(p, bundleId)).FirstOrDefault(a => a is not null);
        if (app is null)
        {
            var r = await Run("/usr/bin/mdfind", [$"kMDItemCFBundleIdentifier == '{bundleId}'"], ct).ConfigureAwait(false);
            app = r.Stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(p => p.EndsWith(".app", StringComparison.Ordinal) && !p.Contains("/.Trash")).Select(p => Read(p, bundleId)).FirstOrDefault(a => a is not null);
        }
        lock (_known) if (app is null) _known.Remove(bundleId); else _known[bundleId] = app.Path;
        return app;
    }

    private static IEnumerable<string> Apps(string folder)
    {
        try { return Directory.Exists(folder) ? Directory.GetDirectories(folder, "*.app") : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>
    /// Reads a .app folder. A Mac app has Contents/Info.plist; an iPad app from the App Store has a Wrapper folder with the
    /// real app in it, and so has the placeholder the App Store shows while it downloads any app. Null when it isn't complete, or isn't the app asked for.
    /// </summary>
    public static NativeApp? Read(string app, string? bundleId = null)
    {
        try
        {
            var contents = System.IO.Path.Combine(app, "Contents");
            if (File.Exists(System.IO.Path.Combine(contents, "Info.plist")))
                return Read(app, System.IO.Path.Combine(contents, "Info.plist"), System.IO.Path.Combine(contents, "MacOS"), false, bundleId);
            var wrapper = System.IO.Path.Combine(app, "Wrapper");
            if (!Directory.Exists(wrapper) || Directory.GetDirectories(wrapper, "*.app").FirstOrDefault() is not { } inner) return null;
            return Read(app, System.IO.Path.Combine(inner, "Info.plist"), inner, true, bundleId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException) { return null; }
    }

    private static NativeApp? Read(string app, string plist, string programs, bool fromIPad, string? wanted)
    {
        if (!File.Exists(plist)) return null;
        // Both kinds of plist hold the id as plain ASCII, so most apps are ruled out without starting plutil.
        if (wanted is not null && File.ReadAllBytes(plist).AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(wanted)) < 0) return null;
        var values = Plist(plist);
        if (values.GetValueOrDefault("CFBundleIdentifier") is not { Length: > 0 } id || values.GetValueOrDefault("CFBundleExecutable") is not { Length: > 0 } name || wanted is not null && id != wanted) return null;
        var program = System.IO.Path.Combine(programs, name);
        return File.Exists(program) ? new NativeApp(id, app, program, fromIPad) : null;
    }

    /// <summary>The top-level texts of an Info.plist. Most are binary, so plutil turns them into XML first.</summary>
    private static Dictionary<string, string> Plist(string file)
    {
        var head = new byte[6];
        using (var f = File.OpenRead(file)) f.ReadAtLeast(head, 6, throwOnEndOfStream: false);
        var text = head.AsSpan().SequenceEqual("bplist"u8)
            ? Proc.Run("/usr/bin/plutil", ["-convert", "xml1", "-o", "-", "--", file]).Stdout : File.ReadAllText(file);
        var settings = new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Ignore, XmlResolver = null };
        using var reader = System.Xml.XmlReader.Create(new StringReader(text), settings);
        var values = new Dictionary<string, string>();
        foreach (var key in XDocument.Load(reader).Root?.Element("dict")?.Elements("key") ?? [])
            if (key.ElementsAfterSelf().FirstOrDefault() is { Name.LocalName: "string" } v) values[key.Value] = v.Value;
        return values;
    }

    /// <summary>What starts the app: macOS' own `open`, with the settings as its environment.</summary>
    public static IReadOnlyList<string> OpenArguments(NativeApp app, IReadOnlyDictionary<string, string> environment, IReadOnlyList<string> arguments)
    {
        var list = new List<string> { "-a", app.Path };
        foreach (var (k, v) in environment.OrderBy(e => e.Key, StringComparer.Ordinal)) { list.Add("--env"); list.Add($"{k}={v}"); }
        if (arguments.Count > 0) { list.Add("--args"); list.AddRange(arguments); }
        return list;
    }

    public async Task StartAsync(NativeApp app, IReadOnlyDictionary<string, string> environment, IReadOnlyList<string> arguments, CancellationToken ct = default)
    {
        var r = await Run("/usr/bin/open", OpenArguments(app, environment, arguments), ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException($"macOS couldn't open {System.IO.Path.GetFileName(app.Path)}: {r.Tail(2)}");
    }

    /// <summary>The process ids of the app's own program.</summary>
    public async Task<IReadOnlyList<int>> PidsAsync(NativeApp app, CancellationToken ct = default) =>
        Pids((await Run("/bin/ps", ["-axww", "-o", "pid=,comm="], ct).ConfigureAwait(false)).Stdout, app);

    public static IReadOnlyList<int> Pids(string ps, NativeApp app)
    {
        var list = new List<int>();
        foreach (var line in ps.Split('\n'))
        {
            var t = line.Trim();
            var space = t.IndexOf(' ');
            if (space <= 0 || !int.TryParse(t[..space], out var pid)) continue;
            var program = t[(space + 1)..].Trim();
            if (program == app.Executable || program == "/private" + app.Executable || app.Executable == "/private" + program) list.Add(pid);
        }
        return list;
    }

    // NSRunningApplication.terminate is what Quit in the Dock does: the app may save and may ask. Never a kill.
    private const string QuitScript = "ObjC.import('AppKit'); function run(a) { const p = $.NSRunningApplication.runningApplicationWithProcessIdentifier(parseInt(a[0])); return p.isNil() ? 'gone' : String(p.terminate); }";

    /// <summary>Asks the app to quit, like Quit in the Dock, and waits up to <paramref name="patience"/>. False: it is still open.</summary>
    public async Task<bool> QuitAsync(NativeApp app, TimeSpan? patience = null, CancellationToken ct = default)
    {
        var pids = await PidsAsync(app, ct).ConfigureAwait(false);
        foreach (var pid in pids) await Run("/usr/bin/osascript", ["-l", "JavaScript", "-e", QuitScript, pid.ToString()], ct).ConfigureAwait(false);
        var until = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(10));
        while (pids.Count > 0)
        {
            pids = await PidsAsync(app, ct).ConfigureAwait(false);
            if (pids.Count == 0 || DateTime.UtcNow >= until) break;
            await Task.Delay(400, ct).ConfigureAwait(false);
        }
        return pids.Count == 0;
    }

    /// <summary>What the app takes on the disk, or null when that can't be told.</summary>
    public async Task<long?> SizeAsync(NativeApp app, CancellationToken ct = default)
    {
        var r = await Run("/usr/bin/du", ["-sk", app.Path], ct).ConfigureAwait(false);
        return long.TryParse(r.Stdout.Split('\t')[0].Trim(), out var kb) ? kb * 1024 : null;
    }

    // macOS draws it, so every kind of app icon works. 256 pixels, as PNG.
    private const string IconScript = """
        ObjC.import('AppKit'); function run(a) { const n = 256, icon = $.NSWorkspace.sharedWorkspace.iconForFile(a[0]);
        const rep = $.NSBitmapImageRep.alloc.initWithBitmapDataPlanesPixelsWidePixelsHighBitsPerSampleSamplesPerPixelHasAlphaIsPlanarColorSpaceNameBytesPerRowBitsPerPixel(null, n, n, 8, 4, true, false, $.NSCalibratedRGBColorSpace, 0, 0);
        $.NSGraphicsContext.saveGraphicsState; $.NSGraphicsContext.setCurrentContext($.NSGraphicsContext.graphicsContextWithBitmapImageRep(rep));
        icon.drawInRectFromRectOperationFraction($.NSMakeRect(0, 0, n, n), $.NSZeroRect, $.NSCompositingOperationCopy, 1); $.NSGraphicsContext.restoreGraphicsState;
        rep.representationUsingTypeProperties($.NSBitmapImageFileTypePNG, $()).writeToFileAtomically(a[1], true); }
        """;

    /// <summary>Saves the app's icon as a PNG.</summary>
    public Task SaveIconAsync(NativeApp app, string file, CancellationToken ct = default) =>
        Run("/usr/bin/osascript", ["-l", "JavaScript", "-e", IconScript, app.Path, file], ct);

    // Apps from the App Store belong to root. Finder may ask for the password, and what it moves can be put back.
    private const string TrashScript = "on run a\nset f to POSIX file (item 1 of a) as alias\nwith timeout of 600 seconds\ntell application \"Finder\" to delete f\nend timeout\nend run";

    /// <summary>
    /// Has Finder move the app to the Trash. When that doesn't work (not allowed, or the person said no), Finder shows the
    /// app instead, so that it can be dragged there by hand.
    /// </summary>
    public async Task TrashAsync(NativeApp app, CancellationToken ct = default)
    {
        if (Read(app.Path, app.BundleId) is null || !app.Path.EndsWith(".app", StringComparison.Ordinal)) throw new BottleException($"{app.Path} isn't the app any more. Nothing was deleted.");
        await Run("/usr/bin/osascript", ["-e", TrashScript, app.Path], ct).ConfigureAwait(false);
        if (!Directory.Exists(app.Path)) return;
        await Run("/usr/bin/open", ["-R", app.Path], ct).ConfigureAwait(false);
        throw new BottleException($"{System.IO.Path.GetFileName(app.Path)} couldn't be moved to the Trash, so nothing was removed. Finder shows the app: drag it to the Trash there, then remove the game here again.");
    }

    /// <summary>Has Steam ask whether to install the game. False: Steam for Mac isn't there; its download page was opened instead.</summary>
    public async Task<bool> OpenSteamInstallAsync(string appId, CancellationToken ct = default)
    {
        var there = await FindAsync(MacSteam.BundleId, ct).ConfigureAwait(false) is not null;
        await OpenLinkAsync(there ? MacSteam.InstallLink(appId) : MacSteam.DownloadPage, ct).ConfigureAwait(false);
        return there;
    }

    /// <summary>Has Steam compare the game's files with the originals and download broken ones again.</summary>
    public Task OpenSteamRepairAsync(string appId, CancellationToken ct = default) => OpenLinkAsync(MacSteam.RepairLink(appId), ct);

    /// <summary>Brings Steam for Mac to the front, opening it when it is closed; its download page when it isn't there.</summary>
    public async Task OpenSteamAsync(CancellationToken ct = default) =>
        await OpenLinkAsync(await FindAsync(MacSteam.BundleId, ct).ConfigureAwait(false) is { } app ? app.Path : MacSteam.DownloadPage, ct).ConfigureAwait(false);

    /// <summary>Steam for Mac as it is now: there or not, open or not, and its games.</summary>
    public async Task<MacSteamState> SteamStateAsync(CancellationToken ct = default)
    {
        if (await FindAsync(MacSteam.BundleId, ct).ConfigureAwait(false) is null) return MacSteamState.None;
        var ps = (await Run("/bin/ps", ["-axww", "-o", "comm="], ct).ConfigureAwait(false)).Stdout;
        return new MacSteamState(true, Steam.SignedIn, MacSteam.Runs(ps), Steam.Installed());
    }

    /// <summary>Has Steam ask whether to uninstall the game.</summary>
    public Task OpenSteamUninstallAsync(string appId, CancellationToken ct = default) => OpenLinkAsync(MacSteam.UninstallLink(appId), ct);

    private async Task OpenLinkAsync(string link, CancellationToken ct)
    {
        var r = await Run("/usr/bin/open", [link], ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException($"Steam couldn't be opened: {r.Tail(2)}");
    }

    /// <summary>
    /// Opens Steam behind the other windows when it is closed, and waits until it has signed in: a Steam game asks it for
    /// achievements and cloud saves, and some don't start without it. Goes on after <paramref name="patience"/> either way.
    /// </summary>
    public async Task WithSteamAsync(TimeSpan? patience = null, CancellationToken ct = default)
    {
        async Task<bool> Runs() => MacSteam.Runs((await Run("/bin/ps", ["-axww", "-o", "comm="], ct).ConfigureAwait(false)).Stdout);
        if (await Runs().ConfigureAwait(false)) return;
        var before = Steam.SignIns();
        var r = await Run("/usr/bin/open", ["-g", "-b", MacSteam.BundleId], ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException("This game needs Steam for Mac, and it couldn't be opened. Is it still installed?");
        var until = DateTime.UtcNow + (patience ?? TimeSpan.FromSeconds(40));
        while (DateTime.UtcNow < until && Steam.SignIns() <= before) await Task.Delay(500, ct).ConfigureAwait(false);
    }

    /// <summary>The page of a game in the App Store app.</summary>
    public static string AppStoreLink(string appId) => $"macappstore://apps.apple.com/app/id{appId}";

    public async Task OpenAppStoreAsync(string appId, CancellationToken ct = default)
    {
        if (Recipes.Stores.Find(Recipes.Stores.AppStore)?.IsId(appId) != true) throw new BottleException($"'{appId}' is not an App Store id.");
        var r = await Run("/usr/bin/open", [AppStoreLink(appId)], ct).ConfigureAwait(false);
        if (!r.Ok) throw new BottleException($"The App Store couldn't be opened: {r.Tail(2)}");
    }
}
