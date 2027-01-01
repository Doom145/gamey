using System.Windows.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.App.Services;
using Gamey.Core.Bottles;
using Gamey.Core.Testing;
using Gamey.Core.Testing.Checks;

namespace Gamey.App.ViewModels;

/// <summary>One of a few choices next to each other.</summary>
public sealed record Choice(string Name, bool On, ICommand Pick) { public IBrush Tone => On ? Ink.Plain : Ink.Quiet; }

public sealed record VersionRow(string Title, string Sub, string Commit, bool Newest, bool On, bool Used, bool Blocked, bool Update, ICommand Pick) { public string State => Update ? "Update ready" : "In use"; public IBrush StateTone => Update ? Ink.New : Ink.Good; public bool Tested => !Newest; public double Fade => Blocked ? .6 : 1; }
/// <summary>Something a game needs before it can be installed.</summary>
public sealed record NeedRow(string Title, string Text, bool? Ok) { public string Mark => Ok switch { true => "✓", false => "!", _ => "•" }; public IBrush Dot => Ok switch { true => Ink.Good, false => Ink.Wait, _ => Ink.Faint }; public IBrush MarkTone => Ok is null ? Ink.Plain : Ink.Dark; }
public enum GamePane { Overview, Versions, Bottle }
public sealed record FactRow(string Name, string Value, string Code);
public sealed record PartList(string Title, IReadOnlyList<PartRow> Rows);
public sealed record PartRow(string Name, string Hash);
public sealed record ProgramLine(string Name, string Text, string Label, bool Main, ICommand Go, bool CanPin, string PinLabel, ICommand Pin);

/// <summary>One numbered step of a short list: done, now or next.</summary>
public sealed record StepRow(string Number, string Title, string Text, StepState State)
{
    public string Mark => State == StepState.Done ? "✓" : Number;
    public IBrush Dot => State switch { StepState.Done => Ink.Good, StepState.Now => Ink.Accent, _ => Ink.Faint };
    public IBrush MarkTone => State == StepState.Next ? Ink.Plain : Ink.Dark;
}
public enum StepState { Done, Now, Next }

/// <summary>A repair: one button, and for the drastic ones a question first.</summary>
public sealed partial class FixRow(string title, string text, string label, Func<FixRow, Task> run, string? ask = null, string? yes = null) : ObservableObject
{
    private readonly string _text = text, _label = label;   // what Reset brings back
    public string Title { get; } = title;
    [ObservableProperty] public partial string Text { get; set; } = text;
    [ObservableProperty] public partial string Label { get; set; } = label;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Idle))] public partial bool Asking { get; set; }
    [ObservableProperty] public partial bool Enabled { get; set; } = true;
    public bool Idle => !Asking;
    public string Yes { get; } = yes ?? "";

    [RelayCommand]
    private async Task Go()
    {
        if (ask is not null && !Asking) { (Asking, Text) = (true, ask); return; }
        await run(this);
    }

    [RelayCommand]
    private void Keep() => (Asking, Text) = (false, _text);

    public void Reset() { Keep(); Label = _label; }
}

