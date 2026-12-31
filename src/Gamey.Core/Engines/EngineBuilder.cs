using System.Security.Cryptography;
using System.Text;
using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Gamey.Core.Util;

namespace Gamey.Core.Engines;

/// <summary>A build problem the user can act on. <see cref="LogFile"/> holds the full output of the failed step.</summary>
public sealed class EngineBuildException(string message, string? logFile = null) : Exception(message)
{
    public string? LogFile { get; } = logFile;
}

/// <param name="Unit">What is being done, e.g. "patch wine-mouselook" or "gnutls: configure".</param>
/// <param name="Event">start, skip, done or line.</param>
public sealed record BuildProgress(string Unit, string Event, string? Line = null);

public sealed class BuildOptions
{
    public int Jobs { get; set; } = Environment.ProcessorCount;
    /// <summary>Throw away the work folder and start from nothing.</summary>
    public bool Clean { get; set; }
    /// <summary>Build again even if this engine is already built.</summary>
    public bool Force { get; set; }
    /// <summary>Redo everything from the first unit whose name contains this text.</summary>
    public string? FromStep { get; set; }
    /// <summary>Use ccache (if installed) so files that didn't change between builds aren't compiled again.</summary>
    public bool CompilerCache { get; set; } = true;
    /// <summary>The ccache program; null: looked up in PATH, /opt/homebrew/bin and /usr/local/bin.</summary>
    public string? CcacheProgram { get; set; }
    /// <summary>How big the compiler cache may grow (ccache's CCACHE_MAXSIZE). One Wine build is about 1–2 GB.</summary>
    public string CompilerCacheSize { get; set; } = "50G";
}

public sealed record BuildResult(string EngineDir, bool AlreadyBuilt, TimeSpan Elapsed, IReadOnlyList<string> Ran, IReadOnlyList<string> Skipped);

public sealed record BuildStatus(bool Built, string EngineDir, bool HasWorkDir, int CompletedUnits, string? LastLog);

/// <summary>
/// Builds an engine (Wine) from the YAML engine file: fetches and verifies the source, applies the patches in order,
/// builds the dependencies, runs the build steps and moves the result into place in one atomic step.
/// Every unit is remembered by a hash chained to everything before it, so a failed or interrupted build resumes where
/// it stopped, while editing a step (or a patch, or a dependency) redoes that unit and everything after it.
/// </summary>
public sealed class EngineBuilder
{
    private readonly string _home;
    /// <summary>Everything a build needs and leaves behind, except the finished engine (see <see cref="BuildFolder"/>).</summary>
    private readonly string _folder;
    private readonly EngineStore _store;
    private readonly Func<string> _sdkPath;
    private readonly Func<CodeSigning> _signing;
    private string? _sdkCache;

    /// <param name="folder">Where to build; null: <see cref="BuildFolder"/> decides.</param>
    public EngineBuilder(string home, Func<string>? sdkPath = null, Func<CodeSigning>? signing = null, string? folder = null)
    {
        _home = home;
        _folder = folder ?? BuildFolder.For(home);
        _store = new EngineStore(home);
        _sdkPath = sdkPath ?? DefaultSdkPath;
        _signing = signing ?? (() => CodeSigning.Current());
    }

    public string ToolsDir => Path.Combine(_folder, "toolchains");
    // Keyed by the engine's name, not its fingerprint: editing a build step changes the fingerprint, but work already
    // done before that step (a 20-minute library build, say) must survive. Units are matched by a hash chain instead.
    public string WorkDir(string engineName) => Path.Combine(_folder, "work", engineName);
    public string DepsDir(string engineName) => Path.Combine(_folder, "deps", engineName);

    private static string DefaultSdkPath()
    {
        var r = Proc.Run("/usr/bin/xcrun", ["--sdk", "macosx", "--show-sdk-path"]);
        if (!r.Ok || string.IsNullOrWhiteSpace(r.Stdout))
            throw new EngineBuildException("Couldn't find the macOS SDK. Install Xcode or the command line tools (xcode-select --install).");
        return r.Stdout.Trim();
    }

    private string Sdk => _sdkCache ??= _sdkPath();

    private static string Sha(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    private static string Safe(string name) => new(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '.' ? c : '-').ToArray());

