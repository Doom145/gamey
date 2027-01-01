namespace Gamey.Core.Recipes;

public enum Severity { Info, Warning, Error }

public sealed record Diagnostic(Severity Severity, string Message, string? File, int Line, string? Hint = null);

/// <summary>Kind is only set where a value has a type beyond text (registry numbers: "dword").</summary>
public sealed record SourcedValue(string Text, string File, int Line, string? Kind = null)
{
    public string Display => Kind is null ? Text : $"{Text} ({Kind})";
}

/// <summary>One effective config key with every value that contributed to it and where it came from.</summary>
public sealed record EffectiveEntry(string Path, IReadOnlyList<SourcedValue> Values, bool Appended)
{
    /// <summary>Lists macOS reads as one text: every feature that inserts a library adds to it instead of replacing the others'.</summary>
    public static readonly IReadOnlySet<string> JoinedPaths = new HashSet<string> { "environment.DYLD_INSERT_LIBRARIES" };

    public SourcedValue Last => Values[^1];
    /// <summary>The value that counts: the last one, or all of them (first come, first loaded, no repeats) for <see cref="JoinedPaths"/>. The colon inside {native:name} doesn't separate.</summary>
    public string Text => JoinedPaths.Contains(Path)
        ? string.Join(':', Values.SelectMany(v => System.Text.RegularExpressions.Regex.Split(v.Text, @":(?![^{}]*\})").Select(p => p.Trim()).Where(p => p.Length > 0)).Distinct())
        : Last.Text;
}

public sealed class IncludeNode
{
    public required string Label { get; set; }
    public string? File { get; set; }
    public Severity? Problem { get; set; }
    public string? Note { get; set; }
    public List<IncludeNode> Children { get; } = new();
}

/// <summary>A file the bottle needs from the web (a setup step "download"), pinned by hash.</summary>
/// <summary>"install_from_file": run a downloaded Windows installer inside the bottle.</summary>
public sealed class InstallFileStep
{
    public string File { get; set; } = "";
    public List<string> Arguments { get; set; } = new();
}

public sealed class DownloadStep
{
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public string As { get; set; } = "";
}

/// <summary>A feature a recipe asked for, with the options chosen.</summary>
public sealed class FeatureUse
{
    public string Name { get; set; } = "";
    public List<string> Options { get; set; } = new();
}

/// <summary>
/// `shader_warmup:` in a game recipe: how Gamey prepares the game's shaders before it starts. Everything is local to the
/// user's Mac; the recipe only says where the game keeps its shader assets and which files tell its version.
/// </summary>
public sealed class ShaderWarmupSpec
{
    public string Extractor { get; set; } = "animestudio";
    /// <summary>The name the extractor knows the game by (e.g. ArknightsEndfield).</summary>
    public string Game { get; set; } = "";
    /// <summary>Folder in the game's install that holds its data blocks, relative to the install.</summary>
    public string Data { get; set; } = "";
    /// <summary>The blocks that hold shaders; empty means every small block.</summary>
    public List<string> Blocks { get; set; } = new();
    /// <summary>Files (globs, relative to the install) whose contents tell the game's version.</summary>
    public List<string> Version { get; set; } = new();
    public int Jobs { get; set; } = 8;
    public List<string> Tiers { get; set; } = new() { "learned", "common" };
}

/// <summary>
/// A small Mac library a feature carries as source text (`native:`), built by Gamey on this Mac. Recipes stay
/// self-contained: the source is in the YAML, never a file next to it.
/// </summary>
public sealed class NativeLibrary
{
    public string Name { get; set; } = "";
    public string Language { get; set; } = "c";
    public string Output { get; set; } = "dylib";
    public string Arch { get; set; } = "x86_64";
    public string Source { get; set; } = "";
    /// <summary>For a Windows program (<c>output: exe</c>): the file's name, e.g. steam.exe. Default: the library's name plus .exe.</summary>
    public string File { get; set; } = "";
    /// <summary>For a Windows program: a folder on C: (e.g. C:\windows\system32) it is copied into, before every start. Empty: stays in Gamey's tools folder.</summary>
    public string Install { get; set; } = "";
    /// <summary>The feature that brought it.</summary>
    public string Feature { get; set; } = "";

    /// <summary>Fingerprint of everything that goes into the build: equal fingerprint, equal file.</summary>
    public string Sha256 => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{Language}\n{Output}\n{Arch}\n{Source}" + (Output == "exe" ? "\n" + File : "")))).ToLowerInvariant();
}

/// <summary>
/// A Wine DLL a feature makes available under another name, for the bottles using that feature only (`wine_dlls:`).
/// Gamey links <see cref="From"/> into {mods}/wine-dlls/x86_64-windows/<see cref="Name"/> (and <see cref="Unix"/> as its
/// x86_64-unix .so) before each start; the feature points WINEDLLPATH there. Example: Apple's nvngx-on-metalfx.dll as nvngx.dll.
/// </summary>
public sealed class WineDll
{
    public string Name { get; set; } = "";
    public string From { get; set; } = "";
    public string? Unix { get; set; }
    public string Feature { get; set; } = "";
}

