using System.Text;
using Gamey.Core.Engines;

namespace Gamey.Core.Bottles;

public sealed record RunOptions
{
    /// <summary>Environment on top of the bottle's own (a test uses this to switch one feature on or off).</summary>
    public IReadOnlyDictionary<string, string> ExtraEnvironment { get; init; } = new Dictionary<string, string>();
    public string? WorkDir { get; init; }
    public string? LogName { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Run on this Wine program instead of the bottle's (tests use it to run on the plain built engine).</summary>
    public string? WineOverride { get; init; }
    /// <summary>Use another Wine prefix than the bottle's own (tests use a scratch one for a stock-Wine control).</summary>
    public string? PrefixOverride { get; init; }
    /// <summary>Environment variables to leave out, whatever the bottle's recipe says.</summary>
    public IReadOnlyList<string> RemoveEnvironment { get; init; } = [];
    /// <summary>Debug tags for this run only ("feature:tag" or a unique "tag"); bottle.yml is not changed.</summary>
    public IReadOnlyList<string> DebugTags { get; init; } = [];
    /// <summary>Feature options to try for this run only: "feature:option" switches one on, "-feature:option" off.</summary>
    public IReadOnlyList<string> TryOptions { get; init; } = [];
    /// <summary>Where a shader warm-up before a start reports its progress (a start with a warm-up can take minutes the first time).</summary>
    public IProgress<WarmupProgress>? WarmupProgress { get; init; }
    /// <summary>Start without preparing the game's shaders first.</summary>
    public bool SkipWarmup { get; init; }
}

/// <summary>Everything needed to start something in a bottle: which Wine, and with what environment.</summary>
/// <param name="Settings">The settings this run uses: the bottle's own, or with this run's debug tags added.</param>
public sealed record LaunchPlan(Bottle Bottle, string Wine, string? BuiltWine, Dictionary<string, string> Env, BottleSettings Settings);

public sealed record RunResult(int ExitCode, string Output, string LogFile);

/// <summary>A program started in the background: its process id (0 if unknown), the log it writes to, and what was started.</summary>
/// <param name="Note">What the shader warm-up had to say.</param>
/// <param name="ControllerNote">What the controller feature had to say.</param>
public sealed record StartResult(int Pid, string LogFile, string Program, IReadOnlyList<string> Arguments, string? Note = null, string? ControllerNote = null);

public sealed partial class BottleService
{
    /// <summary>Works out which Wine a bottle runs on and the environment it gets, without starting anything.</summary>
    public async Task<LaunchPlan> PlanAsync(string slug, RunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new RunOptions();
        var bottle = Get(slug);
        if (bottle.Status != BottleStatus.Ready)
            throw new BottleException($"'{bottle.Config.Name}' isn't ready (status: {bottle.Status}). Initialize it first.");
        var settings = options.DebugTags.Count > 0 || options.TryOptions.Count > 0
            ? await SettingsForRunAsync(bottle, options.DebugTags, options.TryOptions, ct).ConfigureAwait(false)
            : bottle.Config.Settings;

        if (settings.IsMacOS) throw new BottleException($"{bottle.Config.Name} is a Mac app. It has no Wine, so nothing of Windows can run in it.");

        var usesEngine = settings.Engine is not null && settings.EngineFingerprint is not null;
        var built = usesEngine ? new EngineStore(Home).WineFor(settings.Engine!, settings.EngineFingerprint!) : null;
        var wine = options.WineOverride ?? _locator.Locate(settings.Wine.Program, settings.Wine.Version, built, usesEngine)
            ?? throw new BottleException("Wine for this bottle was not found. Build the engine or set GAMEY_WINE.");
        if (options.WineOverride is null && built is not null && wine == built)
            wine = await EngineOverlay.EnsureAsync(Home, RootFor(bottle.Config), wine, settings.Runtimes, ct).ConfigureAwait(false);
        if (new NativeBuilder(Home).Missing(settings.Native) is { Count: > 0 } missing)
            throw new BottleException($"'{bottle.Config.Name}' needs {string.Join(", ", missing.Select(m => $"'{m.Name}' (feature {m.Feature})"))}, which isn't built. Run:  gamey bottle refresh {bottle.Slug}");

        Dictionary<string, string> env;
        try { env = WineInitializer.Environment(bottle.Layout, settings, wine, forInit: false, Home); }
        catch (ArgumentException ex) { throw new BottleException(ex.Message); }
        if (!options.TryOptions.Any(o => o.EndsWith(":hud", StringComparison.Ordinal))) ApplyPerformanceDisplay(env, bottle.Config.PerformanceDisplay);
        foreach (var key in options.RemoveEnvironment) env.Remove(key);
        foreach (var (k, v) in options.ExtraEnvironment) env[k] = Placeholders.Expand(v, bottle.Layout, wine, Home, settings.Runtimes, settings.Native);
        if (options.PrefixOverride is not null)
        {
            env["WINEPREFIX"] = options.PrefixOverride;
            ControllerHelper.LeaveOut(env, bottle.Layout);   // only a run in the bottle itself puts the helper in place
        }
        // Game Mode: the loader starts these programs from an app bundle in the engine, and silently without Game
        // Mode when the bundle is missing. Made once per engine (also the copy with runtimes merged in).
        if (built is not null && env.TryGetValue("WINE_GAME_MODE", out var gameMode) && GameModeApp.Programs(gameMode) is { Count: > 0 } games)
        {
            var engineDir = Path.GetDirectoryName(Path.GetDirectoryName(wine))!;   // …/engine/bin/wine → …/engine
            if (File.Exists(Path.Combine(engineDir, GameModeApp.Loader)))
                try { await GameModeApp.EnsureAsync(engineDir, games, ct).ConfigureAwait(false); }
                catch (EngineBuildException ex) { throw new BottleException($"macOS Game Mode is on for {string.Join(", ", games)}, but the game app couldn't be made. {ex.Message}"); }
        }
        return new LaunchPlan(bottle, wine, built, env, settings);
    }

