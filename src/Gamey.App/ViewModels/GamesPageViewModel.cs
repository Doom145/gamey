using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.Core.Games;

namespace Gamey.App.ViewModels;

public sealed record GameTile(GameItem Item, string Sub, string Note, IBrush Tone, bool Picking, bool Picked, ICommand Open, ICommand? Install)
{
    public string Title => Item.Title;
    public bool HasLine => Note.Length + Sub.Length > 0;
    public bool CanInstall => Install is not null;
    public string Gap => Note.Length > 0 && Sub.Length > 0 ? " · " : "";
    public string Mark => Picked ? "✓" : "";
    /// <summary>Looks the same. The buttons do the same then too: they ask the page what to do when they are pressed.</summary>
    public bool Same(GameTile o) => ReferenceEquals(Item, o.Item) && (Sub, Note, Tone, Picking, Picked, CanInstall) == (o.Sub, o.Note, o.Tone, o.Picking, o.Picked, o.CanInstall);
}

/// <summary>All games: the installed ones, or the ones to add. Several can be picked and removed together.</summary>
public sealed partial class GamesPageViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;
    private readonly HashSet<string> _picked = new();
    private bool _bySize, _onlyFree;

    [ObservableProperty] public partial bool ShowInstalled { get; set; } = true;
    [ObservableProperty] public partial bool Selecting { get; set; }

    partial void OnSelectingChanged(bool value) => _picked.Clear();

    public IReadOnlyList<GameTile> Tiles { get; private set; } = [];
    public string Title => ShowInstalled ? "All games" : "Add games";
    public string Text { get; private set; } = "";
    public IReadOnlyList<Choice> Which { get; private set; } = [];
    /// <summary>Everything or only what is free, for the games to add.</summary>
    public IReadOnlyList<Choice> Price { get; private set; } = [];
    public bool ShowsPrice => Price.Count > 0;
    public IReadOnlyList<Choice> Sort { get; private set; } = [];
    public bool CanSelect => ShowInstalled && !shell.DriveOff && shell.Library.Count > 0;
    public string SelectLabel => Selecting ? "Done" : "Select";
    public string Empty { get; private set; } = "";
    public double MinColumn => ShowInstalled ? 225 : 290;
    public string PickedText { get; private set; } = "";
    public bool CanRemove => _picked.Count > 0;

    [RelayCommand]
    private void FlipSelect() { Selecting = !Selecting; shell.ShowAll(); }

    [RelayCommand]
    private void RemovePicked() => shell.AskRemove(shell.All.Where(g => _picked.Contains(g.Id)).ToList());

    private long Total(IEnumerable<GameItem> games) => games.Sum(g => g.Size(shell.Work.Memory) ?? 0);

    public void Update()
    {
        var memory = shell.Work.Memory;
        var q = shell.Query.Trim();
        var library = shell.Library;
        var shown = (ShowInstalled ? library : shell.All.Except(library)).Where(g => GameSearch.Matches(g.Game, q));
        if (!ShowInstalled && _onlyFree) shown = shown.Where(g => g.Free);
        if (_bySize) shown = shown.OrderByDescending(g => g.Size(memory) ?? 0).ThenBy(g => g.Title);
        Tiles = Keep(Tiles, shown.Select(g =>
        {
            var (note, tone) = shell.NoteOf(g);
            var size = g.Size(memory) is { } n ? Format.Size(n) : "";
            var sub = !ShowInstalled ? "" : size.Length > 0 ? size : note.Length == 0 ? "Ready to play" : "";
            return new GameTile(g, sub, note, tone, Selecting, _picked.Contains(g.Id),
                new RelayCommand(() =>
                {
                    if (!Selecting) { shell.OpenGame(g); return; }
                    if (g.Bottles.Any() && !_picked.Remove(g.Id)) _picked.Add(g.Id);
                    shell.ShowAll();
                }), ShowInstalled ? null : new RelayCommand(() => shell.Install(g, 0)));
        }).ToList(), (a, b) => a.Same(b));

        var total = Total(library);
        Text = q.Length > 0 ? $"{Format.Games(Tiles.Count)} for “{q}”"
            : ShowInstalled ? Format.Games(library.Count) + (total > 0 ? ", " + Format.Size(total) : "")
            : _onlyFree ? $"{Format.Games(Tiles.Count)} you can play for free"
            : $"{Format.Games(Tiles.Count)} that Gamey can set up for you";
        Which = Keep(Which, [Pick("Installed", ShowInstalled, () => (ShowInstalled, Selecting) = (true, false)), Pick("Not installed", !ShowInstalled, () => (ShowInstalled, Selecting) = (false, false))], SameChoice);
        Sort = Keep(Sort, ShowInstalled ? [Pick("A to Z", !_bySize, () => _bySize = false), Pick("Size", _bySize, () => _bySize = true)] : [], SameChoice);
        var toAdd = shell.All.Except(library).ToList();
        Price = Keep(Price, !ShowInstalled && (_onlyFree || toAdd.Any(g => g.Free)) ? [Pick("Any price", !_onlyFree, () => _onlyFree = false), Pick("Free", _onlyFree, () => _onlyFree = true)] : [], SameChoice);
        Empty = Tiles.Count > 0 || !shell.Loaded || shell.NoRecipes ? "" : q.Length > 0 ? _onlyFree && !ShowInstalled ? "No free game matches your search." : "No game matches your search." : ShowInstalled ? "Nothing installed yet. Pick your first game under “Not installed”." : _onlyFree && toAdd.Count > 0 ? "You have every free game Gamey knows." : "You have every game Gamey knows.";
        var picked = library.Where(g => _picked.Contains(g.Id)).ToList();
        PickedText = picked.Count == 0 ? "Pick the games you want to remove." : $"{Format.Games(picked.Count)} picked{(Total(picked) is > 0 and var t ? ", " + Format.Size(t) : "")}";
        OnPropertyChanged(string.Empty);

        static bool SameChoice(Choice a, Choice b) => (a.Name, a.On) == (b.Name, b.On);
        // A list that looks the same stays: with a new one its buttons are made again, and a click between two of them is lost.
        static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> old, IReadOnlyList<T> now, Func<T, T, bool> same) => old.Count == now.Count && old.Zip(now).All(p => same(p.First, p.Second)) ? old : now;
        Choice Pick(string name, bool on, Action set) => new(name, on, new RelayCommand(() => { set(); shell.ShowAll(); }));
    }
}