/// <summary>
/// A debug tag a feature offers (`debug:`): logging (kind log) or a switch for comparing (kind flag), off unless asked
/// for – per bottle (gamey bottle debug on) or for one run (gamey start --debug).
/// </summary>
public sealed record DebugTagInfo(string Feature, string Tag, string Kind, string Description)
{
    public string FullName => $"{Feature}:{Tag}";
}

/// <summary>
/// A feature as found in its file: its version and scope, and its body in a stable form (see RecipeLock.Canonical), so a
/// lock can tell whether what it does changed. Options are kept apart: only the ones a setup switches on count for it.
/// </summary>
public sealed class FixInfo
{
    public string Kind { get; init; } = KeyHints.Feature;
    public string Name { get; init; } = "";
    public string File { get; init; } = "";
    public FixVersion? Version { get; init; }
    public FixScope? Scope { get; init; }
    public string Body { get; init; } = "";
    public Dictionary<string, string> OptionBodies { get; } = new();
    public Dictionary<string, FixScope> OptionScopes { get; } = new();
}

/// <summary>A feature and whether it fits a recipe's game (Mismatch is null when it fits or nothing can be compared).</summary>
public sealed record FeatureFit(string Name, FixVersion? Version, string? Scope, string? Mismatch, bool Used, string Description, IReadOnlyList<OptionFit> Options);

public sealed record OptionFit(string Name, string Scope, string? Mismatch, bool Used);

/// <summary>A runtime a recipe asked for (exactly as written).</summary>
public sealed class RuntimeUse
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public List<string> Options { get; set; } = new();
}

public sealed class ResolveResult
{
    /// <summary>Every file that contributed (recipes and runtime definitions), root first.</summary>
    public List<string> Files { get; } = new();
    public List<RuntimeUse> Runtimes { get; } = new();
    public List<FeatureUse> Features { get; } = new();
    public List<DownloadStep> Downloads { get; } = new();
    public List<InstallFileStep> Installs { get; } = new();
    /// <summary>Check tests (recipes/tests) that features in this recipe say prove they work.</summary>
    public List<string> Tests { get; } = new();
    /// <summary>Mac libraries features carry as source (`native:`), built when the bottle is made or refreshed.</summary>
    public List<NativeLibrary> Natives { get; } = new();
    /// <summary>`shader_warmup:` of the recipe (null when the game doesn't have one).</summary>
    public ShaderWarmupSpec? ShaderWarmup { get; set; }
    /// <summary>Wine DLLs features make available under another name (`wine_dlls:`), linked into the bottle before each start.</summary>
    public List<WineDll> WineDlls { get; } = new();
    /// <summary>Version, scope and body of every feature used, by "feature:name" (patches carry theirs in their definition).</summary>
    public Dictionary<string, FixInfo> FixInfo { get; } = new();
    /// <summary>What the recipe says about its game (game_engine, graphics_api), for checking scopes.</summary>
    public List<string> GameEngine { get; } = new();
    public List<string> GraphicsApi { get; } = new();
    /// <summary>The setup's lock (recipes/locks/&lt;setup&gt;.yml), if it has one: when it was tested, and what changed since.</summary>
    public string? LockTested { get; set; }
    public List<string> UntestedChanges { get; } = new();
    public bool ChangedSinceTested => UntestedChanges.Count > 0;
    /// <summary>Debug tags that were switched on, as "feature:tag".</summary>
    public List<string> DebugTags { get; } = new();

    /// <summary>Source patches for the engine, in the order they must be applied.</summary>
    public List<Gamey.Core.Engines.ResolvedPatch> Patches { get; } = new();
    public string? Engine { get; set; }
    /// <summary>What the game runs on (see <see cref="Platforms"/>).</summary>
    public string Platform { get; set; } = Platforms.Windows;
    public bool IsMacOS => Platform == Platforms.MacOS;
    /// <summary>Where the game comes from (`store:`), or null when the recipe doesn't say.</summary>
    public StoreUse? Store { get; set; }
    /// <summary>The recipe's game_program (e.g. Overwatch.exe), which features use as {game_program}.</summary>
    public string? GameProgram { get; set; }
    public Gamey.Core.Engines.EngineDefinition? EngineDefinition { get; set; }
    /// <summary>Full fingerprint of the engine these features need (null without an engine).</summary>
    public string? EngineFingerprint { get; set; }
    public string? EngineId => Engine is null || EngineFingerprint is null ? null : $"{Engine}-{Gamey.Core.Engines.EngineFingerprint.Short(EngineFingerprint)}";

    /// <summary>The value of a setting (see <see cref="EffectiveEntry.Text"/>), or null.</summary>
    public string? Get(string path) => Effective.FirstOrDefault(e => e.Path == path)?.Text;

    public IncludeNode Tree { get; set; } = new() { Label = "(none)" };
    public List<EffectiveEntry> Effective { get; } = new();
    public List<Diagnostic> Diagnostics { get; } = new();
    public bool HasErrors => Diagnostics.Any(d => d.Severity == Severity.Error);
}