    /// <summary>Set by the feature start-in-program-folder.</summary>
    public const string StartInProgramFolderVariable = "GAMEY_START_IN_PROGRAM_FOLDER";

    /// <summary>Where a program starts when nobody said: the bottle's folder, unless the bottle uses start-in-program-folder.</summary>
    private static string? StartDirectory(LaunchPlan plan, string program) =>
        plan.Env.TryGetValue(StartInProgramFolderVariable, out var on) && on == "1" ? ProgramDirectory(plan.Bottle.Layout, program) : null;

    /// <summary>
    /// The folder a Windows program starts in, like the "Start in" of a Windows shortcut: the folder of its .exe on drive C.
    /// Many games (TrackMania: GameData\…) find their files relative to it. Null when the program isn't a C: path
    /// or its folder isn't there; the caller then falls back to the bottle's folder.
    /// </summary>
    public static string? ProgramDirectory(BottleLayout layout, string program)
    {
        if (string.IsNullOrWhiteSpace(program) || program.Length < 4 || !char.ToLowerInvariant(program[0]).Equals('c') || program[1] != ':' || program[2] != '\\') return null;
        var parts = program[3..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || parts.Any(p => p is "." or "..")) return null;
        var dir = Path.Combine([layout.DriveC, .. parts[..^1]]);
        return Directory.Exists(dir) ? dir : null;
    }

