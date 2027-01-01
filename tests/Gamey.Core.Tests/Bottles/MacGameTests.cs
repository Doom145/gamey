using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Native;
using Gamey.Core.Recipes;
using Gamey.Core.Util;
using Xunit;

namespace Gamey.Core.Tests.Bottles;

/// <summary>Games that are Mac apps: `platform: macos`, `store:`, and starting them without Wine.</summary>
public class MacGameTests : BottleTestBase
{
    private const string Id = "com.example.game";
    private const string Good = "name: G\nkind: recipe\nprotocol: 2\nplatform: macos\nstore:\n  name: app-store\n  app_id: \"6475033368\"\nuses:\n  - feature: metal-native\nlaunch:\n  app: com.example.game\n";

    private ResolveResult Resolve(string yaml) => new RecipeResolver(Recipes).Resolve(yaml, Path.Combine(Recipes, "g.yml"));
    private static List<string> Errors(ResolveResult r) => r.Diagnostics.Where(d => d.Severity == Severity.Error).Select(d => d.Message).ToList();

    // ---------------------------------------------------------------- the recipe

    [Fact]
    public void A_mac_recipe_resolves_with_its_store_and_app()
    {
        var r = Resolve(Good);
        Assert.Empty(r.Diagnostics);
        var s = BottleSettings.From(r);
        Assert.True(s.IsMacOS);
        Assert.Equal(("app-store", "6475033368", Id), (s.Store, s.StoreAppId, s.Launch.App));
    }

    [Theory]
    [InlineData("engine: cx-wine-26.3\n", "'engine'")]
    [InlineData("game_program: Game.exe\n", "'game_program'")]
    [InlineData("wine:\n  sync: msync\n", "'wine'")]
    [InlineData("registry:\n  HKCU\\Software\\X:\n    A: \"1\"\n", "'registry'")]
    [InlineData("dll_overrides:\n  d3d11: native\n", "'dll_overrides'")]
    [InlineData("environment:\n  DYLD_INSERT_LIBRARIES: \"/x.dylib\"\n", "DYLD_INSERT_LIBRARIES")]
    [InlineData("setup:\n  - download:\n      url: https://x/y\n      sha256: aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\n      as: y.exe\n", "'setup'")]
    public void What_only_wine_understands_is_an_error_in_a_mac_recipe(string extra, string named) =>
        Assert.Contains(Errors(Resolve(Good + extra)), m => m.Contains(named));

    [Fact]
    public void Features_for_wine_and_for_mac_apps_dont_mix()
    {
        Assert.Contains(Errors(Resolve(Good.Replace("metal-native", "game-arguments"))), m => m.Contains("'game-arguments' is for Windows games"));   // scope: generic means any Windows game
        Assert.Contains(Errors(Resolve("name: W\nuses:\n  - feature: metal-native\n")), m => m.Contains("'metal-native' is for Mac apps"));
    }

    [Fact]
    public void Mac_needs_protocol_2_so_that_older_gameys_ask_for_an_update()
    {
        Assert.Contains(Errors(Resolve(Good.Replace("protocol: 2", "protocol: 1"))), m => m.Contains("needs recipe protocol 2"));
        Assert.Contains(Errors(Resolve(Good.Replace("protocol: 2", "protocol: 3"))), m => m.Contains("written for recipe protocol 3"));
    }

    [Theory]
    [InlineData("platform: macos", "platform: linux", "isn't a platform")]
    [InlineData("name: app-store", "name: app-stor", "There is no store")]
    [InlineData("6475033368", "abc", "isn't an id")]
    [InlineData("  app_id: \"6475033368\"\n", "", "needs its 'app_id'")]
    [InlineData("platform: macos\n", "", "has no games for platform: windows")]
    [InlineData("name: app-store\n  app_id: \"6475033368\"", "name: battlenet", "can't install a Mac app from Battle.net yet")]
    [InlineData("  app: com.example.game\n", "  arguments: [-x]\n", "needs the app it starts")]
    [InlineData("com.example.game", "Game.app/x", "isn't a bundle id")]
    public void Mistakes_say_what_is_wrong(string from, string to, string message) =>
        Assert.Contains(Errors(Resolve(Good.Replace(from, to))), m => m.Contains(message));

    [Fact]
    public void A_windows_recipe_may_name_its_store_and_stays_protocol_1()
    {
        var r = new RecipeResolver(Recipes).ResolveSetup("overwatch-steam")!;
        Assert.False(r.IsMacOS);
        Assert.Equal(new StoreUse("steam", "2357570"), r.Store);
        var other = File.ReadAllText(Path.Combine(Recipes, "overwatch-steam.yml")).Replace("app_id: \"2357570\"", "app_id: \"730\"");
        Assert.Contains(Resolve(other).Diagnostics, d => d.Severity == Severity.Warning && d.Message.Contains("730"));
    }

