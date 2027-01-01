using System.Text;
using System.Text.RegularExpressions;
using Gamey.Core.Engines;
using Gamey.Core.Recipes;

namespace Gamey.Core.Language;

/// <summary>
/// What an editor asks about a recipe file: its problems (from <see cref="RecipeResolver"/>, the same checks as
/// `gamey recipe inspect`), completion, hover text, go-to and "used by", and short notes after lines.
/// The vocabulary comes from <see cref="KeyHints"/> and the recipes folder (<see cref="RecipeWorkspace"/>), so the
/// editor knows exactly what Gamey knows. Lines and columns count from 0.
/// </summary>
public sealed class RecipeLanguageService(RecipeWorkspace workspace)
{
    public RecipeWorkspace Workspace => workspace;

    // ------------------------------------------------------------------ diagnostics

    /// <summary>The resolver's diagnostics for the open file (unsaved text), on its lines, with quick fixes where the hint names one.</summary>
    public IReadOnlyList<EditorDiagnostic> Diagnose(string path, string text)
    {
        var full = Path.GetFullPath(path);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        ResolveResult r;
        try { r = new RecipeResolver(workspace.Root).Resolve(text, full); }
        catch (Exception ex) { return [new EditorDiagnostic(Severity.Error, "Gamey couldn't check this file: " + ex.Message, 0, 0, -1, "gamey")]; }

        var list = new List<EditorDiagnostic>();
        foreach (var d in r.Diagnostics.Distinct())
        {
            var here = d.File is null || string.Equals(Path.GetFullPath(d.File), full, StringComparison.Ordinal);
            if (!here)
            {
                // a problem in a file this one uses: shown on the line that uses it, so it is not missed
                if (d.Severity != Severity.Error) continue;
                var other = Path.GetFileNameWithoutExtension(d.File!);
                var at = Array.FindIndex(lines, l => Regex.IsMatch(l, $@"^\s*(-\s+)?(feature|recipe|runtime|patch|engine)\s*:\s*[""']?{Regex.Escape(other)}\b"));
                list.Add(new EditorDiagnostic(d.Severity, $"In {Path.GetRelativePath(workspace.Root, d.File!)}:{d.Line}: {d.Message}", Math.Max(at, 0), 0, -1, "gamey", d.Hint));
                continue;
            }
            var line = Math.Clamp(d.Line - 1, 0, lines.Length - 1);
            var (start, end) = Span(lines[line]);
            list.Add(new EditorDiagnostic(d.Severity, d.Message, line, start, end, "gamey", d.Hint, FixFor(d, lines, line)));
        }
        return list;
    }

    /// <summary>The meaningful part of a line (without indentation, dash and trailing comment).</summary>
    private static (int, int) Span(string line)
    {
        var start = line.Length - line.TrimStart(' ').Length;
        if (line.AsSpan(start).StartsWith("- ")) start += 2;
        var end = line.TrimEnd().Length;
        return end <= start ? (0, -1) : (start, end);
    }

    private static readonly Regex RenamedMsg = new(@"^'(?<old>[^']+)' has been renamed to '(?<new>[^']+)'\.$");
    private static readonly Regex UnknownMsg = new(@"^Unknown setting '(?<old>[^']+)'\.$");
    private static readonly Regex DidYouMean = new(@"^Did you mean '(?<new>[^']+)'\?$");
    private static readonly Regex NewShaMsg = new(@"\(sha256 now (?<sha>[0-9a-f]{64})\)");

    private static TextFix? FixFor(Diagnostic d, string[] lines, int line)
    {
        var text = lines[line];
        TextFix? Key(string old, string @new)
        {
            var i = Regex.Match(text, $@"^(\s*(?:-\s+)?){Regex.Escape(old)}\s*:");
            return i.Success ? new TextFix($"Change '{old}' to '{@new}'", line, i.Groups[1].Length, i.Groups[1].Length + old.Length, @new) : null;
        }
        if (RenamedMsg.Match(d.Message) is { Success: true } rn) return Key(rn.Groups["old"].Value, rn.Groups["new"].Value);
        if (UnknownMsg.Match(d.Message) is { Success: true } un && d.Hint is not null && DidYouMean.Match(d.Hint) is { Success: true } dm)
            return Key(un.Groups["old"].Value, dm.Groups["new"].Value);
        if (NewShaMsg.Match(d.Message) is { Success: true } sha)
        {
            // the patch text changed: offer to pin the new hash on the `sha256:` line of source
            for (var i = 0; i < lines.Length; i++)
            {
                var m = Regex.Match(lines[i], @"^(\s+sha256:\s*[""']?)([0-9a-f]{64})");
                if (m.Success) return new TextFix("Pin the patch's new sha256", i, m.Groups[1].Length, m.Groups[1].Length + 64, sha.Groups["sha"].Value);
            }
        }
        if (d.Message.StartsWith("protocol must be") && Regex.Match(text, @"^(protocol:\s*)(.*)$") is { Success: true } p)
            return new TextFix($"Write protocol: {KeyHints.UsualProtocol}", line, p.Groups[1].Length, text.Length, KeyHints.UsualProtocol.ToString());
        return null;
    }

    // ------------------------------------------------------------------ completion

    public IReadOnlyList<CompletionEntry> Complete(string path, string text, int line, int column)
    {
        var ctx = YamlContext.At(text, line, column);
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var lineText = line < lines.Length ? lines[line] : "";
        var list = new List<CompletionEntry>();

        // {placeholders} anywhere a value is typed
        var brace = column > 0 && column <= lineText.Length ? lineText.LastIndexOf('{', column - 1) : -1;
        if (brace >= 0 && !lineText[brace..column].Contains('}') && (brace == 0 || lineText[brace - 1] != '$'))
            return Placeholders(path, ctx, brace, column, lineText);

        if (text.Trim().Length == 0 || (ctx.Parents.Count == 0 && ctx.Role == CursorRole.Key && lines.All(l => l.Trim().Length == 0 || l.TrimStart().StartsWith('#') || l == lineText)))
            list.AddRange(FileTemplates(path, column));

        switch (ctx.Role)
        {
            case CursorRole.Key:
                list.AddRange(Keys(ctx, column));
                break;
            case CursorRole.Value:
                list.AddRange(Values(ctx, ctx.Key!, column, lineText));
                break;
            case CursorRole.ListItem:
                list.AddRange(ListValues(ctx, column, lineText));
                break;
        }
        return list;
    }