/// <summary>The page of one game: play it, get it ready, choose its version, and look after its bottle.</summary>
public sealed partial class GamePageViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;
    public GameItem? Item { get; private set; }
    public Bitmap? Cover { get; private set; }
    private string? _coverOf;

    public int SetupIndex { get; private set; }
    public SetupState? Setup => Item is { } g && SetupIndex < g.Setups.Count ? g.Setups[SetupIndex] : null;

    private VersionList? _versions;
    private string? _versionsOf, _selected;
    private readonly Dictionary<string, SetupVersion> _chosen = new();   // for a setup that isn't installed yet
    private GamePane _pane;

    /// <summary>What happens right now with each setup (by recipe) that isn't in the queue: a game starting, an installer that is open…</summary>
    private readonly Dictionary<string, string> _doing = new();
    /// <summary>What happens with the setup on the page.</summary>
    public string Doing => Setup is { } s ? _doing.GetValueOrDefault(s.Recipe, "") : "";
    private void SetDoing(string recipe, string text) { _doing[recipe] = text; shell.ShowAll(); }

    private string? _warmupOf;
    /// <summary>The graphics being prepared belong to the game on the page.</summary>
    public bool ShowsWarmup => Warmup.Shown && _warmupOf == Setup?.Recipe;
    /// <summary>The Steam app whose download was asked for.</summary>
    private string? _awaitedApp;

    /// <summary>The store was opened for this setup: from now on Gamey waits for the game to appear.</summary>
    public void AwaitStore(SetupState s) { _awaitedApp = s.StoreAppId; shell.ShowAll(); }
    private bool WaitsForStore => Setup is { MacStore: not null } s && _awaitedApp == s.StoreAppId;

    // ---------------------------------------------------------------- which game

    public void Show(GameItem? g, int? setup = null)
    {
        var same = g is not null && g.Id == Item?.Id;
        Item = g;
        SetupIndex = setup ?? (same ? SetupIndex : g?.MainIndex ?? 0);
        if (!same || setup is not null) _selected = null;
        if (!same) _pane = GamePane.Overview;
        LoadCover();
        if (!same) (_askController, _flipTo) = (false, null);
        BuildFixes();
        _ = LookForControllerAsync();
        LoadVersions();
        LoadPrograms();
    }

    public void OpenNewest() { _pane = GamePane.Versions; _selected = SetupVersion.NewestId; }

    private void LoadCover()
    {
        var file = Item is { } g ? shell.Pictures.CoverOf(g, shell.Work.Home) : null;
        if (file == _coverOf) return;
        _coverOf = file;
        Cover = file is null ? null : Pictures.TryLoad(file);
    }

    public void SetPicture(string kind, string? file)
    {
        if (Item is not { } g) return;
        try
        {
            if (file is null) shell.Pictures.Clear(g.Id, kind); else shell.Pictures.Set(g.Id, kind, file);
        }
        catch (Exception ex) { shell.Problem = ex.Message; return; }
        if (kind == "cover") { _coverOf = null; Cover = null; LoadCover(); }   // the new one may have the old one's name
        else g.LoadIcon(shell.Work.Home, shell.Pictures);
        shell.ShowAll();
    }

    // ---------------------------------------------------------------- what the page shows

    public string Title => Item?.Title ?? "";
    public string Description => Item?.Description ?? "";
    public IconViewModel? Icon => Item?.Icon;
    /// <summary>The warning of the store that is picked: one version of a game can be finished while another hardly runs.</summary>
    public string Wip => Setup?.Wip ?? Item?.Wip ?? "";
    public IReadOnlyList<GameTag> Kinds => Item?.Kinds ?? [];
    public bool IsWip => Wip.Length > 0;

    private Stage Stage => Setup?.Stage ?? Stage.None;
    private Job? Job => Setup is { } s ? shell.JobOf(s) : null;
    private bool Running => Setup is { } s && shell.IsRunning(s);
    /// <summary>Unplugged: what was installed can't be read, so nothing is offered but plugging the drive in.</summary>
    private bool Away => shell.DriveOff;
    private bool WaitsForDownload => _awaitedApp is not null && _awaitedApp == Setup?.SteamAppId && shell.Running.Contains(SharedSteam.ManagementBottle);

    public string State => Item is { } g && Away ? (shell.IsInLibrary(g) ? "Drive not connected" : "Not installed")
        : Doing.Length > 0 && !Running ? Doing
        : Running ? "Running"
        : Job is { } job ? job.Running ? "Being prepared" : "Waiting its turn"
        : Stage switch { Stage.Ready => "Ready to play", Stage.Prepared when WaitsForStore => Setup!.FromMacSteam ? "Waiting for Steam" : "Waiting for the App Store", Stage.Prepared => "Prepared", Stage.Unfinished => "Not finished yet", _ => "Not installed" };
    public IBrush StateTone => Away || Doing.Length > 0 || Job is not null || Stage is Stage.Prepared or Stage.Unfinished ? Ink.Wait : Running || Stage == Stage.Ready ? Ink.Good : Ink.Quiet;
    public string VersionLine => Setup is not { } s ? "" : _versions is null ? s.Store : $"{s.Store} · {(Used is { IsNewest: false } v ? $"tested version from {v.Name}" : s.NewerRecipe ? "an update is ready" : "newest version")}";

    public string Action => Setup is not { } s ? ""
        : Away ? shell.IsInLibrary(Item!) ? "Play" : "Install"
        : Running ? "Stop"
        : Doing.Length > 0 ? "One moment…"
        : Job is { } job ? job.Running ? "Preparing…" : "Waiting…"
        : Stage switch
        {
            Stage.Ready => "Play",
            Stage.Prepared when WaitsForDownload => "Waiting for download…",
            Stage.Prepared => s.Steam || s.FromMacSteam ? "Download in Steam" : s.MacStore is not null ? "Open App Store" : "Open installer",
            Stage.Unfinished => "Continue",
            _ => !s.Mac && !shell.Setup.PartsReady || shell.Work.NeedsStorageChoice ? "Set up Gamey first" : s.Steam && !shell.Steam.IsReady ? "Set up Steam first" : "Install",
        };
    public bool CanAct => Setup is not null && !Away && shell.Loaded && (Running || Doing.Length == 0 && Job is null && !(Stage == Stage.Prepared && WaitsForDownload));

    /// <summary>The picture is lower while the steps below it need the room.</summary>
    public double PictureHeight => Away || Stage != Stage.Ready ? 232 : 274;
    public bool ShowsSteps => !Away && Setup is not null && Stage != Stage.Ready;
    public string StepsTitle => Stage == Stage.None && Job is null ? "Three steps until you play" : Stage == Stage.Prepared ? "Step 2 of 3" : "Step 1 of 3";
    public IReadOnlyList<StepRow> Steps => Setup is not { } s ? [] :
    [
        new("1", "Gamey prepares it", s.Mac ? "It’s a Mac game, so this takes only a moment." : "This runs by itself. You can do something else meanwhile.", Stage == Stage.Prepared ? StepState.Done : StepState.Now),
        s.Steam || s.FromMacSteam ? new("2", "Download it in Steam", "Steam opens and asks to install the game. Say yes and let it finish.", Stage == Stage.Prepared ? StepState.Now : StepState.Next)
                : s.MacStore is not null ? new("2", "Get it in the App Store", "Click Get there. Gamey notices when the download is done.", Stage == Stage.Prepared ? StepState.Now : StepState.Next)
                : new("2", "Install it", "The installer opens in its own window. Follow it, and sign in there if it asks.", Stage == Stage.Prepared ? StepState.Now : StepState.Next),
        new("3", "Play", "From then on it’s just one button.", StepState.Next),
    ];

    public Job? Progress => Job is { Running: true } j ? j : null;
    public bool ShowsProgress => Progress is not null;
    public bool CanStopWaiting => Job is { Running: false };
    public WarmupProgressViewModel Warmup { get; } = new();

    public bool ShowsMenu => Item is not null;
    public bool CanRemove => Item?.InLibrary == true && !Away && shell.JobOf(Item) is null && ControllerJob is null;

    public bool ShowsStores => ShowsOverview && Item?.Setups.Count > 1;
    public IReadOnlyList<Choice> Stores { get; private set; } = [];
    public IReadOnlyList<Choice> Panes { get; private set; } = [];

    // ----- versions
    private SetupVersion? Used => _versions is not { } v || Setup is not { } s ? null : s.Bottle is null && _chosen.TryGetValue(s.Recipe, out var c) ? c : v.Used(s.Bottle);
    private SetupVersion? Selected => _versions?.Versions.FirstOrDefault(v => v.Id == _selected) ?? Used;
    private bool HasBottle => Setup?.Bottle?.Status == BottleStatus.Ready;
    private GamePane Pane => _pane == GamePane.Bottle && (!HasBottle || Setup?.Mac == true) ? GamePane.Overview : _pane;
    public bool ShowsOverview => Pane == GamePane.Overview && !Away;
    public bool ShowsBottle => Pane == GamePane.Bottle && !Away;
    public bool ShowsVersions => Pane == GamePane.Versions && !Away;

    // ----- overview: what somebody wants to know who only wants to play
    /// <summary>Something goes on that can't be counted: the game starts, Steam opens.</summary>
    public bool ShowsBusy => Doing.Length > 0 && !Running && !ShowsWarmup;
    public bool ShowsNeeds => ShowsOverview && !HasBottle;
    public bool ShowsOptions => ShowsOverview && HasBottle;
    public IReadOnlyList<NeedRow> Needs => Setup is not { } s ? [] :
    [
        s.Mac && !shell.Work.NeedsStorageChoice ? new("It’s a Mac game", "It runs without Windows, so nothing else has to be set up.", true)
        : shell.Setup.PartsReady && !shell.Work.NeedsStorageChoice ? new("Your Mac is ready", "The parts from Apple are here.", true) : new("Your Mac isn’t ready yet", "The big button leads you through it, once for all games.", false),
        s.Steam ? shell.Steam.IsReady ? new("You’re signed in to Steam", "The game has to belong to this Steam account.", true) : new("Steam isn’t set up yet", "The big button takes you there. You sign in once for all Steam games.", false)
                : new($"You get it from {s.Store}", s.Description, null),
        s.FromMacSteam ? new("Room for the game", "Steam for Mac puts it into its own library, not on Gamey’s drive. You can choose the place in Steam.", null)
        : s.MacStore is not null ? new("Room for the game", $"The App Store puts it on this Mac’s own disk{(Core.Storage.StorageLocation.FreeBytes("/Applications") is { } room ? $", {Format.Size(room)} free" : "")}. Games often download much more when they first start.", null)
        : new("Room for the game", $"The game goes to {(shell.Work.DriveName is { } d ? $"your drive “{d}”" : "this Mac")}{(shell.Settings.Free.Length > 0 ? $", {shell.Settings.Free}" : "")}. Big games can take 100 GB and more.", null),
    ];
    /// <summary>The recipe has better settings than the ones this game was set up with.</summary>
    public bool OffersUpdate => ShowsOptions && Setup is { NewerRecipe: true } && _versions is not null;
    public string VersionName => Used is { IsNewest: false } v ? $"The tested version from {v.Name}" : Setup?.NewerRecipe == true ? "There are newer settings than the ones in use" : "The newest settings for this game";
    [RelayCommand] private void SeeVersions() { if (OffersUpdate) OpenNewest(); else _pane = GamePane.Versions; shell.ShowAll(); }

    /// <summary>Engines, hashes and settings, remembered for every game.</summary>
    public bool Details
    {
        get => shell.Work.Memory.Details;
        set { if (value == Details) return; shell.Work.Memory.Details = value; shell.Work.Memory.Save(); shell.ShowAll(); }
    }
    public bool ShowsDiffRows => ShowsDiff && Details;
    public bool ShowsPlain => VersionsLoaded && !Details;
    public string PlainText { get; private set; } = "";
    public string StepNow => Format.Step(Progress?.Step ?? "", Details);
    public bool VersionsLoading => _versions is null && Setup is not null;
    public bool VersionsLoaded => _versions is not null;
    public IReadOnlyList<VersionRow> Versions { get; private set; } = [];
    public string VersionHelp => _versions is not { } v ? "" : v.HasTested
        ? "Everything works? Then there is nothing to do here. If a game stopped working after an update, go back to a tested version."
        : "This game has only its newest settings so far. Versions that were played and found good appear here later.";
    public string DetailTitle => Selected?.Title ?? "";
    public bool ShowsDiff { get; private set; }
    public string DiffTitle { get; private set; } = "";
    public IReadOnlyList<DiffRow> Diff { get; private set; } = [];
    public string SwitchNote { get; private set; } = "";
    public string SwitchLabel { get; private set; } = "";
    public bool CanSwitch { get; private set; }
    public IReadOnlyList<FactRow> Facts { get; private set; } = [];
    public IReadOnlyList<PartList> Parts { get; private set; } = [];

    // ----- bottle
    public IReadOnlyList<ProgramLine> Programs { get; private set; } = [];
    public IReadOnlyList<FixRow> Fixes { get; private set; } = [];
    public IReadOnlyList<Choice> BottleChoices { get; private set; } = [];
    public bool ManyBottles => BottleChoices.Count > 1;
    public bool ShowsPerformance
    {
        get => Setup?.Bottle is { } b && BottleService.ShowsPerformance(b.Config);
        set { if (value != ShowsPerformance) _ = SetPerformance(value); }
    }
    public string PerformanceText => (Setup?.Steam == true ? "Frames per second and more, over every Steam game." : "Frames per second and more, over the game.") + " Applies from the next start";
    private Core.Recipes.FeatureUse? CommandQ => Setup?.Bottle?.Config.Settings.Features.FirstOrDefault(f => f.Name == "command-q");
    public bool HasCommandQ => CommandQ is not null;
    public bool QuitsWithCommandQ { get => CommandQ?.Options.Contains("on") == true; set { if (value != QuitsWithCommandQ) _ = SetCommandQ(value, false); } }
    public bool NotInGame { get => CommandQ?.Options.Contains("not-in-game") == true; set { if (value != NotInGame) _ = SetCommandQ(true, value); } }

    /// <summary>Works everything out again from what is known now.</summary>
    public void Update()
    {
        Stores = Item is not { } g ? [] : g.Setups.Select((s, i) => new Choice(s.Store, i == SetupIndex, new RelayCommand(() => { Show(Item, i); shell.ShowAll(); }))).ToList();
        Panes = Away ? [] : new[] { (GamePane.Overview, "Overview"), (GamePane.Versions, "Versions"), (GamePane.Bottle, "Programs and files") }.Where(p => HasBottle && Setup?.Mac != true || p.Item1 != GamePane.Bottle)
            .Select(p => new Choice(p.Item2, Pane == p.Item1, new RelayCommand(() => { _pane = p.Item1; foreach (var f in Fixes) f.Reset(); shell.ShowAll(); }))).ToList();
        BottleChoices = Setup is not { } st ? [] : st.Bottles.Select(b => new Choice(b.Slug, b.Slug == st.Slug, new RelayCommand(() => PickBottle(st, b)))).ToList();
        BuildVersions();
        foreach (var f in Fixes) f.Enabled = Doing.Length == 0 && Job is null && ControllerJob is null;
        OnPropertyChanged(string.Empty);
        if (_followed != Progress)
        {
            if (_followed is not null) _followed.PropertyChanged -= OnStep;
            _followed = Progress;
            if (_followed is not null) _followed.PropertyChanged += OnStep;
        }
    }

    private Job? _followed;
    private void OnStep(object? sender, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Services.Job.Step)) OnPropertyChanged(nameof(StepNow)); }

    private void PickBottle(SetupState s, Bottle b)
    {
        shell.Work.Memory.Bottles[s.Recipe] = b.Slug;
        shell.Work.Memory.Save();
        _ = shell.RefreshAsync();
    }

    // ---------------------------------------------------------------- versions

    private int _loadingVersions;

    private async void LoadVersions()
    {
        var key = Setup is { } s ? $"{shell.Work.RecipesRoot}|{shell.Work.Home}|{s.Recipe}|{s.Slug}|{s.Bottle?.Config.RecipeCommit}|{shell.Updates.Generation}" : null;
        if (key == _versionsOf && _versions is not null) return;
        var turn = ++_loadingVersions;
        if (_versions?.Recipe != Setup?.Recipe) _versions = null;   // the same setup: keep showing the old list until the new one is there
        _versionsOf = key;
        if (Setup is not { } setup || Away) { _versionsOf = null; return; }
        try
        {
            var list = await Task.Run(() => VersionList.ReadAsync(shell.Work, setup, default));
            if (turn != _loadingVersions) return;
            _versions = list;
        }
        catch (Exception ex)
        {
            if (turn != _loadingVersions) return;
            _versionsOf = null;
            shell.Problem = $"The versions of {Title} couldn't be read: {ex.Message}";
        }
        shell.ShowAll();
    }

    private void BuildVersions()
    {
        (Versions, Facts, Parts, Diff, ShowsDiff, CanSwitch) = ([], [], [], [], false, false);
        if (_versions is not { } list || Setup is not { } s || Used is not { } used || Selected is not { } sel) return;
        var changed = list.HasTested && Core.Recipes.RecipeLock.Compare(list.Versions[1].Snapshot, list.Newest.Snapshot).Count > 0;
        Versions = list.Versions.Select(v => new VersionRow(v.Title,
            v.IsNewest ? !list.HasTested ? "No tested version yet" : changed ? "Changed since the last test" : "The same as the last test"
                : v.Blocked is not null ? "Can’t be used with this Gamey any more" : $"Engine {v.Snapshot.Engine}",
            v.Commit, v.IsNewest, v.Id == sel.Id, s.Bottle is not null && v.Id == used.Id, v.Blocked is not null, v.IsNewest && list.Pending.Count > 0,
            new RelayCommand(() => { _selected = v.Id; shell.ShowAll(); }))).ToList();

        var engineChanges = false;
        if (sel.Id != used.Id)
        {
            ShowsDiff = true;
            Diff = VersionList.Diff(used.Snapshot, sel.Snapshot);
            DiffTitle = Diff.Count > 0 ? $"Changes from {used.Name} to {sel.Name}" : $"Nothing differs from {used.Name}";
            engineChanges = used.Snapshot.Engine != sel.Snapshot.Engine;
            SwitchLabel = "Use this version";
            CanSwitch = sel.Blocked is null;
            SwitchNote = sel.Blocked ?? (engineChanges ? $"Needs engine {sel.Snapshot.Engine.Split(' ')[^1]}. Gamey builds it first if this Mac doesn’t have it."
                : sel.IsNewest ? "Takes in recipe updates when you apply them." : "Stays on this version until you pick another.");
        }
        else if (used.IsNewest && list.Pending.Count > 0 && s.Bottle is not null)
        {
            ShowsDiff = CanSwitch = true;
            DiffTitle = "New in the recipe since this bottle was set up";
            Diff = list.Pending.Take(8).Select(p => PendingRow(p)).ToList();
            SwitchNote = (list.Pending.Count > 8 ? $"And {list.Pending.Count - 8} more. " : "") + "Your installed game stays.";
            SwitchLabel = "Apply";
        }
        if (Doing.Length > 0 || Job is not null || ControllerJob is not null || Running) CanSwitch = false;
        PlainText = sel.IsNewest
            ? ShowsDiff ? $"{(Diff.Count + Math.Max(0, sel.Id == used.Id ? list.Pending.Count - 8 : 0)) switch { 0 => "Nothing would change", 1 => "One setting changes", var n => $"{n} settings change" }}. New settings usually mean that something works better." : "The settings Gamey thinks are best today. When they change, Gamey offers you an update; it never changes an installed game by itself."
            : "Somebody played the game with exactly these settings and it worked." + (ShowsDiff ? " They stay the same until you pick another version." : " This game stays on them until you pick another version.");
        if (ShowsDiff && Running && sel.Blocked is null) SwitchNote = "Quit the game first, then you can switch.";

        var facts = new List<FactRow>();
        if (sel.Test?.Note is { Length: > 0 } note) facts.Add(new("Test note", note, ""));
        if (!engineChanges && sel.Snapshot.Engine.Split(' ') is [var name, .. var rest] && name.Length > 0) facts.Add(new("Engine", name, string.Join(' ', rest)));
        foreach (var (k, v) in sel.Snapshot.Runtimes) facts.Add(new(k is "d3dmetal" or "mtld3d" ? "Graphics" : "Runtime", (k == "d3dmetal" ? "D3DMetal" : k) + " " + v, ""));
        facts.Add(new("Recipe", s.Recipe, sel.Commit.Length > 0 ? "@ " + sel.Commit : ""));
        Facts = facts;
        static PartRow Row(KeyValuePair<string, Core.Recipes.LockedFix> f) => new($"{f.Key} {f.Value.Version}{(f.Value.Options.Count > 0 ? $" ({string.Join(", ", f.Value.Options)})" : "")}", f.Value.Hash);
        Parts = new[] { new PartList($"{sel.Snapshot.Features.Count} features", sel.Snapshot.Features.Select(Row).ToList()), new PartList($"{sel.Snapshot.Patches.Count} patches", sel.Snapshot.Patches.Select(Row).ToList()) }
            .Where(p => p.Rows.Count > 0).ToList();
    }

    /// <summary>"engine build changed: …" → Engine | build changed: …</summary>
    private static DiffRow PendingRow(string change)
    {
        var space = change.IndexOf(' ');
        var first = space > 0 ? change[..space].TrimEnd(':') : "";
        return first.All(char.IsLetter) && first.Length > 0 ? new(char.ToUpperInvariant(first[0]) + first[1..], change[(space + 1)..]) : new("Change", change);
    }

    /// <summary>Puts the bottle on the picked version (or takes the newest recipe in). Without a bottle it is only remembered for the install.</summary>
    [RelayCommand]
    private async Task Switch()
    {
        if (Item is not { } g || Setup is not { } s || Selected is not { Blocked: null } sel) return;
        if (s.Bottle is not { } bottle) { _chosen[s.Recipe] = sel; shell.ShowAll(); return; }
        await Do("Switching…", async () =>
        {
            shell.RequireClosed(g.Title, bottle.Slug);
            var b = await Task.Run(() => shell.Work.Service.UseVersionAsync(bottle.Slug, sel.Usable));
            _selected = null;
            if (b.Status == BottleStatus.Ready) shell.Say($"{g.Title} is on {(sel.IsNewest ? "the newest version" : $"the version from {sel.Name}")} now.");
            else shell.Finish(g, s, b);
        });
    }

    // ---------------------------------------------------------------- the big button

    /// <summary>One thing at a time per setup, with a word about it instead of the state; the disk is read again afterwards.</summary>
    private async Task Do(string doing, Func<Task> work)
    {
        if (Setup?.Recipe is not { } recipe || _doing.ContainsKey(recipe)) return;
        SetDoing(recipe, doing);
        try { await shell.TryAsync(work); }
        finally
        {
            _doing.Remove(recipe);
            _versionsOf = null;
            await shell.RefreshAsync();
        }
    }

    [RelayCommand]
    private Task Act()
    {
        if (Item is not { } g || Setup is not { } s) return Task.CompletedTask;
        if (Running) return StopAsync(g, s);
        switch (Stage)
        {
            case Stage.Ready: return PlayAsync(g, s);
            case Stage.Prepared: return s.Steam ? DownloadAsync(g, s) : s.MacStore is not null ? OpenStoreAsync(g, s) : InstallerAsync(g, s);
            default:
                var version = _chosen.GetValueOrDefault(s.Recipe) ?? (_versions is { } v && _versionsOf is not null ? v.Used(null) : null);
                shell.Install(g, SetupIndex, version?.Usable, newest: version?.IsNewest == true);
                return Task.CompletedTask;
        }
    }

    public Task PlayAsync(GameItem g, SetupState s) => Do("Starting…", async () =>
    {
        if (s.Slug is not { } slug) return;
        var service = shell.Work.Service;
        _warmupOf ??= s.Recipe;
        void ShownChanged(object? _, System.ComponentModel.PropertyChangedEventArgs e) { if (e.PropertyName == nameof(Warmup.Shown)) OnPropertyChanged(nameof(ShowsWarmup)); }
        Warmup.PropertyChanged += ShownChanged;
        try
        {
            var started = await Warmup.RunAsync((progress, ct) => Task.Run(() => service.StartAsync(slug, options: new RunOptions { WarmupProgress = progress }, ct: ct), ct),
                () => Task.Run(() => service.StartAsync(slug, options: new RunOptions { SkipWarmup = true })));
            shell.Work.Memory.Played(g.Id);
            shell.Say(started.ControllerNote ?? $"{g.Title} is starting. Its window opens in a moment.");
        }
        finally { Warmup.PropertyChanged -= ShownChanged; _warmupOf = null; }
    });

    /// <summary>Works at any time, also while an installer is open or the game still starts.</summary>
    public async Task StopAsync(GameItem g, SetupState s)
    {
        if (s.Slug is not { } slug) return;
        if (await shell.TryAsync(() => Task.Run(() => shell.Work.Service.StopAsync(slug)))) shell.Say($"{g.Title} is closed.");
        await shell.RefreshAsync();
    }

    /// <summary>Opens Steam on its own with the question whether to install this game; the page notices when the download is done.</summary>
    private Task DownloadAsync(GameItem g, SetupState s) => Do("Opening Steam…", async () =>
    {
        await shell.Steam.OpenAsync([$"steam://install/{s.SteamAppId}"]);
        _awaitedApp = s.SteamAppId;
        shell.Work.Memory.Played(g.Id);
    });

    private Task OpenStoreAsync(GameItem g, SetupState s) => Do(s.FromMacSteam ? "Opening Steam…" : "Opening the App Store…", async () =>
    {
        if (s.Slug is not { } slug) return;
        shell.Say(await shell.Work.Service.OpenStoreAsync(slug));
        _awaitedApp = s.StoreAppId;
        shell.Work.Memory.Played(g.Id);
    });

    private Task InstallerAsync(GameItem g, SetupState s) => Do("Getting the installer…", async () =>
    {
        if (s.Slug is not { } slug) return;
        var service = shell.Work.Service;
        var steps = await Task.Run(() => BottleSetup.RunAsync(service, slug, null, Throttle(t => SetDoing(s.Recipe, t))));
        shell.Work.Memory.Forget(slug);   // it has grown
        shell.Work.Memory.Played(g.Id);
        if (steps.FirstOrDefault(x => x.ExitCode is > 0) is { } bad) throw new BottleException($"The installer reported a problem. Press “Open installer” to try again. Details: {bad.LogFile}");
        shell.Say("The installer is done.");
    });

    /// <summary>Download progress as a line of text, a few times a second.</summary>
    public static Action<Core.Recipes.DownloadStep, long, long?> Throttle(Action<string> say)
    {
        var last = DateTime.MinValue;
        return (d, done, total) =>
        {
            if ((DateTime.UtcNow - last).TotalMilliseconds < 250 && done != total) return;
            last = DateTime.UtcNow;
            var text = done == total ? "The installer is open. Follow its window." : $"Downloading {d.As}, {Format.Size(done)}{(total is { } t ? " of " + Format.Size(t) : "")}";
            Avalonia.Threading.Dispatcher.UIThread.Post(() => say(text));
        };
    }

    [RelayCommand]
    private void StopJob() { if (Setup is { } s) shell.Queue.Stop(ShellViewModel.JobKey(s.Recipe)); }

    [RelayCommand]
    private void Remove() { if (Item is { } g) shell.AskRemove([g]); }

    // ---------------------------------------------------------------- the bottle

    private int _loadingPrograms;

    private async void LoadPrograms()
    {
        var turn = ++_loadingPrograms;
        if (Setup is not { Bottle: { Status: BottleStatus.Ready } b } s || Away) { Programs = []; return; }
        IReadOnlyList<ProgramEntry> entries;
        try { entries = await Task.Run(() => shell.Work.Service.ProgramsOf(b.Slug)); }
        catch (Exception) { return; }
        if (turn != _loadingPrograms) return;
        Programs = entries.Take(12).Select(e =>
        {
            var main = e.Source == "Recipe";
            var name = main ? s.Steam ? Title : s.Store : e.Name;
            var text = main ? s.Steam ? "Starts together with Steam" : "What Play starts" : e.Pinned ? "Added by you" : "Installed in this bottle";
            return new ProgramLine(name, text, "Start", main, main ? ActCommand : new AsyncRelayCommand(() => StartProgram(b.Slug, e)), !main, e.Pinned ? "Unpin" : "Pin",
                new AsyncRelayCommand(() => TogglePin(b.Slug, e)));
        }).ToList();
        OnPropertyChanged(nameof(Programs));
    }

    private Task StartProgram(string slug, ProgramEntry e) => Do($"Starting {e.Name}…", async () =>
    {
        await Task.Run(() => shell.Work.Service.StartEntryAsync(slug, e));
        shell.Say($"{e.Name} is starting.");
    });

    private async Task TogglePin(string slug, ProgramEntry e)
    {
        await shell.TryAsync(() => Task.Run(() => { if (e.Pinned) shell.Work.Service.Unpin(slug, e.Name); else shell.Work.Service.Pin(slug, e.Name, e.Path, e.Arguments); }));
        LoadPrograms();
    }

    /// <summary>Runs any .exe from the Mac in this bottle and keeps it in the list.</summary>
    public Task RunFile(string macPath) => Do("Starting…", async () =>
    {
        if (Setup?.Slug is not { } slug) return;
        var (name, path) = (Path.GetFileNameWithoutExtension(macPath), BottleService.WindowsPathOf(macPath));
        await Task.Run(async () => { shell.Work.Service.Pin(slug, name, path); await shell.Work.Service.StartAsync(slug, path, []); });
        shell.Say($"{name} is starting.");
    });

    [RelayCommand]
    private void ShowFiles()
    {
        if (Setup?.Bottle is not { } b) return;
        var dir = Directory.Exists(b.Layout.DriveC) ? b.Layout.DriveC : b.Layout.Root;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/open") { ArgumentList = { dir } });
    }

    private Task SetPerformance(bool on) => Do("Saving…", async () =>
    {
        if (Setup?.Slug is not { } slug) return;
        await Task.Run(() => shell.Work.Service.SetPerformanceDisplay(slug, on));
        shell.Say($"The performance display is {(on ? "on" : "off")} from the next start.");
    });

    /// <summary>Kept in the bottle as its own feature, so it survives recipe updates. Applies from the next start.</summary>
    private Task SetCommandQ(bool on, bool notInGame) => Do("Saving…", async () =>
    {
        if (Setup?.Slug is not { } slug) return;
        var service = shell.Work.Service;
        await Task.Run(async () =>
        {
            if (service.Get(slug).Config.ExtraFeatures.Any(f => f.Name == "command-q")) await service.RemoveFeatureAsync(slug, "command-q");
            if (on) await service.AddFeatureAsync(slug, "command-q", notInGame ? ["on", "not-in-game"] : ["on"]);
        });
        shell.Say("Saved. It applies the next time you start something.");
    });

    // ----- the controller switch
    private ControllerState? Pad => Setup?.Controller;
    private Job? ControllerJob => Setup?.Slug is { } slug ? shell.Queue.Find(ShellViewModel.ControllerJob + slug) : null;
    private string? _connected;
    private bool _askController;
    /// <summary>Where the switch was just put, until it is done or taken back: only a value that changes moves it on the screen.</summary>
    private bool? _flipTo;

    public bool HasController => ShowsOptions && Pad is not null;
    public bool PlaysWithController { get => _flipTo ?? Pad?.On == true; set { if (value != PlaysWithController) _ = FlipController(value); } }
    public bool ControllerBusy => HasController && ControllerJob is not null;
    /// <summary>The question before the long way: the engine this needs isn't on this Mac yet.</summary>
    public bool AsksController => HasController && _askController && ControllerJob is null;
    public bool ShowsControllerSwitch => HasController && !AsksController && !ControllerBusy && !Pad!.Always;
    public bool CanFlipController => Pad is { Possible: true } && !Running && Doing.Length == 0 && Job is null;
    public Job? ControllerProgress => ControllerJob;
    public string ControllerText => Pad is not { } p ? ""
        : !p.Possible ? "This tested version can’t do it yet. With the newest version you can switch it on."
        : ControllerJob is { } job ? job.Running ? "Building a game engine that can do it. You can go on using Gamey." : "Starts when the other work is done"
        : AsksController ? $"{(p.On ? "Switching it off" : "This")} needs another game engine. Gamey builds it once, which takes 20 to 40 minutes. The game stays as it is until then."
        : Running ? "Quit the game first to change this"
        : _connected is { } name ? $"“{name}” is connected"
        : p.On ? "Connect it before you start the game, by cable or Bluetooth" : "Use a gamepad in this game";
    private async Task FlipController(bool on)
    {
        if (Pad is not { } p || !CanFlipController) return;
        _flipTo = on;
        OnPropertyChanged(nameof(PlaysWithController));
        if (!p.EngineReady) { _askController = true; shell.ShowAll(); return; }
        try { await SetController(on); }
        finally { _flipTo = null; shell.ShowAll(); }
    }

    private Task SetController(bool on) => Do("Switching over…", async () =>
    {
        if (Item is not { } g || Setup is not { Slug: { } slug } s) return;
        shell.RequireClosed(g.Title, slug);
        var b = await Task.Run(() => shell.Work.Service.SetControllerAsync(slug, on));
        if (b.Status == BottleStatus.Failed) throw new BottleException($"The controller couldn’t be switched {(on ? "on" : "off")}. Details: {b.Layout.InitLog}");
        if (b.Status != BottleStatus.Ready) shell.Finish(g, s, b);
        else shell.Say(on ? "The controller is on. Connect it before you start the game." : "The controller is off for this game.");
    });

    [RelayCommand] private void KeepController() { _askController = false; _flipTo = null; shell.ShowAll(); }
    [RelayCommand] private void StopController() { if (Setup?.Slug is { } slug) shell.Queue.Stop(ShellViewModel.ControllerJob + slug); }

    /// <summary>Builds the engine first and flips the switch only when it is there, so the game can be played until then.</summary>
    [RelayCommand]
    private void BuildForController()
    {
        if (Item is not { } g || Setup?.Slug is not { } slug || Pad is not { } p) return;
        _askController = false;
        _flipTo = null;
        var (service, on) = (shell.Work.Service, !p.On);
        shell.Queue.Add(new Job(ShellViewModel.ControllerJob + slug, g.Title, async (job, ct) =>
        {
            job.Report("Getting ready");
            var wanted = service.ResolveWithController(slug, on);
            if (!service.HasEngine(wanted))
            {
                if (new Core.Engines.EngineReadiness(service.Home).Check(wanted.EngineDefinition!).FirstOrDefault(x => x.Blocks) is { } missing) throw new BottleException($"{missing.Title}: {missing.Detail}");
                await Core.Games.Library.BuildEngineAsync(service.Home, wanted, ShellViewModel.EngineProgress(job), ct);
            }
            ct.ThrowIfCancellationRequested();
            if ((await RunningBottles.FindAsync([service.Get(slug)])).Contains(slug)) throw new BottleException("The engine is ready, but the game is running. Quit it and flip the controller switch again; that is quick now.");
            job.Report("Switching over");
            var b = await service.SetControllerAsync(slug, on, ct);
            if (b.Status != BottleStatus.Ready) throw new BottleException($"The controller couldn’t be switched {(on ? "on" : "off")}. Details: {b.Layout.InitLog}");
        }));
        shell.ShowAll();
    }

    /// <summary>Looks which controller is connected; only while a page shows it.</summary>
    public async Task LookForControllerAsync()
    {
        if (!shell.ShowsGame || Setup?.Controller is null) return;
        var name = await Task.Run(Controllers.Connected);
        if (name == _connected) return;
        _connected = name;
        OnPropertyChanged(string.Empty);
    }

    private string? _fixesOf;

    private void BuildFixes()
    {
        var key = Item is null || Setup is null ? null : $"{Item.Id}|{SetupIndex}|{Setup.Slug}";
        if (key == _fixesOf) return;
        _fixesOf = key;
        if (Item is not { } g || Setup is not { } s) { Fixes = []; return; }
        if (s.Mac)
        {
            var settings = new FixRow("Set it up again", "Renews Gamey’s settings for the game. The game itself isn’t touched.", "Set up", SetUpAgain);
            Fixes = s is { FromMacSteam: true, StoreAppId: { } number }
                ? [settings, new("Repair the game", "Steam compares the game’s files with the originals and downloads broken ones again.", "Repair", _ => Do("Opening Steam…", () => Core.Native.NativeApps.Shared.OpenSteamRepairAsync(number)))]
                : s.MacStore is not null ? [settings, new("See it in the App Store", "For updates, or to download the game again.", "Open", _ => OpenStoreAsync(g, s))] : [settings];
            return;
        }
        var again = s.Steam ? "Your Steam download stays." : "The game has to be downloaded again.";
        Fixes =
        [
            new("Check it", "Looks whether graphics and the other parts work. A window may open for a moment.", "Check", Check),
            new("Set it up again", "Repeats the setup without touching your game.", "Set up", SetUpAgain),
            new("Start over", $"Empties this game’s box and makes it fresh. {again}", "Start over…", StartOver,
                s.Steam ? "This empties the game’s box and sets Windows up again. Your Steam download stays. Saved games that aren’t in the cloud are lost."
                        : $"This deletes the game and {s.Store} from its box. You download them again afterwards. Saved games that aren’t in the cloud are lost.", "Empty the box"),
        ];
    }

    private Task Fix(FixRow row, string doing, string after, Func<string, Task<Bottle?>> work) => Do(doing, async () =>
    {
        if (Item is not { } g || Setup is not { } s || s.Slug is not { } slug) return;
        shell.RequireClosed(g.Title, slug);
        if (await Task.Run(() => work(slug)) is { } b)
        {
            if (b.Status == BottleStatus.Failed) throw new BottleException($"Setting the bottle up didn’t work. Details: {b.Layout.InitLog}");
            if (b.Status != BottleStatus.Ready) shell.Finish(g, s, b);   // its engine or Apple's files are missing: that takes longer
        }
        row.Reset();
        row.Label = "✓ " + after;
    });

    private Task Check(FixRow row) => Fix(row, "Checking…", "Checked, all fine", async slug =>
    {
        var service = shell.Work.Service;
        var bottle = service.Get(slug);
        var dir = Path.Combine(service.RootFor(bottle.Config), "tests");
        var tests = bottle.Config.Settings.Tests.Select(t => Path.Combine(dir, t + ".yml")).Where(File.Exists).ToList();
        if (tests.Count == 0) throw new BottleException("This game’s recipe has nothing to check automatically.");
        foreach (var file in tests)
        {
            var report = await new CheckRunner(new BottleCheckHost(service, new ProbeTools(service.Home))).RunAsync(TestDefinition.Load(file), slug);
            if (report.Verdict == CheckVerdict.Usable) continue;
            var bad = report.Results.Where(r => r.Status == CheckStatus.Fail).Select(r => $"{r.Title}: {r.Summary}{(r.Fix is null ? "" : " " + r.Fix)}").ToList();
            throw new BottleException($"{report.TestName} found a problem.\n{string.Join("\n", bad.Count > 0 ? bad : [report.Verdict.ToString()])}\nTry “Set it up again”.");
        }
        return null;
    });

    private Task SetUpAgain(FixRow row) => Fix(row, "Setting it up again…", "Done", async slug =>
    {
        await shell.Work.Service.RefreshAsync(slug);
        return await shell.Work.Service.InitializeAsync(slug);
    });

    private Task StartOver(FixRow row) => Fix(row, "Starting over…", "Done", async slug => await shell.Work.Service.RecreateAsync(slug));
}