    private string ToolPrefix(EngineDependency d) => Path.Combine(ToolsDir, $"{d.Name}-{d.Sha256![..8]}");
    private static string ToolMarker(string prefix) => Path.Combine(prefix, ".gamey-installed");
    private bool ToolInstalled(EngineDependency d) => File.Exists(ToolMarker(ToolPrefix(d)));

    // ---------------------------------------------------------------- status

    public BuildStatus Status(ResolveResult resolved)
    {
        if (resolved.Engine is null || resolved.EngineFingerprint is null) throw new EngineBuildException("This recipe has no engine to build.");
        var work = WorkDir(resolved.Engine);
        var stamps = Path.Combine(work, "stamps");
        var logs = Path.Combine(work, "logs");
        return new BuildStatus(
            _store.IsBuilt(resolved.Engine, resolved.EngineFingerprint),
            _store.DirFor(resolved.Engine, resolved.EngineFingerprint),
            Directory.Exists(work),
            Directory.Exists(stamps) ? Directory.GetFiles(stamps, "*.stamp").Length : 0,
            Directory.Exists(logs) ? Directory.GetFiles(logs, "*.log").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null);
    }

    // ---------------------------------------------------------------- tools only

    /// <summary>Installs the engine's tool dependencies (bison, mingw, …) that aren't there yet. Nothing else is built.</summary>
    public async Task<IReadOnlyList<string>> PrepareToolsAsync(EngineDefinition engine, BuildOptions? options = null,
        IProgress<BuildProgress>? progress = null, CancellationToken ct = default)
    {
        options ??= new BuildOptions();
        var installed = new List<string>();
        var work = Path.Combine(_folder, "work", "_tools");
        Directory.CreateDirectory(Path.Combine(work, "logs"));
        foreach (var d in engine.Dependencies.Where(d => d.Role == "tool"))
        {
            if (ToolInstalled(d)) continue;
            var unit = $"tool {d.Name}";
            progress?.Report(new BuildProgress(unit, "start"));
            await InstallDependencyAsync(engine, d, null, work, "_tools", options, progress, ct);
            installed.Add(d.Name!);
            progress?.Report(new BuildProgress(unit, "done"));
        }
        return installed;
    }

    // ---------------------------------------------------------------- build