    private IEnumerable<CompletionEntry> Keys(YamlContext ctx, int column)
    {
        if (ctx.Place is not { } place || !KeyHints.Allowed.TryGetValue(place, out var allowed)) yield break;
        var order = 0;
        foreach (var key in allowed)
        {
            order++;
            if (ctx.Siblings.Contains(key)) continue;
            if (place.StartsWith('@') && key == "wip" && ctx.Kind is not (KeyHints.Recipe or KeyHints.Game)) continue;
            if (place == "uses" && !UsesKeyFits(key, ctx.Siblings)) continue;
            var help = KeyHints.HelpFor(YamlContext.HelpPath(ctx.Parents, key)) ?? KeyHints.HelpFor(key);
            yield return new CompletionEntry(key, ItemKind.Key, place.TrimStart('@'), help, KeySnippet(ctx, key), true,
                ctx.TypedStart, column, $"{order:D3}");
        }
        // inside `uses:` the first key of an item is the thing used
        if (place == "uses" && !ctx.Siblings.Any(s => s is "feature" or "recipe" or "runtime"))
            foreach (var f in workspace.OfKind(KeyHints.Feature))
                yield return new CompletionEntry($"feature: {f.Name}", ItemKind.Feature, f.Title, Describe(f), $"feature: {f.Name}", false, ctx.TypedStart, column, "000" + f.Name);
    }

    /// <summary>A `uses:` item is one of `recipe:`, `feature:` (+ version range, options) or `runtime:` (+ version, options).</summary>
    private static bool UsesKeyFits(string key, IReadOnlyList<string> siblings)
    {
        if (siblings.Contains("recipe")) return false;
        if (siblings.Contains("feature")) return key is "options" or "version";
        if (siblings.Contains("runtime")) return key is "version" or "options";
        return key is "feature" or "recipe" or "runtime";
    }

    /// <summary>What to type after a key: a colon and the shape of its value, as a snippet.</summary>
    private static string KeySnippet(YamlContext ctx, string key)
    {
        var ind = "  ";
        return key switch
        {
            "uses" => $"uses:\n{ind}- feature: $1",
            "environment" => $"environment:\n{ind}${{1:NAME}}: \"${{2:value}}\"",
            "dll_overrides" => $"dll_overrides:\n{ind}${{1:dxgi}}: ${{2|native,builtin,native then builtin,builtin then native,disabled|}}",
            "registry" => $"registry:\n{ind}${{1:HKCU\\Software\\Wine}}:\n{ind}{ind}${{2:Name}}: \"${{3:value}}\"",
            "wine" => $"wine:\n{ind}sync: ${{1|msync,esync,none|}}\n{ind}architecture: ${{2|64-bit,32-bit|}}\n{ind}windows_version: ${{3|Windows 10,Windows 11,Windows 8.1,Windows 8,Windows 7,Windows XP|}}",
            "launch" => $"launch:\n{ind}program: ${{1:C:\\Program Files\\Game\\Game.exe}}",
            "setup" => $"setup:\n{ind}- download:\n{ind}{ind}{ind}url: ${{1:https://}}\n{ind}{ind}{ind}sha256: ${{2}}\n{ind}{ind}{ind}as: ${{3:Setup.exe}}\n{ind}- install_from_file: ${{3:Setup.exe}}",
            "options" when ctx.Kind == KeyHints.Feature && ctx.Parents.Count == 0 =>
                $"options:\n{ind}${{1:my-option}}:\n{ind}{ind}description: ${{2:What it changes (VARIABLE=value).}}\n{ind}{ind}environment:\n{ind}{ind}{ind}${{3:NAME}}: \"${{4:1}}\"",
            "options" => "options:\n" + ind + "- $1",
            "debug" => $"debug:\n{ind}${{1:my-log}}:\n{ind}{ind}description: ${{2:Logs …}}\n{ind}{ind}kind: ${{3|log,flag|}}\n{ind}{ind}environment:\n{ind}{ind}{ind}${{4:NAME}}: \"${{5:1}}\"",
            "native" => $"native:\n{ind}- name: ${{1:my-shim}}\n{ind}{ind}arch: ${{2|x86_64,arm64|}}\n{ind}{ind}source: |\n{ind}{ind}{ind}#include <stdio.h>\n{ind}{ind}{ind}$0",
            "scope" => "scope: ${1:generic}",
            "store" => $"store:\n{ind}name: ${{1|{string.Join(",", Stores.All.Select(s => s.Name))}|}}\n{ind}app_id: \"$2\"",
            "patches" => $"patches:\n{ind}- patch: $1",
            "tests" or "conflicts" or "needs_engine" or "after" or "provides" or "graphics_api" when ctx.Parents.Count == 0 && key != "graphics_api" => $"{key}:\n{ind}- $1",
            "source" when ctx.Kind == KeyHints.Patch => $"source:\n{ind}diff: |\n{ind}{ind}$0\n{ind}sha256: \n{ind}strip: 1",
            "source" or "script" or "program" or "driver" or "diff" => $"{key}: |\n{ind}$0",
            "installs" => $"installs:\n{ind}- name: ${{1:Steam}}\n{ind}{ind}recipe: $2",
            "shader_warmup" => $"shader_warmup:\n{ind}data: ${{1:Game_Data/StreamingAssets}}\n{ind}jobs: ${{2:8}}",
            "protocol" => $"protocol: {KeyHints.UsualProtocol}",
            _ => key + ": $0",
        };
    }

