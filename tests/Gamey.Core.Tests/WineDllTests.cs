using Gamey.Core.Bottles;
using Gamey.Core.Recipes;
using Xunit;

namespace Gamey.Core.Tests;

/// <summary>`wine_dlls:` – a Wine DLL under another name for the bottles using a feature (e.g. nvngx-on-metalfx.dll as nvngx.dll).</summary>
public class WineDllTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("gamey-winedll").FullName;
    public void Dispose() => Directory.Delete(_root, true);

    private string Write(string rel, string text)
    {
        var p = Path.Combine(_root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
        return p;
    }

    private ResolveResult Run(string rel, params FeatureUse[] extra)
    {
        var path = Path.Combine(_root, rel);
        return new RecipeResolver(_root).Resolve(File.ReadAllText(path), path, extra);
    }

    private const string Feature = """
        name: fx
        kind: feature
        wine_dlls:
          - name: nvngx.dll
            from: "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll"
            unix: "{engine}/lib/external/libd3dshared.dylib"
        environment:
          WINEDLLPATH: "{engine}/lib/wine:{mods}/wine-dlls"
        """;

    [Fact]
    public void A_wine_dll_is_collected_and_reaches_the_bottle_settings()
    {
        Write("features/fx.yml", Feature);
        Write("game.yml", "name: game\n");

        var r = Run("game.yml", new FeatureUse { Name = "fx" });   // switched on for one bottle only

        Assert.Empty(r.Diagnostics);
        var d = Assert.Single(r.WineDlls);
        Assert.Equal(("nvngx.dll", "fx"), (d.Name, d.Feature));
        Assert.Equal("{engine}/lib/external/libd3dshared.dylib", d.Unix);
        Assert.Equal("{engine}/lib/wine:{mods}/wine-dlls", r.Get("environment.WINEDLLPATH"));
        Assert.Single(BottleSettings.From(r).WineDlls);
        Assert.Empty(Run("game.yml").WineDlls);                      // other bottles: nothing
    }

    [Theory]
    [InlineData("  - name: nvngx\n    from: x\n", "not a usable DLL name")]
    [InlineData("  - name: nvngx.dll\n", "has no 'from'")]
    [InlineData("  name: nvngx.dll\n", "must be a list")]
    public void Bad_entries_are_errors(string body, string message)
    {
        Write("features/fx.yml", "name: fx\nkind: feature\nwine_dlls:\n" + body);
        Write("game.yml", "name: game\nuses:\n  - feature: fx\n");

        Assert.Contains(Run("game.yml").Diagnostics, x => x.Message.Contains(message));
    }

    [Fact]
    public void Links_are_made_under_the_new_name_and_old_ones_removed()
    {
        var engine = Path.Combine(_root, "engine");
        var dll = Write("engine/lib/wine/x86_64-windows/nvngx-on-metalfx.dll", "pe");
        var so = Write("engine/lib/external/libd3dshared.dylib", "macho");
        Directory.CreateDirectory(Path.Combine(engine, "bin"));
        var wine = Path.Combine(engine, "bin", "wine");
        var layout = new BottleLayout(Path.Combine(_root, "bottle"));
        var settings = new BottleSettings
        {
            WineDlls = [new WineDll { Name = "nvngx.dll", From = "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll", Unix = "{engine}/lib/external/libd3dshared.dylib", Feature = "fx" }],
        };
        var stale = Path.Combine(WineDllLinks.Root(layout), "x86_64-windows", "old.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(stale)!);
        File.WriteAllText(stale, "x");

        var first = WineDllLinks.Apply(layout, wine, settings);

        Assert.Equal(dll, new FileInfo(Path.Combine(WineDllLinks.Root(layout), "x86_64-windows", "nvngx.dll")).LinkTarget);
        Assert.Equal(so, new FileInfo(Path.Combine(WineDllLinks.Root(layout), "x86_64-unix", "nvngx.so")).LinkTarget);
        Assert.False(File.Exists(stale));
        Assert.Equal(3, first.Count);
        Assert.Empty(WineDllLinks.Apply(layout, wine, settings));   // nothing to do the second time

        settings.WineDlls.Clear();
        WineDllLinks.Apply(layout, wine, settings);
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(WineDllLinks.Root(layout), "x86_64-windows")));
    }

    [Fact]
    public void The_dlls_are_also_real_files_in_system32_replacing_wines_stand_ins()
    {
        var engine = Path.Combine(_root, "engine2");
        Write("engine2/lib/wine/x86_64-windows/nvngx-on-metalfx.dll", "the-real-dll-bytes");
        Directory.CreateDirectory(Path.Combine(engine, "bin"));
        var wine = Path.Combine(engine, "bin", "wine");
        var layout = new BottleLayout(Path.Combine(_root, "bottle2"));
        var system32 = Path.Combine(layout.DriveC, "windows", "system32");
        Directory.CreateDirectory(system32);
        File.WriteAllText(Path.Combine(system32, "nvngx.dll"), "stub");                  // what Wine leaves for a name it found on WINEDLLPATH
        var settings = new BottleSettings
        {
            WineDlls =
            [
                new WineDll { Name = "nvngx.dll", From = "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll", Feature = "fx" },
                new WineDll { Name = "_nvngx.dll", From = "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll", Feature = "fx" },
            ]
        };

        var first = WineDllLinks.Apply(layout, wine, settings);

        Assert.Equal("the-real-dll-bytes", File.ReadAllText(Path.Combine(system32, "nvngx.dll")));     // the stand-in is replaced
        Assert.Equal("the-real-dll-bytes", File.ReadAllText(Path.Combine(system32, "_nvngx.dll")));    // and the missing one made
        Assert.Null(new FileInfo(Path.Combine(system32, "nvngx.dll")).LinkTarget);                     // real files, not links
        Assert.Contains("_nvngx.dll copied into system32", first);
        Assert.Empty(WineDllLinks.Apply(layout, wine, settings));                                      // cheap to repeat
    }

    [Fact]
    public async Task An_inline_patch_is_pinned_by_its_text_and_written_for_the_build()
    {
        var recipes = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../recipes"));
        var def = Gamey.Core.Engines.PatchDefinition.Load(Path.Combine(recipes, "patches", "wine-d3dkmt-queryregistry.yml"));

        Assert.DoesNotContain(def.Validate(), p => p.IsError);
        Assert.StartsWith("--- a/dlls/win32u/d3dkmt.c", def.Source!.Diff);
        Assert.Contains("\n \n", def.Source.Diff);   // blank context lines keep their single space
        var file = await new Gamey.Core.Engines.PatchTools(_root).FetchPatchAsync(def);
        Assert.Equal(def.Source.Sha256, Gamey.Core.Util.Hashing.Sha256File(file));

        def.Source.Diff += "x";
        Assert.Contains(def.Validate(), p => p.IsError && p.Message.Contains("changed since it was pinned"));
    }

    [Fact]
    public void A_missing_source_file_is_a_clear_error()
    {
        var layout = new BottleLayout(Path.Combine(_root, "bottle"));
        var settings = new BottleSettings { WineDlls = [new WineDll { Name = "nvngx.dll", From = "{bottle}/nope.dll", Feature = "fx" }] };

        var ex = Assert.Throws<BottleException>(() => WineDllLinks.Apply(layout, "/usr/bin/wine", settings));
        Assert.Contains("doesn't exist", ex.Message);
    }

    [Fact]
    public void The_metalfx_feature_in_the_recipes_folder_resolves_cleanly()
    {
        var recipes = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../recipes"));
        var text = File.ReadAllText(Path.Combine(recipes, "features", "metalfx-dlss.yml"));
        var r = new RecipeResolver(recipes).Resolve("name: t\nengine: cx-wine-26.3\nuses:\n  - feature: metalfx-dlss\n    options: [nvidia]\n", Path.Combine(recipes, "t.yml"));

        Assert.DoesNotContain(r.Diagnostics, d => d.Severity == Severity.Error);
        Assert.Equal(["nvngx.dll", "_nvngx.dll"], r.WineDlls.Select(d => d.Name));
        Assert.Equal(@"C:\windows\system32", r.Get("environment.WINE_D3DKMT_DRIVERSTORE"));
        Assert.Contains(r.Patches, p => p.Name == "wine-d3dkmt-queryregistry");
        Assert.Equal("0x10DE", r.Get("environment.D3DM_VENDOR_ID"));
        Assert.Equal("1", r.Get("environment.D3DM_ENABLE_METALFX"));
        Assert.Contains("wine_dlls", text);
    }
}