    public async Task<BuildResult> BuildAsync(ResolveResult resolved, BuildOptions? options = null,
        IProgress<BuildProgress>? progress = null, CancellationToken ct = default)
    {
        options ??= new BuildOptions();
        var engine = resolved.EngineDefinition ?? throw new EngineBuildException("This recipe has no engine to build.");
        var fingerprint = resolved.EngineFingerprint ?? throw new EngineBuildException("The engine can't be worked out because the recipe has problems. Run  gamey recipe inspect <recipe>.");
        var name = resolved.Engine!;
        var id = name;
        var started = DateTime.UtcNow;

        var finalDir = _store.DirFor(name, fingerprint);
        if (_store.IsBuilt(name, fingerprint) && !options.Force)
            return new BuildResult(finalDir, true, TimeSpan.Zero, [], []);
        // Fail before an hour of building, not at the first launch: ARM64 Wine signed without the entitlement crashes.
        if (engine.Needs.Any(n => n.Split(' ')[0] == "cross-arch-signing") && _signing().Problem() is { } signingProblem)
            throw new EngineBuildException($"{signingProblem}\n{CodeSigning.Hint}");
        if (string.IsNullOrWhiteSpace(engine.Base?.Sha256))
            throw new EngineBuildException("The engine's source isn't pinned yet. Run  gamey engine fetch " + engine.Id + "  and add the printed sha256 to the engine file.");

        var work = WorkDir(id);
        var elsewhere = _folder != _home;
        var building = elsewhere ? new EngineStore(_folder).DirFor(name, fingerprint) + ".building" : finalDir + ".building";
        if (options.Clean || options.Force)
        {
            foreach (var d in new[] { work, DepsDir(id), building }) if (Directory.Exists(d)) Directory.Delete(d, true);
            if (options.Force && Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
        }
        var stamps = Path.Combine(work, "stamps");
        var logs = Path.Combine(work, "logs");
        foreach (var d in new[] { stamps, logs, Path.Combine(work, "src"), Path.Combine(work, "build"), Path.Combine(work, "install"), DepsDir(id), ToolsDir })
            Directory.CreateDirectory(d);

        // What an older Gamey tried to build in a folder where that can't work.
        if (elsewhere)
            foreach (var d in new[] { Path.Combine(_home, "work", id), Path.Combine(_home, "deps", id), Path.Combine(_home, "toolchains") })
                if (Directory.Exists(d)) Directory.Delete(d, true);

        // One build of an engine at a time.
        FileStream lockFile;
        try { lockFile = new FileStream(Path.Combine(work, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { throw new EngineBuildException($"Another build of {id} is already running."); }
        using var _ = lockFile;

        var tools = new PatchTools(_folder);
        progress?.Report(new BuildProgress("download wine source", "start"));
        var (archive, archiveSha) = await tools.FetchBaseAsync(engine, (got, total) =>
            progress?.Report(new BuildProgress("download wine source", "line", total is > 0 ? $"{got / 1048576} of {total / 1048576} MB" : $"{got / 1048576} MB")), ct);
        progress?.Report(new BuildProgress("download wine source", "done"));

        var ran = new List<string>();
        var skipped = new List<string>();
        var chain = archiveSha;                 // what everything after builds on: the exact base source
        var invalid = false;
        var index = 0;

        async Task Unit(string unit, string inputKey, Func<string, Task> action, Func<bool>? outputsExist = null)
        {
            index++;
            var key = Sha($"{chain}\n{unit}\n{inputKey}");
            var stampFile = Path.Combine(stamps, $"{index:00}-{Safe(unit)}.stamp");
            var logFile = Path.Combine(logs, $"{index:00}-{Safe(unit)}.log");
            var forced = options.FromStep is { Length: > 0 } from && unit.Contains(from, StringComparison.OrdinalIgnoreCase);
            var fresh = File.Exists(stampFile) && File.ReadAllText(stampFile).Trim() == key && (outputsExist?.Invoke() ?? true);
            if (fresh && !invalid && !forced)
            {
                chain = key;
                skipped.Add(unit);
                progress?.Report(new BuildProgress(unit, "skip"));
                return;
            }
            invalid = true;
            foreach (var old in Directory.GetFiles(stamps, "*.stamp").Where(f => int.TryParse(Path.GetFileName(f)[..2], out var n) && n >= index)) File.Delete(old);

            progress?.Report(new BuildProgress(unit, "start"));
            await action(logFile);
            await File.WriteAllTextAsync(stampFile, key, ct);
            chain = key;
            ran.Add(unit);
            progress?.Report(new BuildProgress(unit, "done"));
        }

        var cache = CompilerCache(options);   // null until a ccache is there: then it switches on once the engine's own ccache tool is installed

        // 1. Dependencies, in the order the engine lists them. They come first in the chain because they don't depend
        //    on Wine's patches: changing a patch (the common case) keeps the ~10-minute library builds.
        foreach (var d in engine.Dependencies)
        {
            var depSrc = Path.Combine(work, "src", d.Name!);
            var depKey = $"{d.Url}|{d.Sha256}|{d.Subtree}|{d.FromBase}|{(d.FromBase is null ? "" : archiveSha)}";
            await Unit($"unpack {d.Name}", depKey, async _ =>
            {
                if (d.Role == "tool" && ToolInstalled(d)) return;       // shared tool already installed: nothing to unpack
                var depArchive = await FetchDependencyAsync(d, archive, ct);
                if (Directory.Exists(depSrc)) Directory.Delete(depSrc, true);
                await PatchTools.ExtractBaseAsync(depArchive, d.FromBase ?? d.Subtree, depSrc, ct);
            }, () => d.Role == "tool" && ToolInstalled(d) || Directory.Exists(depSrc) && Directory.EnumerateFileSystemEntries(depSrc).Any());

            foreach (var step in d.Steps)
                await Unit($"{d.Name}: {step.Name}", Canonical(step), async log =>
                {
                    if (d.Role == "tool" && ToolInstalled(d)) return;
                    await RunStepAsync($"{d.Name}: {step.Name}", step, Vars(engine, id, d.Name!, d, Path.Combine(work, "src", d.Name!), options, building), Env(engine, id, building, cache), log, progress, ct);
                    if (d.Role == "tool" && step == d.Steps[^1])
                    {
                        Directory.CreateDirectory(ToolPrefix(d));
                        await File.WriteAllTextAsync(ToolMarker(ToolPrefix(d)), $"{d.Name} {d.Sha256}\n", ct);
                    }
                });
            cache ??= CompilerCache(options);
        }

        // 2. Wine's source, then the patches in order.
        var wineSrc = Path.Combine(work, "src", "wine");
        // Keyed by the whole patch series: a changed patch must go onto clean source, not onto the old patched tree.
        // Unpacking takes seconds; the compiler cache keeps unchanged files from being compiled again.
        var series = string.Join(",", resolved.Patches.Select(p => $"{p.Name}:{p.Def.Source!.Sha256}:{p.Def.Source.Strip}"));
        await Unit("unpack wine source", $"{archiveSha}|{engine.Base!.Subtree}|{series}", async _ =>
        {
            if (Directory.Exists(wineSrc)) Directory.Delete(wineSrc, true);
            await PatchTools.ExtractBaseAsync(archive, engine.Base.Subtree, wineSrc, ct);
        }, () => Directory.Exists(wineSrc) && Directory.EnumerateFileSystemEntries(wineSrc).Any());

        foreach (var p in resolved.Patches)
            await Unit($"patch {p.Name}", $"{p.Def.Source!.Sha256}|{p.Def.Source.Strip}", async log =>
            {
                var file = await tools.FetchPatchAsync(p.Def, ct);
                var r = await PatchTools.ApplyAsync(wineSrc, file, p.Def.Source.Strip, ct);
                await File.WriteAllTextAsync(log, r.Stdout + r.Stderr, ct);
                if (!r.Ok) throw new EngineBuildException($"The patch '{p.Name}' doesn't apply (requested by {p.RequestedBy}):\n{r.Tail(8)}", log);
            });

        // 3. Wine itself.
        foreach (var step in engine.Build)
            await Unit($"wine: {step.Name}", Canonical(step), log =>
                RunStepAsync($"wine: {step.Name}", step, Vars(engine, id, "wine", null, wineSrc, options, building), Env(engine, id, building, cache), log, progress, ct));

        // 4. Done: check, describe and move into place in one step.
        if (!File.Exists(Path.Combine(building, "bin", "wine")))
            throw new EngineBuildException($"The build steps finished, but {Path.Combine(building, "bin", "wine")} doesn't exist. The last step should put Wine into {{engine}}.");
        await File.WriteAllTextAsync(Path.Combine(building, "engine.yml"),
            $"name: {name}\nfingerprint: {fingerprint}\nbuilt: {DateTimeOffset.UtcNow:yyyy-MM-dd'T'HH:mm:ss'Z'}\nbase: {engine.Base.Id}\nbase_sha256: {archiveSha}\n" +
            "patches:\n" + string.Concat(resolved.Patches.Select(p => $"  - {p.Name}  # {p.Def.Source!.Sha256}\n")), ct);
        Directory.CreateDirectory(Path.GetDirectoryName(finalDir)!);
        if (elsewhere)
        {
            // Maybe another drive, where a move is a copy: only a complete one gets the final name.
            var arriving = finalDir + ".building";
            if (Directory.Exists(arriving)) Directory.Delete(arriving, true);
            var copy = await Proc.RunAsync("/usr/bin/ditto", [building, arriving], ct: ct);
            if (!copy.Ok) throw new EngineBuildException($"The engine is built, but couldn't be moved to {finalDir}: {copy.Tail(2)}");
            Directory.Delete(building, true);
            building = arriving;
        }
        if (Directory.Exists(finalDir)) Directory.Delete(finalDir, true);
        Directory.Move(building, finalDir);
        return new BuildResult(finalDir, false, DateTime.UtcNow - started, ran, skipped);
    }

    // ---------------------------------------------------------------- one tool, outside a full build

    private async Task InstallDependencyAsync(EngineDefinition engine, EngineDependency d, string? baseArchive, string work, string id,
        BuildOptions options, IProgress<BuildProgress>? progress, CancellationToken ct)
    {
        var src = Path.Combine(work, "src", d.Name!);
        var archive = await FetchDependencyAsync(d, baseArchive ?? "", ct);
        if (Directory.Exists(src)) Directory.Delete(src, true);
        await PatchTools.ExtractBaseAsync(archive, d.FromBase ?? d.Subtree, src, ct);
        var vars = Vars(engine, id, d.Name!, d, src, options, Path.Combine(work, "unused-engine"));
        var i = 0;
        foreach (var step in d.Steps)
            await RunStepAsync($"{d.Name}: {step.Name}", step, vars, Env(engine, id, vars["engine"]),
                Path.Combine(work, "logs", $"{d.Name}-{++i:00}-{Safe(step.Name!)}.log"), progress, ct);
        Directory.CreateDirectory(ToolPrefix(d));
        await File.WriteAllTextAsync(ToolMarker(ToolPrefix(d)), $"{d.Name} {d.Sha256}\n", ct);
    }

    private async Task<string> FetchDependencyAsync(EngineDependency d, string baseArchive, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(d.FromBase)) return baseArchive;
        var dest = Path.Combine(_folder, "downloads", Path.GetFileName(new Uri(d.Url!).LocalPath));
        await Downloader.DownloadAsync(d.Url!, dest, d.Sha256, null, ct);
        return dest;
    }

    // ---------------------------------------------------------------- running steps

    private static string Canonical(BuildStep s) =>
        $"{s.Name}\t{s.Run}\t{s.Script}\t{s.Arch}\t{s.Cwd}\t{string.Join('\u001f', s.Arguments)}\t" +
        string.Join('\u001f', s.Environment.OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => $"{e.Key}={e.Value}"));

    private Dictionary<string, string> Vars(EngineDefinition engine, string id, string component, EngineDependency? dep, string source,
        BuildOptions options, string engineDir)
    {
        var work = Path.Combine(_folder, "work", id);
        var build = Path.Combine(work, "build", component);
        Directory.CreateDirectory(build);
        Directory.CreateDirectory(source);
        var prefix = dep is { Role: "tool" } ? ToolPrefix(dep) : DepsDir(id);
        var signing = _signing();
        return new Dictionary<string, string>
        {
            ["home"] = _folder, ["work"] = work, ["downloads"] = Path.Combine(_folder, "downloads"),
            ["tools"] = ToolsDir, ["deps"] = DepsDir(id), ["install"] = Path.Combine(work, "install"),
            ["engine"] = engineDir, ["jobs"] = options.Jobs.ToString(), ["sdk"] = Sdk,
            ["source"] = source, ["build"] = build, ["prefix"] = prefix,
            ["codesign_identity"] = signing.Identity ?? "", ["provisioning_profile"] = signing.ProvisioningProfile ?? "",
        };
    }

    private IReadOnlyList<string>? _appleTools;

    private static string DeveloperDir() => Environment.GetEnvironmentVariable("DEVELOPER_DIR") is { Length: > 0 } dev ? dev
        : Proc.Run("/usr/bin/xcode-select", ["-p"]).Stdout.Trim();

    /// <summary>
    /// Where Apple's make, clang and the rest really are. The ones in /usr/bin only look them up, through a library that has
    /// no Intel part in the Command Line Tools: in a step for x86_64 they fail ("unable to load libxcrun"). The real tools
    /// can be started from there.
    /// </summary>
    public static IReadOnlyList<string> AppleToolDirs(string developerDir) => developerDir.Length == 0 ? [] :
        [Path.Combine(developerDir, "usr", "bin"), Path.Combine(developerDir, "Toolchains", "XcodeDefault.xctoolchain", "usr", "bin")];

    /// <summary>
    /// The m4 for bison and flex, or null when Apple's isn't there. Bison doesn't look on the PATH: it keeps the path from when
    /// it was built, usually /usr/bin/m4, which fails in Intel steps for the same reason. M4 in the environment comes first.
    /// It is gm4 because Apple's m4 only looks that one up.
    /// </summary>
    public static string? AppleM4(IEnumerable<string> appleTools) => appleTools.Select(d => Path.Combine(d, "gm4")).FirstOrDefault(File.Exists);

    /// <summary>
    /// The compilers of an Intel step, unless its recipe names others. Without them a configure script takes gcc or g++, which
    /// only look clang up (see <see cref="AppleToolDirs"/>) and fail with the Command Line Tools alone. Configure then doesn't
    /// stop: it leaves out what it couldn't check. Bottles kept on an older recipe version need this, their recipes don't change.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string> IntelCompilers = new Dictionary<string, string>
    {
        ["CC"] = "clang -arch x86_64",
        ["CXX"] = "clang++ -arch x86_64",
        ["OBJC"] = "clang -arch x86_64",
    };

    /// <summary>The environment every step starts from: managed tools first, then Apple's, then the caller's PATH, then the system's.
    /// With a compiler cache, its compiler links come before everything else.</summary>
    private Dictionary<string, string> Env(EngineDefinition engine, string id, string engineDir, CompilerCacheSetup? cache = null)
    {
        var bins = engine.Dependencies.Where(d => d.Role == "tool" && d.Sha256 is not null)
            .Select(d => Path.Combine(ToolPrefix(d), "bin")).Where(Directory.Exists);
        if (cache is not null) bins = bins.Prepend(cache.LinkDir);
        bins = bins.Concat(_appleTools ??= AppleToolDirs(DeveloperDir()).Where(Directory.Exists).ToList());
        var path = string.Join(':', bins.Concat((Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries))
            .Concat(["/usr/bin", "/bin", "/usr/sbin", "/sbin"]).Distinct());
        var env = new Dictionary<string, string>
        {
            ["PATH"] = path,
            ["HOME"] = Environment.GetEnvironmentVariable("HOME") ?? Path.GetTempPath(),
            ["TMPDIR"] = Environment.GetEnvironmentVariable("TMPDIR") ?? "/tmp",
            ["SDKROOT"] = Sdk,
            ["LC_ALL"] = "C",
        };
        if (Environment.GetEnvironmentVariable("DEVELOPER_DIR") is { Length: > 0 } dev) env["DEVELOPER_DIR"] = dev;
        if (AppleM4(_appleTools) is { } m4) env["M4"] = m4;
        if (cache is not null)
        {
            env["CCACHE_DIR"] = cache.Dir;
            env["CCACHE_MAXSIZE"] = cache.MaxSize;
            // Wine's source is unpacked fresh for every build, so every file looks new: compare contents, not times.
            env["CCACHE_SLOPPINESS"] = "include_file_mtime,include_file_ctime,time_macros";
        }
        return env;
    }

    // ---------------------------------------------------------------- compiler cache

    /// <summary>ccache, used through links named like the compilers ("masquerade" mode): build steps and recipes stay as
    /// they are, and the engine's fingerprint doesn't change, because the cache gives back exactly what the compiler would.</summary>
    public sealed record CompilerCacheSetup(string Program, string Dir, string LinkDir, string MaxSize);

    // The compiler names Wine's and the libraries' configure scripts look for (Mac side and llvm-mingw's Windows side).
    private static readonly string[] CachedCompilers =
    [
        "cc", "c++", "clang", "clang++", "gcc", "g++",
        "x86_64-w64-mingw32-clang", "x86_64-w64-mingw32-clang++", "x86_64-w64-mingw32-gcc", "x86_64-w64-mingw32-g++",
        "i686-w64-mingw32-clang", "i686-w64-mingw32-clang++", "i686-w64-mingw32-gcc", "i686-w64-mingw32-g++",
        "aarch64-w64-mingw32-clang", "aarch64-w64-mingw32-clang++", "arm64ec-w64-mingw32-clang", "arm64ec-w64-mingw32-clang++",
    ];

    public string CompilerCacheDir => Path.Combine(_folder, "cache", "ccache");

    /// <summary>Sets up the compiler links, or null when the cache is switched off or ccache isn't installed.</summary>
    public CompilerCacheSetup? CompilerCache(BuildOptions options)
    {
        if (!options.CompilerCache) return null;
        var program = options.CcacheProgram ?? FindCcache();
        if (program is null || !File.Exists(program)) return null;
        var links = Path.Combine(_folder, "cache", "ccache-bin");
        Directory.CreateDirectory(links);
        Directory.CreateDirectory(CompilerCacheDir);
        // The size limit also goes into the cache's own config, so `ccache --dir … -s` outside a build shows it too.
        var conf = Path.Combine(CompilerCacheDir, "ccache.conf");
        var wanted = $"max_size = {options.CompilerCacheSize}\n";
        if (!File.Exists(conf) || File.ReadAllText(conf) != wanted) File.WriteAllText(conf, wanted);
        foreach (var name in CachedCompilers)
        {
            var link = Path.Combine(links, name);
            var info = new FileInfo(link);
            if (info.LinkTarget == program) continue;
            if (info.Exists || info.LinkTarget is not null) File.Delete(link);
            File.CreateSymbolicLink(link, program);
        }
        return new CompilerCacheSetup(program, CompilerCacheDir, links, options.CompilerCacheSize);
    }

    /// <summary>A ccache on PATH, from Homebrew, or the one an engine installed as a tool into Gamey's toolchains folder.</summary>
    private string? FindCcache() =>
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(':', StringSplitOptions.RemoveEmptyEntries)
            .Concat(["/opt/homebrew/bin", "/usr/local/bin"])
            .Concat(Directory.Exists(ToolsDir) ? Directory.GetDirectories(ToolsDir, "ccache-*").Order().Select(d => Path.Combine(d, "bin")) : [])
            .Select(d => Path.Combine(d, "ccache")).FirstOrDefault(File.Exists);

    /// <summary>
    /// How many steps a build of this recipe's engine has (for a progress bar): the source download, every dependency's
    /// unpack and steps, Wine's unpack, the patches and Wine's own build steps.
    /// </summary>
    public static int StepCount(ResolveResult resolved) => resolved.EngineDefinition is not { } e ? 0
        : 1 + e.Dependencies.Sum(d => 1 + d.Steps.Count) + 1 + resolved.Patches.Count + e.Build.Count;

    private static string ResolveProgram(string program, string cwd, string path)
    {
        if (program.Contains('/')) return Path.IsPathRooted(program) ? program : Path.GetFullPath(Path.Combine(cwd, program));
        foreach (var dir in path.Split(':', StringSplitOptions.RemoveEmptyEntries))
        {
            var c = Path.Combine(dir, program);
            if (File.Exists(c)) return c;
        }
        return program;
    }

    private async Task RunStepAsync(string unit, BuildStep step, Dictionary<string, string> vars, Dictionary<string, string> baseEnv,
        string logFile, IProgress<BuildProgress>? progress, CancellationToken ct)
    {
        string X(string t) => BuildPlaceholders.Expand(t, vars);
        var cwd = step.Cwd == "build" ? vars["build"] : vars["source"];
        var env = new Dictionary<string, string>(baseEnv);
        if (step.Arch == "x86_64") foreach (var (k, v) in IntelCompilers) env[k] = v;
        foreach (var (k, v) in step.Environment) env[k] = X(v);

        string file; var args = new List<string>();
        if (step.Script is not null) { file = "/bin/sh"; args.AddRange(["-ex", "-c", X(step.Script)]); }
        else { file = ResolveProgram(X(step.Run!), cwd, env["PATH"]); args.AddRange(step.Arguments.Select(X)); }
        // Through a shell: arch itself refuses a program without an Intel part (Apple's make), a shell in Intel mode starts it.
        if (step.Arch == "x86_64") { args.InsertRange(0, step.Script is not null ? ["-x86_64", file] : ["-x86_64", "/bin/sh", "-c", "exec \"$0\" \"$@\"", file]); file = "/usr/bin/arch"; }

        Directory.CreateDirectory(Path.GetDirectoryName(logFile)!);
        await using var log = new StreamWriter(logFile, append: false) { AutoFlush = true };
        await log.WriteLineAsync($"# {unit}\n# cwd: {cwd}\n$ {file} {string.Join(' ', args.Select(a => a.Contains(' ') || a.Contains('\n') ? "'" + a.Replace("\n", "\n  ") + "'" : a))}");
        var tail = new Queue<string>();
        var exit = await Proc.RunStreamingAsync(file, args, cwd, env, line =>
        {
            log.WriteLine(line);
            tail.Enqueue(line); while (tail.Count > 20) tail.Dequeue();
            progress?.Report(new BuildProgress(unit, "line", line));
        }, false, ct);
        if (exit != 0)
            throw new EngineBuildException($"Step '{unit}' failed (exit code {exit}).\nThe last lines of its log:\n  {string.Join("\n  ", tail)}\nFull log: {logFile}", logFile);
    }
}