    private IEnumerable<CompletionEntry> Values(YamlContext ctx, string key, int column, string lineText)
    {
        var start = ctx.TypedStart;
        CompletionEntry V(string v, string? doc = null, ItemKind k = ItemKind.Value, string? detail = null) =>
            new(v, k, detail, doc, NeedsQuotes(v) ? $"\"{v}\"" : v, false, start, column);
        IEnumerable<CompletionEntry> Named(string kind, ItemKind k) => workspace.OfKind(kind).Select(e =>
            new CompletionEntry(e.Name, k, e.Title, Describe(e), e.Name, false, start, column));

        var place = ctx.Place;
        switch (key)
        {
            case "kind" when ctx.Parents.Count == 0:
                return KeyHints.Kinds.Where(k => k != KeyHints.Lock).Select(k => V(k, KindHelp(k)));
            case "kind" when place == "debug-tag":
                return [V("log", "Only observes (logging)."), V("flag", "Changes behaviour, for comparing in one run.")];
            case "protocol":
                return [V("1", "The usual one: every Gamey can read it."), V("2", "Needed for platform: macos.")];
            case "platform" when ctx.Parents.Count == 0 || ctx.Parents is ["scope"]:
                return [V(Platforms.Windows, "A Windows game in Wine (the default)."), V(Platforms.MacOS, "A Mac app, without Wine. Needs protocol: 2.")];
            case "name" when place == "store":
                return Stores.All.Select(s => V(s.Name, s.Help));
            case "feature" when place is "uses" or null:
            case "conflicts":
                return Named(KeyHints.Feature, ItemKind.Feature);
            case "recipe" when place is "uses" or "game-install":
                return workspace.OfKind(KeyHints.Recipe).Select(e => new CompletionEntry(e.Name, ItemKind.Recipe, e.Title, Describe(e), e.Name, false, start, column));
            case "runtime" when place == "uses":
                return Named(KeyHints.Runtime, ItemKind.Runtime);
            case "version" when place == "uses" && ctx.Values.TryGetValue("runtime", out var rt):
                return (workspace.Find(KeyHints.Runtime, rt)?.Versions ?? []).Select(v => V(v));
            case "version" when place == "uses" && ctx.Values.TryGetValue("feature", out var vf):
                return VersionChoices(vf, start, column);
            case "extends" when ctx.Parents.Count == 0 && ctx.Kind == KeyHints.Feature:
            {
                // "extends: fx ^1": the feature first, then its version range
                var colon = lineText.IndexOf(':');
                var typed = colon < 0 || column > lineText.Length ? "" : lineText[(colon + 1)..column].TrimStart();
                if (typed.IndexOf(' ') is var space and > 0)
                    return VersionChoices(typed[..space], column - (typed.Length - space - 1), column);
                return Named(KeyHints.Feature, ItemKind.Feature);
            }
            case "patch" when place == "patch-ref":
                return Named(KeyHints.Patch, ItemKind.Patch);
            case "engine" when ctx.Parents.Count == 0:
                return Named(KeyHints.Engine, ItemKind.Engine);
            case "sync" when place == "wine":
            case "sync" when ctx.Parents is ["scope"]:
                return KeyHints.SyncModes.Select(s => V(s, s == "msync" ? "The fast choice on macOS." : null));
            case "architecture" when place == "wine":
                return KeyHints.Architectures.Select(a => V(a));
            case "architecture" when ctx.Kind == KeyHints.Engine:
            case "arch" when place is "native" or "build-step":
                return [V("x86_64", "Intel, runs under Rosetta (what Wine runs as)."), V("arm64", "Apple silicon.")];
            case "windows_version":
                return KeyHints.WindowsVersions.Keys.Select(w => V(w));
            case "scope" when ctx.Parents.Count == 0 || place == "feature-option":
                return [V("generic", "Works for any game.")];
            case "graphics_api":
                return ApiNames.Select(a => V(a));
            case "game_engine":
                return new[] { "unity", "unreal", "source2", "re-engine" }.Select(a => V(a));
            case "game" when ctx.Parents is ["scope"]:
                return workspace.All.Where(e => e.Kind == KeyHints.Recipe).Select(e => GameProgramOf(e)).OfType<string>().Distinct().Select(g => V(g));
            case "cwd":
                return [V("source", "The source folder (default)."), V("build", "The build folder.")];
            case "role":
                return [V("tool", "Runs while building; installed once for all engines."), V("library", "Linked into this engine.")];
            case "level":
                return [V("required", "A failure means \"does not work\"."), V("advisory", "Good to know; never decides the result.")];
            case "better":
                return [V("lower"), V("higher")];
            case "type" when ctx.Kind == KeyHints.Test && ctx.Parents.Count == 0:
                return [V("check", "Yes/no questions about one bottle, with evidence.")];
            case "type" when place == "download":
                return [V("login", "The link needs a signed-in account; Gamey opens it in your browser."), V("manual", "No direct link; the person downloads it."), V("direct", "Freely redistributable (open source): Gamey downloads the pinned file itself.")];
            case "into":
                return [V("engine", "Merge the files into a copy of the built engine (Wine only finds them there).")];
            case "target":
                return [V("wine")];
            case "free" when ctx.Parents.Count == 0:
                return [V("true", "Costs nothing to get and play.")];
            case "wip" when ctx.Parents.Count == 0:
                return [V("true", "Runs, but isn't finished."), new CompletionEntry("\"what is missing\"", ItemKind.Snippet, null, "Say what is missing.", "\"${1:what is missing}\"", true, start, column)];
            case "language" when place == "native":
                return [V("c")];
        }
        // dll_overrides: <dll>: <word>
        if (ctx.Parents.Count >= 1 && ctx.Parents[^1] == "dll_overrides")
            return KeyHints.DllOverrideValues.Select(v => V(v, v switch
            {
                "native" => "Use the game's own (Windows) file.", "builtin" => "Use Wine's file.", "disabled" => "Don't load it at all.",
                _ => null,
            }));
        return [];
    }

