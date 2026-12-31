using Gamey.Core.Recipes;

namespace Gamey.Core.Bottles;

/// <summary>Runs a bottle's setup: fetches the recipe's downloads (checking every hash), then starts each installer inside the bottle.</summary>
public static class BottleSetup
{
    public sealed record Step(string Title, string? LogFile, int? ExitCode);

    /// <summary>
    /// The recipe has an installer to run and the program it starts isn't in the bottle yet (a new bottle that was only
    /// initialised). Only programs on drive C: can be checked; for others it says no.
    /// </summary>
    public static bool NeedsInstaller(Bottle bottle)
    {
        var s = bottle.Config.Settings;
        if (SharedSteam.Uses(s)) return SharedSteam.NeedsInstall(HomeOf(bottle.Layout));   // Steam is installed once, for all
        if (s.Installs.Count == 0 || s.Launch.Program is not { } program || !program.StartsWith("C:\\", StringComparison.OrdinalIgnoreCase)) return false;
        return !File.Exists(Path.Combine(bottle.Layout.Prefix, "drive_c", program[3..].Replace('\\', '/')));
    }

    private static string HomeOf(BottleLayout layout) => Path.GetDirectoryName(Path.GetDirectoryName(layout.Root))!;   // <Home>/bottles/<slug>

    public static async Task<IReadOnlyList<Step>> RunAsync(BottleService service, string slug,
        Action<string>? say = null, Action<DownloadStep, long, long?>? progress = null, TimeSpan? installerTimeout = null, CancellationToken ct = default)
    {
        var bottle = service.Get(slug);
        var settings = bottle.Config.Settings;
        var done = new List<Step>();
        var sharedSteam = SharedSteam.Uses(settings);
        if (sharedSteam) SharedSteam.LinkInto(service.Home, bottle.Layout);   // before the installer, so it writes into the shared folder
        if (sharedSteam && !SharedSteam.NeedsInstall(service.Home))
        {
            say?.Invoke("Steam is already installed (shared with your other Steam games), nothing to install.");
            return done;
        }
        if (settings.Downloads.Count > 0)
        {
            say?.Invoke($"Downloading {settings.Downloads.Count} file(s), checking each hash…");
            await SetupDownloads.FetchAsync(service.Home, settings.Downloads, progress, ct).ConfigureAwait(false);
            foreach (var d in settings.Downloads) done.Add(new Step($"downloaded {d.As}", null, null));
        }
        if (sharedSteam) SharedSteam.PrepareForInstaller(service.Home);
        var n = 0;
        foreach (var inst in settings.Installs)
        {
            var path = Path.Combine(SetupDownloads.DownloadsDir(service.Home), inst.File);
            if (!File.Exists(path)) throw new BottleException($"The installer '{inst.File}' isn't downloaded. Add a download step with  as: {inst.File}");
            say?.Invoke($"Starting {inst.File} {string.Join(' ', inst.Arguments)} – its window opens on your screen…");
            var r = await service.RunAsync(slug, path, inst.Arguments,
                new RunOptions { LogName = $"setup-{++n}-{Path.GetFileNameWithoutExtension(inst.File)}", Timeout = installerTimeout ?? TimeSpan.FromHours(1) }, ct).ConfigureAwait(false);
            done.Add(new Step($"ran {inst.File}", r.LogFile, r.ExitCode));
        }
        return done;
    }
}
