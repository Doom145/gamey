using Gamey.Core.Engines;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>What a feature brings besides settings: patches, needs, conflicts, tests, native libraries, Wine DLLs, debug tags, warm-up.</summary>
public sealed partial class RecipeResolver
{
    /// <summary>A feature may name check tests that prove it works. They must exist and be check tests.</summary>
    private void CollectTests(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "tests") is not { } tests) return;
        if (tests is not YamlSequenceNode seq)
        {
            Report(ctx, node, Severity.Error, "'tests' must be a list.", path, Line(tests), "Write it as:\n    tests:\n      - metal");
            return;
        }
        var dir = Path.Combine(_root, "tests");
        var known = Names(dir);
        foreach (var item in seq.Children)
        {
            if (item is not YamlScalarNode { Value: { Length: > 0 } id })
            {
                Report(ctx, node, Severity.Error, "Each test is just a name.", path, Line(item), "Example:\n    tests:\n      - metal");
                continue;
            }
            var file = Path.Combine(dir, id + ".yml");
            if (!File.Exists(file))
            {
                Report(ctx, node, Severity.Warning, $"There is no test called '{id}'.", path, Line(item),
                    (KeyHints.Suggest(id, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Tests: {Join(known)}");
                continue;
            }
            bool isCheck;
            try { isCheck = Testing.TestDefinition.Parse(File.ReadAllText(file), file).IsCheck; }
            catch (Exception) { isCheck = false; }
            if (!isCheck) { Report(ctx, node, Severity.Warning, $"'{id}' is a comparison test; a feature can only list check tests.", path, Line(item), "Check tests have  type: check."); continue; }
            if (!ctx.Res.Tests.Contains(id)) ctx.Res.Tests.Add(id);
            var full = Path.GetFullPath(file);
            if (!ctx.Res.Files.Contains(full)) ctx.Res.Files.Add(full);
        }
    }

    /// <summary>Where problems with debug tags are reported (they are chosen per bottle or per run, not in a recipe file).</summary>
    public const string DebugTagsLabel = "debug tags";

    /// <summary>Every debug tag the features in this recipes folder offer, sorted by feature and tag.</summary>
    public IReadOnlyList<DebugTagInfo> DebugCatalog()
    {
        var list = new List<DebugTagInfo>();
        foreach (var name in FeatureNames())
        {
            if (LoadMapping(Path.Combine(FeaturesDir, name + ".yml")) is not { } root || Child(root, "debug") is not YamlMappingNode tags) continue;
            foreach (var (k, v) in tags.Children)
                if (k is YamlScalarNode { Value: { Length: > 0 } tag } && v is YamlMappingNode tm)
                    list.Add(new DebugTagInfo(name, tag, Scalar(tm, "kind") ?? "log", Scalar(tm, "description") ?? ""));
        }
        return list;
    }

    /// <summary>
    /// Every feature in this recipes folder with its version, scope and whether it fits a resolved recipe's game: what can be
    /// reused for a new game. Options with a scope of their own are listed under their feature.
    /// </summary>
    public IReadOnlyList<FeatureFit> FeatureFits(ResolveResult recipe)
    {
        var facts = new FixScope.RecipeFacts(recipe.GameProgram, recipe.GameEngine, recipe.GraphicsApi, recipe.Get("wine.sync"), recipe.Platform);
        var list = new List<FeatureFit>();
        foreach (var name in FeatureNames())
        {
            if (LoadMapping(Path.Combine(FeaturesDir, name + ".yml")) is not { } root) continue;
            var scope = Child(root, "scope") is { } sn ? FixScope.Parse(sn, []) : null;
            FixVersion? version = FixVersion.TryParse(Scalar(root, "version"), out var v) ? v : null;
            var used = recipe.Features.FirstOrDefault(f => f.Name == name);
            var options = new List<OptionFit>();
            if (Child(root, "options") is YamlMappingNode opts)
                foreach (var (k, o) in opts.Children)
                    if (k is YamlScalarNode { Value: { } on } && o is YamlMappingNode om && Child(om, "scope") is { } os && FixScope.Parse(os, []) is { } optScope)
                        options.Add(new OptionFit(on, optScope.Describe(), optScope.Mismatch(facts), used?.Options.Contains(on) == true));
            list.Add(new FeatureFit(name, version, scope?.Describe(), scope?.Mismatch(facts), used is not null, Scalar(root, "description") ?? "", options));
        }
        return list;
    }

    /// <summary>Finds a tag by "feature:tag" or by its short name; returns null and a message when it is unknown or ambiguous.</summary>
    public DebugTagInfo? FindDebugTag(string wanted, out string? problem)
    {
        problem = null;
        var all = DebugCatalog();
        var matches = wanted.Contains(':') ? all.Where(t => t.FullName == wanted).ToList() : all.Where(t => t.Tag == wanted).ToList();
        if (matches.Count == 1) return matches[0];
        problem = matches.Count > 1
            ? $"The debug tag '{wanted}' exists in several features: {string.Join(", ", matches.Select(m => m.FullName))}. Write the full name."
            : $"There is no debug tag '{wanted}'." + (KeyHints.Suggest(wanted, all.Select(t => wanted.Contains(':') ? t.FullName : t.Tag).ToArray()) is { } s ? $" Did you mean '{s}'?" : "") + "  (list them: gamey debug list)";
        return null;
    }

    private static YamlMappingNode? LoadMapping(string file)
    {
        try
        {
            var s = new YamlStream();
            s.Load(new StringReader(File.ReadAllText(file)));
            return s.Documents.Count > 0 ? s.Documents[0].RootNode as YamlMappingNode : null;
        }
        catch (Exception) { return null; }
    }

    private void ApplyDebugTags(IReadOnlyList<string> wantedTags, string rootPath, Ctx ctx)
    {
        var node = new IncludeNode { Label = DebugTagsLabel };
        foreach (var wanted in wantedTags.Distinct())
        {
            if (FindDebugTag(wanted, out var problem) is not { } tag) { Report(ctx, node, Severity.Error, problem!, DebugTagsLabel, 1); continue; }
            if (ctx.Res.DebugTags.Contains(tag.FullName)) continue;
            if (!ctx.VisitedFeatures.ContainsKey(tag.Feature))
            {
                // the bottle doesn't use this feature: bring it in (base settings and native libraries) for the tag
                var child = VisitUse(new YamlMappingNode { { "feature", tag.Feature } }, DebugTagsLabel, [Path.GetFullPath(rootPath)], ctx);
                child.Note = $"brought in by debug tag {tag.FullName}";
                node.Children.Add(child);
            }
            var file = Path.Combine(FeaturesDir, tag.Feature + ".yml");
            if (LoadMapping(file) is { } root && Child(root, "debug") is YamlMappingNode tags && Child(tags, tag.Tag) is YamlMappingNode tm)
            {
                var src = $"{Path.GetFullPath(file)}#debug:{tag.Tag}";
                foreach (var key in new[] { "environment", "dll_overrides", "launch" })
                    if (Child(tm, key) is { } v) Flatten(v, key, src, ctx, node);
                ctx.Res.DebugTags.Add(tag.FullName);
                node.Children.Add(new IncludeNode { Label = $"debug: {tag.FullName}", File = file, Note = tag.Kind });
            }
        }
        ctx.Res.Tree.Children.Add(node);
    }

    /// <summary>`debug:` – tags are a mapping name → { description, kind log|flag, environment / dll_overrides / launch }.</summary>
    private static void CheckDebugTags(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "debug") is not { } d) return;
        const string Example = "Write it as:\n    debug:\n      my-log:\n        description: What it logs\n        kind: log\n        environment:\n          MY_LOG: \"1\"";
        if (d is not YamlMappingNode tags) { Report(ctx, node, Severity.Error, "'debug' must be a list of named tags.", path, Line(d), Example); return; }
        foreach (var (k, v) in tags.Children)
        {
            var name = (k as YamlScalarNode)?.Value ?? "";
            if (!NativeName.IsMatch(name)) { Report(ctx, node, Severity.Error, $"'{name}' is not a usable name for a debug tag.", path, Line(k), "Use small letters, digits and dashes, e.g.  pipelines"); continue; }
            if (v is not YamlMappingNode tm) { Report(ctx, node, Severity.Error, $"Debug tag '{name}' needs a description and what it switches on.", path, Line(v), Example); continue; }
            CheckKeys(tm, "debug-tag", path, node, ctx);
            if (string.IsNullOrWhiteSpace(Scalar(tm, "description")))
                Report(ctx, node, Severity.Error, $"Debug tag '{name}' has no description.", path, Line(tm), "Say in one line what it logs or changes:  description: …");
            if (Scalar(tm, "kind") is { } kind && kind is not ("log" or "flag"))
                Report(ctx, node, Severity.Error, $"Debug tag '{name}': kind must be log (only observes) or flag (changes behaviour).", path, LineOf(tm, "kind"));
        }
    }

    /// <summary>Where problems with a bottle's own features are reported (they are not written in any recipe file).</summary>
    public const string BottleFeaturesLabel = "bottle.yml (extra_features)";

    private static readonly System.Text.RegularExpressions.Regex WindowsFileName = new(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,60}\.exe$");
    private static readonly System.Text.RegularExpressions.Regex WindowsFolder = new(@"^[Cc]:\\[A-Za-z0-9 _.()\\-]+$");
    private static readonly System.Text.RegularExpressions.Regex NativeName = new("^[a-z0-9][a-z0-9-]{0,39}$");

    /// <summary>`native:` – Mac libraries a feature carries as source text. Checked here, built by the bottle service.</summary>
    private static void CollectNatives(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "native") is not { } n) return;
        const string Example = "Write it as:\n    native:\n      - name: my-shim\n        arch: x86_64\n        source: |\n          #include <stdio.h>\n          …";
        if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, "'native' must be a list.", path, Line(n), Example); return; }
        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "Each entry under 'native' needs a name and a source.", path, Line(item), Example); continue; }
            CheckKeys(m, "native", path, node, ctx);
            var lib = new NativeLibrary
            {
                Name = Scalar(m, "name") ?? "", Feature = feature,
                Language = Scalar(m, "language") ?? "c", Output = Scalar(m, "output") ?? "dylib", Arch = Scalar(m, "arch") ?? "x86_64",
                Source = Scalar(m, "source") ?? "", File = Scalar(m, "file") ?? "", Install = Scalar(m, "install") ?? "",
            };
            if (lib.Output == "exe" && lib.File == "") lib.File = lib.Name + ".exe";
            var line = Line(item);
            if (!NativeName.IsMatch(lib.Name)) { Report(ctx, node, Severity.Error, $"'{lib.Name}' is not a usable name for a native library.", path, line, "Use small letters, digits and dashes, e.g.  name: d3dm-pso-shim"); continue; }
            if (lib.Language != "c") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': only  language: c  is supported.", path, LineOf(m, "language")); continue; }
            if (lib.Output is not ("dylib" or "exe")) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': output must be dylib (a Mac library) or exe (a Windows program).", path, LineOf(m, "output")); continue; }
            if (lib.Output == "exe" && lib.Arch != "x86_64") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': a Windows program (output: exe) is built for x86_64.", path, LineOf(m, "arch")); continue; }
            if (lib.Output == "exe" && !WindowsFileName.IsMatch(lib.File)) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'file' must be a plain file name ending in .exe.", path, LineOf(m, "file"), "e.g.  file: steam.exe"); continue; }
            if (lib.Install != "" && (lib.Output != "exe" || !WindowsFolder.IsMatch(lib.Install) || lib.Install.Contains(".."))) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'install' is a folder on C: for a Windows program (output: exe).", path, LineOf(m, "install"), "e.g.  install: C:\\windows\\system32"); continue; }
            if (lib.Output == "dylib" && lib.File != "") { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'file' only goes with  output: exe.", path, LineOf(m, "file")); continue; }
            if (lib.Arch is not ("x86_64" or "arm64")) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': arch must be x86_64 (Wine under Rosetta) or arm64.", path, LineOf(m, "arch")); continue; }
            if (string.IsNullOrWhiteSpace(lib.Source)) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}' has no source.", path, line, "Put the C source right here:\n    source: |\n      …"); continue; }
            if (LooksLikeFilePath(lib.Source.Trim())) { Report(ctx, node, Severity.Error, $"Native library '{lib.Name}': 'source' must be the C code itself, not a file name.", path, LineOf(m, "source"), "Recipes are self-contained: paste the code as a block (source: |)."); continue; }
            if (ctx.Res.Natives.FirstOrDefault(x => x.Name == lib.Name) is { } other)
            {
                if (other.Sha256 != lib.Sha256)
                    Report(ctx, node, Severity.Error, $"Two different native libraries are called '{lib.Name}' (features '{other.Feature}' and '{feature}').", path, line, "Give one of them another name.");
                continue;
            }
            ctx.Res.Natives.Add(lib);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex ApiName = new("^(dx9|dx10|dx11|dx12|vulkan|opengl)$");

    /// <summary>`game_engine:` and `graphics_api:` – what the recipe's game is, for checking scopes. The recipe that builds on another one wins.</summary>
    private static void CollectGameFacts(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        foreach (var (key, target) in new[] { ("game_engine", ctx.Res.GameEngine), ("graphics_api", ctx.Res.GraphicsApi) })
        {
            if (Child(root, key) is not { } n) continue;
            var values = n switch
            {
                YamlScalarNode { Value: { Length: > 0 } v } => [v],
                YamlSequenceNode q when q.Children.All(c => c is YamlScalarNode { Value.Length: > 0 }) => q.Children.Select(c => ((YamlScalarNode)c).Value!).ToList(),
                _ => (List<string>?)null,
            };
            if (values is null) { Report(ctx, node, Severity.Error, $"'{key}' is one name or a list of names.", path, Line(n), key == "graphics_api" ? "Write it as:  graphics_api: dx11" : "Write it as:  game_engine: unity"); continue; }
            if (key == "graphics_api" && values.FirstOrDefault(v => !ApiName.IsMatch(v)) is { } bad)
                Report(ctx, node, Severity.Warning, $"'{bad}' isn't a known graphics API.", path, Line(n), "Use dx9, dx10, dx11, dx12, vulkan or opengl.");
            target.Clear();
            target.AddRange(values);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex BlockName = new(@"^[A-Za-z0-9_.-]{1,64}$");

    /// <summary>`shader_warmup:` – where a game keeps its shaders and which files tell its version. The recipe that builds on another one wins.</summary>
    private static void CollectShaderWarmup(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "shader_warmup") is not { } n) return;
        const string Example = "Write it as:\n    shader_warmup:\n      extractor: animestudio\n      game: ArknightsEndfield\n      data: Endfield_Data/StreamingAssets/VFS\n      version:\n        - Endfield_Data/StreamingAssets/VFS/*.blc\n      jobs: 8";
        if (n is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "'shader_warmup' must be a block of settings.", path, Line(n), Example); return; }
        CheckKeys(m, "shader-warmup", path, node, ctx);
        var spec = new ShaderWarmupSpec { Extractor = Scalar(m, "extractor") ?? "animestudio", Game = Scalar(m, "game") ?? "", Data = (Scalar(m, "data") ?? "").Replace('\\', '/') };
        List<string> List(string key)
        {
            if (Child(m, key) is not { } v) return [];
            if (v is YamlSequenceNode seq && seq.Children.All(c => c is YamlScalarNode)) return seq.Children.Select(c => ((YamlScalarNode)c).Value ?? "").ToList();
            Report(ctx, node, Severity.Error, $"'shader_warmup.{key}' must be a list.", path, LineOf(m, key), $"Write it as:\n      {key}:\n        - first\n        - second");
            return [];
        }
        var ok = true;
        void Fail(string msg, string key, string? hint = null) { Report(ctx, node, Severity.Error, msg, path, LineOf(m, key), hint); ok = false; }
        if (Child(m, "tiers") is not null)
        {
            spec.Tiers = List("tiers");
            if (spec.Tiers.FirstOrDefault(t => t is not ("learned" or "common")) is { } tier) Fail($"shader_warmup.tiers: '{tier}' is not a tier.", "tiers", "Tiers are 'learned' (what you played, any DirectX 11 game) and 'common' (everything the game's shaders can draw; Unity games, read with an extractor).");
            if (spec.Tiers.Count == 0) Fail("shader_warmup.tiers can't be empty.", "tiers");
        }
        // 'learned' replays what play recorded and needs nothing from the game's files; 'common' reads the game's shader assets
        if (!spec.Tiers.Contains("common"))
        {
            if (Scalar(m, "jobs") is { } lj)
            {
                if (!int.TryParse(lj, out var j) || j is < 1 or > 16) Fail("shader_warmup.jobs must be a number from 1 to 16.", "jobs");
                else spec.Jobs = j;
            }
            spec.Blocks = List("blocks");
            spec.Version = List("version");
            spec.Data = spec.Data.Trim('/');
            if (ok) ctx.Res.ShaderWarmup = spec;
            return;
        }
        if (spec.Extractor != "animestudio") Fail($"shader_warmup.extractor '{spec.Extractor}' is not known. Only 'animestudio' (Unity games) exists.", "extractor");
        if (spec.Game.Length == 0) Fail("shader_warmup needs 'game': the name the extractor knows the game by, e.g. ArknightsEndfield.", "game");
        if (spec.Data.Length == 0 || spec.Data.StartsWith('/') || spec.Data.Split('/').Contains("..")) Fail("shader_warmup.data is the folder of the game's data blocks, relative to the game's install, e.g. Endfield_Data/StreamingAssets/VFS.", "data");
        spec.Blocks = List("blocks");
        if (spec.Blocks.FirstOrDefault(b => !BlockName.IsMatch(b)) is { } bad) Fail($"shader_warmup.blocks: '{bad}' is not a block name.", "blocks", "Block names are the folder names inside the data folder, e.g. 0CE8FA57.");
        spec.Version = List("version");
        if (spec.Version.Count == 0) Fail("shader_warmup needs 'version': files whose contents change when the game updates.", "version", "For example:\n      version:\n        - Endfield_Data/StreamingAssets/VFS/*.blc");
        else if (spec.Version.FirstOrDefault(v => v.StartsWith('/') || v.Replace('\\', '/').Split('/').Contains("..")) is { } outside) Fail($"shader_warmup.version: '{outside}' must stay inside the game's folder.", "version");
        if (Scalar(m, "jobs") is { } jobs)
        {
            if (!int.TryParse(jobs, out var j) || j is < 1 or > 16) Fail("shader_warmup.jobs must be a number from 1 to 16.", "jobs");
            else spec.Jobs = j;
        }
        spec.Data = spec.Data.Trim('/');
        if (ok) ctx.Res.ShaderWarmup = spec;
    }

    private static readonly System.Text.RegularExpressions.Regex WineDllName = new(@"^[A-Za-z0-9_.-]+\.(dll|exe|drv|sys)$");

    /// <summary>`wine_dlls:` – a Wine DLL under another name for the bottles using this feature. Checked here, linked by the bottle service.</summary>
    private static void CollectWineDlls(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "wine_dlls") is not { } n) return;
        const string Example = "Write it as:\n    wine_dlls:\n      - name: nvngx.dll\n        from: \"{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll\"\n        unix: \"{engine}/lib/external/libd3dshared.dylib\"";
        if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, "'wine_dlls' must be a list.", path, Line(n), Example); return; }
        foreach (var item in seq.Children)
        {
            if (item is not YamlMappingNode m) { Report(ctx, node, Severity.Error, "Each entry under 'wine_dlls' needs a name and a from.", path, Line(item), Example); continue; }
            CheckKeys(m, "wine-dll", path, node, ctx);
            var dll = new WineDll { Name = Scalar(m, "name") ?? "", From = Scalar(m, "from") ?? "", Unix = Scalar(m, "unix"), Feature = feature };
            var line = Line(item);
            if (!WineDllName.IsMatch(dll.Name)) { Report(ctx, node, Severity.Error, $"'{dll.Name}' is not a usable DLL name.", path, line, "Give the file name Windows programs ask for, e.g.  name: nvngx.dll"); continue; }
            if (string.IsNullOrWhiteSpace(dll.From)) { Report(ctx, node, Severity.Error, $"Wine DLL '{dll.Name}' has no 'from'.", path, line, Example); continue; }
            if (ctx.Res.WineDlls.FirstOrDefault(x => string.Equals(x.Name, dll.Name, StringComparison.OrdinalIgnoreCase)) is { } other)
            {
                if (other.From != dll.From || other.Unix != dll.Unix)
                    Report(ctx, node, Severity.Error, $"Two features provide '{dll.Name}' differently ('{other.Feature}' and '{feature}').", path, line, "Use only one of them.");
                continue;
            }
            ctx.Res.WineDlls.Add(dll);
        }
    }

    private void CollectFeatureRequests(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        if (Child(root, "patches") is { } pn)
        {
            if (pn is not YamlSequenceNode ps)
                Report(ctx, node, Severity.Error, "'patches' must be a list.", path, Line(pn), "Write each patch as:   - patch: wine-mouselook");
            else
                foreach (var item in ps.Children)
                {
                    if (item is not YamlMappingNode pm || Scalar(pm, "patch") is not { Length: > 0 } name)
                    {
                        Report(ctx, node, Severity.Error, "Each patch needs a name.", path, Line(item), "Write it as:   - patch: wine-mouselook");
                        continue;
                    }
                    CheckKeys(pm, "patch-ref", path, node, ctx);
                    var child = new IncludeNode { Label = "patch: " + name, File = Path.Combine(PatchesDir, name + ".yml") };
                    node.Children.Add(child);
                    ctx.PatchRequests.Add(new PatchReq { Name = name, RequestedBy = $"feature '{feature}'", File = path, Line = Line(item), Node = child, BottleFeature = ctx.BottleFeature });
                }
        }
        if (Child(root, "swaps_engine") is { } swaps)
        {
            if (swaps is not YamlMappingNode map) Report(ctx, node, Severity.Error, "'swaps_engine' says which engine to take instead of which.", path, Line(swaps), "Write it as:\n    swaps_engine:\n      cx-wine-26.3: cx-wine-26.3-sdl");
            else
                foreach (var (from, to) in map.Children)
                    if (from is YamlScalarNode { Value: { Length: > 0 } a } && to is YamlScalarNode { Value: { Length: > 0 } b }) ctx.EngineSwaps[a] = (b, path, Line(from));
                    else Report(ctx, node, Severity.Error, "Each entry under 'swaps_engine' is an engine and the one to take instead.", path, Line(from));
        }
        foreach (var (key, list) in new[] { ("needs_engine", true), ("conflicts", false) })
            if (Child(root, key) is { } n)
            {
                if (n is not YamlSequenceNode seq) { Report(ctx, node, Severity.Error, $"'{key}' must be a list of names.", path, Line(n)); continue; }
                foreach (var c in seq.Children)
                {
                    if (c is not YamlScalarNode { Value: { Length: > 0 } v }) { Report(ctx, node, Severity.Error, $"Each entry under '{key}' is just a name.", path, Line(c)); continue; }
                    if (list) ctx.NeededCaps.Add((v, feature, path, Line(c)));
                    else ctx.Conflicts.Add((feature, v, path, Line(c)));
                }
            }
    }
}