    /// <summary>
    /// What `version:` of a feature can say: each version there is a file for (exactly that one), and per major the caret
    /// range ("^1": the newest 1.x). Ranges come first: they are what a recipe usually wants.
    /// </summary>
    private IEnumerable<CompletionEntry> VersionChoices(string feature, int start, int column)
    {
        var all = workspace.Variants(feature);
        var order = 0;
        foreach (var major in all.Select(e => e.Version!.Value.Major).Distinct())
        {
            var newest = all.First(e => e.Version!.Value.Major == major).Version!.Value;
            yield return new CompletionEntry($"^{major}", ItemKind.Value, $"newest {major}.x (now {newest})",
                $"Any {major}.x: Gamey takes the newest one there is, {newest} now. A setup's lock still decides which one it gets.", $"^{major}", false, start, column, $"0{order++:D2}");
            if (newest.Minor > 0)
                yield return new CompletionEntry($"^{newest}", ItemKind.Value, $"{newest} or a newer {major}.x",
                    $"At least {newest}, for a fix this setup needs; never {major + 1}.0.", $"^{newest}", false, start, column, $"0{order++:D2}");
        }
        foreach (var e in all)
        {
            var v = e.Version!.Value.ToString();
            yield return new CompletionEntry(v, ItemKind.Value, e.IsVariant ? "exactly this · kept for older locks" : "exactly this · the current file",
                Describe(e), $"\"{v}\"", false, start, column, $"1{order++:D2}");
        }
    }

    /// <summary>The version a `- feature:` line gets: the setup's lock when it names one, else the newest its range allows (null: none fits).</summary>
    private (FixVersion? Version, bool Locked, VersionRange Range, RecipeEntry? File) ChosenVersion(string feature, string? rangeText, IReadOnlyDictionary<string, FixVersion>? locked)
    {
        VersionRange.TryParse(rangeText, out var range);
        var all = workspace.Variants(feature);
        if (locked?.TryGetValue(feature, out var lv) == true) return (lv, true, range, all.FirstOrDefault(e => e.Version == lv));
        var fit = all.FirstOrDefault(e => range.Allows(e.Version!.Value));
        return (fit?.Version, false, range, fit);
    }

