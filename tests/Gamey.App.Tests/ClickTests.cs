using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Gamey.App.ViewModels;
using Gamey.App.Views;
using Gamey.Core.Bottles;
using Gamey.Core.Storage;
using Page = Gamey.App.ViewModels.Page;

namespace Gamey.App.Tests;

/// <summary>The same ways through the app as a person takes them: with the mouse and the keyboard in the real window.</summary>
public class ClickTests : AppTestBase
{
    private async Task<(MainWindow Window, ShellViewModel Shell)> OpenAsync()
    {
        var shell = Shell();
        await shell.RefreshAsync();
        var window = new MainWindow { DataContext = shell };
        window.Show();
        shell.InSetup = false;
        return (window, shell);
    }

    [Fact]
    public Task From_adding_a_game_to_playing_and_removing_it() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        var (window, shell) = await OpenAsync();
        window.Click("Add games");
        Assert.True(window.Shows("games that Gamey can set up for you"));
        window.ClickAt(Look.Centre(window, window.GetVisualDescendants().OfType<TextBlock>().First(t => t.IsEffectivelyVisible && t.Text == "Counter-Strike 2")));
        Assert.Equal((Page.Library, "Counter-Strike 2"), (shell.Page, shell.Game.Title));

        window.Click("Install");
        await Until(() => shell.Queue.Jobs.Count == 0 && window.Shows("Step 2 of 3"));
        await Until(() => shell.Notice.Length == 0);     // it floats over the page for a moment
        Look.Check(window, "prepared");
        Download("730", "Counter-Strike 2", 71_700_000_000);
        await shell.TickAsync();
        Assert.True(window.Shows("Ready to play"));

        window.Click("Play");
        await Until(() => Wine.Commands.Any(c => c.DetachLog is not null) && shell.Game.Doing.Length == 0);
        Assert.True(window.Shows("is starting"));

        window.Click("Remove…");
        Assert.True(window.Shows("Remove Counter-Strike 2?"));
        window.ClickAt(new(140, 560));                   // the page behind the question can't be reached
        window.ClickAt(new(140, 720));
        Assert.NotNull(shell.Removing);
        Assert.Equal(Page.Library, shell.Page);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Assert.False(window.Shows("Remove Counter-Strike 2?"));
        Assert.Single(Service().List());

