using Gamey.Core.Language;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests.Language;

/// <summary>What the editor extension gets from `gamey lsp`: places, completion, hover, go-to, fixes and checked code blocks.</summary>
public class LanguageServiceTests
{
    private static readonly Lazy<RecipeLanguageService> Shared = new(() => new RecipeLanguageService(new RecipeWorkspace(TestPaths.RecipesRoot())));
    private static RecipeLanguageService Service => Shared.Value;
    private static string Root => TestPaths.RecipesRoot();

    /// <summary>The cursor at the '‸' in the text.</summary>
    private static (string Text, int Line, int Col) Cursor(string withBar)
    {
        var lines = withBar.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains('‸'));
        var col = lines[line].IndexOf('‸');
        lines[line] = lines[line].Remove(col, 1);
        return (string.Join('\n', lines), line, col);
    }

    private static IReadOnlyList<string> Labels(string withBar, string file = "zz-test.yml")
    {
        var (text, line, col) = Cursor(withBar);
        return Service.Complete(Path.Combine(Root, file), text, line, col).Select(c => c.Label).ToList();
    }

    [Theory]
    [InlineData("kind: feature\noptions:\n  hud:\n    ‸", "feature-option")]
    [InlineData("kind: feature\ndebug:\n  caps:\n    ‸", "debug-tag")]
    [InlineData("kind: feature\nnative:\n  - name: x\n    ‸", "native")]
    [InlineData("kind: recipe\nuses:\n  - ‸", "uses")]
    [InlineData("kind: recipe\nuses:\n  - feature: metal\n    ‸", "uses")]
    [InlineData("kind: recipe\nwine:\n  ‸", "wine")]
    [InlineData("kind: recipe\nsetup:\n  - download:\n      ‸", "download-step")]
    [InlineData("kind: engine\ndependencies:\n  - name: x\n    steps:\n      - ‸", "build-step")]
    [InlineData("kind: runtime\nversions:\n  \"1\":\n    download:\n      ‸", "download")]
    [InlineData("kind: patch\nsource:\n  ‸", "patch-source")]
    [InlineData("kind: game\ninstalls:\n  - name: Steam\n    ‸", "game-install")]
    [InlineData("‸", "@recipe")]
    public void Knows_which_place_the_cursor_is_in(string withBar, string place)
    {
        var (text, line, col) = Cursor(withBar);
        Assert.Equal(place, YamlContext.At(text, line, col).Place);
    }

    [Fact]
    public void Top_level_keys_come_from_KeyHints_without_the_ones_already_there()
    {
        var labels = Labels("name: X\nkind: feature\nversion: 1\n‸");
        Assert.Contains("scope", labels);
        Assert.Contains("protocol", labels);
        Assert.Contains("native", labels);
        Assert.DoesNotContain("version", labels);
        Assert.DoesNotContain("name", labels);
    }

    [Fact]
    public void A_feature_item_offers_every_feature_and_then_only_its_version_and_options()
    {
        var names = Labels("uses:\n  - feature: ‸");
        Assert.Contains("metal", names);
        Assert.Contains("raw-mouse", names);
        Assert.Equal(["version", "options"], Labels("uses:\n  - feature: metal\n    ‸"));
    }

    [Fact]
    public void Options_of_the_feature_on_the_same_item()
    {
        var metal = Service.Workspace.Find(KeyHints.Feature, "metal")!;
        Assert.NotEmpty(metal.Options);
        Assert.Equal(metal.Options.Keys.Order(), Labels("uses:\n  - feature: metal\n    options:\n      - ‸").Order());
    }

    [Fact]
    public void Choices_for_wine_settings()
    {
        Assert.Equal(KeyHints.SyncModes, Labels("wine:\n  sync: ‸"));
        Assert.Contains("Windows 10", Labels("wine:\n  windows_version: ‸"));
        Assert.Contains("native then builtin", Labels("dll_overrides:\n  dxgi: ‸"));
    }

    [Fact]
    public void Placeholders_after_a_brace()
    {
        var labels = Labels("environment:\n  A: \"{‸\"");
        Assert.Contains("{bottle}", labels);
        Assert.Contains("{game_program}", labels);
        Assert.Contains("{runtime:d3dmetal}", labels);
        Assert.Contains("{native:d3dm-pso-shim}", labels);
        // engines have their own words
        Assert.Contains("{source}", Labels("kind: engine\nbuild:\n  - script: |\n      cd {‸", Path.Combine("engines", "zz.yml")));
    }

    [Fact]
    public void An_empty_file_offers_a_template_of_the_kind_its_folder_holds()
    {
        var c = Service.Complete(Path.Combine(Root, "features", "zz-new.yml"), "", 0, 0);
        var t = Assert.Single(c, x => x.Kind == ItemKind.Snippet);
        Assert.Contains("kind: feature", t.Insert);
        Assert.Contains($"protocol: {KeyHints.UsualProtocol}", t.Insert);
    }

    [Fact]
    public void An_empty_recipe_offers_templates_for_mac_games_that_fit_the_protocol()
    {
        var file = Path.Combine(Root, "zz-new.yml");
        var all = Service.Complete(file, "", 0, 0).Where(x => x.Kind == ItemKind.Snippet).OrderBy(x => x.SortText, StringComparer.Ordinal).ToList();
        Assert.Equal(["New recipe file", "New recipe file: Mac game from Steam", "New recipe file: Mac game from the App Store"], all.Select(x => x.Label));
        foreach (var t in all.Skip(1))
            Assert.True(new RecipeResolver(Root).Resolve(System.Text.RegularExpressions.Regex.Replace(t.Insert, @"\$\{\d+:([^}]*)\}", "$1"), file).IsMacOS);
    }

    [Fact]
    public void Hover_on_a_feature_shows_its_card_and_who_uses_it()
    {
        var text = "uses:\n  - feature: metal\n";
        var md = Service.Hover(Path.Combine(Root, "zz.yml"), text, 1, 15)!;
        Assert.Contains("Metal", md);
        Assert.Contains("**Used by:**", md);
        Assert.Contains("**Options:**", md);
    }

    [Fact]
    public void Hover_on_a_key_shows_its_help()
    {
        var md = Service.Hover(Path.Combine(Root, "zz.yml"), "wine:\n  sync: msync\n", 1, 3)!;
        Assert.Contains("msync is the fast choice", md);
    }

    [Fact]
    public void Go_to_and_references_follow_names()
    {
        var def = Service.Definition("uses:\n  - feature: raw-mouse\n", 1, 15)!;
        Assert.Equal(Path.Combine(Root, "features", "raw-mouse.yml"), def.File);
        var tests = Service.Definition("kind: feature\ntests:\n  - metal\n", 2, 5)!;
        Assert.Equal(Path.Combine(Root, "tests", "metal.yml"), tests.File);
        var refs = Service.References(Path.Combine(Root, "features", "metal.yml"), File.ReadAllText(Path.Combine(Root, "features", "metal.yml")), 0, 0);
        Assert.Contains(refs, r => Path.GetFileName(r.File) == "overwatch-base.yml");
    }

    [Fact]
    public void A_typo_gets_a_quick_fix()
    {
        var file = Path.Combine(Root, "overwatch-base.yml");
        var text = File.ReadAllText(file).Replace("\nuses:", "\nusess:");
        var d = Assert.Single(Service.Diagnose(file, text), x => x.Fix is not null);
        Assert.Equal("Change 'usess' to 'uses'", d.Fix!.Title);
        Assert.Equal("uses", d.Fix.NewText);
        Assert.Equal("usess", text.Split('\n')[d.Line][d.Fix.StartColumn..d.Fix.EndColumn]);
    }

    [Fact]
    public void A_protocol_newer_than_Gamey_is_an_error()
    {
        var file = Path.Combine(Root, "overwatch-base.yml");
        var text = File.ReadAllText(file).Replace("protocol: 1", "protocol: 99");
        Assert.Contains(Service.Diagnose(file, text), d => d.Severity == Severity.Error && d.Message.Contains("protocol 99"));
        var missing = File.ReadAllText(file).Replace("protocol: 1\n", "");
        Assert.DoesNotContain(Service.Diagnose(file, missing), d => d.Message.Contains("protocol"));
    }

    [Fact]
    public void Links_mark_names_that_point_at_other_files()
    {
        var text = File.ReadAllText(Path.Combine(Root, "games", "endfield.yml"));
        var links = Service.Links(text);
        Assert.Equal(["endfield-gryphlink", "endfield-steam"], links.Select(l => l.Name));
        var lines = text.Split('\n');
        foreach (var l in links)
        {
            Assert.Equal(KeyHints.Recipe, l.Kind);
            Assert.Equal(l.Name, lines[l.Line].Substring(l.Start, l.Length));
            Assert.Equal(Path.Combine(Root, l.Name + ".yml"), l.File);
        }
        var odd = Service.Links("uses:\n  - feature: no-such-thing\n  - feature: metal\ntests:\n  - metal\n");
        Assert.Null(odd[0].File);
        Assert.NotNull(odd[1].File);
        Assert.Equal(KeyHints.Test, odd[2].Kind);
    }

    [Fact]
    public void Every_code_block_gets_an_edit_button()
    {
        string Lenses(string rel) => string.Join(" | ", Service.BlockLenses(Path.Combine(Root, rel), File.ReadAllText(Path.Combine(Root, rel))).Select(l => $"{l.Command}:{l.Name}"));
        Assert.Equal("gamey.editBlock:d3dm-pso-shim", Lenses("features/d3dmetal-pso-fix.yml"));
        Assert.Equal("gamey.editBlock:program | gamey.editBlock:driver", Lenses("tests/metal.yml"));
        Assert.Equal("gamey.editPatch:wine-d3dkmt-queryregistry", Lenses("patches/wine-d3dkmt-queryregistry.yml"));
        var steps = Service.BlockLenses(Path.Combine(Root, "engines", "cx-wine-26.3.yml"), File.ReadAllText(Path.Combine(Root, "engines", "cx-wine-26.3.yml")));
        Assert.Equal(steps.Count, steps.Select(s => s.Name).Distinct().Count());   // every step its own file name
    }

    [Fact]
    public void Line_hints_describe_used_features()
    {
        var hints = Service.LineHints("uses:\n  - feature: raw-mouse\n");
        var h = Assert.Single(hints);
        Assert.Equal(1, h.Line);
    }

    [Fact]
    public void Code_blocks_are_found_with_their_first_line_and_indent()
    {
        var text = "kind: feature\nnative:\n  - name: x\n    arch: arm64\n    source: |\n      int main(void) {\n        return 0;\n      }\n";
        var b = Assert.Single(EmbeddedBlocks.Find(text));
        Assert.Equal(BlockLanguage.MacC, b.Language);
        Assert.Equal(6, b.FirstLine);   // 1-based document line of "int main"
        Assert.Equal(6, b.Indent);
        Assert.Equal("arm64", b.Arch);
    }

    [Fact]
    public void A_broken_hunk_is_reported_on_its_header()
    {
        var ok = "--- a/x.c\n+++ b/x.c\n@@ -1,2 +1,2 @@\n a\n-b\n+c\n";
        Assert.Empty(ScriptChecker.CheckDiff(ok));
        var bad = "--- a/x.c\n+++ b/x.c\n@@ -1,3 +1,2 @@\n a\n-b\n+c\n";
        var f = Assert.Single(ScriptChecker.CheckDiff(bad));
        Assert.Equal(3, f.Line);
        Assert.Contains("3 old", f.Message);
    }

    [Fact]
    public async Task Shell_steps_are_checked_with_bash()
    {
        var checker = new ScriptChecker(Path.Combine(Path.GetTempPath(), "gamey-lsp-tests"), () => null);
        var text = "kind: engine\nbuild:\n  - name: x\n    script: |\n      if true; then\n        echo hi\n";
        var d = await checker.CheckAsync(text, CancellationToken.None);
        Assert.Contains(d, x => x.Severity == Severity.Error && x.Source == "bash" && x.Line >= 4);
    }

    /// <summary>Every shipped file's code blocks compile (where the compiler is installed): the editor shows no errors on them.</summary>
    [Fact]
    public async Task Shipped_code_blocks_have_no_errors()
    {
        var checker = new ScriptChecker(Path.Combine(Path.GetTempPath(), "gamey-lsp-tests"), () => null);
        foreach (var f in Directory.EnumerateFiles(Root, "*.yml", SearchOption.AllDirectories))
        {
            var errors = (await checker.CheckAsync(File.ReadAllText(f), CancellationToken.None)).Where(d => d.Severity == Severity.Error).ToList();
            Assert.True(errors.Count == 0, $"{Path.GetRelativePath(Root, f)}: {string.Join("; ", errors.Select(e => $"{e.Line + 1}: {e.Message}"))}");
        }
    }
}