    /// <summary>The feature versions a setup's lock names, when the file is a setup at the recipes root with a lock.</summary>
    private IReadOnlyDictionary<string, FixVersion>? LockedFor(string? path)
    {
        if (path is null || !string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), workspace.Root, StringComparison.Ordinal)) return null;
        var lockPath = RecipeLock.PathFor(workspace.Root, Path.GetFileNameWithoutExtension(path));
        try { return File.Exists(lockPath) && RecipeLock.Read(File.ReadAllText(lockPath), out _) is { } l ? l.Snapshot.Features.ToDictionary(kv => kv.Key, kv => kv.Value.Version) : null; }
        catch (IOException) { return null; }
    }

    /// <summary>Which setups' locks name which version of a feature: version → setups.</summary>
    private Dictionary<FixVersion, List<string>> LocksOf(string feature)
    {
        var map = new Dictionary<FixVersion, List<string>>();
        var dir = Path.Combine(workspace.Root, RecipeLock.Folder);
        if (!Directory.Exists(dir)) return map;
        foreach (var f in Directory.EnumerateFiles(dir, "*.yml").Order(StringComparer.Ordinal))
        {
            try
            {
                if (RecipeLock.Read(File.ReadAllText(f), out _) is { } l && l.Snapshot.Features.TryGetValue(feature, out var fx))
                    (map.TryGetValue(fx.Version, out var list) ? list : map[fx.Version] = new List<string>()).Add(l.Recipe);
            }
            catch (IOException) { }
        }
        return map;
    }

    /// <summary>A range in words, and what it picks now.</summary>
    private string RangeWords(string feature, string? rangeText, string? path)
    {
        if (!VersionRange.TryParse(rangeText, out var range)) return $"`{rangeText}` isn't a version range. Write ^1 (any 1.x), ^1.2 (1.2 or a newer 1.x), 1.2 (exactly) or leave it out for the newest.";
        var what = range.Kind switch
        {
            '^' => $"`{range}`: the newest {range.Base.Major}.x, at least {range.Base}.",
            '=' => $"`{range}`: exactly {range.Base}.",
            _ => "No range: the newest version there is.",
        };
        var (v, locked, _, file) = ChosenVersion(feature, rangeText, LockedFor(path));
        var have = string.Join(", ", workspace.Variants(feature).Select(e => e.Version!.Value.ToString()));
        if (v is null) return $"{what}\n\nNo version of {feature} fits. There are: {have}.";
        var why = locked ? $"Gamey uses **{v}**, because this setup's lock names it." : $"Gamey uses **{v}**.";
        if (locked && !range.Allows(v.Value)) why = $"This setup's lock names **{v}**, which is outside this range: that is an error until the lock or the range changes.";
        if (locked && file is null) why = $"This setup's lock names **{v}**, but there is no file for it (keep it as features/{feature}@{v}.yml).";
        return $"{what}\n\n{why}\n\nVersions: {have}.";
    }

    private IEnumerable<CompletionEntry> ListValues(YamlContext ctx, int column, string lineText)
    {
        var start = ctx.TypedStart;
        if (ctx.Parents.Count == 0) yield break;
        var holder = ctx.Parents[^1];
        if (holder == "options" && ctx.Values.TryGetValue("feature", out var feature) && workspace.Find(KeyHints.Feature, feature) is { } f)
        {
            foreach (var (name, desc) in f.Options)
                yield return new CompletionEntry(name, ItemKind.Option, $"option of {feature}", desc, name, false, start, column);
            yield break;
        }
        if (holder == "options" && ctx.Values.TryGetValue("runtime", out var runtime) && workspace.Find(KeyHints.Runtime, runtime) is { } r)
        {
            foreach (var (name, desc) in r.Options)
                yield return new CompletionEntry(name, ItemKind.Option, $"option of {runtime}", desc, name, false, start, column);
            yield break;
        }
        IEnumerable<RecipeEntry> pool = holder switch
        {
            "tests" => workspace.OfKind(KeyHints.Test),
            "conflicts" => workspace.OfKind(KeyHints.Feature),
            "after" when ctx.Kind == KeyHints.Patch => workspace.OfKind(KeyHints.Patch),
            _ => [],
        };
        foreach (var e in pool) yield return new CompletionEntry(e.Name, ItemKind.Value, e.Title, Describe(e), e.Name, false, start, column);
        if (holder is "graphics_api") foreach (var a in ApiNames) yield return new CompletionEntry(a, ItemKind.Value, null, null, a, false, start, column);
        if (holder is "tiers") foreach (var t in new[] { "learned", "common" }) yield return new CompletionEntry(t, ItemKind.Value, null, null, t, false, start, column);
    }

    private static readonly string[] ApiNames = ["dx9", "dx10", "dx11", "dx12", "vulkan", "opengl"];

    private IReadOnlyList<CompletionEntry> Placeholders(string path, YamlContext ctx, int brace, int column, string lineText)
    {
        var list = new List<CompletionEntry>();
        var close = column < lineText.Length && lineText[column] == '}' ? column + 1 : column;
        void P(string word, string doc) => list.Add(new CompletionEntry("{" + word + "}", ItemKind.Placeholder, null, doc, "{" + word + "}", false, brace, close));
        if (ctx.Kind == KeyHints.Engine)
        {
            var env = ctx.Parents.Count == 1 && ctx.Parents[0] == "environment";
            foreach (var w in (env ? BuildPlaceholders.EnvironmentNames : BuildPlaceholders.StepNames).Order())
                P(w, EngineWordHelp(w));
            return list;
        }
        P("bottle", "The bottle's folder.");
        P("prefix", "The bottle's Wine prefix (its C: drive lives in drive_c).");
        P("mods", "The bottle's folder for files features link in (wine-dlls…).");
        P("engine", "The folder of the Wine this bottle runs with.");
        P("game_program", "The recipe's game_program (e.g. Overwatch.exe).");
        foreach (var rt in workspace.OfKind(KeyHints.Runtime)) P($"runtime:{rt.Name}", $"The folder of the imported {rt.Name} runtime.");
        foreach (var f in workspace.OfKind(KeyHints.Feature))
            foreach (var n in f.Natives) P($"native:{n}", $"The Mac library '{n}' the {f.Name} feature builds.");
        // this file's own natives, even before it is saved
        foreach (var n in workspace.ForFile(path)?.Natives ?? []) if (!list.Any(x => x.Label == $"{{native:{n}}}")) P($"native:{n}", "A Mac library this feature builds.");
        return list;
    }

    private static string EngineWordHelp(string w) => w switch
    {
        "source" => "The source folder of what is being built.",
        "build" => "Its build folder.",
        "prefix" => "Where a dependency installs.",
        "deps" => "The shared folder of library dependencies.",
        "tools" => "The shared folder of build tools.",
        "install" => "Where the engine is installed.",
        "engine" => "The finished engine's folder.",
        "work" => "The engine's work folder.",
        "jobs" => "How many compile jobs run at once.",
        "sdk" => "The macOS SDK path.",
        "home" => "Gamey's storage folder.",
        "downloads" => "Gamey's downloads folder.",
        _ => "",
    };

    private IEnumerable<CompletionEntry> FileTemplates(string path, int column)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var title = string.Join(' ', name.Split('-', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
        var kind = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path))) switch
        {
            "features" => KeyHints.Feature, "games" => KeyHints.Game, "patches" => KeyHints.Patch, "tests" => KeyHints.Test,
            "runtimes" => KeyHints.Runtime, "engines" => KeyHints.Engine, _ => KeyHints.Recipe,
        };
        var banner = $"# ─────────────────────────────────────────────────────────────\n#  ${{1:{title}}}\n#  ${{2:What it is for, in a line or two.}}\n# ─────────────────────────────────────────────────────────────\n";
        var head = $"name: ${{1:{title}}}\ndescription: ${{3:One sentence for the player.}}\nauthor: ${{4:You}}\nkind: {kind}\nprotocol: {KeyHints.UsualProtocol}\n";
        var body = kind switch
        {
            KeyHints.Feature => "version: 1\nscope: generic\n\nenvironment:\n  ${5:NAME}: \"${6:1}\"\n",
            KeyHints.Game => "\ninstalls:\n  - name: ${5:Steam}\n    recipe: $6\n",
            KeyHints.Recipe => "\nengine: ${5:cx-wine-26.3}\ngame_program: ${6:Game.exe}\n\nwine:\n  sync: msync\n  architecture: 64-bit\n  windows_version: Windows 10\n\nuses:\n  - feature: metal\n  - feature: ${7:rosetta-compat}\n\nlaunch:\n  program: ${8:C:\\\\Program Files\\\\Game\\\\Game.exe}\n",
            _ => "\n$0\n",
        };
        yield return new CompletionEntry($"New {kind} file", ItemKind.Snippet, "template", $"A complete {kind} with the usual header, ready to fill in.",
            banner + head + body, true, 0, column, "!1");
        if (kind != KeyHints.Recipe) yield break;
        var macHead = head.Replace($"protocol: {KeyHints.UsualProtocol}", $"protocol: {KeyHints.MacOSProtocol}");
        yield return new CompletionEntry("New recipe file: Mac game from Steam", ItemKind.Snippet, "template", "A Mac game from Steam for Mac. Gamey finds it by its number in the store's address.",
            banner + macHead + "\nplatform: macos\nstore:\n  name: steam\n  app_id: \"${5:000000}\"\n\nuses:\n  - feature: metal-native\n", true, 0, column, "!2");
        yield return new CompletionEntry("New recipe file: Mac game from the App Store", ItemKind.Snippet, "template", "A Mac game from the Mac App Store, with the number in the store's address (after id) and the app's bundle id.",
            banner + macHead + "\nplatform: macos\nstore:\n  name: app-store\n  app_id: \"${5:0000000000}\"\n\nuses:\n  - feature: metal-native\n\nlaunch:\n  app: ${6:com.example.game}\n", true, 0, column, "!3");
    }

    // ------------------------------------------------------------------ hover, go-to, references

    /// <summary>Markdown for what is under the cursor: a key's meaning, or a named feature/recipe/patch/test/runtime/engine.</summary>
    public string? Hover(string path, string text, int line, int column)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (line >= lines.Length) return null;
        if (NameAt(lines, line, column) is { } named)
            return workspace.Find(named.Kind, named.Name) is { } e ? Card(e) : $"**{named.Name}**: there is no {named.Kind} with this name in {Path.GetFileName(workspace.Root)}/{RecipeWorkspace.FolderOf(named.Kind)}.";

        var l = lines[line];
        var km = Regex.Match(l, @"^(?<indent>\s*)(?:-\s+)?(?<key>[A-Za-z_][A-Za-z0-9_]*)\s*:");
        if (km.Success && km.Groups["key"].Value == "version" && column > km.Groups["key"].Index + km.Groups["key"].Length)
        {
            var vctx = YamlContext.At(text, line, km.Groups["key"].Index);
            if (vctx.Place == "uses" && vctx.Values.TryGetValue("feature", out var vf))
                return RangeWords(vf, l[(l.IndexOf(':') + 1)..].Split('#')[0].Trim().Trim('"', '\''), path);
        }
        if (km.Success && column <= km.Groups["key"].Index + km.Groups["key"].Length)
        {
            var key = km.Groups["key"].Value;
            var ctx = YamlContext.At(text, line, km.Groups["key"].Index);
            var help = KeyHints.HelpFor(YamlContext.HelpPath(ctx.Parents, key)) ?? KeyHints.HelpFor(key);
            var place = ctx.Place;
            var sb = new StringBuilder($"**{key}**");
            if (place is not null) sb.Append($"  ·  _{place.TrimStart('@')}_");
            if (help is not null) sb.Append("\n\n").Append(help);
            if (key == "kind" && ctx.Parents.Count == 0) sb.Append("\n\n").Append(string.Join("\n", KeyHints.Kinds.Select(k => $"- `{k}`: {KindHelp(k)}")));
            return sb.ToString();
        }
        // placeholder
        var pm = Regex.Matches(l, @"\{([a-z_]+(?::[A-Za-z0-9_.\-]+)?)\}").FirstOrDefault(m => column >= m.Index && column <= m.Index + m.Length);
        if (pm is not null)
        {
            var word = pm.Groups[1].Value;
            var doc = Placeholders(path, YamlContext.At(text, line, pm.Index), pm.Index, pm.Index + 1, l).FirstOrDefault(c => c.Label == "{" + word + "}")?.Documentation;
            return doc is null ? $"`{{{word}}}`: not a word Gamey fills in here." : $"`{{{word}}}`: {doc}";
        }
        return null;
    }

    /// <summary>The file a name points at; for a feature, the version file this line gets (its range, or the setup's lock).</summary>
    public FileLocation? Definition(string text, int line, int column, string? path = null)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        if (line >= lines.Length || NameAt(lines, line, column) is not { } n) return null;
        if (n.Kind == KeyHints.Feature && FeatureRange(text, lines, line) is var range && ChosenVersion(n.Name, range, LockedFor(path)).File is { } chosen)
            return new FileLocation(chosen.File, 0);
        return workspace.Find(n.Kind, n.Name) is { } e ? new FileLocation(e.File, 0) : null;
    }

    /// <summary>The version range written with a feature: `version:` next to `- feature:`, or the word after the name in `extends:`.</summary>
    private static string? FeatureRange(string text, string[] lines, int line)
    {
        var ext = Regex.Match(lines[line], @"^\s*extends\s*:\s*\S+\s+(?<range>[^#\s]+)");
        if (ext.Success) return ext.Groups["range"].Value;
        if (Regex.IsMatch(lines[line], @"^\s*extends\s*:")) return null;
        return YamlContext.At(text, line, lines[line].Length).Values.TryGetValue("version", out var v) ? v.Trim('"', '\'') : null;
    }

    /// <summary>Where the thing under the cursor is used; on a file's own `name:`/`kind:` line, where this file is used.</summary>
    public IReadOnlyList<FileLocation> References(string path, string text, int line, int column)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        (string Kind, string Name)? target = line < lines.Length ? NameAt(lines, line, column) : null;
        if (target is null && workspace.ForFile(path) is { } self) target = (self.Kind, self.Name);
        if (target is not { } t) return [];
        return workspace.UsedBy(t.Kind, t.Name).Select(u => new FileLocation(u.By.File, u.Line - 1)).ToList();
    }

    /// <summary>The name of a feature/recipe/runtime/patch/test/engine written at a position.</summary>
    private (string Kind, string Name)? NameAt(string[] lines, int line, int column) =>
        RefOn(lines, line) is { } r && column >= r.KeyStart ? (r.Kind, r.Name) : null;

    /// <summary>A name on a line that points at another file: its kind, the name, where the name starts and where its key starts.</summary>
    private static (string Kind, string Name, int Start, int KeyStart)? RefOn(string[] lines, int line)
    {
        var l = lines[line];
        var m = Regex.Match(l, @"^\s*(?:-\s+)?(?<key>feature|recipe|runtime|patch|engine|extends)\s*:\s*[""']?(?<name>[A-Za-z0-9_.\-]+)");
        if (m.Success)
        {
            var key = m.Groups["key"].Value;
            if (key == "extends" && YamlContext.KindOf(lines) != KeyHints.Feature) return null;
            var kind = key switch { "feature" or "extends" => KeyHints.Feature, "recipe" => KeyHints.Recipe, "runtime" => KeyHints.Runtime, "patch" => KeyHints.Patch, _ => KeyHints.Engine };
            if (key == "engine" && YamlContext.KindOf(lines) is not (KeyHints.Recipe)) return null;
            return (kind, m.Groups["name"].Value, m.Groups["name"].Index, m.Groups["key"].Index);
        }
        // `- metal` under tests:, `- other-feature` under conflicts:, `- wine-x` under a patch's after:
        var item = Regex.Match(l, @"^\s*-\s+[""']?(?<name>[A-Za-z0-9_.\-]+)[""']?\s*(#.*)?$");
        if (item.Success)
        {
            var ctx = YamlContext.At(string.Join('\n', lines), line, l.Length);
            var holder = ctx.Parents.Count > 0 ? ctx.Parents[^1] : null;
            var kind = holder switch
            {
                "tests" => KeyHints.Test, "conflicts" => KeyHints.Feature,
                "after" when ctx.Kind == KeyHints.Patch => KeyHints.Patch,
                _ => null,
            };
            if (kind is not null) return (kind, item.Groups["name"].Value, item.Groups["name"].Index, 0);
        }
        return null;
    }

    /// <summary>Every name in the text that points at another file, with its range and the file (null when there is no such file).</summary>
    public IReadOnlyList<FileLink> Links(string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var list = new List<FileLink>();
        for (var i = 0; i < lines.Length; i++)
        {
            if (lines[i].TrimStart().StartsWith('#') || RefOn(lines, i) is not { } r) continue;
            list.Add(new FileLink(i, r.Start, r.Name.Length, r.Kind, r.Name, workspace.Find(r.Kind, r.Name)?.File));
        }
        return list;
    }

    // ------------------------------------------------------------------ code lenses above code blocks

    /// <summary>
    /// "Edit in its own tab" above every code block (and "Edit the change" above a patch's diff). <see cref="BlockLens.Occurrence"/>
    /// counts the `key: |` lines with the same key above it (0 for the first), which is how the editor finds the block again.
    /// </summary>
    public IReadOnlyList<BlockLens> BlockLenses(string path, string text)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var list = new List<BlockLens>();
        foreach (var b in EmbeddedBlocks.Find(text))
        {
            var line = b.KeyLine - 1;
            var header = new Regex($@"^\s*(-\s+)?{Regex.Escape(b.Key)}\s*:\s*\|[-+0-9]*\s*(#.*)?$");
            var occurrence = lines.Take(line).Count(l => header.IsMatch(l));
            var name = b.Language switch
            {
                BlockLanguage.MacC => NativeNameAbove(lines, line) ?? b.Key,
                BlockLanguage.Shell => $"{occurrence + 1:D2}-{NativeNameAbove(lines, line) ?? "step"}",   // engine steps: 03-install.sh
                _ => b.Key,
            };
            var (title, lang, ext) = b.Language switch
            {
                BlockLanguage.MacC => ("✎ Edit as C (Mac library)", "c", "c"),
                BlockLanguage.WindowsC => ("✎ Edit as C (Windows program)", "c", "c"),
                BlockLanguage.Swift => ("✎ Edit as Swift", "swift", "swift"),
                BlockLanguage.Shell => ("✎ Edit as shell script", "shellscript", "sh"),
                _ => ("", "diff", "diff"),
            };
            if (b.Language == BlockLanguage.Diff)
            {
                var patch = Path.GetFileNameWithoutExtension(path);
                var files = Regex.Matches(b.Code, @"^\+\+\+ b/(\S+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).Distinct().ToList();
                list.Add(new BlockLens(line, $"✎ Edit the change in the Wine source ({files.Count} file{(files.Count == 1 ? "" : "s")})", "gamey.editPatch",
                    b.Key, occurrence, "diff", "diff", patch, null, b.Language.ToString()));
                continue;
            }
            list.Add(new BlockLens(line, title, "gamey.editBlock", b.Key, occurrence, lang, ext, name, b.Arch, b.Language.ToString()));
        }
        return list;
    }

    /// <summary>The `name:` of the list item a block belongs to (a `native:` library, an engine build step).</summary>
    private static string? NativeNameAbove(string[] lines, int line)
    {
        for (var i = line - 1; i >= 0 && i >= line - 12; i--)
        {
            var m = Regex.Match(lines[i], @"^\s*(-\s+)?name:\s*[""']?([A-Za-z0-9_\-]+)");
            if (m.Success) return m.Groups[2].Value;
            if (Regex.IsMatch(lines[i], @"^\S")) break;
        }
        return null;
    }

    // ------------------------------------------------------------------ hints at the end of lines

    /// <summary>
    /// A feature's version and description after `- feature: metal` ("v1.0 locked · 1.2 available"), an option's after
    /// `- hud`, a test's after `- metal`. With the file's path a setup's lock is taken into account.
    /// </summary>
    public IReadOnlyList<LineHint> LineHints(string text, string? path = null)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var list = new List<LineHint>();
        var locked = LockedFor(path);
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            if (l.Contains(" #")) continue;   // the author already wrote a note
            if (NameAt(lines, i, l.Length) is { } n)
            {
                if (workspace.Find(n.Kind, n.Name) is { } e && (e.Description ?? e.Title) is { } d)
                {
                    var label = $"↗ {KindWord(n.Kind)}";
                    var tip = Card(e);
                    if (n.Kind == KeyHints.Feature)
                    {
                        var range = FeatureRange(text, lines, i);
                        var (v, isLocked, asked, _) = ChosenVersion(n.Name, range, locked);
                        var newest = workspace.Variants(n.Name).FirstOrDefault()?.Version;
                        label += v is { } cv ? $" {cv}" + (isLocked ? " locked" : asked.Kind == '*' ? "" : $" ({asked})") + (newest is { } nv && nv > cv ? $", {nv} available" : "")
                            : $" · no version fits {asked}";
                        tip = RangeWords(n.Name, range, path) + "\n\n---\n\n" + tip;
                    }
                    list.Add(new LineHint(i, l.TrimEnd().Length, $"{label} · {Short(d)}", tip));
                }
                continue;
            }
            var item = Regex.Match(l, @"^\s*-\s+(?<name>[a-z0-9\-]+)\s*$");
            if (!item.Success) continue;
            var ctx = YamlContext.At(text, i, l.Length);
            if (ctx.Parents.Count == 0 || ctx.Parents[^1] != "options") continue;
            var owner = ctx.Values.TryGetValue("feature", out var f) ? workspace.Find(KeyHints.Feature, f)
                : ctx.Values.TryGetValue("runtime", out var r) ? workspace.Find(KeyHints.Runtime, r) : null;
            if (owner is not null && owner.Options.TryGetValue(item.Groups["name"].Value, out var od) && od.Length > 0)
                list.Add(new LineHint(i, l.TrimEnd().Length, Short(od), od));
        }
        return list;
    }

    private static string Short(string s)
    {
        s = s.Trim();
        var dot = s.IndexOf(". ", StringComparison.Ordinal);
        if (dot > 0) s = s[..(dot + 1)];
        return s.Length > 90 ? s[..87] + "…" : s;
    }

    // ------------------------------------------------------------------ words

    /// <summary>A markdown card about a feature, recipe, patch… (what hover and inlay tooltips show).</summary>
    public string Card(RecipeEntry e)
    {
        var sb = new StringBuilder();
        sb.Append($"**{e.Title ?? e.Name}**  ·  _{e.Kind}_ `{e.Name}`");
        if (e.Version is { } v) sb.Append($"  ·  v{v}");
        if (e.Wip is { } wip) sb.Append($"\n\n⚠ Work in progress{(wip is "true" ? "" : ": " + wip)}");
        if (e.Description is { } d) sb.Append("\n\n").Append(d);
        if (e.Scope is { } s) sb.Append($"\n\n**For:** {(s == "generic" ? "any game" : s)}");
        if (e.Options.Count > 0)
        {
            sb.Append("\n\n**Options:**");
            foreach (var (n, od) in e.Options) sb.Append($"\n- `{n}`: {od}");
        }
        if (e.DebugTags.Count > 0)
            sb.Append("\n\n**Debug tags:** ").Append(string.Join(", ", e.DebugTags.Keys.Select(t => $"`{t}`")));
        if (e.Versions.Count > 0) sb.Append("\n\n**Versions:** ").Append(string.Join(", ", e.Versions.Select(x => $"`{x}`")));
        if (e.Kind == KeyHints.Feature && workspace.Variants(e.BaseName) is { Count: > 0 } variants)
        {
            var locks = LocksOf(e.BaseName);
            sb.Append("\n\n**Versions:**");
            foreach (var x in variants)
            {
                var ver = x.Version!.Value;
                sb.Append($"\n- `{ver}`{(x.IsVariant ? $" ({Path.GetFileName(x.File)})" : " (current)")}{(x.File == e.File && variants.Count > 1 ? " ← this file" : "")}");
                if (locks.TryGetValue(ver, out var by)) sb.Append($": locked by {string.Join(", ", by)}");
            }
            foreach (var (ver, by) in locks.Where(kv => variants.All(x => x.Version != kv.Key)))
                sb.Append($"\n- `{ver}`: ⚠ no file, but locked by {string.Join(", ", by)}");
        }
        var users = workspace.UsedBy(e.Kind, e.BaseName.Length > 0 ? e.BaseName : e.Name).Select(u => u.By.Name).Distinct().ToList();
        if (users.Count > 0) sb.Append("\n\n**Used by:** ").Append(string.Join(", ", users.Take(12))).Append(users.Count > 12 ? $" and {users.Count - 12} more" : "");
        return sb.ToString();
    }

    private static string? Describe(RecipeEntry e)
    {
        var parts = new List<string>();
        if (e.Description is { } d) parts.Add(d);
        if (e.Scope is { } s && s != "generic") parts.Add($"For: {s}");
        if (e.Options.Count > 0) parts.Add("Options: " + string.Join(", ", e.Options.Keys));
        if (e.Wip is not null) parts.Add("⚠ work in progress");
        return parts.Count == 0 ? null : string.Join("\n\n", parts);
    }

    /// <summary>The kind as a short word in hints ("feature", "recipe" …).</summary>
    public static string KindWord(string kind) => kind == KeyHints.Recipe ? "recipe" : kind;

    private static string KindHelp(string kind) => kind switch
    {
        KeyHints.Recipe => "a setup: how one bottle is made (the default).",
        KeyHints.Feature => "a ready-made behaviour recipes switch on with  - feature: <name>.",
        KeyHints.Patch => "one change to Wine's source code, pinned by sha256.",
        KeyHints.Engine => "how a Wine is built from source.",
        KeyHints.Runtime => "a component to download or import (D3DMetal, DXVK…).",
        KeyHints.Test => "a measurement or check run inside a bottle.",
        KeyHints.Game => "what the Library shows: points at its setups.",
        KeyHints.Lock => "what a setup was tested with (written by gamey recipe lock).",
        _ => "",
    };

    private string? GameProgramOf(RecipeEntry e)
    {
        try
        {
            var m = Regex.Match(File.ReadAllText(e.File), @"^game_program:\s*[""']?([^""'\s#]+)", RegexOptions.Multiline);
            return m.Success ? m.Groups[1].Value : null;
        }
        catch (IOException) { return null; }
    }

    private static bool NeedsQuotes(string v) => v.Contains(": ") || v.StartsWith('{') || v is "true" or "false" or "yes" or "no" || Regex.IsMatch(v, @"^[0-9.]+$") && v.Contains('.');
}
