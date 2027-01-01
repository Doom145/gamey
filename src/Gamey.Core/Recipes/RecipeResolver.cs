using Gamey.Core.Engines;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>
/// Resolves a recipe: follows <c>uses</c> depth-first (recipes, features, runtimes), merges (later/child wins;
/// <c>scripts</c>, <c>setup</c> and <c>launch.arguments</c> lists append, other lists replace), records where each
/// value came from, collects the engine and the ordered source patches the chosen features need.
/// The root document may be an unsaved editor buffer; everything it uses is read from disk.
/// Folders under the recipes root: runtimes/, features/, patches/, engines/.
/// </summary>
public sealed partial class RecipeResolver
{
    private static readonly string[] MetaKeys = ["name", "description", "author", "kind", "platform", "store", "uses", "engine", "game_program", "shader_warmup", "patches", "options", "needs_engine", "swaps_engine", "conflicts", "icon", "icon_sha256", "wip", "free", "installs", "tests", "native", "wine_dlls", "debug",
        "version", "scope", "game_engine", "graphics_api", "recipe", "tested", "note", "runtimes", "features"];
    private readonly string _root;

    public RecipeResolver(string recipesRoot) => _root = recipesRoot;

    /// <summary>
    /// The feature versions to use, overriding the setup's lock (for `recipe bump` and `recipe impact`, which ask what other
    /// versions would give). Without it, a setup with a lock in recipes/locks/ gets exactly the versions the lock names.
    /// </summary>
    public IReadOnlyDictionary<string, FixVersion>? Locked { get; init; }

    /// <summary>Ignore the setup's lock and take the newest version each recipe's range allows ("what would an update give?").</summary>
    public bool IgnoreLock { get; init; }

    private string RuntimesDir => Path.Combine(_root, "runtimes");
    private string FeaturesDir => Path.Combine(_root, "features");
    private string PatchesDir => Path.Combine(_root, "patches");
    private string EnginesDir => Path.Combine(_root, "engines");

    private sealed record UseRequest(IReadOnlyList<string> Options, string FromPath, int Line);

    private sealed class PatchReq
    {
        public required string Name { get; init; }
        public required string RequestedBy { get; init; }
        public required string File { get; init; }
        public required int Line { get; init; }
        public required IncludeNode Node { get; init; }
        /// <summary>The feature that asked for it, when that feature was switched on for one bottle (extra_features).</summary>
        public string? BottleFeature { get; init; }
    }

    private sealed class Ctx
    {
        public required ResolveResult Res { get; init; }
        public Dictionary<string, EffectiveEntry> Merged { get; } = new();
        public List<string> Order { get; } = new();
        public List<PatchReq> PatchRequests { get; } = new();
        public Dictionary<string, HashSet<string>> VisitedFeatures { get; } = new();
        public IReadOnlyDictionary<string, FixVersion>? LockedVersions { get; init; }
        /// <summary>Every range a feature was asked for with, and the version chosen for it.</summary>
        public Dictionary<string, (FixVersion Version, List<VersionRange> Ranges)> UsedFeatureVersions { get; } = new();
        /// <summary>Versions to choose up front, learned from a run where a later range ruled out the first choice.</summary>
        public IReadOnlyDictionary<string, FixVersion> Narrowed { get; init; } = new Dictionary<string, FixVersion>();
        /// <summary>Found in this run: a version every range of a feature allows, where the first choice didn't fit them all.</summary>
        public Dictionary<string, FixVersion> NarrowNext { get; } = new();
        public bool MayNarrow { get; init; } = true;
        public HashSet<string> VisitedRecipes { get; } = new();
        public string RootKind { get; set; } = KeyHints.Recipe;
        public (string Name, string File, int Line)? EngineChoice { get; set; }
        /// <summary>Engines a feature takes instead of the recipe's own: a variant of it with something more built in.</summary>
        public Dictionary<string, (string Engine, string File, int Line)> EngineSwaps { get; } = new();
        public SourcedValue? GameProgram { get; set; }
        public SourcedValue? Platform { get; set; }
        public (StoreUse Use, string File, int Line)? Store { get; set; }
        /// <summary>"feature:option" switched off for one run (gamey start --try -feature:option), and the ones that were found.</summary>
        public HashSet<string> WithoutOptions { get; init; } = new();
        public HashSet<string> WithoutOptionsSeen { get; } = new();
        /// <summary>Set while a bottle's own feature (extra_features) is being visited.</summary>
        public string? BottleFeature { get; set; }
        public List<(string Cap, string Feature, string File, int Line)> NeededCaps { get; } = new();
        public List<(string A, string B, string File, int Line)> Conflicts { get; } = new();
        /// <summary>Scopes of the features, options and patches in use, checked against the recipe at the end.</summary>
        public List<ScopeUse> Scoped { get; } = new();
    }

    /// <summary>A scope to check: what it belongs to ("feature tenprotect-compat"), the feature that brought it, and where it is written.</summary>
    private sealed record ScopeUse(string What, string Feature, FixScope Scope, string File, int Line);

    public const string ShaderWarmupFeature = "shader-warmup";

    public ResolveResult Resolve(string rootText, string rootPath) => Resolve(rootText, rootPath, []);

    /// <summary>
    /// Resolves a recipe plus features one bottle switched on for itself (bottle.yml: extra_features). They are applied
    /// after the recipe, exactly like a last entry under its 'uses', so they win over it and touch no other bottle.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures) =>
        Resolve(rootText, rootPath, extraFeatures, []);

    /// <summary>
    /// As above, plus debug tags ("feature:tag" or a unique "tag"). They are applied last, so they win. A tag whose
    /// feature the recipe doesn't use brings that feature in (with its native libraries), so a tag works in any bottle.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures, IReadOnlyList<string> debugTags) =>
        Resolve(rootText, rootPath, extraFeatures, debugTags, []);

