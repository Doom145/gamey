using System.Text;
using System.Text.RegularExpressions;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;

namespace Gamey.Core.Bottles;

/// <summary>A problem the user can understand and fix.</summary>
public sealed class BottleException(string message) : Exception(message);

public sealed record Bottle(BottleLayout Layout, BottleConfig Config, BottleLock? Lock)
{
    public string Slug => Config.Slug;
    public string Status => Config.Status;
}

public sealed partial class BottleService
{
    private const string Header = "# Written by Gamey. Change the recipe, not this file – 'refresh' takes recipe changes in (keeps the installed games), 'recreate' rebuilds everything.\n";

    private readonly string _recipesRoot;
    private readonly IWineRunner _runner;
    private readonly WineLocator _locator;
    private readonly Func<DateTimeOffset> _clock;

    public string Home { get; }
    public string BottlesDir => Path.Combine(Home, "bottles");

    public BottleService(string home, string recipesRoot, IWineRunner runner, WineLocator? locator = null, Func<DateTimeOffset>? clock = null)
    {
        Home = Path.GetFullPath(home);
        _recipesRoot = Path.GetFullPath(recipesRoot);
        _runner = runner;
        _locator = locator ?? new WineLocator(Home);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,39}$")]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_-]*$")]
    private static partial Regex RecipeIdPattern();

    public static string Slugify(string name)
    {
        var chars = name.Trim().ToLowerInvariant().Select(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' ? c : '-').ToArray();
        var slug = string.Join('-', new string(chars).Split('-', StringSplitOptions.RemoveEmptyEntries));
        return slug.Length > 40 ? slug[..40].TrimEnd('-') : slug;
    }

    // ---------------------------------------------------------------- create

    public async Task<Bottle> CreateAsync(string name, string recipeId, CancellationToken ct = default, string? game = null, string? recipeCommit = null)
    {
        var slug = Slugify(name);
        if (slug.Length == 0) throw new BottleException("Give the bottle a name using letters or numbers.");
        var layout = LayoutFor(slug);
        if (Directory.Exists(layout.Root)) throw new BottleException($"A bottle called '{slug}' already exists.");

        var (resolved, settings) = ResolveRecipe(RootFor(recipeCommit), recipeId);   // throws before anything is written
        await BuildNativesAsync(resolved, ct);

        CreateFolders(layout, settings);

        var config = new BottleConfig
        {
            Name = name.Trim(), Slug = slug, Recipe = recipeId, Game = game, RecipeCommit = recipeCommit,
            Status = BottleStatus.Created, Created = Stamp(), Settings = settings,
        };
        BottleYaml.Write(layout.ConfigFile, config, Header);
        BottleYaml.Write(layout.LockFile, BottleLock.Build(recipeId, resolved, RootFor(recipeCommit), null), Header);

        return await InitializeAsync(slug, ct);
    }

    // ---------------------------------------------------------------- initialize

    /// <summary>Sets up Wine inside the bottle using the bottle's saved settings. Safe to repeat.</summary>
    public async Task<Bottle> InitializeAsync(string slug, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var layout = bottle.Layout;
        var config = bottle.Config;
        var settings = config.Settings;
        if (settings.IsMacOS) return InitializeMac(bottle);

        var usesEngine = settings.Engine is not null && settings.EngineFingerprint is not null;
        var built = usesEngine ? new EngineStore(Home).WineFor(settings.Engine!, settings.EngineFingerprint!) : null;
        var wine = _locator.Locate(settings.Wine.Program, settings.Wine.Version, built, usesEngine);
        if (wine is null)
        {
            File.WriteAllText(layout.InitLog, usesEngine
                ? $"This bottle needs the engine '{settings.Engine}' (build {EngineFingerprint.Short(settings.EngineFingerprint!)}), which hasn't been built yet.\n"
                : "No Wine program was found, so the Wine prefix has not been created yet.\n");
            return SetStatus(bottle, usesEngine ? BottleStatus.NeedsEngine : BottleStatus.NeedsWine, null);
        }

        var missing = new Engines.RuntimeFetcher(Home, RootFor(config)).Missing(settings.Runtimes);
        if (missing.Count > 0)
        {
            File.WriteAllText(layout.InitLog, "This bottle needs files you have to bring yourself, which haven't been imported yet:\n" +
                string.Concat(missing.Select(m => $"  • {m.Name} {m.Version}  (gamey runtime get {m.Name} --version {m.Version})\n")));
            return SetStatus(bottle, BottleStatus.NeedsRuntime, wine);
        }

        try { if (built is not null && wine == built) wine = await Engines.EngineOverlay.EnsureAsync(Home, RootFor(config), wine, settings.Runtimes, ct); }
        catch (BottleException ex)
        {
            File.WriteAllText(layout.InitLog, ex.Message + "\n");
            return SetStatus(bottle, BottleStatus.Failed, wine);
        }

        var log = new StringBuilder();
        IReadOnlyList<WineCommand> commands;
        try { commands = WineInitializer.Build(layout, settings, wine, Home); }
        catch (ArgumentException ex)
        {
            File.WriteAllText(layout.InitLog, ex.Message + "\n");
            return SetStatus(bottle, BottleStatus.Failed, wine);
        }

        Directory.CreateDirectory(layout.Prefix);
        Directory.CreateDirectory(layout.Logs);
        try { PrepareController(layout, settings); }
        catch (BottleException ex)
        {
            File.WriteAllText(layout.InitLog, ex.Message + "\n");
            return SetStatus(bottle, BottleStatus.Failed, wine);
        }
        var ok = true;
        foreach (var cmd in commands)
        {
            log.AppendLine($"$ {cmd}");
            var result = await _runner.RunAsync(cmd, ct);
            log.AppendLine(result.Output.TrimEnd());
            log.AppendLine($"(exit code {result.ExitCode})");
            if (result.ExitCode != 0) { ok = false; break; }
        }
        if (ok && !settings.Environment.GetValueOrDefault(BottleSettings.InsertLibraries, "").Contains(ControllerHelper.StateDirName) && Directory.Exists(ControllerHelper.StateDir(layout)))
        {
            // The controller was on once. Its registry entry would go on loading the helper into every game a launcher starts.
            var drop = new WineCommand(wine, ["reg", "delete", @"HKCU\Environment", "/v", BottleSettings.InsertLibraries, "/f"], WineInitializer.Environment(layout, settings, wine, forInit: true, Home), layout.Root);
            log.AppendLine($"$ {drop}");
            log.AppendLine($"(exit code {(await _runner.RunAsync(drop, ct)).ExitCode}; it is fine when there was nothing to remove)");
        }
        if (ok && !(Directory.Exists(layout.DriveC) && File.Exists(layout.SystemReg)))
        {
            ok = false;
            log.AppendLine("Wine finished, but the prefix looks incomplete (drive_c or system.reg is missing).");
        }
        if (ok && Engines.Wow64Seed.Needed(layout, wine))
        {
            // native ARM64 Wine leaves syswow64 empty (see Wow64Seed): fill it, then let wineboot run its 32-bit setup once
            try
            {
                await Engines.Wow64Seed.ApplyAsync(layout, wine, ct);
                log.AppendLine("32-bit DLLs of the engine copied into syswow64");
                var update = new WineCommand(wine, ["wineboot", "--update", "--force"], WineInitializer.Environment(layout, settings, wine, forInit: true, Home), layout.Root);
                log.AppendLine($"$ {update}");
                var r = await _runner.RunAsync(update, ct);
                log.AppendLine(r.Output.TrimEnd());
                log.AppendLine($"(exit code {r.ExitCode})");
                if (r.ExitCode != 0) ok = false;
            }
            catch (BottleException ex) { ok = false; log.AppendLine(ex.Message); }
        }
        if (ok)
        {
            try
            {
                foreach (var f in RecipeFiles.Apply(layout, settings, wine, Home)) log.AppendLine($"recipe file written: {f}");
                var placed = await Engines.RuntimeOverlay.ApplyAsync(Home, RootFor(config), layout, settings.Runtimes, ct);
                foreach (var p in placed) log.AppendLine($"runtime file put into the bottle: {p}");
            }
            catch (BottleException ex) { ok = false; log.AppendLine(ex.Message); }
        }
        if (ok && SharedSteam.Uses(settings))
        {
            try { SharedSteam.LinkInto(Home, layout); log.AppendLine("shared Steam linked in: C:\\Program Files (x86)\\Steam"); }
            catch (BottleException ex) { ok = false; log.AppendLine(ex.Message); }
        }
        File.WriteAllText(layout.InitLog, log.ToString());
        return SetStatus(bottle, ok ? BottleStatus.Ready : BottleStatus.Failed, wine);
    }

    private Bottle SetStatus(Bottle bottle, string status, string? wineProgram)
    {
        bottle.Config.Status = status;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        var lockFile = bottle.Lock ?? new BottleLock();
        lockFile.WineProgram = wineProgram;
        BottleYaml.Write(bottle.Layout.LockFile, lockFile, Header);
        return new Bottle(bottle.Layout, bottle.Config, lockFile);
    }

    // ---------------------------------------------------------------- read

    public IReadOnlyList<Bottle> List()
    {
        if (!Directory.Exists(BottlesDir)) return [];
        var list = new List<Bottle>();
        foreach (var dir in Directory.EnumerateDirectories(BottlesDir).Order())
        {
            var slug = Path.GetFileName(dir);
            if (!SlugPattern().IsMatch(slug) || !File.Exists(Path.Combine(dir, "bottle.yml"))) continue;
            try { list.Add(Get(slug)); } catch (Exception) { /* unreadable bottle: skip, don't hide the others */ }
        }
        return list;
    }

    public Bottle Get(string slug)
    {
        var layout = LayoutFor(slug);
        if (!File.Exists(layout.ConfigFile)) throw NoSuchBottle(slug);
        BottleConfig config;
        try { config = BottleYaml.Read<BottleConfig>(layout.ConfigFile); }
        catch (Exception ex) { throw new BottleException($"The settings of bottle '{slug}' can't be read: {ex.Message}"); }
        var lockFile = File.Exists(layout.LockFile) ? BottleYaml.Read<BottleLock>(layout.LockFile) : null;
        return new Bottle(layout, config, lockFile);
    }

    private BottleException NoSuchBottle(string slug)
    {
        var names = List().Select(b => b.Slug).ToList();
        return new BottleException($"There is no bottle called '{slug}'. {(names.Count == 0 ? "There are no bottles yet." : $"Your bottles: {string.Join(", ", names)}")}");
    }

    // ---------------------------------------------------------------- delete / recreate

    public void Delete(string slug)
    {
        var layout = LayoutFor(slug);
        if (!Directory.Exists(layout.Root)) throw NoSuchBottle(slug);
        if (new DirectoryInfo(layout.Root).LinkTarget is not null)
            throw new BottleException($"'{slug}' is a link, not a bottle. Gamey won't delete it.");
        if (SharedSteam.Uses(Get(slug).Config.Settings)) SharedSteam.CaptureLogin(Home, layout);   // the login outlives the bottle
        SharedSteam.Unlink(layout);   // never delete the shared Steam through the link
        Directory.Delete(layout.Root, recursive: true);
    }

    /// <summary>Wipes the Wine prefix and sets it up again from the recipe as it is now. Keeps mods and snapshots.</summary>
    public async Task<Bottle> RecreateAsync(string slug, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var (resolved, settings) = ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, bottle.Config.ExtraFeatures, bottle.Config.DebugTags);   // fails first: nothing is deleted if the recipe is broken
        await BuildNativesAsync(resolved, ct);
        var layout = bottle.Layout;

        if (SharedSteam.Uses(bottle.Config.Settings))
        {
            // Steam's saved login lives in this prefix: stop what runs (so the registry is written out), keep it, put it back after.
            try { await StopAsync(slug, ct).ConfigureAwait(false); } catch (BottleException) { /* not ready: nothing runs */ }
            SharedSteam.CaptureLogin(Home, layout);
        }
        SharedSteam.Unlink(layout);
        if (Directory.Exists(layout.Prefix)) Directory.Delete(layout.Prefix, recursive: true);
        if (Directory.Exists(layout.Logs)) Directory.Delete(layout.Logs, recursive: true);
        CreateFolders(layout, settings);

        bottle.Config.Settings = settings;
        bottle.Config.Status = BottleStatus.Created;
        bottle.Config.Recreated = Stamp();
        BottleYaml.Write(layout.ConfigFile, bottle.Config, Header);
        BottleYaml.Write(layout.LockFile, BottleLock.Build(bottle.Config.Recipe, resolved, RootFor(bottle.Config), null, bottle.Config.ExtraFeatures), Header);

        return await InitializeAsync(slug, ct);
    }

    // ---------------------------------------------------------------- refresh / features of one bottle

    /// <summary>What a refresh changed, in words, and whether Wine's setup has to run again for all of it to apply.</summary>
    public sealed record RefreshResult(Bottle Bottle, IReadOnlyList<string> Changes, bool NeedsInit);

    /// <summary>
    /// Takes the recipe as it is now (plus this bottle's own features) into bottle.yml and the lock, and builds the
    /// native libraries they need. Keeps the Wine prefix (the installed games), the logs and pinned programs.
    /// Settings that only matter when Wine is set up (registry, Windows version, runtimes, engine) are saved too;
    /// <see cref="RefreshResult.NeedsInit"/> says when 'gamey bottle init' must run to apply them.
    /// </summary>
    public async Task<RefreshResult> RefreshAsync(string slug, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var (resolved, settings) = ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, bottle.Config.ExtraFeatures, bottle.Config.DebugTags);   // a broken recipe changes nothing
        await BuildNativesAsync(resolved, ct);
        var old = bottle.Config.Settings;
        var changes = DescribeChanges(old, settings).ToList();
        if (bottle.Lock is { } was)
        {
            // A lock from before feature versions records none: whichever version the bottle had, name the ones it gets now
            // where there is a choice, so a move to a new major isn't silent.
            var unrecorded = was.Features.Count == 0;
            var resolver = new RecipeResolver(RootFor(bottle.Config));
            foreach (var now in RecipeLock.Take(resolved).Features)
                if (was.Features.FirstOrDefault(f => f.Name == now.Key) is { } before && before.Version != now.Value.Version.ToString())
                    changes.Add($"feature {now.Key} {before.Version} → {now.Value.Version}");
                else if (unrecorded && resolver.AvailableVersions(now.Key).Count > 1)
                    changes.Add($"feature {now.Key} is now {now.Value.Version} (the bottle's lock didn't record which version it had; others: {string.Join(", ", resolver.AvailableVersions(now.Key).Select(v => v.Version).Where(v => v != now.Value.Version).OrderDescending())})");
        }
        var needsInit = Yaml(old.Registry) != Yaml(settings.Registry) || Yaml(old.Runtimes) != Yaml(settings.Runtimes)
            || old.Wine.WindowsVersion != settings.Wine.WindowsVersion || old.Wine.Architecture != settings.Wine.Architecture
            || old.EngineFingerprint != settings.EngineFingerprint
            || RegistryNamesNatives(settings) && Yaml(old.Native) != Yaml(settings.Native);   // the registry holds the built file's path, and that changed

        bottle.Config.Settings = settings;
        // A new engine that isn't built yet: the bottle can't start until it is, so say so (the app then offers "Build engine").
        // Same lookup as a start: GAMEY_WINE or an explicit program still win over the built engine.
        if (settings.Engine is not null && settings.EngineFingerprint is not null && bottle.Config.Status == BottleStatus.Ready
            && _locator.Locate(settings.Wine.Program, settings.Wine.Version, new Engines.EngineStore(Home).WineFor(settings.Engine, settings.EngineFingerprint), requireEngine: true) is null)
            bottle.Config.Status = BottleStatus.NeedsEngine;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        var engineSame = old.EngineFingerprint == settings.EngineFingerprint && old.Wine.Version == settings.Wine.Version;
        var lockFile = BottleLock.Build(bottle.Config.Recipe, resolved, RootFor(bottle.Config), engineSame ? bottle.Lock?.WineProgram : null, bottle.Config.ExtraFeatures);
        BottleYaml.Write(bottle.Layout.LockFile, lockFile, Header);
        return new RefreshResult(new Bottle(bottle.Layout, bottle.Config, lockFile), changes, needsInit);
    }

    /// <summary>Switches a feature on for this one bottle (or adds options to it), then refreshes. Nothing is saved if the result doesn't resolve.</summary>
    public async Task<RefreshResult> AddFeatureAsync(string slug, string feature, IReadOnlyList<string> options, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var extras = bottle.Config.ExtraFeatures.Select(f => new FeatureUse { Name = f.Name, Options = f.Options.ToList() }).ToList();
        var entry = extras.FirstOrDefault(f => f.Name == feature);
        if (entry is null) extras.Add(entry = new FeatureUse { Name = feature });
        foreach (var o in options) if (!entry.Options.Contains(o)) entry.Options.Add(o);
        ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, extras, bottle.Config.DebugTags);   // throws (and saves nothing) if the feature or an option doesn't exist
        bottle.Config.ExtraFeatures = extras;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        return await RefreshAsync(slug, ct);
    }

    /// <summary>Switches off a feature this bottle had switched on for itself, then refreshes.</summary>
    public async Task<RefreshResult> RemoveFeatureAsync(string slug, string feature, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        if (bottle.Config.ExtraFeatures.RemoveAll(f => f.Name == feature) == 0)
            throw new BottleException($"'{feature}' isn't switched on for bottle '{slug}' itself" +
                (bottle.Config.Settings.Features.Any(f => f.Name == feature) ? " (it comes from the recipe; change the recipe instead)." : "."));
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        return await RefreshAsync(slug, ct);
    }

    /// <summary>
    /// Switches debug tags on or off for this one bottle (kept in bottle.yml, survives refresh and recreate), then
    /// refreshes. Nothing is saved if a tag doesn't exist or is ambiguous.
    /// </summary>
    public async Task<RefreshResult> SetDebugTagsAsync(string slug, IReadOnlyList<string> on, IReadOnlyList<string> off, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        var resolver = new RecipeResolver(RootFor(bottle.Config));
        string Canonical(string t) => resolver.FindDebugTag(t, out var problem)?.FullName ?? throw new BottleException(problem!);
        var tags = bottle.Config.DebugTags.Select(t => resolver.FindDebugTag(t, out _)?.FullName ?? t).ToList();
        foreach (var t in on.Select(Canonical)) if (!tags.Contains(t)) tags.Add(t);
        foreach (var t in off)
        {
            var full = resolver.FindDebugTag(t, out _)?.FullName ?? t;
            if (tags.RemoveAll(x => x == full) == 0) throw new BottleException($"The debug tag '{t}' isn't on for bottle '{slug}'.");
        }
        ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, bottle.Config.ExtraFeatures, tags);   // throws, saves nothing
        bottle.Config.DebugTags = tags;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        return await RefreshAsync(slug, ct);
    }

    /// <summary>The settings a run gets with extra debug tags (for that run only, nothing is saved); natives are built if needed.</summary>
    /// <summary>
    /// The bottle's settings with this run's debug tags and tried options (--try feature:option / -feature:option).
    /// bottle.yml is not changed. Anything that would need another engine build is refused.
    /// </summary>
    internal async Task<BottleSettings> SettingsForRunAsync(Bottle bottle, IReadOnlyList<string> runTags, IReadOnlyList<string> tryOptions, CancellationToken ct)
    {
        var tags = bottle.Config.DebugTags.Concat(runTags).ToList();
        var extras = bottle.Config.ExtraFeatures.Select(f => new FeatureUse { Name = f.Name, Options = f.Options.ToList() }).ToList();
        var without = new List<string>();
        foreach (var raw in tryOptions)
        {
            var off = raw.StartsWith('-');
            var parts = raw.TrimStart('-').Split(':', 2);
            if (parts.Length != 2 || parts[0].Length == 0 || parts[1].Length == 0)
                throw new BottleException($"'{raw}' isn't an option to try. Write it as feature:option (switch on) or -feature:option (switch off), e.g. precise-mouse:faster-keys.");
            var (feature, option) = (parts[0], parts[1]);
            if (off) without.Add($"{feature}:{option}");   // the resolver leaves it out wherever it is switched on
            else if (extras.FirstOrDefault(e => e.Name == feature) is { } e) { if (!e.Options.Contains(option)) e.Options.Add(option); }
            else extras.Add(new FeatureUse { Name = feature, Options = [option] });
        }
        var (resolved, settings) = ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, extras, tags, without);
        if (settings.EngineFingerprint != bottle.Config.Settings.EngineFingerprint)
            throw new BottleException(tryOptions.Count > 0
                ? "This run's choices need a differently built engine (they bring Wine patches). Switch the feature on for the bottle (gamey bottle feature add) and build the engine."
                : "These debug tags need a differently built engine (they bring Wine patches). Switch them on with  gamey bottle debug on  and build the engine.");
        await BuildNativesAsync(resolved, ct);
        return settings;
    }

    private async Task BuildNativesAsync(ResolveResult resolved, CancellationToken ct)
    {
        var builder = new NativeBuilder(Home);
        foreach (var lib in resolved.Natives) await builder.EnsureAsync(lib, ct).ConfigureAwait(false);
    }

    private static bool RegistryNamesNatives(BottleSettings s) => s.Registry.Values.SelectMany(v => v.Values).Any(v => v.Data.Contains("{native"));

    private static string Yaml<T>(T value) => new YamlDotNet.Serialization.SerializerBuilder().Build().Serialize(value!);

    /// <summary>Plain-language list of what differs between two sets of settings.</summary>
    public static IReadOnlyList<string> DescribeChanges(BottleSettings old, BottleSettings now)
    {
        var list = new List<string>();
        void Dict(string what, IReadOnlyDictionary<string, string> a, IReadOnlyDictionary<string, string> b)
        {
            foreach (var k in a.Keys.Union(b.Keys).Order(StringComparer.Ordinal))
            {
                var had = a.TryGetValue(k, out var va); var has = b.TryGetValue(k, out var vb);
                if (had && !has) list.Add($"{what} removed: {k}");
                else if (!had && has) list.Add($"{what} added: {k}={vb}");
                else if (va != vb) list.Add($"{what} changed: {k}={vb} (was {va})");
            }
        }
        static string F(FeatureUse f) => f.Options.Count > 0 ? $"{f.Name} [{string.Join(", ", f.Options)}]" : f.Name;
        foreach (var f in now.Features.Select(F).Except(old.Features.Select(F))) list.Add($"feature on: {f}");
        foreach (var f in old.Features.Select(F).Except(now.Features.Select(F))) list.Add($"feature off: {f}");
        Dict("environment", old.Environment, now.Environment);
        Dict("dll override", old.DllOverrides, now.DllOverrides);
        if (old.Launch.Program != now.Launch.Program || old.Launch.Arguments != now.Launch.Arguments || old.Launch.App != now.Launch.App)
            list.Add($"launch: {now.Launch.App ?? now.Launch.Program} {now.Launch.Arguments}".TrimEnd());
        foreach (var n in now.Native.Where(n => !old.Native.Any(o => o.Name == n.Name && o.Sha256 == n.Sha256))) list.Add($"native library: {n.Name} ({n.Sha256[..12]})");
        foreach (var n in old.Native.Where(o => !now.Native.Any(x => x.Name == o.Name))) list.Add($"native library removed: {n.Name}");
        foreach (var d in now.WineDlls.Where(d => !old.WineDlls.Any(o => o.Name == d.Name && o.From == d.From && o.Unix == d.Unix))) list.Add($"wine dll: {d.Name} ← {d.From}");
        foreach (var d in old.WineDlls.Where(o => !now.WineDlls.Any(x => x.Name == o.Name))) list.Add($"wine dll removed: {d.Name}");
        if (Yaml(old.Registry) != Yaml(now.Registry)) list.Add("registry values changed");
        if (Yaml(old.Files) != Yaml(now.Files)) list.Add("files changed");
        if (Yaml(old.Runtimes) != Yaml(now.Runtimes)) list.Add("runtimes changed");
        foreach (var t in now.DebugTags.Except(old.DebugTags)) list.Add($"debug tag on: {t}");
        foreach (var t in old.DebugTags.Except(now.DebugTags)) list.Add($"debug tag off: {t}");
        if (old.EngineFingerprint != now.EngineFingerprint) list.Add($"engine build changed: {EngineFingerprint.Short(now.EngineFingerprint ?? "????????")}");
        return list;
    }

    // ---------------------------------------------------------------- tested versions

    /// <summary>
    /// Keeps the bottle on a tested recipe version (<paramref name="commit"/>, see <see cref="RecipeHistory"/>) or lets it follow the
    /// newest recipes again (null), and takes that recipe in. The installed game stays. Nothing is saved if the recipe doesn't resolve.
    /// </summary>
    public async Task<Bottle> UseVersionAsync(string slug, string? commit, CancellationToken ct = default)
    {
        var bottle = Get(slug);
        ResolveRecipe(RootFor(commit), bottle.Config.Recipe, bottle.Config.ExtraFeatures, bottle.Config.DebugTags);   // throws, saves nothing
        var before = bottle.Config.RecipeCommit;
        bottle.Config.RecipeCommit = commit;
        BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
        RefreshResult r;
        try { r = await RefreshAsync(slug, ct); }
        catch
        {
            bottle.Config.RecipeCommit = before;   // its settings are still the old version's
            BottleYaml.Write(bottle.Layout.ConfigFile, bottle.Config, Header);
            throw;
        }
        return await SetUpIfNeededAsync(r, ct);
    }

    /// <summary>Refreshes the bottle and runs Wine's setup again when the changes need it. The installed game stays.</summary>
    public async Task<Bottle> ApplyRecipeAsync(string slug, CancellationToken ct = default) => await SetUpIfNeededAsync(await RefreshAsync(slug, ct), ct);

    private async Task<Bottle> SetUpIfNeededAsync(RefreshResult r, CancellationToken ct) =>
        r.NeedsInit || r.Bottle.Status != BottleStatus.Ready ? await InitializeAsync(r.Bottle.Slug, ct) : r.Bottle;

    /// <summary>What applying the recipe as it is now would change in the bottle, in words. Empty: nothing.</summary>
    public IReadOnlyList<string> PendingChanges(string slug)
    {
        var c = Get(slug).Config;
        return DescribeChanges(c.Settings, ResolveRecipe(RootFor(c), c.Recipe, c.ExtraFeatures, c.DebugTags).Item2);
    }

    /// <summary>
    /// The recipe as it is now changes the bottle, and all it needs is on this Mac: its engine is built, Apple's files are
    /// imported. False too when the recipe doesn't resolve; the bottle can go on as it is.
    /// </summary>
    public bool CanApplyRecipeNow(string slug)
    {
        var c = Get(slug).Config;
        BottleSettings now;
        try { now = ResolveRecipe(RootFor(c), c.Recipe, c.ExtraFeatures, c.DebugTags).Item2; }
        catch (BottleException) { return false; }
        if (DescribeChanges(c.Settings, now).Count == 0) return false;
        if (now.IsMacOS) return true;
        var usesEngine = now.Engine is not null && now.EngineFingerprint is not null;
        var built = usesEngine ? new EngineStore(Home).WineFor(now.Engine!, now.EngineFingerprint!) : null;
        return _locator.Locate(now.Wine.Program, now.Wine.Version, built, usesEngine) is not null
            && new Engines.RuntimeFetcher(Home, RootFor(c)).Missing(now.Runtimes).Count == 0;
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The recipes folder a bottle is made from: the newest recipes, or its tested version's own copy.</summary>
    public string RootFor(BottleConfig config) => RootFor(config.RecipeCommit);

    private string RootFor(string? commit)
    {
        if (string.IsNullOrEmpty(commit)) return _recipesRoot;
        var dir = RecipeHistory.SnapshotDir(Home, commit);
        return Directory.Exists(dir) ? dir : throw new BottleException($"The recipes of version {commit} are missing from {Path.GetDirectoryName(dir)}. Pick the version again in the Gamey app.");
    }

    private BottleLayout LayoutFor(string slug)
    {
        if (!SlugPattern().IsMatch(slug)) throw new BottleException($"'{slug}' is not a valid bottle name.");
        return new BottleLayout(Path.Combine(BottlesDir, slug));
    }

    /// <summary>The recipe as this bottle uses it: with its own features and debug tags (e.g. to build its engine).</summary>
    public ResolveResult ResolveFor(string slug)
    {
        var bottle = Get(slug);
        return ResolveRecipe(RootFor(bottle.Config), bottle.Config.Recipe, bottle.Config.ExtraFeatures, bottle.Config.DebugTags).Item1;
    }

    private (ResolveResult, BottleSettings) ResolveRecipe(string root, string recipeId, IReadOnlyList<FeatureUse>? extraFeatures = null, IReadOnlyList<string>? debugTags = null,
        IReadOnlyCollection<string>? withoutOptions = null)
    {
        if (!RecipeIdPattern().IsMatch(recipeId))
            throw new BottleException($"'{recipeId}' is not a valid recipe name.");
        var resolved = new RecipeResolver(root).ResolveSetup(recipeId, extraFeatures, debugTags, withoutOptions)
            ?? throw new BottleException($"There is no recipe called '{recipeId}'.");
        if (resolved.HasErrors)
        {
            var problems = resolved.Diagnostics.Where(d => d.Severity == Severity.Error)
                .Select(d => $"  • {Path.GetFileName(d.File)}:{d.Line}  {d.Message}");
            throw new BottleException($"Recipe '{recipeId}' has problems:\n{string.Join("\n", problems)}");
        }
        return (resolved, BottleSettings.From(resolved));
    }

    private string Stamp() => _clock().ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
}
