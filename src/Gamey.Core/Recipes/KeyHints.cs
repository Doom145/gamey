namespace Gamey.Core.Recipes;

/// <summary>
/// The vocabulary of the recipe format in one place: which settings exist where, what they mean in
/// plain language, and which old names were renamed. Drives typo hints, "was renamed" messages and UI tooltips.
/// </summary>
public static class KeyHints
{
    public const string Recipe = "recipe";
    public const string Runtime = "runtime";
    public const string Feature = "feature";
    public const string Patch = "patch";
    public const string Engine = "engine";
    public const string Test = "test";
    public const string Game = "game";
    public const string Lock = "lock";
    public static readonly string[] Kinds = [Recipe, Runtime, Feature, Patch, Engine, Test, Game, Lock];

    /// <summary>Keys every kind of file may have to show a picture: a file next to the recipe, an https link, or a data: URI.</summary>
    public static readonly string[] IconKeys = ["icon", "icon_sha256"];

    /// <summary>The newest recipe protocol this Gamey understands (docs/protocol.md). A file without `protocol:` is protocol 1.</summary>
    public const int CurrentProtocol = 2;

    /// <summary>What new files and locks are written in: the oldest protocol that can say it, so older Gameys can read them too.</summary>
    public const int UsualProtocol = 1;

    /// <summary>The protocol that brought `platform: macos`. An older Gamey would take such a file for a Windows game.</summary>
    public const int MacOSProtocol = 2;

    /// <summary>Every top-level place may say which protocol it is written in.</summary>
    public static readonly string[] ProtocolKeys = ["protocol"];

    /// <summary>Allowed keys by place. "@recipe"/"@runtime" are the top level of each kind of file (all of them also take the icon keys).</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Allowed = WithIcons(Places);

    private static IReadOnlyDictionary<string, string[]> WithIcons(Dictionary<string, string[]> places) =>
        places.ToDictionary(kv => kv.Key, kv => kv.Key.StartsWith('@') ? kv.Value.Concat(IconKeys).Concat(ProtocolKeys).ToArray() : kv.Value);

    private static Dictionary<string, string[]> Places => new()
    {
        ["@recipe"] = ["name", "description", "author", "kind", "wip", "platform", "store", "engine", "game_program", "game_engine", "graphics_api", "uses", "shader_warmup", "wine", "environment", "dll_overrides", "registry", "files", "processes", "setup", "launch", "scripts"],
        ["@feature"] = ["name", "description", "author", "kind", "version", "scope", "extends", "uses", "needs_engine", "swaps_engine", "conflicts", "patches", "tests", "native", "wine_dlls", "debug", "options", "wine", "environment", "dll_overrides", "registry", "files", "processes", "setup", "launch", "scripts"],
        ["native"] = ["name", "language", "output", "arch", "file", "install", "source"],
        ["shader-warmup"] = ["extractor", "game", "data", "blocks", "version", "jobs", "tiers"],
        ["wine-dll"] = ["name", "from", "unix"],
        ["debug-tag"] = ["description", "kind", "environment", "dll_overrides", "launch"],
        ["@patch"] = ["name", "description", "author", "kind", "version", "scope", "target", "base", "license", "source", "after", "provides"],
        ["@engine"] = ["name", "description", "author", "kind", "base", "architecture", "needs", "dependencies", "build", "environment", "provides"],
        ["@test"] = ["name", "description", "author", "kind", "type", "checks", "program", "libraries", "driver", "input", "runs", "arms", "metrics"],
        ["@game"] = ["name", "description", "author", "kind", "wip", "free", "installs"],
        ["@lock"] = ["name", "description", "author", "kind", "recipe", "tested", "note", "engine", "runtimes", "features", "patches"],
        ["game-install"] = ["name", "recipe", "description"],
        ["test-check"] = ["id", "level"],
        ["test-input"] = ["rate_hz", "seconds", "dx", "dy"],
        ["test-arm"] = ["name", "description", "environment", "hardware"],
        ["test-metric"] = ["name", "label", "better", "unit"],
        ["dependency"] = ["name", "role", "url", "sha256", "subtree", "from_base", "steps"],
        ["patch-ref"] = ["patch"],
        ["patch-source"] = ["url", "file", "diff", "sha256", "strip"],
        ["engine-base"] = ["id", "url", "sha256", "subtree"],
        ["build-step"] = ["name", "run", "script", "arguments", "environment", "arch", "cwd"],
        ["feature-option"] = ["description", "scope", "environment", "dll_overrides", "registry", "launch"],
        ["download-step"] = ["url", "sha256", "as"],
        ["@runtime"] = ["name", "description", "author", "kind", "license_notice", "versions"],
        ["wine"] = ["version", "sync", "architecture", "windows_version", "program"],
        ["launch"] = ["program", "app", "arguments"],
        ["store"] = ["name", "app_id"],
        ["scripts"] = ["after_setup", "before_launch", "after_exit"],
        ["uses"] = ["recipe", "runtime", "feature", "version", "options"],
        ["version"] = ["download", "open", "copy", "into", "options"],
        ["download"] = ["type", "url", "file", "volume_name", "steps", "sha256"],
        ["option"] = ["description", "dlls", "environment"],
        ["step"] = ["install", "install_from_file", "download", "run", "arguments"],
        ["script"] = ["name", "run"],
    };