        window.Click("Remove…");
        window.Click("Remove");
        await Until(() => shell.Removing is null && Service().List().Count == 0);
        Assert.Single(SteamApps.Installed(Home));        // the box about the download wasn't ticked
        window.Close();
    });

    [Fact]
    public Task A_new_mac_gets_the_list_of_games_first() => HeadlessApp.Run(async () =>
    {
        var repo = Path.Combine(Home, "data", "recipes-repo");
        var web = new NoInternet();
        var work = new Services.Workspace(Path.Combine(repo, "recipes"), Store(Home), (h, root) => new BottleService(h, root, Wine, new WineLocator(h, _ => FakeWineProgram)))
        {
            FindRecipes = () => new(Path.Combine(repo, "recipes"), Core.Recipes.RecipeOrigin.Managed),
            MakeUpdater = () => new Core.Recipes.RecipeUpdater(repo, () => null, web),
        };
        var shell = new ShellViewModel(work);
        var window = new MainWindow { DataContext = shell };
        window.Show();
        shell.InSetup = false;
        await Until(() => window.Shows("The list of games isn’t here yet"));
        Assert.True(window.Shows("Check your internet connection"));
        Assert.Equal((Page.Games, 0), (shell.Page, shell.All.Count));
        Look.Check(window, "no recipes");

        shell.Setup.OpenParts();                                  // without recipes nobody knows which parts are needed
        await shell.Setup.LookAsync();
        shell.InSetup = false;

        web.Online = true;
        window.Click("Try again");
        await Until(() => shell.All.Count == 1 && !shell.NoRecipes);
        Assert.False(window.Shows("The list of games"));
        Assert.Equal("", shell.Problem);
        shell.Open(Page.Updates);
        Assert.Contains("up to date", shell.Updates.State);
        Assert.Equal("ccccccc", shell.Updates.RecipesVersion);

        // A fork, from the settings: a wrong one changes nothing, a right one is used from then on.
        shell.Open(Page.Settings);
        Assert.True(window.Shows("Gamey’s own recipes"));
        window.Click("Change where recipes come from");
        Look.Check(window, "another repository");
        if (Environment.GetEnvironmentVariable("GAMEY_SHOTS") is { Length: > 0 } dir) window.CaptureRenderedFrame()!.Save(Path.Combine(dir, "source.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        shell.Settings.Source = "me/gamey";
        web.Online = false;
        window.Click("Use these recipes");
        await Until(() => window.Shows("Check your internet connection"));
        Assert.Null(work.Settings.Load().RecipeSource);
        web.Online = true;
        window.Click("Use these recipes");
        await Until(() => window.Shows("github.com/me/gamey") && !shell.Settings.Changing);
        Assert.Equal("https://github.com/me/gamey", work.Settings.Load().RecipeSource);
        Assert.Equal("From me/", Assert.Single(shell.All).Description);
        window.Click("Change where recipes come from");
        window.Click("Back to Gamey’s own");
        await Until(() => window.Shows("Gamey’s own recipes"));
        Assert.Null(work.Settings.Load().RecipeSource);
        window.Close();
    });

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public Task Newer_recipes_come_by_themselves_and_the_setup_asks_for_what_they_need(bool? auto) => HeadlessApp.Run(async () =>
    {
        var repo = Path.Combine(Home, "data", "recipes-repo");
        var web = new NoInternet { Online = true, Toolkit = "Old.dmg" };
        Core.Recipes.RecipeUpdater Updater() => new(repo, () => null, web);
        await Updater().UpdateAsync(null);                         // what an earlier Gamey left here
        var store = Store(Home);
        var saved = store.Load(); saved.AutoUpdate = auto; store.Save(saved);
        async Task<ShellViewModel> Start()
        {
            var shell = new ShellViewModel(new Services.Workspace(Path.Combine(repo, "recipes"), store, (h, root) => new BottleService(h, root, Wine, new WineLocator(h, _ => FakeWineProgram)))
            {
                FindRecipes = () => new(Path.Combine(repo, "recipes"), Core.Recipes.RecipeOrigin.Managed),
                MakeUpdater = Updater,
            });
            await shell.Setup.LookAsync();                         // the setup looks before the update is there
            await shell.StartAsync();
            return shell;
        }

        (web.Online, web.Commit, web.Toolkit) = (false, 'd', "New.dmg");
        var offline = await Start();
        Assert.Contains("Old.dmg", offline.Setup.ToolkitHelp);
        Assert.Equal(("", true), (offline.Problem, offline.Updates.CanAct));
        Assert.NotEqual("The update stopped", offline.Updates.State);   // nobody asked for it
        offline.Close();

        web.Online = true;
        var shell = await Start();
        Assert.Contains(auto == false ? "Old.dmg" : "New.dmg", shell.Setup.ToolkitHelp);
        Assert.Equal(auto == false ? "ccccccc" : "ddddddd", shell.Updates.RecipesVersion);
        shell.Close();
    });

    private sealed class NoInternet : HttpMessageHandler
    {
        public bool Online;
        public char Commit = 'c';
        public string? Toolkit;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (!Online) throw new HttpRequestException("offline");
            if (request.RequestUri!.AbsolutePath.EndsWith("/info/refs", StringComparison.Ordinal)) return new(System.Net.HttpStatusCode.OK) { Content = new StringContent($"003f{new string(Commit, 40)} refs/heads/main\n") };
            var bytes = new MemoryStream();
            await using (var zip = new System.IO.Compression.GZipStream(bytes, System.IO.Compression.CompressionMode.Compress, leaveOpen: true))
            await using (var tar = new System.Formats.Tar.TarWriter(zip))
            {
                await tar.WriteEntryAsync(new System.Formats.Tar.PaxGlobalExtendedAttributesTarEntry(new Dictionary<string, string> { ["comment"] = new(Commit, 40) }), ct);
                await tar.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "gamey-main/recipes/games/one.yml") { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"name: One\nkind: game\ndescription: From {request.RequestUri!.Segments[1]}\n")) }, ct);
                if (Toolkit is not null)
                    foreach (var (name, text) in new[]
                    {
                        ("steam.yml", "name: Steam\nkind: recipe\nprotocol: 1\nuses:\n  - runtime: d3dmetal\n    version: \"1\"\n"),
                        ("runtimes/d3dmetal.yml", $"name: Toolkit\nkind: runtime\nprotocol: 1\nversions:\n  \"1\":\n    download:\n      type: login\n      url: https://example.com/\n      file: {Toolkit}\n      sha256: {new string('0', 64)}\n"),
                    })
                        await tar.WriteEntryAsync(new System.Formats.Tar.PaxTarEntry(System.Formats.Tar.TarEntryType.RegularFile, "gamey-main/recipes/" + name) { DataStream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)) }, ct);
            }
            return new(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(bytes.ToArray()) };
        }
    }

    [Fact]
    public Task The_controller_is_one_switch() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "pragmata-steam", game: "pragmata");
        var (window, shell) = await OpenAsync();
        OpenPage(shell, "pragmata");
        window.Click("Controller");
        await Until(() => Service().Get("mine").Config.ExtraFeatures.Count == 1 && shell.Game.Doing.Length == 0, () => shell.Problem);
        await Until(() => shell.Game.Setup!.Controller!.On);
        Assert.True(shell.Game.PlaysWithController);
        Assert.True(window.Shows("The controller is on"));
        Look.Check(window, "controller on");

        window.Click("Controller");
        await Until(() => shell.Game.Setup!.Controller is { On: false } && shell.Game.Doing.Length == 0);
        Assert.False(shell.Game.PlaysWithController);
        Assert.Empty(Service().Get("mine").Config.ExtraFeatures);
        Assert.Equal("", shell.Problem);
        window.Close();
    });

    [Fact]
    public Task The_performance_display_is_one_switch() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "pragmata-steam", game: "pragmata");
        var (window, shell) = await OpenAsync();
        OpenPage(shell, "pragmata");
        Assert.False(shell.Game.ShowsPerformance);
        window.Click("Performance display");
        await Until(() => shell.Game.ShowsPerformance && shell.Game.Doing.Length == 0, () => shell.Problem);
        Assert.True(Service().Get("mine").Config.PerformanceDisplay);
        Look.Check(window, "performance display on");
        window.Click("Performance display");
        await Until(() => !shell.Game.ShowsPerformance && shell.Game.Doing.Length == 0, () => shell.Problem);
        Assert.False(Service().Get("mine").Config.PerformanceDisplay);
        window.Close();
    });

    [Fact]
    public Task A_controller_that_needs_another_engine_asks_first() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "pragmata-steam", game: "pragmata");
        var shell = Shell(wine: false);                            // no engine is built here
        await shell.RefreshAsync();
        var window = new MainWindow { DataContext = shell };
        window.Show();
        OpenPage(shell, "pragmata");
        window.Click("Controller");
        Assert.True(window.Shows("20 to 40 minutes"));
        Look.Check(window, "controller question");
        window.Click("Not now");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal((false, 0), (shell.Game.PlaysWithController, shell.Queue.Jobs.Count));
        Assert.All(window.GetVisualDescendants().OfType<ToggleButton>().Where(b => Avalonia.Automation.AutomationProperties.GetName(b) == "Controller"), b => Assert.False(b.IsChecked));

        // while it builds, the game can still be played, and the build can be stopped
        var gate = new TaskCompletionSource();
        shell.Queue.Add(new Services.Job(ShellViewModel.ControllerJob + "mine", "PRAGMATA", (j, ct) => { j.Report("Building", .42); return gate.Task.WaitAsync(ct); }));
        await Until(() => window.Shows("42%"));
        Assert.True(shell.Game.CanAct);
        Assert.False(shell.Game.CanRemove);
        Look.Check(window, "controller builds");
        window.Click("Stop");
        await Until(() => shell.Queue.Jobs.Count == 0);
        window.Close();
    });

    [Fact]
    public Task Every_place_in_the_side_bar_opens_and_search_filters() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        await Service().CreateAsync("Two", "overwatch-battlenet", game: "overwatch");
        var (window, shell) = await OpenAsync();
        foreach (var (place, page, says) in new[] { ("All games", Page.Games, "2 games"), ("Steam", Page.Steam, "One Steam for all your Windows games"), ("Updates", Page.Updates, "Recipes"), ("Settings", Page.Settings, "Where games are kept") })
        {
            window.Click(place);
            Assert.Equal(page, shell.Page);
            Assert.True(window.Shows(says), says);
        }
        var search = window.GetVisualDescendants().OfType<TextBox>().First(t => t.IsEffectivelyVisible);
        window.ClickAt(Look.Centre(window, search));
        window.KeyTextInput("overw");
        Assert.Equal("overw", shell.Query);
        Assert.Equal("Overwatch 2", Assert.Single(shell.Groups.SelectMany(g => g.Games)).Item.Title);
        window.Click("Overwatch 2");
        Assert.Equal("Overwatch 2", shell.Game.Title);
        window.Close();
    });

    [Fact]
    public Task A_click_isn_t_lost_when_something_is_read_again_meanwhile() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        var (window, shell) = await OpenAsync();
        window.Click("All games");
        window.CaptureRenderedFrame()?.Dispose();
        var at = Look.Centre(window, window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.IsEffectivelyVisible && t.Text == "Counter-Strike 2"));
        window.MouseMove(at);
        window.MouseDown(at, MouseButton.Left);
        await shell.RefreshAsync();
        window.CaptureRenderedFrame()?.Dispose();
        window.MouseUp(at, MouseButton.Left);
        Assert.Equal((Page.Library, "cs2"), (shell.Page, shell.Game.Item?.Id));
        window.Close();
    });

    [Fact]
    public Task Several_games_are_ticked_and_removed_together() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        await Service().CreateAsync("Two", "overwatch-battlenet", game: "overwatch");
        await Service().CreateAsync("Three", "dmc5-steam", game: "dmc5");
        var (window, shell) = await OpenAsync();
        window.Click("All games");
        window.Click("Select");
        foreach (var name in new[] { "Counter-Strike 2", "Overwatch 2" })
            window.ClickAt(Look.Centre(window, window.GetVisualDescendants().OfType<TextBlock>().Last(t => t.IsEffectivelyVisible && t.Text == name)));
        Assert.True(window.Shows("2 games picked"));
        window.Click("Remove…");
        Look.Check(window, "remove two");
        window.Click("Remove");
        await Until(() => shell.Removing is null && Service().List().Count == 1);
        Assert.Equal("three", Service().List()[0].Slug);
        window.Close();
    });

    [Fact]
    public Task The_first_start_is_walked_through_with_the_mouse() => HeadlessApp.Run(async () =>
    {
        var (window, shell) = await OpenAsync();
        window.Click("Settings");
        window.Click("Open");                            // "First-time setup"
        Assert.True(window.Shows("First, let’s get your Mac ready"));
        window.Click("Let’s start");
        Assert.True(window.Shows("Where should your games go?"));
        await Until(() => window.Shows("This Mac"));     // the drives are looked up in the background
        Look.Check(window, "storage");
        window.Click("Back");
        window.Click("Look around first");
        Assert.False(shell.InSetup);
        Assert.True(window.Shows("Pick your first game"));
        window.ClickAt(new(140, 720));                   // the dark layer keeps the window below out of reach
        Assert.Equal(Page.Games, shell.Page);
        window.Click("Next");
        Assert.True(window.Shows("Your games live here"));
        window.Click("Next");
        window.Click("Got it");
        Assert.False(shell.Tour.Running);
        window.Close();
    });

    [Fact]
    public Task With_motion_everything_comes_to_rest_where_it_belongs() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        Controls.Motion.Reduced = false;
        try
        {
            var (window, shell) = await OpenAsync();
            window.Click("Help");
            await Settle();
            Assert.All(window.GetVisualDescendants().OfType<HelpPageView>(), v => Assert.Equal(1, v.Opacity));
            window.Click("Watch");
            for (var i = 0; i < 4; i++) { await Settle(); Look.Check(window, $"film {i + 1}"); window.Click(i < 3 ? "Next" : "Done"); }
            shell.Tour.Around();
            for (var i = 0; shell.Tour.Running; i++)
            {
                await Settle();
                var light = window.GetVisualDescendants().OfType<Controls.Spotlight>().Single();
                Assert.True(light.Place.Width > 20 && new Avalonia.Rect(window.Bounds.Size).Contains(light.Place), $"stop {i + 1}: {light.Place}");
                Look.Check(window, $"tour {i + 1}");
                window.Click(i < 4 ? "Next" : "Got it");
            }
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            window.Close();
        }
        finally { Controls.Motion.Reduced = true; }

        static async Task Settle() { for (var i = 0; i < 30; i++) { Avalonia.Threading.Dispatcher.UIThread.RunJobs(); await Task.Delay(20); } }
    });

    [Fact]
    public Task The_menu_and_the_window_with_all_bottles_can_be_read() => HeadlessApp.Run(async () =>
    {
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        var (window, shell) = await OpenAsync();
        OpenPage(shell, "cs2");
        window.Click("Icon and cover");
        Keep(window, "menu");
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        window.Close();

        var bottles = new BottlesWindow { DataContext = new BottlesViewModel(shell.Work) };
        bottles.Show();
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.True(bottles.Shows("Mine"));
        Keep(bottles, "bottles");
        bottles.Close();

        static void Keep(Window window, string name)
        {
            using var frame = window.CaptureRenderedFrame()!;
            Look.Check(window, name);
            if (Environment.GetEnvironmentVariable("GAMEY_SHOTS") is { Length: > 0 } dir) frame.Save(Path.Combine(dir, $"{name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
        }
    });
}
