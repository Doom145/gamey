using System.Security.Cryptography;
using System.Text;
using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>A feature or patch as a setup uses it: its version, a hash of what it does, and (features) the options switched on.</summary>
public sealed record LockedFix(FixVersion Version, string Hash, IReadOnlyList<string> Options)
{
    /// <summary>Records compare their option lists by reference, so equality goes through this.</summary>
    public string Text => $"{Version} {Hash}" + (Options.Count > 0 ? " " + string.Join(",", Options) : "");
}

/// <summary>Everything a setup resolves to that is shared with other games: engine, runtimes, features and patches.</summary>
public sealed class LockSnapshot
{
    public string Engine { get; init; } = "";
    public SortedDictionary<string, string> Runtimes { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, LockedFix> Features { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, LockedFix> Patches { get; } = new(StringComparer.Ordinal);
}

/// <summary>A lock file as read: what was tested, when, and the line of every entry (for diagnostics).</summary>
public sealed class RecipeLockFile
{
    public string Recipe { get; init; } = "";
    public string Tested { get; init; } = "";
    public string? Note { get; init; }
    public LockSnapshot Snapshot { get; init; } = new();
    public Dictionary<string, int> Lines { get; } = new();
}

/// <summary>
/// recipes/locks/&lt;setup&gt;.yml: what a setup was last tested with. Features and patches are shared by several games, so
/// a change made for one game reaches the others; the lock makes that visible. Gamey writes it (gamey recipe lock), the
/// resolver compares it with what the setup resolves to now and warns about every difference, and `gamey recipe status`
/// lists every setup that changed since it was tested until it is played and locked again.
/// </summary>
public static class RecipeLock
{
    public const string Folder = "locks";

    public static string PathFor(string recipesRoot, string recipe) => Path.Combine(recipesRoot, Folder, recipe + ".yml");

    public static string Short(string hex) => hex.Length > 12 ? hex[..12] : hex;

    public static string Hash(string text) => Short(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant());

    /// <summary>The hash of a feature as used with these options: a hash of everything that makes it do something.</summary>
    public static string FeatureTag(FixInfo info, IEnumerable<string> options) =>
        Hash(info.Body + string.Concat(options.Distinct().Order(StringComparer.Ordinal).Select(o => $"\noption {o}: " + info.OptionBodies.GetValueOrDefault(o, ""))));

    /// <summary>What a resolved setup uses. Only the recipe's own features count, never a bottle's extra ones or debug tags.</summary>
    public static LockSnapshot Take(ResolveResult r)
    {
        var s = new LockSnapshot
        {
            Engine = r.EngineDefinition is { } def && r.Engine is { } e
                ? $"{e} {Engines.EngineFingerprint.Short(Engines.EngineFingerprint.Compute(def, []))}" : r.Engine ?? "",
        };
        foreach (var rt in r.Runtimes) s.Runtimes[rt.Name] = rt.Options.Count > 0 ? $"{rt.Version} {string.Join(",", rt.Options.Order(StringComparer.Ordinal))}" : rt.Version;
        foreach (var f in r.Features)
            if (r.FixInfo.TryGetValue("feature:" + f.Name, out var info))
            {
                var options = f.Options.Distinct().Order(StringComparer.Ordinal).ToList();
                s.Features[f.Name] = new LockedFix(info.Version ?? 1, FeatureTag(info, options), options);
            }
        foreach (var p in r.Patches)
            s.Patches[p.Name] = new LockedFix(p.Def.Version ?? 1, Short(p.Def.Source?.Sha256 ?? "none"), []);
        return s;
    }

    /// <summary>The differences, in words, oldest state first: empty when the setup still uses exactly what was tested.</summary>
    public static List<(string Key, string Change)> Compare(LockSnapshot tested, LockSnapshot now)
    {
        var d = new List<(string, string)>();
        if (tested.Engine != now.Engine) d.Add(("engine", $"engine {tested.Engine} → {now.Engine}"));
        Diff("runtimes", "runtime", tested.Runtimes, now.Runtimes, (a, b) => $"{a} → {b}");
        Diff("features", "feature", tested.Features, now.Features, Fix);
        Diff("patches", "patch", tested.Patches, now.Patches, Fix);
        return d;

        static string Fix(LockedFix a, LockedFix b)
        {
            var parts = new List<string>();   // other options give another hash by themselves, so the hash only counts with the same options
            if (a.Version != b.Version) parts.Add($"{a.Version} → {b.Version}");
            else if (a.Hash != b.Hash && a.Options.SequenceEqual(b.Options)) parts.Add($"changed without a new version (still {a.Version})");
            if (!a.Options.SequenceEqual(b.Options)) parts.Add($"options {(a.Options.Count == 0 ? "none" : string.Join(", ", a.Options))} → {(b.Options.Count == 0 ? "none" : string.Join(", ", b.Options))}");
            return string.Join(", ", parts);
        }

        void Diff<T>(string section, string word, IDictionary<string, T> a, IDictionary<string, T> b, Func<T, T, string> change) where T : notnull
        {
            foreach (var (k, v) in a)
            {
                if (!b.TryGetValue(k, out var nv)) d.Add(($"{section}.{k}", $"{word} {k} is no longer used"));
                else if (!Equals(v, nv) && !(v is LockedFix x && nv is LockedFix y && x.Text == y.Text)) d.Add(($"{section}.{k}", $"{word} {k}: {change(v, nv)}"));
            }
            foreach (var k in b.Keys.Where(k => !a.ContainsKey(k))) d.Add(($"{section}.{k}", $"new {word} {k}"));
        }
    }

    public static string Write(string recipe, LockSnapshot s, string tested, string? note)
    {
        var sb = new StringBuilder();
        sb.Append("# ─────────────────────────────────────────────────────────────\n");
        sb.Append($"#  Tested: {recipe}\n");
        sb.Append($"#  Written by Gamey, not by hand. After testing again:  gamey recipe lock {recipe} --note \"…\"\n");
        sb.Append("# ─────────────────────────────────────────────────────────────\n");
        sb.Append($"name: \"Tested: {recipe}\"\n");
        sb.Append($"description: The engine, runtimes, features and patches {recipe} was last tested with.\n");
        sb.Append("author: Gamey\n");
        sb.Append("kind: lock\n");
        sb.Append($"protocol: {KeyHints.UsualProtocol}\n");
        sb.Append($"recipe: {recipe}\n");
        sb.Append($"tested: \"{tested}\"\n");
        if (!string.IsNullOrWhiteSpace(note)) sb.Append($"note: \"{note.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"\n");
        sb.Append($"engine: \"{s.Engine}\"\n");
        if (s.Runtimes.Count > 0)
        {
            sb.Append("\nruntimes:\n");
            foreach (var (k, v) in s.Runtimes) sb.Append($"  {k}: \"{v}\"\n");
        }
        void Fixes(string key, string word, IEnumerable<KeyValuePair<string, LockedFix>> items)
        {
            var list = items.ToList();
            if (list.Count == 0) return;
            sb.Append($"\n{key}:\n");
            foreach (var (k, f) in list)
            {
                sb.Append($"  - {word}: {k}\n    version: {f.Version}\n    hash: {f.Hash}\n");
                if (f.Options.Count > 0) sb.Append($"    options: [{string.Join(", ", f.Options)}]\n");
            }
        }
        Fixes("features", "feature", s.Features);
        Fixes("patches", "patch", s.Patches);
        return sb.ToString();
    }

    /// <summary>Reads a lock file; null with a message when it can't be understood.</summary>
    public static RecipeLockFile? Read(string text, out string? problem)
    {
        problem = null;
        YamlMappingNode root;
        try
        {
            var y = new YamlStream();
            y.Load(new StringReader(text));
            if (y.Documents.Count == 0 || y.Documents[0].RootNode is not YamlMappingNode m) { problem = "The lock file is empty."; return null; }
            root = m;
        }
        catch (YamlDotNet.Core.YamlException ex) { problem = $"The lock file can't be read: {ex.Message}"; return null; }

        string? Scalar(string key) => root.Children.TryGetValue(new YamlScalarNode(key), out var n) ? (n as YamlScalarNode)?.Value : null;
        var lockFile = new RecipeLockFile
        {
            Recipe = Scalar("recipe") ?? "", Tested = Scalar("tested") ?? "", Note = Scalar("note"),
            Snapshot = new LockSnapshot { Engine = Scalar("engine") ?? "" },
        };
        if (root.Children.TryGetValue(new YamlScalarNode("engine"), out var en)) lockFile.Lines["engine"] = (int)en.Start.Line;
        if (root.Children.TryGetValue(new YamlScalarNode("runtimes"), out var rn))
        {
            if (rn is not YamlMappingNode rm) { problem = "'runtimes' must be a block of name: value lines."; return null; }
            foreach (var (k, v) in rm.Children)
            {
                var name = (k as YamlScalarNode)?.Value ?? "";
                lockFile.Lines[$"runtimes.{name}"] = (int)k.Start.Line;
                lockFile.Snapshot.Runtimes[name] = (v as YamlScalarNode)?.Value ?? "";
            }
        }
        foreach (var (section, word) in new[] { ("features", "feature"), ("patches", "patch") })
        {
            if (!root.Children.TryGetValue(new YamlScalarNode(section), out var sn)) continue;
            if (sn is not YamlSequenceNode sq) { problem = $"'{section}' must be a list of '- {word}: <name>' items."; return null; }
            foreach (var item in sq.Children)
            {
                string? Field(string key) => item is YamlMappingNode im && im.Children.TryGetValue(new YamlScalarNode(key), out var n) ? (n as YamlScalarNode)?.Value : null;
                var name = Field(word);
                if (name is null || !FixVersion.TryParse(Field("version"), out var version) || Field("hash") is not { Length: > 0 } tag)
                { problem = $"{section}: every item needs '{word}', 'version' and 'hash'."; return null; }
                var options = item is YamlMappingNode om && om.Children.TryGetValue(new YamlScalarNode("options"), out var on) && on is YamlSequenceNode oq
                    ? oq.Children.Select(o => (o as YamlScalarNode)?.Value ?? "").ToList() : [];
                lockFile.Lines[$"{section}.{name}"] = (int)item.Start.Line;
                (section == "features" ? lockFile.Snapshot.Features : lockFile.Snapshot.Patches)[name] = new LockedFix(version, tag, options);
            }
        }
        if (lockFile.Recipe.Length == 0) problem = "The lock file doesn't say which setup it is for (recipe:).";
        return problem is null ? lockFile : null;
    }

    /// <summary>
    /// A YAML body in a stable form, for hashing what a feature does: keys sorted, comments gone, and the words that only
    /// describe it (name, description, author, icon, version, scope, debug tags) left out, so rewording never counts as a change.
    /// </summary>
    public static string Canonical(YamlNode node, ISet<string>? skipTop = null)
    {
        var sb = new StringBuilder();
        Write(node, skipTop);
        return sb.ToString();

        void Write(YamlNode n, ISet<string>? skip)
        {
            switch (n)
            {
                case YamlScalarNode s: sb.Append('"').Append((s.Value ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"")).Append('"'); break;
                case YamlSequenceNode q:
                    sb.Append('[');
                    foreach (var c in q.Children) { Write(c, null); sb.Append(','); }
                    sb.Append(']');
                    break;
                case YamlMappingNode m:
                    sb.Append('{');
                    foreach (var (k, v) in m.Children.Select(kv => ((kv.Key as YamlScalarNode)?.Value ?? "", kv.Value)).OrderBy(kv => kv.Item1, StringComparer.Ordinal))
                    {
                        if (k == "description" || skip?.Contains(k) == true) continue;
                        sb.Append('"').Append(k).Append("\":");
                        Write(v, null);
                        sb.Append(',');
                    }
                    sb.Append('}');
                    break;
            }
        }
    }

    /// <summary>Top-level keys of a feature that don't change what it does, or are hashed separately (options).</summary>
    public static readonly ISet<string> FeatureWordsOnly = new HashSet<string> { "name", "author", "kind", "protocol", "icon", "icon_sha256", "version", "scope", "debug", "options" };
}
