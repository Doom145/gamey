using YamlDotNet.RepresentationModel;

namespace Gamey.Core.Recipes;

/// <summary>
/// `scope:` of a feature, a feature option or a patch: what it is for. `scope: generic` works for any game; otherwise a
/// block of keys (game, game_engine, graphics_api, launcher, anticheat, protection, sync), each one value or a list.
/// It describes and warns, it never switches anything on: a recipe whose game doesn't match gets a warning, not an error.
/// </summary>
public sealed class FixScope
{
    /// <summary>Keys a scope may have, with what they mean. The first five are checked against the recipe.</summary>
    public static readonly IReadOnlyDictionary<string, string> Keys = new Dictionary<string, string>
    {
        ["platform"] = "what the game runs on (windows, macos), checked against the recipe's platform; without it: windows",
        ["game"] = "the game programs it acts on (e.g. Endfield.exe), checked against the recipe's game_program",
        ["game_engine"] = "the game engines it works with (unity, unreal, …), checked against the recipe's game_engine",
        ["graphics_api"] = "the DirectX versions it works with (dx11, dx12), checked against the recipe's graphics_api",
        ["sync"] = "the Wine sync mode it needs (msync), checked against the recipe's wine.sync",
        ["launcher"] = "the launcher it is for (battlenet, gryphlink, steam)",
        ["anticheat"] = "the anti-cheat it is for (ace)",
        ["protection"] = "the copy protection it is for (tpshell)",
    };

    public bool Generic { get; init; }
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Values { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    public IReadOnlyList<string> Of(string key) => Values.TryGetValue(key, out var v) ? v : [];

    /// <summary>One short line: "generic" or "graphics_api dx11 · game_engine unity".</summary>
    public string Describe() => Generic ? "generic" : string.Join(" · ", Values.Select(kv => $"{kv.Key} {string.Join(", ", kv.Value)}"));

    /// <summary>Reads a scope node; problems (unknown keys, empty values) go to <paramref name="problems"/> with their line.</summary>
    public static FixScope? Parse(YamlNode node, List<(string Message, int Line)> problems)
    {
        if (node is YamlScalarNode { Value: "generic" }) return new FixScope { Generic = true };
        if (node is not YamlMappingNode m)
        {
            problems.Add(("'scope' is either  generic  or a block of keys like  graphics_api: dx11.", (int)node.Start.Line));
            return null;
        }
        var values = new Dictionary<string, IReadOnlyList<string>>();
        foreach (var (k, v) in m.Children)
        {
            var key = (k as YamlScalarNode)?.Value ?? "";
            if (!Keys.ContainsKey(key))
            {
                problems.Add(($"'{key}' isn't a scope key. Use: {string.Join(", ", Keys.Keys)}.", (int)k.Start.Line));
                continue;
            }
            var list = v switch
            {
                YamlScalarNode s when !string.IsNullOrWhiteSpace(s.Value) => [s.Value!],
                YamlSequenceNode q when q.Children.All(c => c is YamlScalarNode { Value.Length: > 0 }) => q.Children.Select(c => ((YamlScalarNode)c).Value!).ToList(),
                _ => (List<string>?)null,
            };
            if (list is null || list.Count == 0) { problems.Add(($"scope.{key} needs a value or a list of values.", (int)v.Start.Line)); continue; }
            values[key] = list;
        }
        if (values.Count == 0 && problems.Count == 0) problems.Add(("An empty scope says nothing: write  scope: generic  or name what it is for.", (int)node.Start.Line));
        return new FixScope { Values = values };
    }

    /// <summary>The same, from a value YamlDotNet's object deserializer produced (patch files): a string or a mapping.</summary>
    public static FixScope? FromObject(object? value, List<(string Message, int Line)> problems)
    {
        if (value is null) return null;
        return Parse(ToNode(value), problems);
    }

    private static YamlNode ToNode(object value) => value switch
    {
        IDictionary<object, object> d => new YamlMappingNode(d.Select(kv => new KeyValuePair<YamlNode, YamlNode>(new YamlScalarNode(kv.Key?.ToString()), ToNode(kv.Value)))),
        IEnumerable<object> l when value is not string => new YamlSequenceNode(l.Select(ToNode)),
        _ => new YamlScalarNode(value?.ToString()),
    };

    /// <summary>
    /// What the recipe says about its game, to compare a scope with. Null fields are unknown and never warned about.
    /// </summary>
    public sealed record RecipeFacts(string? GameProgram, IReadOnlyList<string> GameEngine, IReadOnlyList<string> GraphicsApi, string? Sync, string Platform = Platforms.Windows);

    /// <summary>Works on this platform. A scope that doesn't name one is for Windows games, `generic` too: those fixes act on Wine.</summary>
    public bool Fits(string platform) => Of("platform") is { Count: > 0 } p ? p.Contains(platform) : platform == Platforms.Windows;

    /// <summary>Why this scope doesn't fit the recipe, or null when it fits (or nothing can be compared).</summary>
    public string? Mismatch(RecipeFacts facts)
    {
        if (!Fits(facts.Platform)) return facts.Platform == Platforms.MacOS ? "it is for Windows games in Wine, and this one is a Mac app" : "it is for Mac apps, and this game runs in Wine";
        if (Generic) return null;
        var why = new List<string>();
        if (Of("game") is { Count: > 0 } games && facts.GameProgram is { } program && !games.Contains(program, StringComparer.OrdinalIgnoreCase))
            why.Add($"it acts on {string.Join(", ", games)}, and this recipe's game is {program}");
        if (Of("game_engine") is { Count: > 0 } engines && facts.GameEngine.Count > 0 && !engines.Intersect(facts.GameEngine, StringComparer.OrdinalIgnoreCase).Any())
            why.Add($"it is for {string.Join("/", engines)} games, and this one is {string.Join("/", facts.GameEngine)}");
        if (Of("graphics_api") is { Count: > 0 } apis && facts.GraphicsApi.Count > 0 && !apis.Intersect(facts.GraphicsApi, StringComparer.OrdinalIgnoreCase).Any())
            why.Add($"it is for {string.Join("/", apis)}, and this game draws with {string.Join("/", facts.GraphicsApi)}");
        if (Of("sync") is { Count: > 0 } syncs && facts.Sync is { } sync && !syncs.Contains(sync, StringComparer.OrdinalIgnoreCase))
            why.Add($"it needs wine.sync {string.Join("/", syncs)}, and this recipe uses {sync}");
        return why.Count == 0 ? null : string.Join("; ", why);
    }
}