    /// <summary>Runs a Windows program inside a ready bottle with that bottle's environment. Output is also saved under logs/.</summary>
    public async Task<RunResult> RunAsync(string slug, string program, IReadOnlyList<string> arguments, RunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new RunOptions();
        var plan = await PlanAsync(slug, options, ct).ConfigureAwait(false);
        var bottle = plan.Bottle;
        // A run in another prefix (a test's plain-Wine control) leaves the bottle alone: no runtime overlay and no
        // relinking of its wine_dlls, which may point at files only the runtime engine has (metalfx-dlss → nvngx).
        if (options.PrefixOverride is null)
            await PutFilesInPlaceAsync(plan, ct).ConfigureAwait(false);

        var args = new List<string> { program };
        args.AddRange(arguments);
        var cmd = new WineCommand(plan.Wine, args, plan.Env, options.WorkDir ?? StartDirectory(plan, program) ?? bottle.Layout.Root);

        Directory.CreateDirectory(bottle.Layout.Logs);
        var name = options.LogName ?? $"run-{DateTime.Now:yyyyMMdd-HHmmss}";
        var logFile = Path.Combine(bottle.Layout.Logs, name + ".log");

        var runner = _runner is ProcessWineRunner ? new ProcessWineRunner(options.Timeout) : _runner;
        var result = await runner.RunAsync(cmd, ct).ConfigureAwait(false);
        var text = new StringBuilder().AppendLine($"$ {cmd}").Append(result.Output).AppendLine($"(exit code {result.ExitCode})").ToString();
        File.WriteAllText(logFile, text);
        return new RunResult(result.ExitCode, result.Output, logFile);
    }

    /// <summary>
    /// What a bottle's settings need on disk before anything runs in it: runtime files, recipe files, linked Wine DLLs and
    /// the controller helper. Fast when nothing changed. Returns what the controller feature has to say, or null.
    /// </summary>
    private async Task<string?> PutFilesInPlaceAsync(LaunchPlan plan, CancellationToken ct)
    {
        var (layout, settings) = (plan.Bottle.Layout, plan.Settings);
        await RuntimeOverlay.ApplyAsync(Home, RootFor(plan.Bottle.Config), layout, settings.Runtimes, ct).ConfigureAwait(false);
        RecipeFiles.Apply(layout, settings, plan.Wine, Home);
        WineDllLinks.Apply(layout, plan.Wine, settings, Home);
        return PrepareController(layout, settings);
    }

    /// <summary>macOS ends any program whose inserted library is missing, so the helper has to be there before Wine runs at all.</summary>
    private string? PrepareController(BottleLayout layout, BottleSettings settings) =>
        ControllerHelper.Uses(settings) ? ControllerHelper.Prepare(layout, settings, AppFolders.UserHome, AppFolders.System) : null;

    /// <summary>Where Nokcandu.app is looked for (the user's home, null for the real one, and the Mac's Applications). Replaceable for tests.</summary>
    public (string? UserHome, string System) AppFolders { get; set; } = (null, "/Applications");