    /// <summary>Old name → new name, by place.</summary>
    public static readonly IReadOnlyDictionary<(string Place, string Old), string> Renamed = new Dictionary<(string, string), string>
    {
        [("@top", "includes")] = "uses",
        [("@top", "env")] = "environment",
        [("@top", "install")] = "setup",
        [("@top", "id")] = "name",
        [("@top", "type")] = "kind",
        [("wine", "arch")] = "architecture",
        [("launch", "target")] = "program",
        [("launch", "args")] = "arguments",
        [("scripts", "post_prefix")] = "after_setup",
        [("scripts", "pre_launch")] = "before_launch",
        [("scripts", "post_exit")] = "after_exit",
        [("uses", "provider")] = "runtime",
        [("uses", "variants")] = "options",
        [("version", "variants")] = "options",
        [("version", "source")] = "download",
        [("version", "extract")] = "copy",
    };

    /// <summary>Friendly Windows version → the short name winecfg understands.</summary>
    public static readonly IReadOnlyDictionary<string, string> WindowsVersions = new Dictionary<string, string>
    {
        ["Windows 11"] = "win11",
        ["Windows 10"] = "win10",
        ["Windows 8.1"] = "win81",
        ["Windows 8"] = "win8",
        ["Windows 7"] = "win7",
        ["Windows XP"] = "winxp",
    };

    public static readonly string[] Architectures = ["64-bit", "32-bit"];
    public static readonly string[] SyncModes = ["msync", "esync", "none"];

    /// <summary>A registry value written as <c>(default)</c> in a recipe is the key's unnamed default value (reg add /ve).</summary>
    public static bool IsDefaultRegistryValue(string name) => string.Equals(name, "(default)", StringComparison.OrdinalIgnoreCase);

    public static readonly string[] DllOverrideValues =
        ["native", "builtin", "native then builtin", "builtin then native", "disabled"];

