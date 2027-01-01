using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>What is looked at once everything is merged: scopes, the shader warm-up, the lock, <c>{game_program}</c>.</summary>
public sealed partial class RecipeResolver
{
    /// <summary>The versions a setup's lock names, so the same recipe always gives the same features: null when there is no lock to follow.</summary>
    private IReadOnlyDictionary<string, FixVersion>? LockedFor(string rootPath)
    {
        if (Locked is not null) return Locked;
        if (IgnoreLock) return null;
        var full = Path.GetFullPath(rootPath);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)) return null;
        var lockPath = RecipeLock.PathFor(_root, Path.GetFileNameWithoutExtension(full));
        if (!File.Exists(lockPath) || RecipeLock.Read(File.ReadAllText(lockPath), out _) is not { } file) return null;
        return file.Snapshot.Features.ToDictionary(kv => kv.Key, kv => kv.Value.Version);
    }

    /// <summary>Warns when a feature, an option or a patch is for another game, engine, DirectX version or sync mode than the recipe's.</summary>
    private static void CheckScopes(Ctx ctx)
    {
        var res = ctx.Res;
        var facts = new FixScope.RecipeFacts(res.GameProgram, res.GameEngine, res.GraphicsApi,
            ctx.Merged.TryGetValue("wine.sync", out var sync) ? sync.Last.Text : null, res.Platform);
        var warned = new HashSet<string>();
        // features and options first, so a patch isn't reported again when the feature that brought it already was
        foreach (var use in ctx.Scoped.OrderBy(u => u.What.StartsWith("patch ") ? 1 : 0))
        {
            if (use.What.StartsWith("patch ") && warned.Contains(use.Feature)) continue;
            if (use.What.StartsWith("feature ") && !use.Scope.Fits(res.Platform)) { warned.Add(use.Feature); continue; }   // an error already, from CheckPlatform
            if (!use.What.StartsWith("feature ") && res.IsMacOS && use.Scope.Of("platform").Count == 0) continue;   // an option says only what differs from its feature
            if (use.Scope.Mismatch(facts) is not { } why) continue;
            warned.Add(use.Feature);
            Report(ctx, res.Tree, Severity.Warning, $"{char.ToUpperInvariant(use.What[0])}{use.What[1..]} may not fit this game: {why}.", use.File, use.Line,
                "Leave it out if the game doesn't need it. If it does work here, widen its scope (and say so in its description).");
        }
    }

    /// <summary>
    /// The shader-warmup feature records what the game draws; the recipe's shader_warmup block says how to prepare it. With the
    /// feature and no block the warm-up uses what was recorded in play only (the 'learned' tier), which works for any DirectX 11 game.
    /// </summary>
    private static void CheckShaderWarmupFeature(string rootPath, Ctx ctx)
    {
        var res = ctx.Res;
        var hasFeature = res.Features.Any(f => f.Name == ShaderWarmupFeature);
        if (hasFeature && res.ShaderWarmup is null && res.GameProgram is not null)
            res.ShaderWarmup = new ShaderWarmupSpec { Extractor = "", Tiers = ["learned"] };
        else if (!hasFeature && res.ShaderWarmup is not null)
            Report(ctx, res.Tree, Severity.Warning, "There is a shader_warmup block, but the shader-warmup feature isn't used, so nothing is recorded to prepare.", rootPath, 1,
                "Add to 'uses':  - feature: shader-warmup");
    }

    /// <summary>
    /// A setup with a lock (recipes/locks/&lt;setup&gt;.yml) says when shared features, patches, runtimes or the engine changed
    /// since it was tested. A bottle's own features and debug tags don't count: the lock is compared with the setup alone.
    /// </summary>
    private void CheckLock(string rootText, string rootPath, bool plain, Ctx ctx)
    {
        var full = Path.GetFullPath(rootPath);
        if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_root).TrimEnd(Path.DirectorySeparatorChar), StringComparison.Ordinal)) return;
        var name = Path.GetFileNameWithoutExtension(full);
        var lockPath = RecipeLock.PathFor(_root, name);
        if (!File.Exists(lockPath) || ctx.Res.HasErrors) return;
        if (!plain)
        {
            var basis = Resolve(rootText, rootPath);
            ctx.Res.LockTested = basis.LockTested;
            ctx.Res.UntestedChanges.AddRange(basis.UntestedChanges);
            foreach (var d in basis.Diagnostics.Where(d => d.Message.StartsWith(LockWarningStart))) ctx.Res.Diagnostics.Add(d);
            return;
        }
        if (RecipeLock.Read(File.ReadAllText(lockPath), out var problem) is not { } locked)
        {
            Report(ctx, ctx.Res.Tree, Severity.Warning, $"{name}'s lock can't be read: {problem}", lockPath, 1, $"Write it again:  gamey recipe lock {name}");
            return;
        }
        ctx.Res.LockTested = locked.Tested;
        var changes = RecipeLock.Compare(locked.Snapshot, RecipeLock.Take(ctx.Res)).Select(c => c.Change).ToList();
        if (changes.Count == 0) return;
        ctx.Res.UntestedChanges.AddRange(changes);
        var shown = string.Join("; ", changes.Take(6)) + (changes.Count > 6 ? $"; and {changes.Count - 6} more" : "");
        Report(ctx, ctx.Res.Tree, Severity.Warning, $"{LockWarningStart} {name} was tested ({locked.Tested}): {shown}.", rootPath, 1,
            $"Shared features changed for another game can change this one. Play-test {name}, then:  gamey recipe lock {name} --note \"what you tested\"");
    }

    public const string LockWarningStart = "Changed since";

    /// <summary>A lock file opened on its own: compares it with what its setup resolves to now, line by line.</summary>
    private void CheckLockFile(string text, string path, IncludeNode node, Ctx ctx)
    {
        if (RecipeLock.Read(text, out var problem) is not { } locked) { Report(ctx, node, Severity.Error, problem!, path, 1, "Write it again:  gamey recipe lock <setup>"); return; }
        var recipePath = Path.Combine(_root, locked.Recipe + ".yml");
        if (!File.Exists(recipePath)) { Report(ctx, node, Severity.Error, $"There is no setup called '{locked.Recipe}'.", path, 1, "Delete this lock, or lock the setup again under its new name."); return; }
        if (Path.GetFileNameWithoutExtension(path) != locked.Recipe)
            Report(ctx, node, Severity.Warning, $"This lock is for '{locked.Recipe}', so its file should be called {locked.Recipe}.yml.", path, 1);
        var r = new RecipeResolver(_root).Resolve(File.ReadAllText(recipePath), recipePath);
        if (r.HasErrors) { Report(ctx, node, Severity.Warning, $"'{locked.Recipe}' has errors, so it can't be compared with this lock.", path, 1); return; }
        foreach (var (key, change) in RecipeLock.Compare(locked.Snapshot, RecipeLock.Take(r)))
            Report(ctx, node, Severity.Warning, $"{LockWarningStart} it was tested: {change}.", path, locked.Lines.GetValueOrDefault(key, 1),
                $"Play-test {locked.Recipe}, then:  gamey recipe lock {locked.Recipe}");
    }

    /// <summary>`version:` and `scope:` of a feature, its options' scopes, and its body for locks.</summary>
    private static void CollectFixInfo(YamlMappingNode root, string feature, string path, IncludeNode node, Ctx ctx)
    {
        FixVersion? version = null;
        if (Child(root, "version") is { } vn)
        {
            if (vn is YamlScalarNode { Value: { } vt } && FixVersion.TryParse(vt, out var v)) version = v;
            else Report(ctx, node, Severity.Error, "'version' is a number like 1 or 1.2 (major.minor, from 1 up).", path, Line(vn), "Write it as:  version: 1.0");
        }
        // A missing version or scope isn't reported here (small features of one's own don't need them); the shipped recipes
        // must have both, which RecipeStyleTests checks.

        FixScope? scope = null;
        var problems = new List<(string Message, int Line)>();
        if (Child(root, "scope") is { } sn) scope = FixScope.Parse(sn, problems);

        if (scope?.Of("platform").Contains(Platforms.MacOS) == true) NeedsMacOSProtocol(root, "scope: platform: macos", path, LineOf(root, "scope"), node, ctx);
        var info = new FixInfo { Name = feature, File = path, Version = version, Scope = scope, Body = RecipeLock.Canonical(root, RecipeLock.FeatureWordsOnly) };
        if (Child(root, "options") is YamlMappingNode opts)
            foreach (var (k, o) in opts.Children)
            {
                if (k is not YamlScalarNode { Value: { } name } || o is not YamlMappingNode om) continue;
                info.OptionBodies[name] = RecipeLock.Canonical(om, new HashSet<string> { "scope" });
                if (Child(om, "scope") is { } os && FixScope.Parse(os, problems) is { } optScope) info.OptionScopes[name] = optScope;
            }
        foreach (var (msg, line) in problems) Report(ctx, node, Severity.Warning, msg, path, line);
        ctx.Res.FixInfo["feature:" + feature] = info;
        if (scope is not null) ctx.Scoped.Add(new ScopeUse($"feature {feature}", feature, scope, path, LineOf(root, "scope")));
    }

    public const string GameProgramWord = "{game_program}";

    /// <summary>
    /// `{game_program}`: the recipe's `game_program` (e.g. Overwatch.exe), so generic features (Game Mode, mouselook…)
    /// name the game without knowing it. Filled in here, so the bottle's settings and the engine stay plain values.
    /// </summary>
    private static void ExpandGameProgram(Ctx ctx)
    {
        if (ctx.GameProgram is { } game)
        {
            ctx.Res.GameProgram = game.Text;
            Set(ctx, new EffectiveEntry("game_program", [game], false));
        }
        foreach (var key in ctx.Order.ToList())
        {
            var e = ctx.Merged[key];
            if (!e.Values.Any(v => v.Text.Contains(GameProgramWord))) continue;
            if (ctx.GameProgram is null)
            {
                if (ctx.RootKind != KeyHints.Recipe) continue;   // a feature on its own: the recipe that uses it fills it in
                var v = e.Values.First(v => v.Text.Contains(GameProgramWord));
                Report(ctx, ctx.Res.Tree, Severity.Error, $"'{key}' uses {GameProgramWord}, but the recipe doesn't say which program is the game.", v.File, v.Line,
                    "Add a line to the game's recipe like:  game_program: Overwatch.exe");
                continue;
            }
            ctx.Merged[key] = e with { Values = e.Values.Select(v => v with { Text = v.Text.Replace(GameProgramWord, ctx.GameProgram.Text) }).ToList() };
        }
    }
}
