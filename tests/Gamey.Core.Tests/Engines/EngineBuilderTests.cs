using Gamey.Core.Bottles;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using Gamey.Core.Tests.Bottles;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Engines;

/// <summary>
/// The whole build pipeline on a synthetic mini engine: a tiny source tarball, a patch, a tool and a library.
/// No Wine is compiled; the steps just write small files, which is enough to prove ordering, resuming and placement.
/// </summary>
public class EngineBuilderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("gamey-build").FullName;
    private string Home => Path.Combine(_dir, "home");
    private string Recipes => Path.Combine(_dir, "recipes");

    private string _baseArchive = "", _toolArchive = "", _libArchive = "";

    public EngineBuilderTests()
    {
        Directory.CreateDirectory(Home);
        Make("src", "sources/wine/hello.c", "int main() { return 1; }\n", "base.tar.gz", "czf", out _baseArchive);
        Make("tool", "tool-1/bin/mytool", "#!/bin/sh\necho from-mytool\n", "tool.tar.gz", "czf", out _toolArchive);
        Make("lib", "lib-1/lib.txt", "library contents\n", "lib.tar.xz", "cJf", out _libArchive);   // .xz on purpose
        File.SetUnixFileMode(Path.Combine(_dir, "tool", "tool-1", "bin", "mytool"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Proc.Run("/usr/bin/tar", ["czf", _toolArchive, "-C", Path.Combine(_dir, "tool"), "tool-1"]);   // re-pack with the exec bit
        WriteRecipes();
    }

    public void Dispose() => Directory.Delete(_dir, true);

    private void Make(string folder, string rel, string content, string archive, string mode, out string archivePath)
    {
        var file = Path.Combine(_dir, folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
        archivePath = Path.Combine(_dir, archive);
        var top = rel.Split('/')[0];
        var r = Proc.Run("/usr/bin/tar", [mode, archivePath, "-C", Path.Combine(_dir, folder), top]);
        Assert.True(r.Ok, r.Stderr);
    }

    private static string Uri(string path) => new Uri(path).AbsoluteUri;

    private const string PatchText = "--- a/hello.c\n+++ b/hello.c\n@@ -1 +1 @@\n-int main() { return 1; }\n+int main() { return 0; }\n";

    private string EngineYaml(string extraBuild = "", string libSha = "", string compileExtra = "") => $$"""
        name: Mini engine
        kind: engine
        base:
          id: base-1
          url: {{Uri(_baseArchive)}}
          sha256: {{Hashing.Sha256File(_baseArchive)}}
          subtree: sources/wine
        architecture: x86_64
        provides: [mini]
        environment:
          DYLD_FALLBACK_LIBRARY_PATH: "{engine}/lib:/usr/lib"
        dependencies:
          - name: mytool
            role: tool
            url: {{Uri(_toolArchive)}}
            sha256: {{Hashing.Sha256File(_toolArchive)}}
            subtree: tool-1
            steps:
              - name: install
                script: |
                  mkdir -p "{prefix}/bin"
                  cp bin/mytool "{prefix}/bin/mytool"
          - name: mylib
            role: library
            url: {{Uri(_libArchive)}}
            sha256: {{(libSha.Length > 0 ? libSha : Hashing.Sha256File(_libArchive))}}
            subtree: lib-1
            steps:
              - name: build
                script: |
                  mkdir -p "{prefix}/lib"
                  cp lib.txt "{prefix}/lib/libdep.txt"
        build:
          - name: configure
            script: |
              echo configured > "{build}/configured.txt"
          - name: arch-check
            arch: x86_64
            script: |
              uname -m > "{build}/arch-x86.txt"
        {{extraBuild}}
          - name: compile
            script: |
              test -f "{home}/allow-compile" || { echo "compile not allowed yet" >&2; exit 3; }
              mytool > "{build}/tool-output.txt"
              cp hello.c "{build}/hello.c"
              {{compileExtra}}
          - name: assemble
            script: |
              rm -rf "{engine}"
              mkdir -p "{engine}/bin" "{engine}/lib" "{engine}/share"
              printf '#!/bin/sh\necho wine-mini\n' > "{engine}/bin/wine"
              chmod +x "{engine}/bin/wine"
              cp "{deps}/lib/libdep.txt" "{engine}/lib/"
              cp "{build}/hello.c" "{build}/tool-output.txt" "{build}/arch-x86.txt" "{engine}/share/"
        """;

    private void WriteRecipes(string? engineYaml = null)
    {
        foreach (var d in new[] { "engines", "features", "patches" }) Directory.CreateDirectory(Path.Combine(Recipes, d));
        File.WriteAllText(Path.Combine(Recipes, "engines", "mini.yml"), engineYaml ?? EngineYaml());
        File.WriteAllText(Path.Combine(Recipes, "patches", "p1.patch"), PatchText);
        File.WriteAllText(Path.Combine(Recipes, "patches", "p1.yml"),
            $"name: p1\nkind: patch\nbase: base-1\nlicense: MIT\nsource:\n  file: p1.patch\n  sha256: {Hashing.Sha256File(Path.Combine(Recipes, "patches", "p1.patch"))}\n  strip: 1\n");
        File.WriteAllText(Path.Combine(Recipes, "features", "f.yml"), "name: f\nkind: feature\npatches:\n  - patch: p1\n");
        File.WriteAllText(Path.Combine(Recipes, "game.yml"), "name: Game\nengine: mini\nuses:\n  - feature: f\n");
    }

    private ResolveResult Resolve()
    {
        var file = Path.Combine(Recipes, "game.yml");
        return new RecipeResolver(Recipes).Resolve(File.ReadAllText(file), file);
    }

    private EngineBuilder Builder() => new(Home, () => "/fake/sdk");
    private void AllowCompile() => File.WriteAllText(Path.Combine(Home, "allow-compile"), "");

    private sealed class Events : IProgress<BuildProgress>
    {
        public List<BuildProgress> All { get; } = new();
        public void Report(BuildProgress value) { lock (All) All.Add(value); }
    }

    [Fact]
    public async Task A_full_build_patches_builds_dependencies_and_places_the_engine()
    {
        AllowCompile();
        var resolved = Resolve();
        Assert.Empty(resolved.Diagnostics);
        var events = new Events();

        var result = await Builder().BuildAsync(resolved, new BuildOptions { Jobs = 4 }, events);

        var engineDir = new EngineStore(Home).DirFor("mini", resolved.EngineFingerprint!);
        Assert.Equal(engineDir, result.EngineDir);
        Assert.False(result.AlreadyBuilt);
        Assert.False(Directory.Exists(engineDir + ".building"));                       // moved into place, nothing left behind
        Assert.True(new EngineStore(Home).IsBuilt("mini", resolved.EngineFingerprint!));

        // the built "Wine" runs
        var run = Proc.Run(Path.Combine(engineDir, "bin", "wine"), []);
        Assert.Equal("wine-mini", run.Stdout.Trim());
        // the patch was applied before building
        Assert.Equal("int main() { return 0; }\n", File.ReadAllText(Path.Combine(engineDir, "share", "hello.c")));
        // the tool was installed and found on PATH while building
        Assert.Equal("from-mytool", File.ReadAllText(Path.Combine(engineDir, "share", "tool-output.txt")).Trim());
        // the library was built into the engine's dependency prefix and copied in
        Assert.Equal("library contents\n", File.ReadAllText(Path.Combine(engineDir, "lib", "libdep.txt")));
        // arch: x86_64 really runs the step as an Intel program (when Rosetta is there)
        if (Proc.Run("/usr/bin/arch", ["-x86_64", "/usr/bin/true"]).Ok)
            Assert.Equal("x86_64", File.ReadAllText(Path.Combine(engineDir, "share", "arch-x86.txt")).Trim());

        var info = File.ReadAllText(Path.Combine(engineDir, "engine.yml"));
        Assert.Contains(resolved.EngineFingerprint!, info);
        Assert.Contains("  - p1", info);

        Assert.Contains(result.Ran, u => u == "patch p1");
        Assert.Contains(result.Ran, u => u == "mylib: build");
        var order = events.All.Where(e => e.Event == "start").Select(e => e.Unit).ToList();
        Assert.True(order.IndexOf("mytool: install") < order.IndexOf("unpack wine source"));   // dependencies first: they don't depend on patches
        Assert.True(order.IndexOf("mylib: build") < order.IndexOf("unpack wine source"));
        Assert.True(order.IndexOf("unpack wine source") < order.IndexOf("patch p1"));
        Assert.True(order.IndexOf("patch p1") < order.IndexOf("wine: configure"));
        Assert.True(order.IndexOf("wine: compile") < order.IndexOf("wine: assemble"));
    }

    [Fact]
    public async Task An_already_built_engine_is_not_built_again()
    {
        AllowCompile();
        var resolved = Resolve();
        await Builder().BuildAsync(resolved);
        var again = await Builder().BuildAsync(resolved);
        Assert.True(again.AlreadyBuilt);
        Assert.Empty(again.Ran);
    }

    [Fact]
    public async Task A_failing_step_reports_where_and_why_and_the_build_resumes_from_it()
    {
        var resolved = Resolve();                                                      // no allow-compile file: "compile" fails
        var ex = await Assert.ThrowsAsync<EngineBuildException>(() => Builder().BuildAsync(resolved));
        Assert.Contains("Step 'wine: compile' failed (exit code 3)", ex.Message);
        Assert.Contains("compile not allowed yet", ex.Message);
        Assert.True(File.Exists(ex.LogFile));
        Assert.Contains("compile not allowed yet", File.ReadAllText(ex.LogFile!));
        Assert.False(new EngineStore(Home).IsBuilt("mini", resolved.EngineFingerprint!));
        var status = Builder().Status(resolved);
        Assert.False(status.Built);
        Assert.True(status.HasWorkDir);
        Assert.True(status.CompletedUnits >= 6);

        AllowCompile();
        var second = await Builder().BuildAsync(resolved);

        Assert.Contains("unpack wine source", second.Skipped);                       // finished before the failure: not redone
        Assert.Contains("patch p1", second.Skipped);
        Assert.Contains("mylib: build", second.Skipped);
        Assert.Contains("wine: configure", second.Skipped);
        Assert.Equal(new[] { "wine: compile", "wine: assemble" }, second.Ran);
        Assert.True(new EngineStore(Home).IsBuilt("mini", resolved.EngineFingerprint!));
    }

    [Fact]
    public async Task Editing_a_step_redoes_that_step_and_what_follows_but_keeps_earlier_work()
    {
        AllowCompile();
        await Builder().BuildAsync(Resolve());

        WriteRecipes(EngineYaml(compileExtra: "echo changed > \"{build}/note.txt\""));    // edit only the compile step
        var resolved = Resolve();
        var result = await Builder().BuildAsync(resolved);

        Assert.Equal(new[] { "wine: compile", "wine: assemble" }, result.Ran);
        Assert.Contains("mylib: build", result.Skipped);
        Assert.Contains("wine: arch-check", result.Skipped);
    }

    [Fact]
    public async Task Changing_a_patch_keeps_the_dependency_builds()
    {
        AllowCompile();
        await Builder().BuildAsync(Resolve());

        File.WriteAllText(Path.Combine(Recipes, "patches", "p1.patch"), PatchText.Replace("return 0;", "return 2;"));
        File.WriteAllText(Path.Combine(Recipes, "patches", "p1.yml"),
            $"name: p1\nkind: patch\nbase: base-1\nlicense: MIT\nsource:\n  file: p1.patch\n  sha256: {Hashing.Sha256File(Path.Combine(Recipes, "patches", "p1.patch"))}\n  strip: 1\n");
        var resolved = Resolve();
        var result = await Builder().BuildAsync(resolved);

        Assert.Contains("mylib: build", result.Skipped);
        Assert.Contains("mytool: install", result.Skipped);
        Assert.Contains("patch p1", result.Ran);
        Assert.Contains("wine: compile", result.Ran);
        var engineDir = new EngineStore(Home).DirFor("mini", resolved.EngineFingerprint!);
        Assert.Equal("int main() { return 2; }\n", File.ReadAllText(Path.Combine(engineDir, "share", "hello.c")));
    }

    [Fact]
    public async Task The_compiler_cache_puts_compiler_links_first_in_path()
    {
        var fake = Path.Combine(_dir, "fake-ccache");
        File.WriteAllText(fake, "#!/bin/sh\nexit 0\n");
        var builder = Builder();
        var cache = builder.CompilerCache(new BuildOptions { CcacheProgram = fake });

        Assert.NotNull(cache);
        Assert.Equal(fake, new FileInfo(Path.Combine(cache!.LinkDir, "clang")).LinkTarget);
        Assert.Equal(fake, new FileInfo(Path.Combine(cache.LinkDir, "x86_64-w64-mingw32-clang")).LinkTarget);
        Assert.StartsWith(Home, cache.Dir);
        Assert.Null(builder.CompilerCache(new BuildOptions { CompilerCache = false }));
        Assert.Null(builder.CompilerCache(new BuildOptions { CcacheProgram = Path.Combine(_dir, "missing") }));
    }

    [Fact]
    public async Task From_forces_a_step_and_everything_after_it()
    {
        AllowCompile();
        await Builder().BuildAsync(Resolve(), new BuildOptions { Force = false });
        var resolved = Resolve();
        // already built: need Force to build again, and FromStep to keep the earlier work
        Directory.Delete(new EngineStore(Home).DirFor("mini", resolved.EngineFingerprint!), true);
        var result = await Builder().BuildAsync(resolved, new BuildOptions { FromStep = "wine: configure" });
        Assert.Equal(new[] { "wine: configure", "wine: arch-check", "wine: compile", "wine: assemble" }, result.Ran);
        Assert.Contains("mylib: build", result.Skipped);
    }

    [Fact]
    public async Task Clean_starts_from_nothing()
    {
        AllowCompile();
        var resolved = Resolve();
        await Builder().BuildAsync(resolved);
        var result = await Builder().BuildAsync(resolved, new BuildOptions { Clean = true, Force = true });
        Assert.Empty(result.Skipped);
        Assert.Contains("unpack wine source", result.Ran);
    }

    [Fact]
    public async Task A_dependency_with_the_wrong_hash_stops_the_build_and_builds_nothing()
    {
        AllowCompile();
        WriteRecipes(EngineYaml(libSha: new string('0', 64)));
        var resolved = Resolve();
        var ex = await Assert.ThrowsAsync<DownloadException>(() => Builder().BuildAsync(resolved));
        Assert.Contains("isn't the one this recipe expects", ex.Message);
        Assert.False(new EngineStore(Home).IsBuilt("mini", resolved.EngineFingerprint!));
    }

    [Fact]
    public async Task Cancelling_stops_the_step_and_leaves_the_build_resumable()
    {
        AllowCompile();
        WriteRecipes(EngineYaml(extraBuild: "  - name: slow\n    script: sleep 30\n  "));
        var resolved = Resolve();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Builder().BuildAsync(resolved, null, null, cts.Token));
        Assert.False(new EngineStore(Home).IsBuilt("mini", resolved.EngineFingerprint!));
        Assert.DoesNotContain(Directory.GetFiles(Path.Combine(Home, "work", "mini", "stamps")), f => f.Contains("slow"));
        Assert.Contains(Directory.GetFiles(Path.Combine(Home, "work", "mini", "stamps")), f => f.Contains("configure"));   // earlier work kept
    }

    [Fact]
    public async Task Only_one_build_of_an_engine_runs_at_a_time()
    {
        AllowCompile();
        var work = Builder().WorkDir("mini");
        Directory.CreateDirectory(work);
        using var held = new FileStream(Path.Combine(work, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var ex = await Assert.ThrowsAsync<EngineBuildException>(() => Builder().BuildAsync(Resolve()));
        Assert.Contains("already running", ex.Message);
    }

    [Fact]
    public async Task Tools_can_be_installed_ahead_and_are_then_shared()
    {
        var engine = EngineDefinition.Load(Path.Combine(Recipes, "engines", "mini.yml"));
        var first = await Builder().PrepareToolsAsync(engine);
        Assert.Equal(new[] { "mytool" }, first);
        var tool = Directory.GetDirectories(Path.Combine(Home, "toolchains")).Single();
        Assert.Matches(@"mytool-[a-f0-9]{8}$", tool);
        Assert.True(File.Exists(Path.Combine(tool, "bin", "mytool")));
        Assert.True(File.Exists(Path.Combine(tool, ".gamey-installed")));
        Assert.Empty(await Builder().PrepareToolsAsync(engine));                      // nothing left to do

        AllowCompile();
        var result = await Builder().BuildAsync(Resolve());                            // the build uses the shared tool
        Assert.Equal("from-mytool", File.ReadAllText(Path.Combine(result.EngineDir, "share", "tool-output.txt")).Trim());
    }

    [Fact]
    public void An_unknown_placeholder_is_reported_when_the_recipe_is_read()
    {
        WriteRecipes(EngineYaml(extraBuild: "  - name: oops\n    script: echo {nowhere}\n  "));
        var d = Resolve().Diagnostics.Select(x => x.Message).ToList();
        Assert.Contains(d, m => m.Contains("uses {nowhere}") && m.Contains("isn't a known placeholder"));
    }

    [Fact]
    public void Dependencies_and_the_engines_environment_are_part_of_the_fingerprint()
    {
        var a = Resolve().EngineFingerprint;
        WriteRecipes(EngineYaml(libSha: Hashing.Sha256File(_toolArchive)));            // a different library archive pinned
        var b = Resolve().EngineFingerprint;
        WriteRecipes(EngineYaml().Replace("/usr/lib\"", "/usr/lib:/more\""));
        var c = Resolve().EngineFingerprint;
        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void A_half_finished_build_directory_does_not_count_as_built()
    {
        var store = new EngineStore(Home);
        var fp = new string('a', 64);
        var building = store.DirFor("mini", fp) + ".building";
        Directory.CreateDirectory(Path.Combine(building, "bin"));
        File.WriteAllText(Path.Combine(building, "bin", "wine"), "");
        Assert.False(store.IsBuilt("mini", fp));
    }

    [Fact]
    public async Task A_bottle_uses_the_built_engine_and_gets_its_environment()
    {
        AllowCompile();
        var resolved = Resolve();
        var result = await Builder().BuildAsync(resolved);

        var fake = new FakeWineRunner();
        var svc = new BottleService(Home, Recipes, fake);
        var bottle = await svc.CreateAsync("mini", "game");

        Assert.Equal(BottleStatus.Ready, bottle.Status);
        Assert.Equal(Path.Combine(result.EngineDir, "bin", "wine"), fake.Commands[0].Program);
        Assert.Equal($"{result.EngineDir}/lib:/usr/lib", fake.Commands[0].Env["DYLD_FALLBACK_LIBRARY_PATH"]);
        Assert.Equal($"{result.EngineDir}/lib:/usr/lib", bottle.Config.Settings.EngineEnvironment["DYLD_FALLBACK_LIBRARY_PATH"].Replace("{engine}", result.EngineDir));
    }

    [Fact]
    public async Task Intel_steps_get_Apples_real_tools_and_not_the_ones_that_look_them_up()
    {
        File.WriteAllText(Path.Combine(Home, "allow-compile"), "");
        WriteRecipes(EngineYaml("  - name: intel-make\n    arch: x86_64\n    run: make\n    arguments:\n      - --version", compileExtra: "command -v make clang > \"{build}/which.txt\""));
        await Builder().BuildAsync(Resolve());   // with a step that runs Apple's make in Intel mode
        var found = File.ReadAllLines(Path.Combine(Home, "work", "mini", "build", "wine", "which.txt"));
        Assert.Equal(2, found.Length);
        Assert.All(found, f => Assert.DoesNotContain("/usr/bin/", f.StartsWith("/usr/bin/") ? f : ""));
    }

    [Fact]
    public async Task Bison_gets_an_m4_that_also_starts_in_Intel_steps()
    {
        File.WriteAllText(Path.Combine(Home, "allow-compile"), "");
        WriteRecipes(EngineYaml("  - name: intel-m4\n    arch: x86_64\n    script: |\n      echo \"$M4\" > \"{build}/m4.txt\"\n      \"$M4\" --version"));
        await Builder().BuildAsync(Resolve());
        var m4 = File.ReadAllText(Path.Combine(Home, "work", "mini", "build", "wine", "m4.txt")).Trim();
        Assert.EndsWith("/gm4", m4);   // the real one; /usr/bin/m4 only looks it up, and can't do that in Intel mode
    }

    [Fact]
    public async Task Intel_steps_get_compilers_that_start_there_unless_the_recipe_names_its_own()
    {
        File.WriteAllText(Path.Combine(Home, "allow-compile"), "");
        const string Say = "script: |\n      echo \"$CC|$CXX|$OBJC\" > \"{build}/";
        WriteRecipes(EngineYaml($"  - name: intel\n    arch: x86_64\n    {Say}intel.txt\"\n"
            + $"  - name: own\n    arch: x86_64\n    environment:\n      OBJC: mine\n    {Say}own.txt\"\n"
            + $"  - name: native\n    {Say}native.txt\""));
        await Builder().BuildAsync(Resolve());
        string Said(string file) => File.ReadAllText(Path.Combine(Home, "work", "mini", "build", "wine", file)).Trim();
        Assert.Equal("clang -arch x86_64|clang++ -arch x86_64|clang -arch x86_64", Said("intel.txt"));   // not gcc: it can't start there without Xcode
        Assert.Equal("clang -arch x86_64|clang++ -arch x86_64|mine", Said("own.txt"));
        Assert.DoesNotContain("x86_64", Said("native.txt"));
    }

    [Fact]
    public async Task A_folder_with_a_space_keeps_the_engine_but_nothing_is_built_in_it()
    {
        var home = Path.Combine(_dir, "Application Support", "Gamey");
        var build = Directory.CreateDirectory(Path.Combine(_dir, "safe")).FullName;
        File.WriteAllText(Path.Combine(build, "allow-compile"), "");
        Directory.CreateDirectory(Path.Combine(home, "toolchains", "half-built"));   // from a Gamey that tried it there
        var resolved = Resolve();

        var r = await new EngineBuilder(home, () => "/fake/sdk", folder: build).BuildAsync(resolved);

        Assert.StartsWith(home, r.EngineDir);
        Assert.Equal("wine-mini", Proc.Run(Path.Combine(r.EngineDir, "bin", "wine"), []).Stdout.Trim());
        Assert.True(new EngineStore(home).IsBuilt(resolved.Engine!, resolved.EngineFingerprint!));
        Assert.True(Directory.Exists(Path.Combine(build, "toolchains")));
        Assert.Equal(["engines"], Directory.GetDirectories(home).Select(Path.GetFileName));
        Assert.Empty(Directory.GetDirectories(Path.Combine(build, "engines")));       // moved, not copied
        Assert.Empty(Directory.GetDirectories(Path.Combine(home, "engines"), "*.building"));
    }

    [Theory]
    [InlineData("/Volumes/CoveBuild/Gamey", "/Volumes/CoveBuild/Gamey")]
    [InlineData("/Users/me/Library/Application Support/Gamey", "/Users/me/Library/Gamey")]
    [InlineData("/Volumes/T7 Shield/Gamey", "/Users/me/Library/Gamey")]
    [InlineData("/Volumes/Spiele (neu)/Gamey", "/Users/me/Library/Gamey")]
    public void Builds_happen_where_no_path_can_be_taken_apart(string home, string build) => Assert.Equal(build, BuildFolder.For(home, "/Users/me"));

    [Fact]
    public void A_user_folder_that_is_no_good_either_is_not_used() => Assert.StartsWith("/Users/Shared/Gamey-", BuildFolder.For("/Users/a b/x", "/Users/a b"));
}

public class EngineDefinitionTests
{
    private static EngineDefinition Parse(string yaml) => EngineDefinition.Parse(yaml, "/x/engines/e.yml");

    private const string Good = """
        name: e
        kind: engine
        base: {id: b, url: "https://x/y.tar.gz", sha256: "%S%"}
        dependencies:
          - name: lib
            role: library
            url: https://x/lib.tar.gz
            sha256: "%S%"
            steps:
              - name: build
                script: echo hi
        build:
          - name: go
            run: make
        """;

    private static string S => new('a', 64);

    [Fact]
    public void A_complete_definition_has_no_problems() => Assert.Empty(Parse(Good.Replace("%S%", S)).Validate());

    [Fact]
    public void Dependency_and_step_mistakes_are_explained()
    {
        var yaml = """
            name: e
            kind: engine
            base: {id: b, url: "https://x/y.tar.gz", sha256: "%S%"}
            dependencies:
              - name: nohash
                url: https://x/a.tar.gz
                steps: [{name: s, script: x}]
              - name: twosources
                url: https://x/a.tar.gz
                sha256: "%S%"
                from_base: sources/x
                steps: [{name: s, script: x}]
              - name: nosteps
                from_base: sources/y
              - name: badrole
                role: gadget
                from_base: sources/z
                steps: [{name: s, script: x}]
              - name: badstep
                from_base: sources/w
                steps:
                  - name: both
                    run: make
                    script: x
                  - name: neither
                  - name: weird
                    run: make
                    arch: riscv
                    cwd: moon
            """.Replace("%S%", S);
        var m = Parse(yaml).Validate().Select(p => p.Message).ToList();
        Assert.Contains(m, x => x.Contains("'nohash' needs its sha256"));
        Assert.Contains(m, x => x.Contains("'twosources' needs exactly one source"));
        Assert.Contains(m, x => x.Contains("'nosteps' has no steps"));
        Assert.Contains(m, x => x.Contains("'badrole' has role 'gadget'"));
        Assert.Equal(2, m.Count(x => x.Contains("needs exactly one of 'run'")));
        Assert.Contains(m, x => x.Contains("has arch 'riscv'"));
        Assert.Contains(m, x => x.Contains("has cwd 'moon'"));
    }

    [Fact]
    public void Placeholders_are_found_and_shell_variables_are_left_alone()
    {
        Assert.Equal(new[] { "deps", "jobs" }, BuildPlaceholders.Used("-L{deps}/lib -j{jobs} ${HOME} $(echo {1,2})").ToArray());
        var values = new Dictionary<string, string> { ["deps"] = "/d" };
        Assert.Equal("-L/d/lib ${deps} {other}", BuildPlaceholders.Expand("-L{deps}/lib ${deps} {other}", values));
    }
}
