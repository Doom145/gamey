using Gamey.Core.Recipes;

namespace Gamey.Core.Bottles;

public sealed class WineSettings
{
    public string? Version { get; set; }
    public string Sync { get; set; } = "none";
    public string Architecture { get; set; } = "64-bit";
    public string? WindowsVersion { get; set; }
    public string? Program { get; set; }
}

public sealed class LaunchSettings
{
    public string? Program { get; set; }
    /// <summary>The Mac app to start (its bundle id), for platform macos.</summary>
    public string? App { get; set; }
    /// <summary>All arguments on one line, for reading.</summary>
    public string? Arguments { get; set; }
    /// <summary>The arguments one by one, as the program receives them.</summary>
    public List<string> ArgumentList { get; set; } = new();
}

public sealed class PatchRef
{
    public string Name { get; set; } = "";
    public string Sha256 { get; set; } = "";
}

/// <summary>A Mac library a feature brought as source (`native:`); built into Gamey's tools folder, found by its fingerprint.</summary>
public sealed class NativeRef
{
    public string Name { get; set; } = "";
    public string Feature { get; set; } = "";
    public string Arch { get; set; } = "x86_64";
    public string Sha256 { get; set; } = "";
    /// <summary>"dylib" (a Mac library) or "exe" (a Windows program, <see cref="File"/> is its name).</summary>
    public string Output { get; set; } = "dylib";
    public string File { get; set; } = "";
    /// <summary>A folder on C: the program is copied into before every start (see <see cref="RecipeFiles"/>); empty: not copied.</summary>
    public string Install { get; set; } = "";
}

/// <summary>The resolved recipe in typed form – what a bottle is configured with.</summary>
public sealed class BottleSettings
{
    /// <summary>"macos" for a Mac app; empty for a Windows game in Wine, as in every bottle made before there was a choice.</summary>
    public string? Platform { get; set; }
    [YamlDotNet.Serialization.YamlIgnore] public bool IsMacOS => Platform == Platforms.MacOS;
    /// <summary>The store the game comes from and its id there (`store:`).</summary>
    public string? Store { get; set; }
    public string? StoreAppId { get; set; }
    /// <summary>How the Mac app is looked for (see NativeApps.KeyOf).</summary>
    [YamlDotNet.Serialization.YamlIgnore] public string? MacAppKey => IsMacOS ? Gamey.Core.Native.NativeApps.KeyOf(Store, StoreAppId, Launch.App) : null;
    public WineSettings Wine { get; set; } = new();
    public Dictionary<string, string> Environment { get; set; } = new();
    /// <summary>Destination path (placeholders allowed, inside the bottle) → text, written before each start. See <see cref="RecipeFiles"/>.</summary>
    public Dictionary<string, string> Files { get; set; } = new();
    public Dictionary<string, string> DllOverrides { get; set; } = new();
    public LaunchSettings Launch { get; set; } = new();
    public List<string> Setup { get; set; } = new();
    public List<RuntimeUse> Runtimes { get; set; } = new();
    /// <summary>Registry key → (value name → text or number), written when the bottle is created.</summary>
    public Dictionary<string, Dictionary<string, RegistryValue>> Registry { get; set; } = new();
    public List<DownloadStep> Downloads { get; set; } = new();
    public List<InstallFileStep> Installs { get; set; } = new();
    public string? Engine { get; set; }
    public string? EngineFingerprint { get; set; }
    /// <summary>What the engine itself asks every bottle to start with (e.g. where its libraries are).</summary>
    public Dictionary<string, string> EngineEnvironment { get; set; } = new();
    public List<FeatureUse> Features { get; set; } = new();
    /// <summary>Check tests that prove this bottle's features work (run with: gamey bottle verify).</summary>
    public List<string> Tests { get; set; } = new();
    public List<PatchRef> Patches { get; set; } = new();
    /// <summary>Mac libraries this bottle's features carry as source; {native:name} in settings is the built file.</summary>
    public List<NativeRef> Native { get; set; } = new();
    /// <summary>The game's own program (e.g. Endfield.exe), from the recipe.</summary>
    public string? GameProgram { get; set; }
    /// <summary>How to prepare the game's shaders before it starts; null when the recipe doesn't ask for it.</summary>
    public ShaderWarmupSpec? ShaderWarmup { get; set; }
    /// <summary>Wine DLLs under another name for this bottle (`wine_dlls:`); linked into {mods}/wine-dlls before each start.</summary>
    public List<WineDll> WineDlls { get; set; } = new();
    /// <summary>Debug tags in effect ("feature:tag"), from this bottle's own list or a single run.</summary>
    public List<string> DebugTags { get; set; } = new();

    private static readonly System.Text.RegularExpressions.Regex RegistryPath = new(@"^registry\[(?<key>.+)\]\.(?<name>[^.]+)$");

