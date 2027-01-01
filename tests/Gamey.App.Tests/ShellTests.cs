using Avalonia.Headless;
using Avalonia.Threading;
using Gamey.App.Controls;
using Gamey.App.Services;
using Gamey.App.ViewModels;
using Gamey.App.Views;
using Gamey.Core.Bottles;
using Gamey.Core.Native;
using Gamey.Core.Util;
using Gamey.Core.Storage;
using Gamey.Core.Tests.Bottles;
using Page = Gamey.App.ViewModels.Page;

namespace Gamey.App.Tests;

/// <summary>The app against an empty Gamey folder with a stand-in for Wine: what each page offers in each state of a game.</summary>
public class ShellTests : AppTestBase
{
    [Fact]
    public Task First_start_asks_and_then_shows_the_games() => HeadlessApp.Run(async () =>
    {
        var shell = new ShellViewModel(new Workspace(Recipes, Store(null)));
        if (Environment.GetEnvironmentVariable("GAMEY_HOME") is not null) return;
        Assert.True(shell.InSetup);
        Assert.Equal(("Next", "Skip", 0), (shell.Setup.NextLabel, shell.Setup.BackLabel, shell.Setup.FilmAt));
        await shell.RefreshAsync();
        shell.Setup.BackCommand.Execute(null);   // "Skip" goes to the last picture, where the way parts
        Assert.Equal(("Let’s start", true), (shell.Setup.NextLabel, shell.Setup.CanLookAround));
        shell.Setup.LookAroundCommand.Execute(null);
        Assert.False(shell.InSetup);
        Assert.Equal(Page.Games, shell.Page);
        Assert.False(shell.Games.ShowInstalled);
        Assert.Equal(shell.All.Count, shell.Games.Tiles.Count);
        Assert.Equal((true, "Next: pick a place for your games"), (shell.Setup.ShowsCard, shell.Setup.CardText));
        Assert.True(shell.Tour.Running);         // the first look around comes with a short tour
        shell.Tour.CloseCommand.Execute(null);
        shell.Games.Tiles[0].Install!.Execute(null);
        Assert.Equal((true, SetupStep.Storage), (shell.InSetup, shell.Setup.Step));   // no storage folder yet: installing leads to the step that is missing
        Assert.Empty(shell.Queue.Jobs);
    });