/// <summary>Preparing a game's shaders before it starts: only shown while there is real work (the first start, a game update).</summary>
public sealed partial class WarmupProgressViewModel : ObservableObject
{
    [ObservableProperty] public partial bool Shown { get; private set; }
    [ObservableProperty] public partial bool Uncounted { get; private set; }
    [ObservableProperty] public partial double Fraction { get; private set; }
    [ObservableProperty] public partial string Text { get; private set; } = "";
    private CancellationTokenSource? _cancel;

    /// <summary>Starts the game now. What was prepared is kept; the next start carries on.</summary>
    [RelayCommand]
    private void Skip() => _cancel?.Cancel();

    /// <summary>Starts with the warm-up; when it is skipped, starts without.</summary>
    public async Task<StartResult> RunAsync(Func<IProgress<WarmupProgress>, CancellationToken, Task<StartResult>> start, Func<Task<StartResult>> plain)
    {
        using var cancel = _cancel = new CancellationTokenSource();
        var progress = new Core.Engines.SyncProgress<WarmupProgress>(p => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            if (_cancel is null || !p.IsWork && !Shown) return;
            Shown = true;
            Fraction = p.Fraction;
            Uncounted = p.Stage is "extract" or "plan" or "helper";
            Text = p.Stage switch
            {
                "extract" => "Reading the game’s shaders. This takes about 3 minutes, once per game version.",
                "plan" => "Working out what the game can draw.",
                "helper" => "Getting ready.",
                _ => $"Preparing the game’s graphics so new scenes don’t stutter ({p.Detail}).",
            };
        }));
        try { return await start(progress, cancel.Token); }
        catch (OperationCanceledException) { return await plain(); }
        finally { _cancel = null; Shown = false; }
    }
}