    /// <summary>
    /// As above, minus options ("feature:option") wherever the recipe or the bottle switches them on: for trying a run
    /// without one (gamey start --try -feature:option). Naming an option that isn't on is an error.
    /// </summary>
    public ResolveResult Resolve(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures, IReadOnlyList<string> debugTags,
        IReadOnlyCollection<string> withoutOptions)
    {
        // A feature asked for with several ranges gets the newest version all of them allow. Requests are met in 'uses'
        // order, so when a later range rules out what an earlier one chose, resolve again with the common version chosen
        // up front. Nested features could in theory keep changing which ranges are seen, so after a few rounds the
        // conflict is reported as an error instead.
        var narrowed = new Dictionary<string, FixVersion>();
        for (var round = 0; round < 8; round++)
        {
            var (res, next) = ResolveOnce(rootText, rootPath, extraFeatures, debugTags, withoutOptions, narrowed, mayNarrow: true);
            if (next.Count == 0) return res;
            foreach (var (k, v) in next) narrowed[k] = v;
        }
        return ResolveOnce(rootText, rootPath, extraFeatures, debugTags, withoutOptions, narrowed, mayNarrow: false).Item1;
    }

    /// <summary>
    /// Resolves the recipe file called <paramref name="name"/> (without .yml), or null when there is none. Problems inside it
    /// are in the result (<see cref="ResolveResult.HasErrors"/>); what to say about either is up to the caller.
    /// </summary>
    public ResolveResult? ResolveSetup(string name, IReadOnlyList<FeatureUse>? extraFeatures = null, IReadOnlyList<string>? debugTags = null,
        IReadOnlyCollection<string>? withoutOptions = null)
    {
        var file = Path.Combine(_root, name + ".yml");
        return File.Exists(file) ? Resolve(File.ReadAllText(file), file, extraFeatures ?? [], debugTags ?? [], withoutOptions ?? []) : null;
    }

    private (ResolveResult, IReadOnlyDictionary<string, FixVersion>) ResolveOnce(string rootText, string rootPath, IReadOnlyList<FeatureUse> extraFeatures,
        IReadOnlyList<string> debugTags, IReadOnlyCollection<string> withoutOptions, IReadOnlyDictionary<string, FixVersion> narrowed, bool mayNarrow)
    {
        var ctx = new Ctx { Res = new ResolveResult(), WithoutOptions = withoutOptions.ToHashSet(), LockedVersions = LockedFor(rootPath), Narrowed = narrowed, MayNarrow = mayNarrow };
        ctx.Res.Tree = Visit(rootText, rootPath, new List<string>(), ctx, null, null);
        foreach (var extra in extraFeatures)
        {
            var item = new YamlMappingNode { { "feature", extra.Name } };
            if (extra.Options.Count > 0) item.Add("options", new YamlSequenceNode(extra.Options.Select(o => new YamlScalarNode(o))));
            ctx.BottleFeature = extra.Name;
            var child = VisitUse(item, BottleFeaturesLabel, [Path.GetFullPath(rootPath)], ctx);
            ctx.BottleFeature = null;
            child.Note = "this bottle only";
            ctx.Res.Tree.Children.Add(child);
        }
        if (debugTags.Count > 0) ApplyDebugTags(debugTags, rootPath, ctx);
        foreach (var missing in ctx.WithoutOptions.Except(ctx.WithoutOptionsSeen).Order())
            Report(ctx, ctx.Res.Tree, Severity.Error, $"The option '{missing}' isn't switched on in this bottle, so it can't be left out.", null, 1,
                "See which features and options are on:  gamey bottle show <bottle>");
        Finish(ctx, ctx.Res.Tree);
        ExpandGameProgram(ctx);
        if (ctx.RootKind == KeyHints.Recipe)
        {
            CheckPlatform(rootPath, ctx);
            CheckScopes(ctx);
            CheckShaderWarmupFeature(rootPath, ctx);
        }
        foreach (var k in ctx.Order) ctx.Res.Effective.Add(ctx.Merged[k]);
        if (ctx.NarrowNext.Count > 0) return (ctx.Res, ctx.NarrowNext);   // resolved again with these; checks would only repeat
        if (ctx.RootKind == KeyHints.Recipe) CheckLock(rootText, rootPath, extraFeatures.Count == 0 && debugTags.Count == 0 && withoutOptions.Count == 0, ctx);
        return (ctx.Res, ctx.NarrowNext);
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>Feature names; an older variant "name@1.yml" is the same feature, not another one.</summary>
    private string[] FeatureNames() => Names(FeaturesDir).Where(n => !n.Contains('@')).ToArray();

    private static string[] Names(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.yml").Select(f => Path.GetFileNameWithoutExtension(f)!).Order().ToArray() : [];

    private static string Join(string[] names) => names.Length == 0 ? "none" : string.Join(", ", names);

    private static YamlNode? Child(YamlMappingNode m, string key) =>
        m.Children.TryGetValue(new YamlScalarNode(key), out var n) ? n : null;

    private static string? Scalar(YamlMappingNode m, string key) => (Child(m, key) as YamlScalarNode)?.Value;

    private static int LineOf(YamlMappingNode m, string key) => Child(m, key) is { } n ? Line(n) : 1;

    private static int Line(YamlNode n) => (int)n.Start.Line;

    private static void Report(Ctx ctx, IncludeNode node, Severity sev, string msg, string? file, int line, string? hint = null)
    {
        ctx.Res.Diagnostics.Add(new Diagnostic(sev, msg, file, line, hint));
        if (node.Problem is null || sev > node.Problem) node.Problem = sev;
    }
}