    private static readonly Dictionary<string, string> Help = new()
    {
        ["protocol"] = "Which version of the recipe format this file is written in (1; 2 for platform: macos). Leave it out and Gamey reads it as 1. A number higher than Gamey knows means the file needs a newer Gamey.",
        ["uses"] = "Other recipes, features and runtimes this one builds on.",
        ["free"] = "true when the game costs nothing to get and play, in every install listed (in-game purchases don't count, a demo or trial does not make it free). The app marks it and can show only free games.",
        ["platform"] = "What the game runs on: windows (in Wine, the default) or macos (a Mac app, started without Wine; needs protocol: 2).",
        ["store"] = "Where the game comes from: name (steam, app-store, battlenet, …) and, where the store has one, the game's app_id there. With platform it is exact: steam on windows is the shared Steam in Wine, steam on macos is Steam for Mac.",
        ["store.name"] = "The store or launcher the game comes from.",
        ["store.app_id"] = "The game's id in that store, in quotes: the number in its Steam or App Store address.",
        ["launch.app"] = "For platform: macos: the bundle id of the Mac app to start, e.g. com.example.game. Leave it out for Steam games: Gamey finds them by their app_id.",
        ["game_program"] = "The file name of the game's own program (e.g. Overwatch.exe). Features that treat the game specially (Game Mode, mouselook) use it as {game_program}.",
        ["shader_warmup"] = "Lets Gamey compile the game's shaders before it starts, so the first time something new appears on screen it doesn't stutter. Says where the game keeps its shader assets (data), how its version is told (version) and how many threads to use (jobs). Needs the shader-warmup feature.",
        ["game_engine"] = "The game engine the game is made with (unity, unreal, …). Features whose scope names another engine get a warning.",
        ["graphics_api"] = "The DirectX version(s) the game draws with here (dx11, dx12). Features and options whose scope names another one get a warning.",
        ["version"] = "major.minor (1, 1.2). Raise the minor for a fix or an addition that keeps games working, the major when it may break a game that uses it. Keep the old file as features/<name>@<old version>.yml while setups are locked on it.",
        ["uses.version"] = "For a runtime: which version. For a feature: which versions this recipe accepts. ^1 (the newest 1.x), ^1.2 (1.2 or a newer 1.x), 1.2 (exactly), or leave it out for the newest. A setup's lock still decides which one it gets.",
        ["extends"] = "A feature this one builds on, with an optional version range: 'd3dmetal-pso-fix ^1'. The base is applied first, then this file adds or overrides.",
        ["scope"] = "What this is for: 'generic' (any game) or keys like game: Endfield.exe, game_engine: unity, graphics_api: dx11, launcher: battlenet, anticheat: ace. A recipe whose game doesn't match gets a warning.",
        ["tests"] = "Check tests (files in recipes/tests) that prove this feature works. Run them with: gamey bottle verify <bottle>.",
        ["engine"] = "Which Wine to run the game with (a file in recipes/engines). Gamey builds it from source, including the patches your features need.",
        ["patches"] = "Changes to Wine's source code this feature needs. Gamey applies them when it builds the engine.",
        ["debug"] = "Debug tags this feature offers: logging (kind: log) or switches for comparing (kind: flag). Off unless switched on for a bottle (gamey bottle debug on) or one run (gamey start --debug <tag>), in any bottle.",
        ["native"] = "Small programs this feature brings as C source (name, arch, source: |): a Mac library (default) or, with output: exe, a Windows program (file: steam.exe; install: C:\\windows\\system32 copies it into the bottle before every start). Gamey builds them when the bottle is made or refreshed; use the result in settings as {native:<name>} (a Mac path) or {native-win:<name>} (the Windows path of an exe).",
        ["wine_dlls"] = "Wine DLLs this feature makes available under another name, in its bottles only (name, from, unix). Gamey links them into {mods}/wine-dlls before each start; point WINEDLLPATH at \"{engine}/lib/wine:{mods}/wine-dlls\".",
        ["needs_engine"] = "Abilities the Wine must have for this feature to work.",
        ["swaps_engine"] = "Which engine this feature takes instead of which, e.g. cx-wine-26.3: cx-wine-26.3-sdl. For a feature that needs a variant of the recipe's engine; other engines stay as they are.",
        ["conflicts"] = "Features that can't be used together with this one.",
        ["registry.*"] = "A Windows registry value set when the bottle is created.",
        ["processes"] = "Per-program overrides, by file name: a program a launcher starts can be started through a wrapper program instead (wrap: a Windows path, wrap_args: its arguments), without touching game or launcher files. Needs the engine patch wine-kernelbase-wrap-game-program. {game_program} may be used as the name. A recipe overrides a feature by writing the same program name.",
        ["files"] = "Small text files written into the bottle (destination path: |-block with the content), before each start. The path must stay inside the bottle; {bottle}, {prefix} and {mods} are filled in. Later settings win per path.",
        ["wine"] = "Which Wine (the Windows compatibility layer) to run the game with.",
        ["wine.version"] = "Name of the Wine build.",
        ["wine.sync"] = "How Wine keeps game threads in sync. msync is the fast choice on macOS.",
        ["wine.architecture"] = "64-bit or 32-bit Windows.",
        ["wine.windows_version"] = "Which version of Windows the game should think it runs on (Windows 10 is a good default).",
        ["wine.program"] = "Optional: full path to a Wine program to use instead of looking for one.",
        ["environment.*"] = "A setting passed to the game when it starts.",
        ["dll_overrides.*"] = "Whether Windows uses its own file ('native') or Wine's ('builtin') for this component.",
        ["setup"] = "Things to install when the bottle is created.",
        ["launch.program"] = "The Windows program that starts the game or launcher.",
        ["launch.arguments"] = "Extra options given to that program.",
        ["scripts.after_setup"] = "Runs once, right after the bottle is created.",
        ["scripts.before_launch"] = "Runs every time before the game starts.",
        ["scripts.after_exit"] = "Runs every time after the game closes.",
        ["runtimes.*"] = "A graphics or Wine component this recipe uses (version and options).",
        ["runtime.*"] = "Files provided by the chosen runtime options.",
    };

    /// <summary>Every help text, by path ("wine.sync", "environment.*"), for `gamey schema export`.</summary>
    public static IReadOnlyDictionary<string, string> AllHelp => Help;

    public static string? HelpFor(string path)
    {
        if (path.StartsWith("registry[")) path = "registry.x";
        if (Help.TryGetValue(path, out var h)) return h;
        var dot = path.IndexOf('.');
        if (dot > 0 && Help.TryGetValue(path[..dot] + ".*", out h)) return h;
        return null;
    }

    public static string? Suggest(string word, IEnumerable<string> candidates)
    {
        string? best = null; var bestD = 3;
        foreach (var c in candidates)
        {
            var d = Distance(word.ToLowerInvariant(), c.ToLowerInvariant());
            if (d < bestD) { bestD = d; best = c; }
        }
        return best;
    }

    private static int Distance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }
}
