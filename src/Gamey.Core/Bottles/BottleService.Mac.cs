using Gamey.Core.Native;

namespace Gamey.Core.Bottles;

/// <summary>
/// Mac games (`platform: macos`). Their "bottle" is only Gamey's folder with the settings and logs: there is no Wine and no
/// prefix, and the app itself stays where its store put it. Gamey starts it with the recipe's settings and never changes it.
/// </summary>
public sealed partial class BottleService
{
    /// <summary>The Mac's apps. Replaceable for tests.</summary>
    public NativeApps Apps { get; set; } = NativeApps.Shared;

    private static void CreateFolders(BottleLayout layout, BottleSettings settings)
    {
        Directory.CreateDirectory(layout.Root);
        Directory.CreateDirectory(layout.Logs);
        if (settings.IsMacOS) return;
        Directory.CreateDirectory(layout.Prefix);
        Directory.CreateDirectory(layout.Mods);
        Directory.CreateDirectory(layout.Snapshots);
    }

    /// <summary>Nothing to prepare. Whether the app is there is looked up when it matters, because it comes and goes without Gamey.</summary>
    private Bottle InitializeMac(Bottle bottle)
    {
        Directory.CreateDirectory(bottle.Layout.Logs);
        File.WriteAllText(bottle.Layout.InitLog, $"A Mac app ({bottle.Config.Settings.Launch.App}): no Wine to set up.\n");
        return SetStatus(bottle, BottleStatus.Ready, null);
    }

    /// <summary>The bottle's Mac app, or null while it isn't installed (or for a Windows game).</summary>
    public async Task<NativeApp?> MacAppAsync(Bottle bottle, CancellationToken ct = default) =>
        bottle.Config.Settings is { IsMacOS: true, MacAppKey: { } key } ? await Apps.FindAsync(key, ct).ConfigureAwait(false) : null;

    private static bool FromSteam(Bottle b) => b.Config.Settings is { IsMacOS: true, Store: Recipes.Stores.Steam, StoreAppId: not null };

    /// <summary>Opens the bottle's game in its store, where the person installs it. Returns what to do now, in one sentence.</summary>
    public async Task<string> OpenStoreAsync(string slug, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        switch (bottle.Config.Settings)
        {
            case { Store: Recipes.Stores.AppStore, StoreAppId: { } id }:
                await Apps.OpenAppStoreAsync(id, ct).ConfigureAwait(false);
                return "The App Store shows the game. Click Get there.";
            case { IsMacOS: true, Store: Recipes.Stores.Steam, StoreAppId: { } id }:
                return await Apps.OpenSteamInstallAsync(id, ct).ConfigureAwait(false) ? "Steam asks to install the game. Click Install there."
                    : "Steam for Mac isn't installed yet. Its page is open in your browser: install Steam, sign in, then try again.";
            default: throw new BottleException($"Gamey doesn't know where {bottle.Config.Name} is installed from.");
        }
    }

    private async Task<StartResult> StartMacAsync(Bottle bottle, string? program, IReadOnlyList<string>? arguments, RunOptions options, CancellationToken ct)
    {
        if (program is not null) throw new BottleException($"{bottle.Config.Name} is a Mac app. It has no Wine, so nothing of Windows can run in it.");
        var app = await MacAppAsync(bottle, ct).ConfigureAwait(false) ?? throw new BottleException(NotInstalled(bottle));
        if ((await Apps.PidsAsync(app, ct).ConfigureAwait(false)).Count > 0)
            throw new BottleException($"{bottle.Config.Name} is already open. Quit it first, then its settings apply from the start.");

        var settings = options.DebugTags.Count > 0 || options.TryOptions.Count > 0
            ? await SettingsForRunAsync(bottle, options.DebugTags, options.TryOptions, ct).ConfigureAwait(false) : bottle.Config.Settings;
        var env = settings.Environment.ToDictionary(e => e.Key, e => Placeholders.Expand(e.Value, bottle.Layout, ""));
        if (!options.TryOptions.Any(o => o.EndsWith(":hud", StringComparison.Ordinal))) ApplyPerformanceDisplay(env, bottle.Config.PerformanceDisplay);
        foreach (var key in options.RemoveEnvironment) env.Remove(key);
        foreach (var (k, v) in options.ExtraEnvironment) env[k] = v;
        if (FromSteam(bottle))
        {
            // Without its number a Steam game may close itself and have Steam start it again, without these settings.
            env["SteamAppId"] = env["SteamGameId"] = settings.StoreAppId!;
            await Apps.WithSteamAsync(ct: ct).ConfigureAwait(false);
        }
        arguments ??= settings.Launch.ArgumentList;

        Directory.CreateDirectory(bottle.Layout.Logs);
        var logFile = Path.Combine(bottle.Layout.Logs, (options.LogName ?? $"start-{DateTime.Now:yyyyMMdd-HHmmss}") + ".log");
        File.WriteAllText(logFile, $"$ open {string.Join(' ', NativeApps.OpenArguments(app, env, arguments))}\n");
        await Apps.StartAsync(app, env, arguments, ct).ConfigureAwait(false);
        return new StartResult((await Apps.PidsAsync(app, ct).ConfigureAwait(false)).FirstOrDefault(), logFile, app.Path, arguments);
    }

    /// <summary>
    /// Gets rid of the bottle's Mac app: Steam asks to uninstall its games, any other app goes to the Trash. False: it wasn't installed.
    /// </summary>
    public async Task<bool> RemoveAppAsync(string slug, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        if (await MacAppAsync(bottle, ct).ConfigureAwait(false) is not { } app) return false;
        await StopMacAsync(bottle, ct).ConfigureAwait(false);
        if (FromSteam(bottle)) await Apps.OpenSteamUninstallAsync(bottle.Config.Settings.StoreAppId!, ct).ConfigureAwait(false);
        else await Apps.TrashAsync(app, ct).ConfigureAwait(false);
        return true;
    }

    private static string NotInstalled(Bottle b) => b.Config.Settings.Store is Recipes.Stores.AppStore or Recipes.Stores.Steam
        ? $"{b.Config.Name} isn't installed yet, or {(FromSteam(b) ? "Steam" : "the App Store")} is still downloading it. Open its page with:  gamey store {b.Slug}"
        : $"{b.Config.Name} isn't installed on this Mac.";

    private async Task StopMacAsync(Bottle bottle, CancellationToken ct)
    {
        if (await MacAppAsync(bottle, ct).ConfigureAwait(false) is not { } app) return;
        if (!await Apps.QuitAsync(app, ct: ct).ConfigureAwait(false))
            throw new BottleException($"{bottle.Config.Name} was asked to quit but is still open. It may be asking something; look at its window.");
    }
}
