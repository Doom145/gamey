using Gamey.Core.Engines;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>Following <c>uses</c>: files, recipes, features with their versions, runtimes and options.</summary>
public sealed partial class RecipeResolver
{
    /// <summary>`protocol:` is the version of the recipe format (docs/protocol.md). Missing means 1; a newer one than we know is an error.</summary>
    private static void CheckProtocol(YamlMappingNode root, string path, IncludeNode node, Ctx ctx)
    {
        if (Scalar(root, "protocol") is not { } text) return;
        var line = LineOf(root, "protocol");
        if (!int.TryParse(text, out var n) || n < 1)
            Report(ctx, node, Severity.Error, $"protocol must be a whole number from 1 up, not '{text}'.", path, line, "Write it as:  protocol: 1");
        else if (n > KeyHints.CurrentProtocol)
            Report(ctx, node, Severity.Error, $"This file is written for recipe protocol {n}; this Gamey understands up to {KeyHints.CurrentProtocol}.", path, line, "Update Gamey, or use a version of the recipe written for an older protocol.");
    }

    private IncludeNode Visit(string text, string path, List<string> chain, Ctx ctx, string? expectedKind, UseRequest? use)
    {
        var node = new IncludeNode { Label = Path.GetFileNameWithoutExtension(path), File = path };
        var full = Path.GetFullPath(path);
        chain.Add(full);
        if (!ctx.Res.Files.Contains(full)) ctx.Res.Files.Add(full);
        try
        {
            if (!TryParse(text, path, node, ctx, out var root)) return node;

            var kind = Scalar(root, "kind") ?? KeyHints.Recipe;
            if (!KeyHints.Kinds.Contains(kind))
            {
                Report(ctx, node, Severity.Error, $"Unknown kind '{kind}'.", path, LineOf(root, "kind"),
                    $"Use one of: {string.Join(", ", KeyHints.Kinds)}.");
                kind = KeyHints.Recipe;
            }
            CheckProtocol(root, path, node, ctx);
            if (expectedKind is not null && kind != expectedKind)
            {
                var (file, line) = use is null ? (path, 1) : (use.FromPath, use.Line);
                Report(ctx, node, Severity.Error, $"'{node.Label}' is a {kind}, not a {expectedKind}.", file, line,
                    $"Write it as:  - {kind}: {node.Label}");
                return node;
            }
            if (chain.Count == 1) ctx.RootKind = kind;
            var place = "@" + kind;
            var isBody = kind is KeyHints.Recipe or KeyHints.Feature;

            if (Scalar(root, "name") is null)
                Report(ctx, node, Severity.Warning, $"This {kind} has no name yet.", path, 1, "Add a line like:  name: My game setup");
            CheckKeys(root, place, path, node, ctx);
            if (kind != KeyHints.Game && Scalar(root, "icon") is { } iconValue && Icons.IconSource.Describe(iconValue, path) is { } iconProblem)
                Report(ctx, node, Severity.Warning, iconProblem, path, LineOf(root, "icon"));

            var featureName = Path.GetFileNameWithoutExtension(path).Split('@')[0];   // "name@1.yml" is an older variant of "name"
            if (isBody)
            {
                if (kind == KeyHints.Feature && Scalar(root, "extends") is { } extends)
                {
                    var parts = extends.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    var baseItem = new YamlMappingNode { { "feature", parts.Length > 0 ? parts[0] : "" } };
                    if (parts.Length > 1) baseItem.Add("version", parts[1]);
                    node.Children.Add(VisitUse(baseItem, path, chain, ctx));
                }
                if (Child(root, "uses") is { } uses)
                {
                    if (uses is not YamlSequenceNode seq)
                        Report(ctx, node, Severity.Error, "'uses' must be a list.", path, Line(uses),
                            "Write each item on its own line starting with  - recipe: …  - feature: …  or  - runtime: …");
                    else
                        foreach (var item in seq.Children) node.Children.Add(VisitUse(item, path, chain, ctx));
                }
                CheckBodyDetails(root, kind == KeyHints.Feature, path, node, ctx);
            }
            switch (kind)
            {
                case KeyHints.Recipe:
                    if (Scalar(root, "engine") is { } engine) ctx.EngineChoice = (engine, path, LineOf(root, "engine"));
                    if (Scalar(root, "game_program") is { } game)
                    {
                        if (game.Contains('/') || game.Contains('\\') || !game.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                            Report(ctx, node, Severity.Error, $"'game_program' is the file name of the game's program, like Overwatch.exe, not '{game}'.", path, LineOf(root, "game_program"));
                        else ctx.GameProgram = new SourcedValue(game, path, LineOf(root, "game_program"));
                    }
                    CollectShaderWarmup(root, path, node, ctx);
                    CollectGameFacts(root, path, node, ctx);
                    CollectPlatform(root, path, node, ctx);
                    break;
                case KeyHints.Feature:
                    CollectFixInfo(root, featureName, path, node, ctx);
                    CollectFeatureRequests(root, featureName, path, node, ctx);
                    CollectTests(root, path, node, ctx);
                    CollectNatives(root, featureName, path, node, ctx);
                    CollectWineDlls(root, featureName, path, node, ctx);
                    CheckDebugTags(root, path, node, ctx);
                    break;
                case KeyHints.Runtime:
                    CheckRuntimeDetails(root, path, node, ctx);
                    break;
                case KeyHints.Lock:
                    CheckLockFile(text, path, node, ctx);
                    break;
                default:
                    ValidateDefinition(kind, text, path, node, ctx);
                    break;
            }

            foreach (var (k, v) in root.Children)
            {
                var key = ((YamlScalarNode)k).Value ?? "";
                if (MetaKeys.Contains(key) || !KeyHints.Allowed[place].Contains(key)) continue;
                Flatten(v, key, path, ctx, node);
            }

            if (kind == KeyHints.Feature && use is not null && ctx.VisitedFeatures.TryGetValue(featureName, out var applied))
                ApplyOptions(root, path, node, ctx, use, applied);
        }
        finally { chain.RemoveAt(chain.Count - 1); }
        return node;
    }

    private bool TryParse(string text, string path, IncludeNode node, Ctx ctx, out YamlMappingNode root)
    {
        root = null!;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(text));
            if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode m)
            {
                Report(ctx, node, Severity.Error, "This file is empty or isn't a list of settings.", path, 1, "Start with:  name: My recipe");
                return false;
            }
            root = m;
            return true;
        }
        catch (YamlException ex)
        {
            Report(ctx, node, Severity.Error, $"The file can't be read: {ex.Message}", path, (int)ex.Start.Line,
                "Check the spaces at the start of the line – YAML needs consistent indentation (spaces, not tabs).");
            return false;
        }
    }

    private IncludeNode VisitUse(YamlNode item, string fromPath, List<string> chain, Ctx ctx)
    {
        var line = Line(item);
        var node = new IncludeNode { Label = "(unclear)" };
        if (item is not YamlMappingNode m)
        {
            Report(ctx, node, Severity.Error, "Each item under 'uses' needs to say whether it is a recipe, a feature or a runtime.", fromPath, line,
                "Write it as:   - recipe: overwatch-base   or   - feature: metal   or   - runtime: d3dmetal");
            return node;
        }
        CheckKeys(m, "uses", fromPath, node, ctx);

        var recipe = Scalar(m, "recipe");
        var runtime = Scalar(m, "runtime");
        var feature = Scalar(m, "feature");
        if (new[] { recipe, runtime, feature }.Count(x => x is not null) != 1)
        {
            Report(ctx, node, Severity.Error, "Each item under 'uses' needs exactly one of 'recipe:', 'feature:' or 'runtime:'.", fromPath, line);
            return node;
        }
        if (recipe is not null) return UseRecipe(recipe, fromPath, line, chain, ctx);
        if (feature is not null) return UseFeature(feature, m, fromPath, line, chain, ctx);
        return UseRuntime(runtime!, m, fromPath, line, ctx);
    }

    private IncludeNode UseRecipe(string name, string fromPath, int line, List<string> chain, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var target = Path.GetFullPath(Path.Combine(_root, name + ".yml"));
        if (chain.Contains(target))
        {
            var loop = string.Join(" → ", chain.Concat([target]).Select(Path.GetFileNameWithoutExtension));
            Report(ctx, node, Severity.Error, $"These recipes use each other in a loop: {loop}", fromPath, line, "Remove one of the 'uses' lines so the chain ends.");
            return node;
        }
        if (!File.Exists(target))
        {
            var known = Names(_root);
            Report(ctx, node, Severity.Error, $"There is no recipe called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available recipes: {Join(known)}");
            return node;
        }
        if (!ctx.VisitedRecipes.Add(target)) { node.File = target; node.Note = "already included"; return node; }
        var child = Visit(File.ReadAllText(target), target, chain, ctx, KeyHints.Recipe, new UseRequest([], fromPath, line));
        child.Label = name;
        return child;
    }

    private IncludeNode UseFeature(string name, YamlMappingNode m, string fromPath, int line, List<string> chain, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var options = ParseOptions(m, name, node, fromPath, ctx);
        foreach (var o in options.Where(o => ctx.WithoutOptions.Contains($"{name}:{o}")).ToList())
        {
            ctx.WithoutOptionsSeen.Add($"{name}:{o}");
            options.Remove(o);
        }
        var asked = Scalar(m, "version");
        if (!VersionRange.TryParse(asked, out var range))
        {
            Report(ctx, node, Severity.Error, $"'{asked}' isn't a version range for feature {name}.", fromPath, line,
                "Write ^1 (any 1.x), ^1.2 (1.2 or newer 1.x), 1.2 (exactly) or leave it out for the newest.");
            return node;
        }
        var have = AvailableVersions(name);
        var target = Path.GetFullPath(Path.Combine(FeaturesDir, name + ".yml"));
        if (have.Count > 0)
        {
            var fits = have.Where(h => range.Allows(h.Version)).OrderByDescending(h => h.Version).ToList();
            if (fits.Count == 0)
            {
                Report(ctx, node, Severity.Error, $"Feature {name} has no version that fits {range}.", fromPath, line,
                    $"Available versions: {string.Join(", ", have.Select(h => h.Version).OrderBy(v => v))}");
                return node;
            }
            (FixVersion Version, string Path) chosen;
            if (ctx.LockedVersions?.TryGetValue(name, out var locked) == true)
            {
                if (have.FirstOrDefault(h => h.Version == locked) is not { Path: not null } lockedFile)
                {
                    Report(ctx, node, Severity.Error, $"Feature {name} is locked at {locked}, but there is no file for that version.", fromPath, line,
                        $"Available versions: {string.Join(", ", have.Select(h => h.Version).OrderBy(v => v))}. Keep the old file as features/{name}@{locked}.yml, or move the lock:  gamey recipe bump <setup> {name}");
                    return node;
                }
                if (!range.Allows(locked))
                {
                    Report(ctx, node, Severity.Error, $"Feature {name} is locked at {locked}, which is outside the recipe's {range}.", fromPath, line,
                        "Change the 'version:' line of the recipe, or lock another version:  gamey recipe bump <setup> " + name);
                    return node;
                }
                chosen = lockedFile;
            }
            else chosen = ctx.Narrowed.TryGetValue(name, out var narrow) && fits.FirstOrDefault(f => f.Version == narrow) is { Path: not null } common ? common : fits[0];
            if (ctx.UsedFeatureVersions.TryGetValue(name, out var used))
            {
                used.Ranges.Add(range);
                if (used.Version != chosen.Version)
                {
                    if (range.Allows(used.Version)) chosen = fits.First(f => f.Version == used.Version);
                    else if (ctx.MayNarrow && ctx.LockedVersions?.ContainsKey(name) != true
                             && fits.FirstOrDefault(f => used.Ranges.All(r => r.Allows(f.Version))) is { Path: not null } all)
                    {
                        ctx.NarrowNext[name] = all.Version;   // an earlier request chose too new a version: resolve again with this one
                        return node;
                    }
                    else
                    {
                        var earlier = string.Join(" and as ", used.Ranges.Take(used.Ranges.Count - 1).Distinct());
                        Report(ctx, node, Severity.Error, $"Feature {name} is asked for as {earlier} and as {range}, which no single version fits ({used.Version} was chosen first).", fromPath, line,
                            "A setup uses one version of a feature; make the 'version:' lines agree.");
                        return node;
                    }
                }
            }
            else ctx.UsedFeatureVersions[name] = (chosen.Version, [range]);
            target = chosen.Path;
        }
        if (chain.Contains(target))
        {
            var loop = string.Join(" → ", chain.Concat([target]).Select(Path.GetFileNameWithoutExtension));
            Report(ctx, node, Severity.Error, $"These features use each other in a loop: {loop}", fromPath, line, "Remove one of the 'uses' lines so the chain ends.");
            return node;
        }
        if (!File.Exists(target))
        {
            var known = FeatureNames();
            Report(ctx, node, Severity.Error, $"There is no feature called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available features: {Join(known)}");
            return node;
        }

        var use = new UseRequest(options, fromPath, line);
        var fu = ctx.Res.Features.FirstOrDefault(f => f.Name == name);
        if (fu is null) ctx.Res.Features.Add(fu = new FeatureUse { Name = name });
        foreach (var o in options) if (!fu.Options.Contains(o)) fu.Options.Add(o);

        if (ctx.VisitedFeatures.TryGetValue(name, out var applied))
        {
            // Already included once: only switch on any extra options.
            node.File = target; node.Note = "already included";
            var again = new YamlStream();
            again.Load(new StringReader(File.ReadAllText(target)));
            if (again.Documents[0].RootNode is YamlMappingNode r) ApplyOptions(r, target, node, ctx, use, applied);
            return node;
        }
        ctx.VisitedFeatures[name] = new HashSet<string>();
        var child = Visit(File.ReadAllText(target), target, chain, ctx, KeyHints.Feature, use);
        child.Label = options.Count > 0 ? $"{name}  [{string.Join(", ", options)}]" : name;
        return child;
    }

    /// <summary>The versions a feature exists in: the current file and every "name@version.yml" next to it.</summary>
    public List<(FixVersion Version, string Path)> AvailableVersions(string name)
    {
        var all = new List<(FixVersion, string)>();
        var current = Path.GetFullPath(Path.Combine(FeaturesDir, name + ".yml"));
        if (File.Exists(current))
            all.Add((LoadMapping(current) is { } cur && FixVersion.TryParse(Scalar(cur, "version"), out var v) ? v : 1, current));
        if (Directory.Exists(FeaturesDir))
            foreach (var f in Directory.EnumerateFiles(FeaturesDir, name + "@*.yml"))
                if (FixVersion.TryParse(Path.GetFileNameWithoutExtension(f)[(name.Length + 1)..], out var o)) all.Add((o, Path.GetFullPath(f)));
        return all;
    }

    private IncludeNode UseRuntime(string name, YamlMappingNode m, string fromPath, int line, Ctx ctx)
    {
        var node = new IncludeNode { Label = name };
        var version = Scalar(m, "version");
        if (string.IsNullOrWhiteSpace(version))
        {
            Report(ctx, node, Severity.Error, $"'{name}' needs a version.", fromPath, line, "Add a line like:  version: \"3.0\"");
            return node;
        }
        var options = ParseOptions(m, name, node, fromPath, ctx);

        var file = Path.Combine(RuntimesDir, name + ".yml");
        node.Label = $"{name} {version}";
        if (!File.Exists(file))
        {
            var known = Names(RuntimesDir);
            Report(ctx, node, Severity.Warning, $"There is no runtime called '{name}'.", fromPath, line,
                (KeyHints.Suggest(name, known) is { } s ? $"Did you mean '{s}'? " : "") + $"Available runtimes: {Join(known)}");
            return node;
        }

        YamlMappingNode? doc;
        try
        {
            var stream = new YamlStream();
            stream.Load(new StringReader(File.ReadAllText(file)));
            doc = stream.Documents[0].RootNode as YamlMappingNode;
        }
        catch (Exception ex)
        {
            Report(ctx, node, Severity.Error, $"The runtime file for '{name}' can't be read: {ex.Message}", file, 1);
            return node;
        }

        var versions = doc is null ? null : Child(doc, "versions") as YamlMappingNode;
        var verNode = versions is null ? null : Child(versions, version!) as YamlMappingNode;
        if (verNode is null)
        {
            var known = versions is null ? "none" : string.Join(", ", versions.Children.Keys.Select(k => ((YamlScalarNode)k).Value));
            Report(ctx, node, Severity.Error, $"{name} has no version '{version}'.", fromPath, line, $"Available versions: {known}");
            return node;
        }

        var defined = Child(verNode, "options") as YamlMappingNode;
        foreach (var opt in options)
        {
            if (defined is null || Child(defined, opt) is not YamlMappingNode om)
            {
                var names = defined is null ? [] : defined.Children.Keys.Select(k => ((YamlScalarNode)k).Value ?? "").ToArray();
                Report(ctx, node, Severity.Error, $"'{opt}' is not an option of {name} {version}.", fromPath, line,
                    (KeyHints.Suggest(opt, names) is { } s ? $"Did you mean '{s}'? " : "") + $"Choose from: {string.Join(", ", names)}");
                continue;
            }
            var src = $"{file}#{opt}";
            if (Child(om, "environment") is YamlMappingNode env)
                foreach (var (ek, ev) in env.Children) Flatten(ev, $"environment.{((YamlScalarNode)ek).Value}", src, ctx, node);
            if (Child(om, "dlls") is { } dlls) Flatten(dlls, $"runtime.{name}.dlls", src, ctx, node);
        }

        node.Note = options.Count > 0 ? $"options: {string.Join(", ", options)}" : null;
        node.File = file;
        var fullRuntimeFile = Path.GetFullPath(file);
        if (!ctx.Res.Files.Contains(fullRuntimeFile)) ctx.Res.Files.Add(fullRuntimeFile);
        if (!ctx.Res.Runtimes.Any(r => r.Name == name && r.Version == version && r.Options.SequenceEqual(options)))
            ctx.Res.Runtimes.Add(new RuntimeUse { Name = name, Version = version!, Options = options });
        Set(ctx, new EffectiveEntry($"runtimes.{name}",
            [new SourcedValue(options.Count > 0 ? $"{version} ({string.Join(", ", options)})" : version!, fromPath, line)], false));
        return node;
    }

    private List<string> ParseOptions(YamlMappingNode m, string name, IncludeNode node, string fromPath, Ctx ctx)
    {
        var options = new List<string>();
        if (Child(m, "options") is not { } on) return options;
        if (on is YamlSequenceNode os)
            foreach (var c in os.Children)
            {
                if (c is YamlScalarNode { Value: { Length: > 0 } t }) options.Add(t);
                else Report(ctx, node, Severity.Error, "Each option is just a name.", fromPath, Line(c), "Example:\n    options:\n      - slim");
            }
        else Report(ctx, node, Severity.Error, "'options' must be a list.", fromPath, Line(on), "Write each option on its own line starting with  - ");
        return options;
    }

    /// <summary>Switches on the chosen options of a feature (each adds environment, DLL overrides, registry values, launch flags).</summary>
    private void ApplyOptions(YamlMappingNode root, string path, IncludeNode node, Ctx ctx, UseRequest use, HashSet<string> applied)
    {
        var defined = Child(root, "options") as YamlMappingNode;
        foreach (var opt in use.Options)
        {
            if (!applied.Add(opt)) continue;
            if (defined is null || Child(defined, opt) is not YamlMappingNode om)
            {
                var names = defined is null ? [] : defined.Children.Keys.Select(k => ((YamlScalarNode)k).Value ?? "").ToArray();
                Report(ctx, node, Severity.Error, $"'{opt}' is not an option of the feature '{Path.GetFileNameWithoutExtension(path)}'.", use.FromPath, use.Line,
                    (KeyHints.Suggest(opt, names) is { } s ? $"Did you mean '{s}'? " : "") + (names.Length == 0 ? "This feature has no options." : $"Choose from: {string.Join(", ", names)}"));
                continue;
            }
            var src = $"{path}#{opt}";
            foreach (var key in new[] { "environment", "dll_overrides", "registry", "launch" })
                if (Child(om, key) is { } v) Flatten(v, key, src, ctx, node);
            var feature = Path.GetFileNameWithoutExtension(path);
            if (Child(om, "scope") is { } sn && FixScope.Parse(sn, []) is { } scope)
                ctx.Scoped.Add(new ScopeUse($"option {feature}:{opt}", $"{feature}:{opt}", scope, path, Line(sn)));
        }
    }
}