    /// <summary>
    /// Starts a program in the background with the bottle's environment and returns at once. Without a program it
    /// starts the recipe's own entry (<c>launch.program</c> with its arguments).
    /// </summary>
    public async Task<StartResult> StartAsync(string slug, string? program = null, IReadOnlyList<string>? arguments = null, RunOptions? options = null, CancellationToken ct = default)
    {
        options ??= new RunOptions();
        if (Get(slug) is { Config.Settings.IsMacOS: true } mac) return await StartMacAsync(mac, program, arguments, options, ct).ConfigureAwait(false);
        var plan = await PlanAsync(slug, options, ct).ConfigureAwait(false);
        var bottle = plan.Bottle;
        var settings = plan.Settings;
        program ??= settings.Launch.Program;
        if (string.IsNullOrWhiteSpace(program))
            throw new BottleException($"'{bottle.Config.Name}' has no program to start. Name one:  gamey start {bottle.Slug} <program.exe>");
        arguments ??= program == settings.Launch.Program ? settings.Launch.ArgumentList : [];
        // Before the game's own launcher starts, its shaders are prepared (fast when nothing changed). Never blocks the start.
        string? note = null;
        if (!options.SkipWarmup && settings.ShaderWarmup is not null && program == settings.Launch.Program)
        {
            var outcome = await EnsureShaderWarmupAsync(slug, options.WarmupProgress, ct).ConfigureAwait(false);
            if (outcome.Status is not (WarmupStatus.NotConfigured or WarmupStatus.Off or WarmupStatus.Ready)) note = outcome.Message;
        }
        var controllerNote = await PutFilesInPlaceAsync(plan, ct).ConfigureAwait(false);
        if (ControllerHelper.Uses(settings)) await ControllerHelper.OpenAppAsync(settings, AppFolders.UserHome, AppFolders.System, ct).ConfigureAwait(false);
        var steam = SharedSteam.Uses(settings);
        if (steam)
        {
            // A game's Steam takes over from the management Steam (it only manages, nothing is lost); another game's Steam is never closed.
            if (!SharedSteam.IsManagement(bottle.Slug) && SharedSteam.ManagementHolds(Home)) await StopAsync(SharedSteam.ManagementBottle, ct).ConfigureAwait(false);
            SharedSteam.Acquire(Home, bottle.Slug);   // one Steam at a time: refuses while another bottle's Steam runs
            SharedSteam.LinkInto(Home, bottle.Layout);
            // Bottles made before the shared machine id existed get it now (about a second; writing the same value again changes nothing).
            await _runner.RunAsync(new WineCommand(plan.Wine, SharedSteam.MachineGuidArguments(Home), plan.Env, bottle.Layout.Root), ct).ConfigureAwait(false);
            // A prefix that has Steam's login keeps it for the others; one that has none (new, recreated) gets the saved one.
            if (!SharedSteam.CaptureLogin(Home, bottle.Layout) && SharedSteam.RestoreLoginArguments(Home) is { } restore)
                await _runner.RunAsync(new WineCommand(plan.Wine, restore, plan.Env, bottle.Layout.Root), ct).ConfigureAwait(false);
        }

        Directory.CreateDirectory(bottle.Layout.Logs);
        var logFile = Path.Combine(bottle.Layout.Logs, (options.LogName ?? $"start-{DateTime.Now:yyyyMMdd-HHmmss}") + ".log");
        File.WriteAllText(logFile, $"$ {program} {string.Join(' ', arguments)}\n" + (note is null ? "" : $"(shader warm-up: {note})\n") + (controllerNote is null ? "" : $"({controllerNote})\n"));
        var args = new List<string> { program };
        args.AddRange(arguments);
        var result = await _runner.RunAsync(new WineCommand(plan.Wine, args, plan.Env, options.WorkDir ?? StartDirectory(plan, program) ?? bottle.Layout.Root, logFile), ct).ConfigureAwait(false);
        if (result.ExitCode != 0) { if (steam) SharedSteam.Release(Home, bottle.Slug); throw new BottleException(result.Output); }
        var pid = result.Output.StartsWith("pid ") && int.TryParse(result.Output[4..], out var n) ? n : 0;
        if (steam) SharedSteam.Bind(Home, bottle.Slug, pid);
        return new StartResult(pid, logFile, program, arguments, note, controllerNote);
    }

    /// <summary>
    /// Closes everything running in the bottle (wineserver -k for its prefix), then what lost its wineserver. Safe when
    /// nothing is running. Returns how many of those leftovers were closed.
    /// </summary>
    public async Task<int> StopAsync(string slug, CancellationToken ct = default)
    {
        if (Get(slug) is { Config.Settings.IsMacOS: true } mac) { await StopMacAsync(mac, ct).ConfigureAwait(false); return 0; }
        // Closing needs no inserted library, and one that is missing would keep wineserver from starting.
        var plan = await PlanAsync(slug, new RunOptions { RemoveEnvironment = [BottleSettings.InsertLibraries] }, ct).ConfigureAwait(false);
        var server = Path.Combine(Path.GetDirectoryName(plan.Wine)!, "wineserver");
        if (!File.Exists(server)) throw new BottleException($"Couldn't find wineserver next to {plan.Wine}.");
        await _runner.RunAsync(new WineCommand(server, ["-k"], plan.Env, plan.Bottle.Layout.Root), ct).ConfigureAwait(false);
        var steam = SharedSteam.Uses(plan.Settings);
        await Task.Delay(1500, ct).ConfigureAwait(false);   // let wineserver -k finish first
        var leftovers = await WineProcesses.KillLeftoversAsync([plan.Bottle.Layout.Prefix, .. steam ? new[] { SharedSteam.Dir(Home) } : []], ct).ConfigureAwait(false);
        if (steam) SharedSteam.CaptureLogin(Home, plan.Bottle.Layout);   // wineserver has written the registry out by now
        SharedSteam.Release(Home, plan.Bottle.Slug);
        return leftovers.Count;
    }
}