    [Fact]
    public void Steam_is_still_recognised_in_a_recipe_without_store()
    {
        var file = Path.Combine(Recipes, "cs2-steam.yml");
        File.WriteAllText(file, File.ReadAllText(file).Replace("store:\n  name: steam\n  app_id: \"730\"\n", ""));
        var s = Assert.Single(Library.InstallStates(GameDefinition.LoadAll(Recipes).Single(g => g.Id == "cs2"), [], Recipes, Home));
        Assert.Equal((true, "730", new StoreUse("steam", "730")), (s.UsesSharedSteam, s.SteamAppId, s.Store!));
    }

    // ---------------------------------------------------------------- the app

    [Fact]
    public async Task A_steam_game_is_found_by_its_number_and_started_with_steam_open()
    {
        WriteRecipe("s", Good.Replace("name: app-store\n  app_id: \"6475033368\"", "name: steam\n  app_id: \"1289310\"").Replace("launch:\n  app: com.example.game\n", ""));
        Assert.Empty(Resolve(File.ReadAllText(Path.Combine(Recipes, "s.yml"))).Diagnostics);
        var service = Service(wineAvailable: false);
        service.Apps = Fake();
        await service.CreateAsync("s", "s");
        Assert.Contains("page is open in your browser", await service.OpenStoreAsync("s"));      // no Steam for Mac here
        Assert.Contains("open https://store.steampowered.com/about/", _ran);

        // The game lies in a library on another drive and still has the bundle id its engine starts with.
        var library = Path.Combine(Home, "other-drive");
        var common = Path.Combine(library, "steamapps", "common", "Game Folder");
        Directory.CreateDirectory(Path.Combine(SteamDir, "steamapps"));
        Directory.CreateDirectory(Path.Combine(common, "g.app", "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(SteamDir, "steamapps", "libraryfolders.vdf"), $"\"libraryfolders\"\n{{\n\t\"1\"\n\t{{\n\t\t\"path\"\t\t\"{library}\"\n\t}}\n}}\n");
        File.WriteAllText(Path.Combine(common, "g.app", "Contents", "Info.plist"), Plist("com.Company.ProductName"));
        File.WriteAllText(Path.Combine(common, "g.app", "Contents", "MacOS", "Game"), "");
        void Manifest(int flags) => File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_1289310.acf"), $"\"AppState\"\n{{\n\t\"appid\"\t\t\"1289310\"\n\t\"StateFlags\"\t\t\"{flags}\"\n\t\"installdir\"\t\t\"Game Folder\"\n}}\n");
        Manifest(1026);
        await Assert.ThrowsAsync<BottleException>(() => service.StartAsync("s"));                 // still downloading
        Manifest(4);

        _ps = "/Users/x/Library/Application Support/Steam/Steam.AppBundle/Steam/Contents/MacOS/steam_osx\n";
        await service.StartAsync("s");
        Assert.Contains($"open -a {common}/g.app --env SteamAppId=1289310 --env SteamGameId=1289310", _ran);
        Assert.DoesNotContain(_ran, r => r.StartsWith("open -g"));                                // Steam was open already

        Assert.True(await service.RemoveAppAsync("s"));
        Assert.Contains("open steam://uninstall/1289310", _ran);
        Assert.True(Directory.Exists(common));                                                    // that is Steam's work
    }