    public static BottleSettings From(ResolveResult r)
    {
        var s = new BottleSettings
        {
            Platform = r.IsMacOS ? r.Platform : null,
            Store = r.Store?.Name,
            StoreAppId = r.Store?.AppId,
            Wine = new WineSettings
            {
                Version = r.Get("wine.version") ?? r.Engine,   // with an engine, its name is the Wine version
                Sync = r.Get("wine.sync") ?? "none",
                Architecture = r.Get("wine.architecture") ?? "64-bit",
                WindowsVersion = r.Get("wine.windows_version"),
                Program = r.Get("wine.program"),
            },
            Launch = new LaunchSettings { Program = r.Get("launch.program"), App = r.Get("launch.app") },
            Downloads = r.Downloads.Select(d => new DownloadStep { Url = d.Url, Sha256 = d.Sha256, As = d.As }).ToList(),
            Installs = r.Installs.Select(i => new InstallFileStep { File = i.File, Arguments = i.Arguments.ToList() }).ToList(),
            Engine = r.Engine,
            EngineFingerprint = r.EngineFingerprint,
            EngineEnvironment = r.EngineDefinition?.Environment.OrderBy(e => e.Key, StringComparer.Ordinal).ToDictionary(e => e.Key, e => e.Value) ?? new(),
            Features = r.Features.Select(f => new FeatureUse { Name = f.Name, Options = f.Options.ToList() }).ToList(),
            Tests = r.Tests.ToList(),
            Patches = r.Patches.Select(p => new PatchRef { Name = p.Name, Sha256 = p.Def.Source?.Sha256 ?? "" }).ToList(),
            Runtimes = r.Runtimes.Select(x => new RuntimeUse { Name = x.Name, Version = x.Version, Options = x.Options.ToList() }).ToList(),
            Native = r.Natives.Select(n => new NativeRef { Name = n.Name, Feature = n.Feature, Arch = n.Arch, Sha256 = n.Sha256, Output = n.Output, File = n.File, Install = n.Install }).ToList(),
            WineDlls = r.WineDlls.Select(d => new WineDll { Name = d.Name, From = d.From, Unix = d.Unix, Feature = d.Feature }).ToList(),
            DebugTags = r.DebugTags.ToList(),
            GameProgram = r.GameProgram,
            ShaderWarmup = r.ShaderWarmup,
        };
        foreach (var e in r.Effective.OrderBy(e => e.Path, StringComparer.Ordinal))
        {
            if (e.Path.StartsWith("environment.")) s.Environment[e.Path["environment.".Length..]] = e.Text;
            else if (e.Path.StartsWith("dll_overrides.")) s.DllOverrides[e.Path["dll_overrides.".Length..]] = e.Last.Text;
            else if (e.Path.StartsWith("files.")) s.Files[e.Path["files.".Length..]] = e.Last.Text;
            else if (e.Path == "setup") s.Setup = e.Values.Select(v => v.Text).ToList();
            else if (e.Path == "launch.arguments")
            {
                s.Launch.ArgumentList = e.Values.Select(v => v.Text).ToList();
                s.Launch.Arguments = string.Join(' ', s.Launch.ArgumentList);
            }
            else if (RegistryPath.Match(e.Path) is { Success: true } m)
            {
                var key = m.Groups["key"].Value;
                if (!s.Registry.TryGetValue(key, out var values)) s.Registry[key] = values = new Dictionary<string, RegistryValue>();
                values[m.Groups["name"].Value] = e.Last.Kind == RegistryValue.Dword && RegistryValue.TryParseNumber(e.Last.Text, out var num)
                    ? RegistryValue.FromDword(num) : RegistryValue.FromText(e.Last.Text);
            }
        }
        // Wine gives a value under HKCU\Environment to everything the first program starts (a launcher's game, winedevice.exe)
        // instead of the Mac's own value, so there it has to name every inserted library too, not only the feature's own.
        if (s.Environment.TryGetValue(InsertLibraries, out var inserted) && s.Registry.TryGetValue(@"HKCU\Environment", out var user) && user.ContainsKey(InsertLibraries))
            user[InsertLibraries] = RegistryValue.FromText(inserted);
        return s;
    }

    public const string InsertLibraries = "DYLD_INSERT_LIBRARIES";
}

/// <summary>Turns the friendly words used in recipes into Wine's compact override syntax.</summary>
public static class DllOverrides
{
    public static string Code(string word) => word.Trim().ToLowerInvariant() switch
    {
        "native" => "n",
        "builtin" => "b",
        "native then builtin" => "n,b",
        "builtin then native" => "b,n",
        "disabled" => "",
        var other => throw new ArgumentException($"'{other}' is not a known DLL setting.")
    };

    /// <summary>E.g. <c>d3d12=n,b;dxgi=n,b</c>, sorted by component name so the result is stable.</summary>
    public static string ToWineString(IReadOnlyDictionary<string, string> map) =>
        string.Join(";", map.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key}={Code(k.Value)}"));
}
