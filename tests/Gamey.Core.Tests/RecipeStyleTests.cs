using System.Text.RegularExpressions;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>
/// One style for every file under recipes/ (docs/recipe-style.md), so a new game's recipes can copy any of them:
/// a banner header, keys in a fixed order, environment values as quoted strings, and debug tags that say what they do.
/// </summary>
public class RecipeStyleTests
{
    private static readonly Regex Rule = new(@"^# ─{20,}$");
    private static readonly Regex TopKey = new(@"^([a-z_0-9]+):");

    /// <summary>The order of top-level keys. Engines and tests are left out: their order follows the build and the test.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> KeyOrder = new Dictionary<string, string[]>
    {
        ["recipe"] = ["name", "description", "author", "kind", "protocol", "wip", "icon", "icon_sha256", "platform", "store", "engine", "game_program", "game_engine", "graphics_api", "wine", "uses", "shader_warmup", "environment", "registry", "dll_overrides", "setup", "launch"],
        ["feature"] = ["name", "description", "author", "kind", "protocol", "version", "scope", "icon", "icon_sha256", "extends", "uses", "needs_engine", "swaps_engine", "conflicts", "patches", "native", "wine_dlls", "wine", "environment", "registry", "dll_overrides", "setup", "launch", "tests", "options", "debug"],
        ["patch"] = ["name", "description", "author", "kind", "protocol", "version", "scope", "target", "base", "license", "source", "after", "provides"],
        ["game"] = ["name", "description", "author", "kind", "protocol", "wip", "free", "icon", "icon_sha256", "installs"],
        ["lock"] = ["name", "description", "author", "kind", "protocol", "recipe", "tested", "note", "engine", "runtimes", "features", "patches"],
    };

    public static IEnumerable<object[]> Files() =>
        Directory.EnumerateFiles(TestPaths.RecipesRoot(), "*.yml", SearchOption.AllDirectories).Order()
            .Select(f => new object[] { Path.GetRelativePath(TestPaths.RecipesRoot(), f) });

    private static string[] Lines(string rel) => File.ReadAllText(Path.Combine(TestPaths.RecipesRoot(), rel)).Split('\n');

    private static string KindOf(string[] lines) =>
        lines.FirstOrDefault(l => l.StartsWith("kind:"))?["kind:".Length..].Trim() ?? "recipe";

    [Theory]
    [MemberData(nameof(Files))]
    public void Starts_with_a_short_banner_header(string rel)
    {
        var lines = Lines(rel);
        Assert.True(Rule.IsMatch(lines[0]), $"{rel}: the first line must be the banner rule  # ───…");
        var close = Array.FindIndex(lines, 1, l => Rule.IsMatch(l));
        var minClose = KindOf(lines) == "game" ? 2 : 3; // a game's banner is just its title; its description says the rest
        Assert.True(close >= minClose, $"{rel}: the banner needs a title line" + (minClose > 2 ? " and a line saying what it is for" : ""));
        Assert.True(close <= 11, $"{rel}: the banner has {close + 1} lines; keep it at 12 at most and put background in docs/");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Top_level_keys_come_in_the_usual_order(string rel)
    {
        var lines = Lines(rel);
        if (!KeyOrder.TryGetValue(KindOf(lines), out var order)) return;
        var keys = lines.Select(l => TopKey.Match(l)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToList();
        var expected = order.Where(keys.Contains).ToList();
        Assert.Equal(expected, keys.Where(order.Contains).ToList());
    }

    /// <summary>Every file says which recipe protocol it is written in (docs/protocol.md), right after kind.</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void Says_which_protocol_it_is_written_in(string rel)
    {
        var lines = Lines(rel);
        var kindAt = Array.FindIndex(lines, l => l.StartsWith("kind:"));
        Assert.True(kindAt >= 0 && lines.Length > kindAt + 1 && Regex.IsMatch(lines[kindAt + 1], @"^protocol: [1-9][0-9]*\s*$"),
            $"{rel}: add  protocol: {Gamey.Core.Recipes.KeyHints.UsualProtocol}  on the line after kind");
    }

    /// <summary>Shared building blocks say which version they are (locks compare it) and what they are for (scope).</summary>
    [Theory]
    [MemberData(nameof(Files))]
    public void Features_and_patches_have_a_version_and_a_scope(string rel)
    {
        var lines = Lines(rel);
        if (KindOf(lines) is not ("feature" or "patch")) return;
        Assert.True(lines.Any(l => Regex.IsMatch(l, @"^version: [1-9][0-9]*(\.[0-9]+)?\s*$")), $"{rel}: add  version: 1  under kind (raise it whenever what it does changes)");
        Assert.True(lines.Any(l => l.StartsWith("scope:")), $"{rel}: add  scope: generic  or say what it is for (game, game_engine, graphics_api, launcher, anticheat, protection, sync)");
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Environment_values_are_quoted_strings(string rel)
    {
        var lines = Lines(rel);
        int? envIndent = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var l = lines[i];
            var indent = l.Length - l.TrimStart().Length;
            if (Regex.Match(l, @"^( *)environment:\s*$") is { Success: true } env) { envIndent = env.Groups[1].Length; continue; }
            if (envIndent is not null && l.Trim().Length > 0 && indent <= envIndent) envIndent = null;
            if (envIndent is null) continue;
            var m = Regex.Match(l, @"^( +)[A-Za-z_][A-Za-z0-9_]*: (.+)$");
            if (!m.Success || m.Groups[1].Length != envIndent + 2) continue;
            Assert.True(m.Groups[2].Value[0] is '"' or '\'', $"{rel}:{i + 1}: write environment values as quoted strings, e.g. \"1\":  {l.Trim()}");
        }
    }

    [Theory]
    [MemberData(nameof(Files))]
    public void Debug_tags_say_whether_they_log_or_change_one_run(string rel)
    {
        var lines = Lines(rel);
        if (KindOf(lines) != "feature") return;
        var inDebug = false;
        for (var i = 0; i < lines.Length; i++)
        {
            if (Regex.IsMatch(lines[i], @"^\S")) inDebug = lines[i].StartsWith("debug:");
            var m = Regex.Match(lines[i], "^    description: \"?(.*)");
            if (!inDebug || !m.Success) continue;
            var kind = lines.Skip(i).Take(4).FirstOrDefault(l => l.Trim().StartsWith("kind:"))?.Split(':')[1].Trim() ?? "log";
            string[] starts = kind == "flag" ? ["For one run"] : ["Logs", "Records", "Saves"];
            Assert.True(starts.Any(m.Groups[1].Value.StartsWith),
                $"{rel}:{i + 1}: a {kind} tag's description starts with {string.Join(" / ", starts.Select(s => $"\"{s}\""))}");
        }
    }
}
