using System.Collections.ObjectModel;
using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.App.Services;
using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

public enum Page { Library, Games, Steam, Updates, Settings, Help }

/// <summary>A game in the side bar.</summary>
public sealed partial class SideGame(GameItem item, ICommand go) : ObservableObject
{
    public GameItem Item { get; } = item;
    public ICommand Go { get; } = go;
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial IBrush Tone { get; set; } = Ink.Quiet;
    [ObservableProperty] public partial bool On { get; set; }
}

public sealed record SideGroup(string Name, IReadOnlyList<SideGame> Games);

/// <summary>A page in the side bar.</summary>
public sealed partial class SidePlace(Page page, string name, string icon, ICommand go) : ObservableObject
{
    public Page Page { get; } = page;
    public string Name { get; } = name;
    public Geometry Icon { get; } = Geometry.Parse(icon);
    public ICommand Go { get; } = go;
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial IBrush Tone { get; set; } = Ink.Quiet;
    [ObservableProperty] public partial bool On { get; set; }
}

/// <summary>
/// The window: which page is open, the side bar, and what all pages share (the games, what runs, long work, messages).
/// The state of the disk is read in the background by <see cref="RefreshAsync"/> and looked at every few seconds by <see cref="TickAsync"/>.
/// </summary>
public sealed partial class ShellViewModel : ViewModelBase
{
    public Workspace Work { get; }
    public Pictures Pictures { get; }
    public IconViewModel SteamIcon { get; } = new("Steam", KeyHints.Game, Palette.Steam.Tile);
    public WorkQueue Queue { get; } = new();

    public GamePageViewModel Game { get; }
    public GamesPageViewModel Games { get; }
    public SteamPageViewModel Steam { get; }
    public UpdatesPageViewModel Updates { get; }
    public SettingsPageViewModel Settings { get; }
    public SetupFlowViewModel Setup { get; }
    public HelpPageViewModel Help { get; }
    public TourViewModel Tour { get; }

    /// <summary>Every game Gamey has a recipe for, by name.</summary>
    public IReadOnlyList<GameItem> All { get; private set; } = [];
    public IReadOnlyList<GameItem> Library => All.Where(g => IsInLibrary(g)).ToList();
    /// <summary>The bottles something runs in right now.</summary>
    public IReadOnlySet<string> Running { get; private set; } = new HashSet<string>();
    public IReadOnlyList<Bottle> Bottles { get; private set; } = [];
    public bool Loaded { get; private set; }

    [ObservableProperty] public partial Page Page { get; private set; } = Page.Library;
    [ObservableProperty] public partial bool InSetup { get; set; }
    [ObservableProperty] public partial bool DriveOff { get; private set; }
    [ObservableProperty] public partial string Query { get; set; } = "";
    /// <summary>A short message that goes away by itself.</summary>
    [ObservableProperty] public partial string Notice { get; private set; } = "";
    /// <summary>Something went wrong: stays until it is closed.</summary>
    [ObservableProperty] public partial string Problem { get; set; } = "";
    [ObservableProperty] public partial RemoveDialogViewModel? Removing { get; set; }

    public ObservableCollection<SideGroup> Groups { get; } = new();
    public IReadOnlyList<SidePlace> Places { get; }
    [ObservableProperty] public partial string SideEmpty { get; private set; } = "";

    public bool InApp => !InSetup;
    public bool ShowsGame => InApp && Page == Page.Library && Game.Item is not null;
    /// <summary>The page to show; the view is found by its name.</summary>
    public ViewModelBase? Current => Page switch { Page.Games => Games, Page.Steam => Steam, Page.Updates => Updates, Page.Settings => Settings, Page.Help => Help, _ => Game.Item is null ? null : Game };
    /// <summary>A new Mac: the recipes, and with them the list of games, have to be fetched first.</summary>
    public bool NoRecipes => Updates.NoRecipes;
    public string DriveTitle => $"Plug in your drive “{Work.DriveName}”";

    // ----- the picture behind everything
    public Palette Scene => InSetup ? Palette.Setup : Page switch
    {
        Page.Steam => Palette.Steam, Page.Updates => Palette.Updates, Page.Settings => Palette.Settings, Page.Games => Palette.Games, Page.Help => Palette.Setup,
        _ => Game.Item?.Palette ?? Palette.Games,
    };
    public Bitmap? Cover => ShowsGame ? Game.Cover : null;
    public double FadeAt => ShowsGame ? 460 : 0;
    public bool Dim => InApp && Page != Page.Library;