    [Fact]
    public async Task A_closed_steam_is_opened_first_and_waited_for()
    {
        Directory.CreateDirectory(Path.Combine(SteamDir, "logs"));
        var log = Path.Combine(SteamDir, "logs", "connection_log.txt");
        const string In = "[2026-12-31 16:16:59] [Logged On, 4, 7] [U:1:1] RecvMsgClientLogOnResponse() : processing complete\n";
        File.WriteAllText(log, In);
        var waiting = Fake().WithSteamAsync(TimeSpan.FromSeconds(20));
        await Task.Delay(700);
        Assert.Contains("open -g -b com.valvesoftware.steam", _ran);
        Assert.False(waiting.IsCompleted);          // the old sign-in in the log doesn't count
        File.AppendAllText(log, In);
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private string SteamDir => Path.Combine(Home, "mac-steam");
    private readonly List<string> _ran = [];
    private string _ps = "";
    private string Apps => Path.Combine(Home, "Applications");

    private NativeApps Fake() => new()
    {
        Folders = [Apps],
        Steam = new MacSteam { Dir = SteamDir },
        Run = (file, args, _) =>
        {
            _ran.Add(Path.GetFileName(file) + " " + string.Join(' ', args));
            if (file.EndsWith("osascript")) _ps = "";
            return Task.FromResult(new ProcResult(0, file.EndsWith("ps") ? _ps : "", ""));
        },
    };

    private string MakeApp(string id = Id, bool program = true)
    {
        var app = Path.Combine(Apps, "Game.app");
        Directory.CreateDirectory(Path.Combine(app, "Contents", "MacOS"));
        File.WriteAllText(Path.Combine(app, "Contents", "Info.plist"), Plist(id));
        if (program) File.WriteAllText(Path.Combine(app, "Contents", "MacOS", "Game"), "");
        return app;
    }

    private static string Plist(string id) => $"<?xml version=\"1.0\"?><plist version=\"1.0\"><dict><key>CFBundleIdentifier</key><string>{id}</string><key>CFBundleExecutable</key><string>Game</string></dict></plist>";

    [Fact]
    public async Task An_app_counts_only_when_its_program_is_there()
    {
        Assert.Null(await Fake().FindAsync(Id));
        MakeApp(program: false);
        Assert.Null(await Fake().FindAsync(Id));
        MakeApp();
        Assert.Null(await Fake().FindAsync("com.example.other"));
        Assert.False((await Fake().FindAsync(Id))!.FromIPad);
    }

    [Fact]
    public async Task The_app_stores_placeholder_isnt_an_app_but_a_finished_ipad_app_is()
    {
        var inner = Directory.CreateDirectory(Path.Combine(Apps, "Pad.app", "Wrapper", "Pad.app")).FullName;
        File.WriteAllText(Path.Combine(inner, "Info.plist"), Plist(Id));
        Assert.Null(await Fake().FindAsync(Id));
        File.WriteAllText(Path.Combine(inner, "Game"), "");
        Assert.True((await Fake().FindAsync(Id))!.FromIPad);
    }

    [Fact]
    public async Task An_app_that_was_deleted_is_noticed()
    {
        var apps = Fake();
        var app = MakeApp();
        Assert.NotNull(await apps.FindAsync(Id));
        Directory.Delete(app, true);
        Assert.Null(await apps.FindAsync(Id));
    }

    // ---------------------------------------------------------------- the bottle

    private async Task<BottleService> WithBottle()
    {
        WriteRecipe("g", Good);
        var service = Service(wineAvailable: false);   // there must be no look for Wine at all
        service.Apps = Fake();
        await service.CreateAsync("g", "g");
        return service;
    }

    [Fact]
    public async Task The_bottle_is_ready_without_wine_or_a_prefix()
    {
        var b = (await WithBottle()).Get("g");
        Assert.Equal(BottleStatus.Ready, b.Status);
        Assert.False(Directory.Exists(b.Layout.Prefix));
        Assert.Empty(Wine.Commands);
    }

    [Fact]
    public async Task It_starts_with_the_recipes_settings_and_the_performance_display()
    {
        var service = await WithBottle();
        await Assert.ThrowsAsync<BottleException>(() => service.StartAsync("g"));   // not installed yet
        var app = MakeApp();
        service.SetPerformanceDisplay("g", true);
        await service.StartAsync("g");
        Assert.Contains($"open -a {app} --env MTL_HUD_DISABLE_MENU_BAR=1 --env MTL_HUD_ENABLED=1", _ran);
        Assert.Empty(Wine.Commands);
        await Assert.ThrowsAsync<BottleException>(() => service.StartAsync("g", "C:\\x.exe"));
        await Assert.ThrowsAsync<BottleException>(() => service.RunAsync("g", "x.exe", []));
    }

    [Fact]
    public async Task Running_is_seen_and_stop_asks_the_app_to_quit()
    {
        var service = await WithBottle();
        var app = MakeApp();
        _ps = $"  12 /bin/zsh\n  77 {app}/Contents/MacOS/Game\n";
        Assert.Contains("g", await RunningBottles.FindAsync(service.List(), apps: service.Apps));
        await Assert.ThrowsAsync<BottleException>(() => service.StartAsync("g"));   // already open
        await service.StopAsync("g");
        Assert.Contains(_ran, r => r.StartsWith("osascript") && r.EndsWith(" 77"));
        Assert.DoesNotContain(_ran, r => r.StartsWith("kill"));
        Assert.Empty(await RunningBottles.FindAsync(service.List(), apps: service.Apps));
    }

    [Fact]
    public async Task Start_over_and_delete_leave_the_app_alone()
    {
        var service = await WithBottle();
        var app = MakeApp();
        Assert.Equal(BottleStatus.Ready, (await service.RecreateAsync("g")).Status);
        service.Delete("g");
        Assert.Empty(service.List());
        Assert.True(File.Exists(Path.Combine(app, "Contents", "MacOS", "Game")));
    }

    [Fact]
    public async Task The_store_page_opens_and_the_library_waits_for_the_app()
    {
        var service = await WithBottle();
        await service.OpenStoreAsync("g");
        Assert.Contains("open macappstore://apps.apple.com/app/id6475033368", _ran);

        var game = new GameDefinition { Id = "g", Name = "G", Installs = [new GameInstall { Name = "Mac App Store", Recipe = "g" }] };
        string State() => Library.StateOf(game, service.List(), Library.InstallStates(game, service.List(), Recipes, Home, service.Apps));
        Assert.Equal("Waiting for its store", State());
        MakeApp();
        Assert.Equal("Ready", State());
    }

    [Fact]
    public async Task Only_the_app_that_was_asked_for_goes_to_the_trash()
    {
        var app = (await Fake().FindAsync(Id)) ?? NativeApps.Read(MakeApp(), Id)!;
        File.WriteAllText(Path.Combine(app.Path, "Contents", "Info.plist"), Plist("com.example.other"));   // another app took its place
        await Assert.ThrowsAsync<BottleException>(() => Fake().TrashAsync(app));
        Assert.DoesNotContain(_ran, r => r.StartsWith("osascript"));
    }
}