    [Fact]
    public Task A_steam_game_goes_from_install_to_download_to_play() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "cs2");
        Assert.Equal(("Not installed", "Set up Steam first"), (shell.Game.State, shell.Game.Action));

        SignIntoSteam();
        await shell.RefreshAsync();
        Assert.Equal("Install", shell.Game.Action);
        Assert.True(shell.Game.ShowsSteps);
        shell.Game.ActCommand.Execute(null);
        Assert.Single(shell.Queue.Jobs);
        Assert.False(shell.Game.CanAct);
        await Until(() => shell.Queue.Jobs.Count == 0 && Game(shell, "cs2").InLibrary);
        Assert.Equal("", shell.Problem);
        Assert.Equal(("Prepared", "Download in Steam", "Step 2 of 3"), (shell.Game.State, shell.Game.Action, shell.Game.StepsTitle));
        Assert.Equal("Getting ready", shell.Groups[0].Name);
        Assert.Equal("Download", shell.Groups[0].Games[0].Note);

        Download("730", "Counter-Strike 2", 71_700_000_000);
        await shell.TickAsync();                 // notices the finished download by itself
        Assert.Equal(("Ready to play", "Play"), (shell.Game.State, shell.Game.Action));
        Assert.False(shell.Game.ShowsSteps);
        shell.Open(Page.Games);
        Assert.Equal("1 game, 72 GB", shell.Games.Text);
        Assert.Equal("Counter-Strike 2", Assert.Single(shell.Steam.Games).Name);

        shell.OpenLibrary();
        shell.Game.ActCommand.Execute(null);
        await Until(() => Wine.Commands.Any(c => c.DetachLog is not null) && shell.Game.Doing.Length == 0);
        Assert.Contains("is starting", shell.Notice);
        Assert.Equal("cs2", shell.Work.Memory.Recent[0]);
    });

    [Fact]
    public Task A_mac_game_opens_the_app_store_waits_and_then_plays() => HeadlessApp.Run(async () =>
    {
        var before = NativeApps.Shared;
        var ran = new List<string>();
        var apps = Path.Combine(Home, "Applications");
        var finderWorks = false;
        NativeApps.Shared = new NativeApps
        {
            Folders = [apps],
            Run = (file, args, _) => { if (finderWorks && file.EndsWith("osascript")) Directory.Delete(args[^1], true); lock (ran) ran.Add(Path.GetFileName(file) + " " + string.Join(' ', args)); return Task.FromResult(new ProcResult(0, file.EndsWith("du") ? "24117248\t" : "", "")); },
        };
        try
        {
            var shell = Shell();
            await shell.RefreshAsync();
            OpenPage(shell, "wuthering-waves");
            Assert.Equal(("Not installed", "Install"), (shell.Game.State, shell.Game.Action));   // no Steam and no Apple toolkit asked for
            shell.Game.ActCommand.Execute(null);
            await Until(() => shell.Queue.Jobs.Count == 0 && Game(shell, "wuthering-waves").Stage == Stage.Prepared && shell.Game.State == "Waiting for the App Store");
            Assert.Equal("", shell.Problem);
            Assert.Equal("Open App Store", shell.Game.Action);
            Assert.True(shell.Game.CanAct);      // the store may have been closed again
            Assert.Contains("open macappstore://apps.apple.com/app/id6475033368", ran);

            var contents = Directory.CreateDirectory(Path.Combine(apps, "W.app", "Contents", "MacOS")).Parent!.FullName;
            File.WriteAllText(Path.Combine(contents, "Info.plist"), "<plist><dict><key>CFBundleIdentifier</key><string>com.kurogame.wutheringwaves.global</string><key>CFBundleExecutable</key><string>W</string></dict></plist>");
            File.WriteAllText(Path.Combine(contents, "MacOS", "W"), "");
            await shell.TickAsync();             // notices the finished install by itself
            Assert.Equal(("Ready to play", "Play"), (shell.Game.State, shell.Game.Action));
            Assert.DoesNotContain(shell.Game.Panes, p => p.Name == "Programs and files");

            shell.Game.ActCommand.Execute(null);
            await Until(() => shell.Game.Doing.Length == 0 && shell.Notice.Contains("is starting"));
            lock (ran) Assert.Contains(ran, r => r.StartsWith("open -a ") && r.Contains("W.app"));
            Assert.Empty(Wine.Commands);
            shell.AskRemove([Game(shell, "wuthering-waves")]);
            Assert.Contains("only Gamey’s settings", shell.Removing!.Text);
            Assert.Equal((true, false), (shell.Removing.HasApps, shell.Removing.RemoveApps));   // the app goes only when asked
            var window = new MainWindow { DataContext = shell, Width = 900, Height = 600 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            using (var frame = window.CaptureRenderedFrame()!) if (Environment.GetEnvironmentVariable("GAMEY_SHOTS") is { Length: > 0 } dir) frame.Save(Path.Combine(dir, "remove-mac.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            Look.Check(window, "remove a Mac game");
            window.Close();
            shell.Removing.RemoveApps = true;
            shell.Removing.RemoveCommand.Execute(null);      // this Finder does nothing: the game stays and Finder shows the app
            await Until(() => shell.Removing is null && shell.Problem.Length > 0);
            Assert.Contains("drag it to the Trash", shell.Problem);
            lock (ran) Assert.Contains(ran, r => r.StartsWith("open -R ") && r.EndsWith("W.app"));
            Assert.Single(Service().List());

            finderWorks = true;
            shell.AskRemove([Game(shell, "wuthering-waves")]);
            shell.Removing!.RemoveApps = true;
            shell.Removing.RemoveCommand.Execute(null);
            await Until(() => shell.Removing is null && shell.Notice.Contains("Empty the Trash"));
            Assert.Empty(Service().List());
            Assert.False(Directory.Exists(Path.Combine(apps, "W.app")));
        }
        finally { NativeApps.Shared = before; }
    });

    [Fact]
    public Task A_game_with_its_own_launcher_needs_its_installer() => HeadlessApp.Run(async () =>
    {
        await Service().CreateAsync("Overwatch", "overwatch-battlenet", game: "overwatch");
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "overwatch");
        Assert.Equal(["Battle.net", "Steam"], shell.Game.Stores.Select(s => s.Name));
        Assert.Equal(("Prepared", "Open installer"), (shell.Game.State, shell.Game.Action));
        shell.Game.Stores[1].Pick.Execute(null);
        Assert.Equal(("Not installed", "Set up Steam first"), (shell.Game.State, shell.Game.Action));
        Assert.False(shell.Game.ShowsBottle);
    });

    [Fact]
    public Task An_installer_error_stays_on_screen_and_the_game_can_go_on() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Wine.FailBoot = true;
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "cs2");
        shell.Game.ActCommand.Execute(null);
        await Until(() => shell.Queue.Jobs.Count == 0 && Game(shell, "cs2").Stage == Stage.Unfinished);
        Assert.StartsWith("Counter-Strike 2: Setting up", shell.Problem);
        Assert.Equal(("Not finished yet", "Continue"), (shell.Game.State, shell.Game.Action));

        Wine.FailBoot = false;
        shell.Game.ActCommand.Execute(null);
        await Until(() => shell.Queue.Jobs.Count == 0 && Game(shell, "cs2").Stage == Stage.Prepared);
        Assert.Equal("", shell.Problem);
        Assert.Single(Service().List());          // it went on with the same bottle
    });

    [Fact]
    public Task Removing_says_what_goes_and_keeps_the_rest() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("730", "Counter-Strike 2", 71_700_000_000);
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        await Service().CreateAsync("Other", "dmc5-steam", game: "dmc5");
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "cs2");
        shell.Game.RemoveCommand.Execute(null);
        var ask = shell.Removing!;
        Assert.Equal(("Remove Counter-Strike 2?", false, false), (ask.Title, ask.Chooses, ask.Purge));
        Assert.Contains("72 GB", ask.DownloadText);
        ask.CloseCommand.Execute(null);
        Assert.Equal(2, Service().List().Count);

        shell.Game.RemoveCommand.Execute(null);
        shell.Removing!.Purge = true;
        shell.Removing.RemoveCommand.Execute(null);
        await Until(() => shell.Removing is null && !Game(shell, "cs2").InLibrary);
        Assert.Equal("other", Assert.Single(Service().List()).Slug);
        Assert.Empty(SteamApps.Installed(Home));
        Assert.Contains("72 GB is free again", shell.Notice);
        Assert.Equal(Page.Games, shell.Page);
    });

    [Fact]
    public Task With_several_bottles_only_the_ticked_ones_go() => HeadlessApp.Run(async () =>
    {
        await Service().CreateAsync("One", "overwatch-battlenet", game: "overwatch");
        await Service().CreateAsync("Two", "overwatch-battlenet");
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "overwatch");
        Assert.Equal("one", shell.Game.Setup!.Slug);        // the one made from the library
        shell.Game.BottleChoices.Single(b => b.Name == "two").Pick.Execute(null);
        await Until(() => shell.Game.Setup!.Slug == "two");

        shell.Game.RemoveCommand.Execute(null);
        Assert.True(shell.Removing!.Chooses);
        Assert.Equal(["two"], shell.Removing.Bottles.Where(b => b.On).Select(b => b.Bottle.Slug));
        shell.Removing.RemoveCommand.Execute(null);
        await Until(() => shell.Removing is null);
        Assert.Equal("one", Assert.Single(Service().List()).Slug);
        Assert.Equal(Page.Library, shell.Page);             // the game is still there
    });

    [Fact]
    public Task Without_the_drive_the_games_are_still_listed_but_nothing_can_be_started() => HeadlessApp.Run(async () =>
    {
        var memory = AppMemory.Load(Settings);
        memory.Installed = ["cs2", "dmc5"];
        memory.Save();
        var shell = Shell("/Volumes/GameyTestDriveThatIsNotThere/Gamey");
        await shell.RefreshAsync();
        Assert.True(shell.DriveOff);
        Assert.Contains("GameyTestDriveThatIsNotThere", shell.DriveTitle);
        Assert.Equal(["cs2", "dmc5"], shell.Library.Select(g => g.Id));
        OpenPage(shell, "cs2");
        Assert.Equal(("Drive not connected", "Play"), (shell.Game.State, shell.Game.Action));
        Assert.False(shell.Game.ShowsVersions);
        Assert.False(shell.Game.CanAct);
        Assert.False(shell.Game.CanRemove);
        Assert.Equal(["cs2", "dmc5"], AppMemory.Load(Settings).Installed);
        Assert.False(Directory.Exists("/Volumes/GameyTestDriveThatIsNotThere"));
    });

    [Fact]
    public Task Starting_over_asks_first_and_then_sets_the_bottle_up_again() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("730", "Counter-Strike 2", 71_700_000_000);
        var bottle = await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        var save = Path.Combine(bottle.Layout.DriveC, "save.txt");
        File.WriteAllText(save, "");
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "cs2");
        var fix = shell.Game.Fixes.Single(f => f.Title == "Start over");
        fix.GoCommand.Execute(null);
        Assert.True(fix.Asking);
        Assert.Contains("Your Steam download stays", fix.Text);
        fix.KeepCommand.Execute(null);
        Assert.True(File.Exists(save));

        fix.GoCommand.Execute(null);
        fix.GoCommand.Execute(null);
        Assert.Equal("Starting over…", shell.Game.State);
        OpenPage(shell, "dmc5");                 // another game's page doesn't say so
        Assert.Equal("Not installed", shell.Game.State);
        OpenPage(shell, "cs2");
        await Until(() => shell.Game.Doing.Length == 0 && shell.Game.State == "Ready to play");
        Assert.Equal("", shell.Problem);
        Assert.False(File.Exists(save));
        Assert.Single(SteamApps.Installed(Home));
    });

    [Fact]
    public Task An_older_version_can_be_picked_and_left_again() => HeadlessApp.Run(async () =>
    {
        void Git(params string[] args) => Assert.True(Core.Util.Proc.Run("/usr/bin/git", ["-C", Recipes, "-c", "user.name=t", "-c", "user.email=t@localhost", "-c", "commit.gpgsign=false", .. args]).Ok);
        var setup = Path.Combine(Recipes, "dmc5-steam.yml");
        Directory.Delete(Path.Combine(Recipes, "locks"), true);
        Directory.CreateDirectory(Path.Combine(Recipes, "locks"));
        var now = new Core.Recipes.RecipeResolver(Recipes) { IgnoreLock = true }.ResolveSetup("dmc5-steam")!;
        File.WriteAllText(Core.Recipes.RecipeLock.PathFor(Recipes, "dmc5-steam"), Core.Recipes.RecipeLock.Write("dmc5-steam", Core.Recipes.RecipeLock.Take(now), "2026-12-01", "first"));
        Git("init", "-q"); Git("add", "-A"); Git("commit", "-q", "-m", "tested");
        File.AppendAllText(setup, "\nenvironment:\n  GAMEY_TEST: \"2\"\n");
        SignIntoSteam();
        await Service().CreateAsync("Mine", "dmc5-steam", game: "dmc5");

        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "dmc5");
        await Until(() => shell.Game.VersionsLoaded, () => $"{shell.Problem} | {shell.Game.Setup?.Recipe} {shell.Game.State} {shell.Page} setup:{shell.InSetup}");
        Assert.Equal(["Newest", "Tested 1 Dec 2026"], shell.Game.Versions.Select(v => v.Title));
        Assert.Equal([true, false], shell.Game.Versions.Select(v => v.Used));
        shell.Game.Versions[1].Pick.Execute(null);
        Assert.Equal((true, "Use this version", "Tested 1 Dec 2026"), (shell.Game.CanSwitch, shell.Game.SwitchLabel, shell.Game.DetailTitle));
        shell.Game.SwitchCommand.Execute(null);
        await Until(() => shell.Game.Doing.Length == 0 && shell.Game.Versions.Count == 2 && shell.Game.Versions[1].Used);
        Assert.Equal("", shell.Problem);
        var bottle = Assert.Single(Service().List());
        Assert.NotNull(bottle.Config.RecipeCommit);
        Assert.False(bottle.Config.Settings.Environment.ContainsKey("GAMEY_TEST"));
        Assert.Contains("tested version from 1 Dec 2026", shell.Game.VersionLine);

        shell.Game.Versions[0].Pick.Execute(null);
        shell.Game.SwitchCommand.Execute(null);
        await Until(() => shell.Game.Doing.Length == 0 && shell.Game.Versions[0].Used);
        Assert.Equal("2", Assert.Single(Service().List()).Config.Settings.Environment["GAMEY_TEST"]);
    });

    [Fact]
    public Task Several_games_wait_for_each_other() => HeadlessApp.Run(async () =>
    {
        var queue = new WorkQueue();
        var (order, gate) = (new List<string>(), new TaskCompletionSource());
        var ended = new List<string>();
        queue.Ended += (j, e, stopped) => ended.Add($"{j.Key}:{(stopped ? "stopped" : e?.Message ?? "ok")}");
        queue.Add(new Job("a", "A", async (_, _) => { await gate.Task; lock (order) order.Add("a"); }));
        queue.Add(new Job("b", "B", (_, _) => { lock (order) order.Add("b"); throw new InvalidOperationException("broken"); }));
        queue.Add(new Job("c", "C", (_, _) => { lock (order) order.Add("c"); return Task.CompletedTask; }));
        queue.Add(new Job("d", "D", (_, _) => { lock (order) order.Add("d"); return Task.CompletedTask; }));
        Assert.Same(queue.Find("a"), queue.Add(new Job("a", "again", (_, _) => Task.CompletedTask)));
        queue.Stop("c");
        gate.SetResult();
        await Until(() => queue.Jobs.Count == 0);
        Assert.Equal(["a", "b", "d"], order);
        Assert.Equal(["c:stopped", "a:ok", "b:broken", "d:ok"], ended);
    });

    [Fact]
    public Task Search_finds_installed_and_other_games() => HeadlessApp.Run(async () =>
    {
        await Service().CreateAsync("One", "overwatch-battlenet", game: "overwatch");
        var shell = Shell();
        await shell.RefreshAsync();
        shell.Query = "e";
        Assert.Equal(["Your games", "Not installed"], shell.Groups.Select(g => g.Name));
        shell.Query = "nothing is called this";
        Assert.Equal("No game matches your search.", shell.SideEmpty);
    });

    [Fact]
    public Task While_the_engine_builds_the_window_is_free_and_a_card_leads_back() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        await shell.Setup.LookAsync();
        var gate = new TaskCompletionSource();
        shell.Queue.Add(new Job("engine", "The game engine", (j, ct) => { j.Report("Building the engine: wine (compiling dlls/ntdll)", .42); return gate.Task.WaitAsync(ct); }));
        await Until(() => shell.Setup.EnginePercent == "42%");
        shell.InSetup = false;
        Assert.Equal((true, "Building the game engine, 42%"), (shell.Setup.ShowsCard, shell.Setup.CardText));
        Assert.DoesNotContain("ntdll", shell.Setup.EngineStep);
        shell.Work.Memory.Details = true;
        Assert.Contains("ntdll", shell.Setup.EngineStep);       // for whoever wants to know

        shell.Setup.OpenCardCommand.Execute(null);
        Assert.True(shell.InSetup);
        if (shell.Setup.PartsReady)                             // a Mac without Apple's parts is led to those first
        {
            Assert.Equal((SetupStep.Engine, "Look around meanwhile", true), (shell.Setup.Step, shell.Setup.NextLabel, shell.Setup.CanNext));
            shell.Setup.NextCommand.Execute(null);
            Assert.Equal((false, Page.Games), (shell.InSetup, shell.Page));
        }
        gate.SetResult();
        await Until(() => shell.Queue.Jobs.Count == 0);
    });

    [Fact]
    public Task Steam_waits_for_the_engine_and_only_what_is_there_gets_a_tick() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        shell.Setup.OpenSteam();                                // nobody looked yet
        Assert.False(shell.Setup.Rail[2].Done);                 // being on a later page doesn't build an engine

        var gate = new TaskCompletionSource();
        shell.Queue.Add(new Job("engine", "The game engine", (j, ct) => gate.Task.WaitAsync(ct)));   // so opening the step starts no real build
        await shell.Setup.LookAsync();
        shell.Setup.OpenSteam();
        Assert.Equal((SetupStep.Engine, false), (shell.Setup.Step, shell.Setup.Rail[2].Done));
        gate.SetResult();
        await Until(() => shell.Queue.Jobs.Count == 0);
    });

    [Theory]
    [InlineData(500, 900, "mac")]      // plenty of room here: no reason to depend on a drive
    [InlineData(51, 234, "drive")]
    [InlineData(51, 20, "mac")]
    public void The_place_with_room_is_suggested(long mac, long drive, string picked) =>
        Assert.Equal(picked, SetupFlowViewModel.Suggest([("mac", mac * 1_000_000_000), ("drive", drive * 1_000_000_000)]));

    [Fact]
    public Task Without_steam_the_setup_is_complete_too() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        shell.Setup.OpenSteam();
        Assert.Equal("I don’t use Steam", shell.Setup.BackLabel);
        shell.Setup.BackCommand.Execute(null);
        Assert.Equal((SetupStep.Done, false), (shell.Setup.Step, shell.Setup.ShowsCard));
        var kept = AppMemory.Load(Settings);
        Assert.Equal((true, true), (kept.SetUp, kept.NoSteam));
    });

    [Fact]
    public Task The_tour_comes_once_and_a_known_user_is_only_asked() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("730", "Counter-Strike 2", 71_700_000_000);
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        var shell = Shell();
        await shell.RefreshAsync();
        Assert.Equal((false, true, false), (shell.Tour.Running, shell.Tour.ShowsOffer, shell.Setup.ShowsCard));   // games are there: no setup, no surprise
        shell.Tour.AroundCommand.Execute(null);
        var seen = new List<string>();
        while (shell.Tour.Stop is { } stop) { seen.Add(stop.Target); shell.Tour.NextCommand.Execute(null); }
        Assert.Equal(["side.games", "game.action", "game.tabs", "side.add", "side.places"], seen);
        Assert.False(shell.Tour.ShowsOffer);
        shell.Tour.First();
        OpenPage(shell, "dmc5");
        Assert.False(shell.Tour.Running);

        var next = Shell();
        await next.RefreshAsync();
        Assert.False(next.Tour.ShowsOffer);
    });

    [Fact]
    public Task Technical_details_stay_out_of_the_way_until_asked_for() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("730", "Counter-Strike 2", 71_700_000_000);
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "cs2");
        await Until(() => shell.Game.VersionsLoaded);
        Assert.Equal(["Overview", "Versions", "Programs and files"], shell.Game.Panes.Select(p => p.Name));
        Assert.Equal((true, false, true), (shell.Game.ShowsOverview, shell.Game.Details, shell.Game.ShowsPlain));
        shell.Game.SeeVersionsCommand.Execute(null);
        Assert.True(shell.Game.ShowsVersions);
        shell.Game.Details = true;
        Assert.False(shell.Game.ShowsPlain);
        Assert.True(AppMemory.Load(Settings).Details);
    });

    [Fact]
    public Task Free_games_are_marked_and_can_be_listed_alone() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        shell.AddGames();
        Assert.Equal(["Any price", "Free"], shell.Games.Price.Select(p => p.Name));
        Assert.True(shell.Games.Tiles.Single(t => t.Item.Id == "cs2").Item.Free);
        Assert.False(shell.Games.Tiles.Single(t => t.Item.Id == "dmc5").Item.Free);
        shell.Games.Price[1].Pick.Execute(null);
        Assert.Equal(shell.All.Count(g => g.Free), shell.Games.Tiles.Count);
        Assert.All(shell.Games.Tiles, t => Assert.True(t.Item.Free));
        Assert.EndsWith("you can play for free", shell.Games.Text);
        Assert.Equal(["Native", "Free", "Mac App Store", "Steam"], Game(shell, "wuthering-waves").Tags.Select(t => t.Name));
        Assert.Equal(["Free", "GRYPHLINK", "Steam"], Game(shell, "endfield").Tags.Select(t => t.Name));
        Assert.Equal(["Steam"], Game(shell, "dmc5").Tags.Select(t => t.Name));
        shell.Games.Which[0].Pick.Execute(null);
        Assert.False(shell.Games.ShowsPrice);     // the installed games aren't filtered by it
    });

    [Fact]
    public Task The_warning_is_the_one_of_the_store_that_is_picked() => HeadlessApp.Run(async () =>
    {
        var shell = Shell();
        await shell.RefreshAsync();
        OpenPage(shell, "wuthering-waves");
        Assert.False(shell.Game.IsWip);
        shell.Game.Stores.Single(s => s.Name == "Steam").Pick.Execute(null);
        Assert.True(shell.Game.IsWip);
        Assert.StartsWith("NOT REALLY PLAYABLE", shell.Game.Wip);
    });

    [Fact]
    public Task The_steam_page_shows_both_steams_and_every_download_can_go() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("504230", "Celeste", 1_164_000_000);
        MacDownload("1289310", "Helltaker", 349_000_000);
        MacDownload("999", "Another", 5_000_000);
        await Service().CreateAsync("Hell", "helltaker-steam-mac", game: "helltaker");
        var shell = Shell();
        await shell.RefreshAsync();
        shell.Open(Page.Steam);

        // a Windows game without a recipe: Gamey asks, then deletes
        Assert.Equal("Celeste", Assert.Single(shell.Steam.Games).Name);
        shell.Steam.Games[0].Remove.Execute(null);
        Assert.Equal(("Delete Celeste?", true, "Delete"), (shell.Removing!.Title, shell.Removing.CanRemove, shell.Removing.Yes));
        shell.Removing.RemoveCommand.Execute(null);
        await Until(() => shell.Removing is null && shell.Steam.Games.Count == 0);
        Assert.False(Directory.Exists(Path.Combine(SharedSteam.Dir(Home), "steamapps", "common", "Celeste")));

        shell.Steam.Which[1].Pick.Execute(null);
        Assert.Equal(("Steam for Mac", "Signed in", "Open Steam"), (shell.Steam.Title, shell.Steam.State, shell.Steam.Action));
        Assert.Equal(["Helltaker", "Another"], shell.Steam.Games.Select(g => g.Name));
        Assert.Equal(["Play", ""], shell.Steam.Games.Select(g => g.Label));
        shell.Steam.Games[1].Remove.Execute(null);        // Steam asks itself
        await Until(() => shell.Notice.Contains("asks to uninstall Another"));
        Assert.Contains("open steam://uninstall/999", Ran);
        Assert.True(Directory.Exists(Path.Combine(MacSteamDir, "steamapps", "common", "Another")));
        shell.Steam.Games[0].Remove.Execute(null);
        Assert.Contains("uninstall it in Steam", shell.Removing!.AppText);
        shell.Removing = null;
        MacSteamOpen = true;
        await shell.TickAsync();
        Assert.Equal("Signed in, open", shell.Steam.State);

        OpenPage(shell, "helltaker");
        Assert.Equal(["Set it up again", "Repair the game"], shell.Game.Fixes.Select(f => f.Title));
    });

    /// <summary>Every page can be drawn, in a wide and in the narrowest window. Set GAMEY_SHOTS to a folder to keep the pictures.</summary>
    [Fact]
    public Task Every_page_draws() => HeadlessApp.Run(async () =>
    {
        SignIntoSteam();
        Download("730", "Counter-Strike 2", 71_700_000_000);
        await Service().CreateAsync("Mine", "cs2-steam", game: "cs2");
        await Service().CreateAsync("Two", "overwatch-battlenet", game: "overwatch");
        await Service().CreateAsync("Hell", "helltaker-steam-mac", game: "helltaker");
        MacDownload("1289310", "Helltaker", 349_000_000);
        var shell = Shell();
        await shell.RefreshAsync();
        var window = new MainWindow { DataContext = shell };
        window.Show();
        OpenPage(shell, "cs2");
        await Until(() => shell.Game.VersionsLoaded && shell.Setup.Parts.All(p => p.Waiting != "Looking…"));
        foreach (var (width, height) in new[] { (1280, 820), (900, 600) })
        {
            (window.Width, window.Height) = (width, height);
            OpenPage(shell, "cs2"); Draw("ready");
            shell.Game.Fixes[2].GoCommand.Execute(null); Draw("start-over");
            shell.Game.Fixes[2].KeepCommand.Execute(null);
            shell.Game.Panes[1].Pick.Execute(null); Draw("versions");
            shell.Game.Details = true; Draw("versions-details"); shell.Game.Details = false;
            shell.Game.Panes[2].Pick.Execute(null); Draw("bottle"); shell.Game.Panes[0].Pick.Execute(null);
            OpenPage(shell, "overwatch"); Draw("prepared");
            OpenPage(shell, "tmnf"); Draw("not-installed");
            OpenPage(shell, "wuthering-waves"); shell.Game.Stores[1].Pick.Execute(null); Draw("warning");
            shell.Open(Page.Games); Draw("games");
            shell.AddGames(); Draw("add");
            shell.Open(Page.Steam); Draw("steam");
            shell.Steam.Which[1].Pick.Execute(null); Draw("steam-mac"); shell.Steam.Which[0].Pick.Execute(null);
            OpenPage(shell, "helltaker"); Draw("mac-game");
            shell.Open(Page.Updates); Draw("updates");
            shell.Open(Page.Settings); Draw("settings");
            shell.AskRemove([Game(shell, "cs2")]); Draw("remove"); shell.Removing = null;
            shell.Open(Page.Help); Draw("help");
            shell.Setup.PlayFilm();
            for (var i = 1; i <= 4; i++) { Draw($"film-{i}"); shell.Setup.NextCommand.Execute(null); }
            Assert.Equal((false, Page.Help), (shell.InSetup, shell.Page));      // watched again from the help page: back to it
            shell.Tour.Around();
            for (var i = 1; shell.Tour.Running; i++) { Draw($"tour-{i}"); shell.Tour.NextCommand.Execute(null); }
            shell.Setup.OpenSteam(); Draw("setup-steam");
            shell.Setup.OpenParts(); Draw("setup-apple");
            shell.Problem = "Something specific went wrong."; shell.OpenLibrary(); Draw("problem"); shell.Problem = "";

            void Draw(string name)
            {
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame()!;
                Look.Check(window, name);
                Assert.Equal(width, frame.PixelSize.Width);
                if (Environment.GetEnvironmentVariable("GAMEY_SHOTS") is { Length: > 0 } dir) frame.Save(Path.Combine(dir, $"{width}-{name}.png"), new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
            }
        }
        window.Close();
    });

    [Fact]
    public void Every_game_keeps_its_colours()
    {
        Assert.Same(Palette.For("some new game"), Palette.For("Some New Game"));
        Assert.NotSame(Palette.For("cs2"), Palette.For("dmc5"));
    }
}