    /// <summary>Opens the list of all bottles in its own window; the window sets this.</summary>
    public Action? OpenBottles { get; set; }

    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(4) };
    private int _reading, _recipes;
    private bool _ticking;

    public ShellViewModel() : this(new Workspace(RecipeLocation.Find().Path)) { }

    public ShellViewModel(Workspace work)
    {
        Work = work;
        Pictures = new Pictures(work.Settings);
        Game = new GamePageViewModel(this);
        Games = new GamesPageViewModel(this);
        Steam = new SteamPageViewModel(this);
        Updates = new UpdatesPageViewModel(this);
        Settings = new SettingsPageViewModel(this);
        Help = new HelpPageViewModel(this);
        Tour = new TourViewModel(this);
        Setup = new SetupFlowViewModel(this);
        SidePlace Place(Page p, string name, string icon) => new(p, name, icon, new RelayCommand(() => Open(p)));
        Places =
        [
            Place(Page.Games, "All games", "M2.5 2.5h4v4h-4zM9.5 2.5h4v4h-4zM2.5 9.5h4v4h-4zM9.5 9.5h4v4h-4z"),
            Place(Page.Steam, "Steam", "M2 3h12v8H2zM5.5 14h5M8 11v3"),
            Place(Page.Updates, "Updates", "M13.5 6.5A5.7 5.7 0 0 0 3.3 5M2.5 2.5V5.5H5.5M2.5 9.5a5.7 5.7 0 0 0 10.2 1.5M13.5 13.5V10.5H10.5"),
            Place(Page.Settings, "Settings", "M2 4.5h6M12 4.5h2M8 4.5a2 2 0 1 0 4 0a2 2 0 1 0-4 0M2 11.5h2M8 11.5h6M4 11.5a2 2 0 1 0 4 0a2 2 0 1 0-4 0"),
            Place(Page.Help, "Help", "M8 1.500A6.500 6.500 0 1 0 8 14.500A6.500 6.500 0 1 0 8 1.500M6 6.300a2 2 0 1 1 2.700 1.900q-.700.300-.700 1.100M8 11.400h.010"),
        ];
        InSetup = work.NeedsStorageChoice;
        work.Moved += () => _ = RefreshAsync();
        work.Changed += () => _ = RefreshAsync();
        Queue.Changed += OnQueueChanged;
        Queue.Ended += OnJobEnded;
        _timer.Tick += (_, _) => _ = TickAsync();
    }

    /// <summary>Reads everything for the first time and starts looking for changes.</summary>
    public async Task StartAsync()
    {
        var first = Updates.GetFirstAsync();
        await RefreshAsync();
        await first;
        _timer.Start();
        await Updates.StartAsync();
    }

    /// <summary>The window closes: a build that is still running stops; what is done is kept and the next one goes on from there.</summary>
    public void Close()
    {
        _timer.Stop();
        Queue.StopAll();
    }

    // ---------------------------------------------------------------- reading the disk

    private sealed record Snapshot(IReadOnlyList<(GameDefinition Game, IReadOnlyList<SetupState> Setups, string Wip)> Games, IReadOnlyList<Bottle> Bottles, IReadOnlySet<string> Running, bool DriveOff, bool SteamReady, Core.Native.MacSteamState MacSteam);

    private async Task<Snapshot> ReadAsync()
    {
        var service = Work.Service;
        var off = Work.IsDriveMissing();
        var bottles = off ? [] : service.List();
        var games = GameDefinition.LoadAll(Work.RecipesRoot).Select(g => (g,
            (IReadOnlyList<SetupState>)Core.Games.Library.InstallStates(g, bottles, Work.RecipesRoot, off ? null : Work.Home)
                .Select(s => SetupState.Read(s, bottles, Work) with { Wip = GameItem.WipText(g.WipWarning(Work.RecipesRoot, s.Install.Name)) }).ToList(),
            GameItem.WipText(g.WipWarning(Work.RecipesRoot)))).ToList();
        var running = off ? new HashSet<string>() : await RunningBottles.FindAsync(bottles).ConfigureAwait(false);
        return new Snapshot(games, bottles, running, off, !off && !SharedSteam.NeedsInstall(Work.Home) && SharedSteam.SignedIn(Work.Home), await Core.Native.NativeApps.Shared.SteamStateAsync().ConfigureAwait(false));
    }

    /// <summary>Reads the games, bottles and Steam from disk (in the background) and shows them.</summary>
    public async Task RefreshAsync()
    {
        var turn = ++_reading;
        Snapshot s;
        try { s = await Task.Run(ReadAsync); }
        catch (Exception ex) { Problem = $"Gamey couldn't read your games: {ex.Message}"; return; }
        if (turn != _reading) return;   // a newer read is on its way

        var old = _recipes == Updates.Generation ? All.ToDictionary(g => g.Id) : [];   // other recipes: other texts and icons too
        _recipes = Updates.Generation;
        All = s.Games.Select(g => old.TryGetValue(g.Game.Id, out var was) && GameItem.Signature(was.Setups) == GameItem.Signature(g.Setups) && was.Wip == g.Wip && was.Title == g.Game.Title && was.Free == g.Game.Free
            ? was : new GameItem(g.Game, g.Setups, g.Wip, Work.Home, Pictures)).ToList();
        (Bottles, Running, DriveOff, Steam.IsReady, Steam.Mac) = (s.Bottles, s.Running, s.DriveOff, s.SteamReady, s.MacSteam);
        Loaded = true;
        if (!SteamIcon.HasImage) { var home = Work.Home; SteamIcon.Load(() => Task.FromResult(Pictures.SteamIcon(home))); }
        if (!DriveOff)
        {
            var installed = All.Where(g => g.InLibrary).Select(g => g.Id).ToList();
            if (!installed.SequenceEqual(Work.Memory.Installed)) { Work.Memory.Installed = installed; Work.Memory.Save(); }
        }
        var keep = Game.Item?.Id ?? Work.Memory.Recent.FirstOrDefault(id => All.Any(g => g.Id == id && IsInLibrary(g)));
        Game.Show(All.FirstOrDefault(g => g.Id == keep) ?? Library.FirstOrDefault() ?? All.FirstOrDefault());
        if (Library.Count == 0 && Page == Page.Library && !InSetup && keep is null) { Games.ShowInstalled = false; Page = Page.Games; }
        ShowAll();
        _ = MeasureAsync();
    }

    /// <summary>Notices what happens outside the app: a game that was quit, a finished Steam download, a drive that is back.</summary>
    public async Task TickAsync()
    {
        if (_ticking || !Loaded) return;
        _ticking = true;
        try
        {
            var bottles = Bottles;
            var home = Work.Home;
            var macApps = All.SelectMany(g => g.Setups).Select(s => s.MacAppId).OfType<string>().Distinct().ToList();
            var (off, running, apps, signedIn) = await Task.Run(async () =>
            {
                var gone = Work.IsDriveMissing();
                return (gone, gone ? new HashSet<string>() : await RunningBottles.FindAsync(bottles), gone ? "" : AppsSignature(home) + await MacAppsSignature(macApps) + (await Core.Native.NativeApps.Shared.SteamStateAsync()).Signature, !gone && !SharedSteam.NeedsInstall(home) && SharedSteam.SignedIn(home));
            });
            await Game.LookForControllerAsync();
            if (off != DriveOff || apps != _apps) { _apps = apps; await RefreshAsync(); return; }
            if (running.SetEquals(Running) && signedIn == Steam.IsReady) return;
            (Running, Steam.IsReady) = (running, signedIn);
            ShowAll();
        }
        catch (Exception) { /* the next look is in a few seconds */ }
        finally { _ticking = false; }
    }

    private string _apps = "";

    private static string AppsSignature(string home) => string.Join(",", SteamApps.Installed(home).Select(a => $"{a.AppId}{(a.Installed ? "+" : "-")}"));

    /// <summary>Which Mac games are installed: their stores tell nobody when they are done.</summary>
    private static async Task<string> MacAppsSignature(IEnumerable<string> ids)
    {
        var there = new List<string>();
        foreach (var id in ids) if (await Core.Native.NativeApps.Shared.FindAsync(id) is not null) there.Add("|" + id);
        return string.Concat(there);
    }

    /// <summary>Counts how big games outside Steam are: once per bottle, one after another, and never while something runs.</summary>
    private async Task MeasureAsync()
    {
        if (_measuring || DriveOff) return;
        _measuring = true;
        try
        {
            foreach (var b in All.SelectMany(g => g.Setups).Where(s => s is { Stage: Stage.Ready, Steam: false, Mac: false }).Select(s => s.Bottle!).ToList())
            {
                if (!Work.Memory.NeedsMeasuring(b.Slug)) continue;
                if (Running.Count > 0 || Queue.Current is not null) return;   // later: it would take disk time from the game
                var r = await Core.Util.Proc.RunAsync("/usr/bin/du", ["-sk", b.Layout.Prefix]);
                if (!long.TryParse(r.Stdout.Split('\t')[0], out var kb)) continue;
                Work.Memory.Measure(b.Slug, kb * 1024);
                ShowAll();
            }
        }
        catch (Exception) { /* a size is only nice to have */ }
        finally { _measuring = false; }
    }

    private bool _measuring;

    // ---------------------------------------------------------------- what pages ask

    public const string ControllerJob = "controller:";
    public static string JobKey(string recipe) => "game:" + recipe;
    public Job? JobOf(SetupState s) => Queue.Find(JobKey(s.Recipe));
    public Job? JobOf(GameItem g) => g.Setups.Select(JobOf).FirstOrDefault(j => j is not null);
    public bool IsRunning(SetupState s) => s.Slug is { } slug && Running.Contains(slug);
    public SetupState? RunningSetup(GameItem g) => g.Setups.FirstOrDefault(IsRunning);

    /// <summary>While the drive is unplugged nothing can be read from it, so what was installed is remembered.</summary>
    public bool IsInLibrary(GameItem g) => g.InLibrary || JobOf(g) is not null || DriveOff && Work.Memory.Installed.Contains(g.Id);

    /// <summary>The few words next to a game in a list. A game that is simply ready has none.</summary>
    public (string Text, IBrush Tone) NoteOf(GameItem g)
    {
        if (RunningSetup(g) is not null) return ("Running", Ink.Good);
        if (JobOf(g) is { } job) return (job.Running ? job.Percent is { Length: > 0 } p ? p : "Preparing" : "Waiting", Ink.Wait);
        return g.Stage switch
        {
            Stage.Unfinished => ("Not finished", Ink.Wait),
            Stage.Prepared => (g.Main!.Steam || g.Main.MacStore is not null ? "Download" : "Install", Ink.Wait),
            Stage.Ready when g.Main!.NewerRecipe => ("Update", Ink.New),
            _ => ("", Ink.Quiet),
        };
    }

    // ---------------------------------------------------------------- showing it

    partial void OnQueryChanged(string value) => ShowAll();
    partial void OnInSetupChanged(bool value) => ShowAll();
    partial void OnPageChanged(Page value) => ShowAll();
    partial void OnDriveOffChanged(bool value) => ShowAll();

    /// <summary>Brings the side bar and every page in line with what is known now.</summary>
    public void ShowAll()
    {
        if (Settings is null || Setup is null) return;   // still being made
        ShowSide();
        Game.Update();
        Games.Update();
        Steam.Update();
        Updates.Update();
        Settings.Update();
        Setup.Update();
        Tour.Update();
        OnPropertyChanged(string.Empty);
    }

    private string _groupsKey = "";

    private void ShowSide()
    {
        var q = Query.Trim();
        bool Hit(GameItem g) => GameSearch.Matches(g.Game, q);
        var library = Library;
        List<(string Name, List<GameItem> Games)> groups;
        if (q.Length > 0) groups = [("Your games", library.Where(Hit).ToList()), ("Not installed", All.Except(library).Where(Hit).ToList())];
        else
        {
            var busy = library.Where(g => !DriveOff && (JobOf(g) is not null || g.Stage is Stage.Unfinished or Stage.Prepared)).ToList();
            var recent = library.Count <= 6 ? [] : Work.Memory.Recent.Select(id => library.FirstOrDefault(g => g.Id == id)).OfType<GameItem>().Except(busy).Take(5).ToList();   // a short list needs no shortcut
            groups = [("Getting ready", busy), ("Played last", recent), ("A to Z", library.Except(busy).Except(recent).ToList())];
        }
        groups.RemoveAll(g => g.Games.Count == 0);
        var key = string.Join("/", groups.Select(g => g.Name + ":" + string.Join(",", g.Games.Select(x => $"{x.Id}#{x.GetHashCode()}"))));
        if (key != _groupsKey)
        {
            _groupsKey = key;
            Groups.Clear();
            foreach (var (name, games) in groups) Groups.Add(new SideGroup(name, games.Select(g => new SideGame(g, new RelayCommand(() => OpenGame(g)))).ToList()));
        }
        foreach (var row in Groups.SelectMany(g => g.Games))
        {
            (row.Note, row.Tone) = NoteOf(row.Item);
            row.On = Page == Page.Library && row.Item.Id == Game.Item?.Id;
        }
        SideEmpty = groups.Count > 0 || !Loaded ? "" : q.Length > 0 ? "No game matches your search." : "No games yet.";
        foreach (var p in Places)
        {
            p.On = p.Page == Page;
            (p.Note, p.Tone) = p.Page switch
            {
                Page.Games => (library.Count > 0 ? library.Count.ToString() : "", Ink.Quiet),
                Page.Steam => (DriveOff ? "" : !Steam.IsReady ? "Set up" : Steam.IsOpen ? "Open" : "", Ink.Quiet),
                Page.Updates => Updates.Note,
                _ => ("", Ink.Quiet),
            };
        }
    }

    // ---------------------------------------------------------------- moving around

    public void Open(Page page)
    {
        if (page == Page.Games) { Games.ShowInstalled = true; Games.Selecting = false; }
        InSetup = false;
        Page = page;
        ShowAll();
    }

    /// <summary>Back to the library, or to the games to add while there are none.</summary>
    public void OpenLibrary()
    {
        if (Library.Count == 0) { AddGames(); return; }
        InSetup = false;
        Page = Page.Library;
        if (Game.Item is not { } g || !IsInLibrary(g)) Game.Show(Library[0]);
        ShowAll();
    }

    public void OpenGame(GameItem g, int? setup = null, bool versions = false)
    {
        InSetup = false;
        Page = Page.Library;
        Game.Show(g, setup ?? g.MainIndex);
        if (versions) Game.OpenNewest();
        ShowAll();
        Tour.OnGame();
    }

    [RelayCommand]
    public void AddGames()
    {
        InSetup = false;
        Games.Selecting = false;
        Games.ShowInstalled = false;
        Page = Page.Games;
        ShowAll();
    }

    [RelayCommand]
    public Task DriveBack() => RefreshAsync();

    [RelayCommand]
    public void PickFolder() => Setup.ChangeStorage();

    [RelayCommand]
    public void CloseProblem() => Problem = "";

    private int _notices;

    public async void Say(string text)
    {
        var n = ++_notices;
        Notice = text;
        await Task.Delay(TimeSpan.FromSeconds(6));
        if (n == _notices) Notice = "";
    }

    /// <summary>Runs something the user asked for. What goes wrong is shown in plain words; true when it worked.</summary>
    public async Task<bool> TryAsync(Func<Task> work)
    {
        Problem = "";
        try { await work(); return true; }
        catch (OperationCanceledException) { return false; }
        catch (BottleException ex) { Problem = ex.Message; }
        catch (Exception ex) { Problem = $"Something went wrong: {ex.Message}"; }
        return false;
    }

    // ---------------------------------------------------------------- installing and removing

    /// <summary>
    /// Prepares a game: makes its bottle (on the tested version, when there is one), gets what it needs and sets Wine up.
    /// Leads to the first-time setup when that isn't done.
    /// </summary>
    public void Install(GameItem g, int setup, string? commit = null, bool newest = false)
    {
        if (setup >= g.Setups.Count) return;
        var s = g.Setups[setup];
        if (!s.Mac && !Setup.PartsReady || Work.NeedsStorageChoice) { Setup.Resume(); return; }   // a Mac game needs nothing from Apple's toolkit
        if (s.Steam && !Steam.IsReady) { Setup.OpenSteam(); return; }
        Problem = "";
        var root = Work.RecipesRoot;
        var service = Work.Service;
        Queue.Add(new Job(JobKey(s.Recipe), g.Title, async (job, ct) =>
        {
            job.Report("Getting ready");
            var bottle = s.Bottle;
            if (bottle is null)
            {
                if (!newest) commit ??= await DefaultVersionAsync(service.Home, root, s.Recipe, ct);
                bottle = await Core.Games.Library.InstallAsync(service, g.Game, s.Store, ct, commit);
            }
            if (bottle.Status == BottleStatus.Failed) bottle = await service.InitializeAsync(bottle.Slug, ct);
            await FinishAsync(service, bottle, job, ct);
            if (s.MacStore is not null && await service.MacAppAsync(bottle, ct) is null)
            {
                var next = await service.OpenStoreAsync(bottle.Slug, ct);
                Avalonia.Threading.Dispatcher.UIThread.Post(() => { Game.AwaitStore(s); Say(next); });
            }
        }));
        OpenGame(g, setup);
    }

    /// <summary>Brings an existing bottle back to ready in the queue (its new version needs an engine that isn't built yet).</summary>
    public void Finish(GameItem g, SetupState s, Bottle bottle) =>
        Queue.Add(new Job(JobKey(s.Recipe), g.Title, (job, ct) => FinishAsync(Work.Service, bottle, job, ct)));

    private static async Task FinishAsync(BottleService service, Bottle bottle, Job job, CancellationToken ct) =>
        await Core.Games.Library.FinishAsync(service, bottle, EngineProgress(job), m => job.Report(m), ct);

    public static IProgress<EngineBuildUpdate> EngineProgress(Job job)
    {
        var last = DateTime.MinValue;
        return new Core.Engines.SyncProgress<EngineBuildUpdate>(u =>
        {
            if (u.Line is not null && (DateTime.UtcNow - last).TotalMilliseconds < 250) return;   // every compiler line ends up here
            last = DateTime.UtcNow;
            job.Report($"Building the engine: {u.Step}", u.Fraction);
        });
    }

    /// <summary>The newest tested version that works in this Gamey, or null: the newest recipe (nothing tested, or no history).</summary>
    public static async Task<string?> DefaultVersionAsync(string home, string root, string setup, CancellationToken ct)
    {
        var history = new RecipeHistory();
        if ((await history.ListAsync(root, setup, ct)).FirstOrDefault() is not { } newest) return null;
        try { return await history.PrepareAsync(home, root, setup, newest, ct); }
        catch (BottleException) { return null; }
    }

    private void OnJobEnded(Job job, Exception? error, bool stopped)
    {
        if (error is not null) Problem = $"{job.Title}: {(error is BottleException ? error.Message : "Something went wrong: " + error.Message)}";
        else if (stopped) Say("Stopped. What is done so far is kept.");
        else if (job.Key.StartsWith("game:")) Say($"{job.Title} is prepared. Its page has the next step.");
        else if (job.Key.StartsWith(ControllerJob)) Say($"{job.Title}: the controller switch is flipped. Connect a controller before you start the game.");
        if (!stopped) Dock.Jump();
        _ = RefreshAsync();
    }

    private Job? _followed;

    /// <summary>The side bar shows how far the running job is.</summary>
    private void OnQueueChanged()
    {
        if (_followed != Queue.Current)
        {
            if (_followed is not null) _followed.PropertyChanged -= OnJobMoved;
            _followed = Queue.Current;
            if (_followed is not null) _followed.PropertyChanged += OnJobMoved;
        }
        ShowAll();
    }

    private void OnJobMoved(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Job.Percent)) ShowSide(); }

    public void AskRemove(IReadOnlyList<GameItem> games)
    {
        if (games.Count > 0) Removing = new RemoveDialogViewModel(this, games);
    }

    /// <summary>Asks before the download of a Steam game without a bottle is deleted.</summary>
    public void AskDelete(SteamApp app, IconViewModel icon) => Removing = new RemoveDialogViewModel(this, app, icon);

    /// <summary>Which of the running bottles would be in the way: a game whose bottle is changed or deleted has to be closed first.</summary>
    public void RequireClosed(string title, string slug)
    {
        if (Running.Contains(slug)) throw new BottleException($"{title} is still running. Quit it first.");
    }
}
