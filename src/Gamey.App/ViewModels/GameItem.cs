using CommunityToolkit.Mvvm.ComponentModel;
using Gamey.App.Controls;
using Gamey.App.Services;
using Gamey.Core.Bottles;
using Gamey.Core.Games;
using Gamey.Core.Icons;
using Gamey.Core.Recipes;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

/// <summary>How far a setup is on this Mac.</summary>
public enum Stage
{
    /// <summary>There is no bottle.</summary>
    None,
    /// <summary>There is a bottle, but preparing it stopped halfway.</summary>
    Unfinished,
    /// <summary>The bottle is ready; the game itself has to be downloaded in its store or installed.</summary>
    Prepared,
    Ready,
}

/// <summary>One way to get a game (Steam, Battle.net…) and what this Mac has of it. Read from disk in one go, then only looked at.</summary>
public sealed record SetupState(string Store, string Recipe, string Description, IReadOnlyList<Bottle> Bottles, Bottle? Bottle, bool Steam, string? SteamAppId, SteamApp? SteamApp, Stage Stage, bool NewerRecipe, ControllerState? Controller = null,
    bool Mac = false, string? StoreAppId = null, string? MacAppId = null)
{
    /// <summary>A Mac game's store, "App Store" or "Steam": the person installs it there, Gamey notices. Null for all others.</summary>
    public string? MacStore { get; init; }
    public bool FromMacSteam => MacStore == "Steam";
    public string? Slug => Bottle?.Slug;
    /// <summary>What is still missing in this way to get the game, or "" when it is finished.</summary>
    public string Wip { get; init; } = "";

    /// <summary>
    /// The bottle Play uses: the one picked, else a ready one made from the library, else any ready one. A setup can have
    /// several (made on the command line, for a test).
    /// </summary>
    public static Bottle? Choose(IReadOnlyList<Bottle> bottles, string? picked) =>
        bottles.FirstOrDefault(b => b.Slug == picked)
        ?? bottles.OrderByDescending(b => b.Status == BottleStatus.Ready).ThenByDescending(b => b.Config.Game is not null).FirstOrDefault();

    public static SetupState Read(Library.InstallState s, IReadOnlyList<Bottle> all, Workspace ws)
    {
        var recipe = s.Install.Recipe ?? "";
        var mine = all.Where(b => string.Equals(b.Config.Recipe, recipe, StringComparison.OrdinalIgnoreCase)).ToList();
        var bottle = Choose(mine, ws.Memory.Bottles.GetValueOrDefault(recipe));
        var stage = bottle is null ? Stage.None
            : bottle.Status != BottleStatus.Ready ? Stage.Unfinished
            : s.IsMacOS ? (s.MacApp is null ? Stage.Prepared : Stage.Ready)
            : s.UsesSharedSteam ? (s.SteamAppId is null || s.InSharedSteam ? Stage.Ready : Stage.Prepared)
            : BottleSetup.NeedsInstaller(bottle) ? Stage.Prepared : Stage.Ready;
        return new SetupState(s.Install.Name ?? recipe, recipe, s.Install.Description ?? "", mine, bottle, s.UsesSharedSteam, s.SteamAppId, s.SteamApp, stage, bottle is not null && Newer(ws, bottle),
            bottle is { Status: BottleStatus.Ready } && !s.IsMacOS ? ControllerOf(ws, bottle) : null,
            s.IsMacOS, s.Store?.AppId, s.MacAppId) { MacStore = !s.IsMacOS ? null : s.Store?.Name switch { Stores.AppStore => "App Store", Stores.Steam => "Steam", _ => null } };
    }

    /// <summary>The controller switch; null where there is no way to have one, also not with a newer version.</summary>
    private static ControllerState? ControllerOf(Workspace ws, Bottle b)
    {
        try { return ws.Service.ControllerOf(b.Slug) is var c && (c.Possible || b.Config.RecipeCommit is not null) ? c : null; }
        catch (BottleException) { return null; }
    }

    /// <summary>The newest recipe would set this bottle up differently.</summary>
    private static bool Newer(Workspace ws, Bottle b)
    {
        try
        {
            if (b.Config.RecipeCommit is null) return ws.Service.PendingChanges(b.Slug).Count > 0;
            var now = new RecipeResolver(ws.RecipesRoot).ResolveSetup(b.Config.Recipe);
            var then = new RecipeResolver(ws.Service.RootFor(b.Config)).ResolveSetup(b.Config.Recipe);
            return now is { HasErrors: false } && then is not null && RecipeLock.Compare(RecipeLock.Take(then), RecipeLock.Take(now)).Count > 0;
        }
        catch (BottleException) { return false; }   // the recipe or its copy can't be read: the game page says so
    }
}

/// <summary>A small label of a game in the lists.</summary>
public sealed record GameTag(string Name, string Tip)
{
    public static readonly GameTag Native = new("Native", "Runs on macOS itself, without Windows"), Free = new("Free", "Costs nothing to get and play");
    public bool IsFree => this == Free;
    public bool IsNative => this == Native;
}

/// <summary>A game in the lists: its name, picture and colours, and the state of each way to get it.</summary>
public sealed partial class GameItem : ObservableObject
{
    public GameDefinition Game { get; }
    public string Id => Game.Id;
    public string Title => Game.Title;
    public bool Free => Game.Free;
    /// <summary>The ways to get it that count: those on this Mac, or all of them while there is none.</summary>
    private IEnumerable<SetupState> Ways => InLibrary ? Setups.Where(s => s.Stage != Stage.None) : Setups;
    public bool Native => Ways.Any(s => s.Mac);
    /// <summary>What kind of game it is, without its stores.</summary>
    public IReadOnlyList<GameTag> Kinds => [.. Native ? [GameTag.Native] : Array.Empty<GameTag>(), .. Free ? [GameTag.Free] : Array.Empty<GameTag>()];
    /// <summary>The kinds, then the stores it was installed from, or every store that has it.</summary>
    public IReadOnlyList<GameTag> Tags => [.. Kinds, .. Ways.Select(s => s.Store).Select(s => new GameTag(s, "From " + s))];
    public string Wip { get; }
    public string Description { get; }
    public Palette Palette { get; }
    public IconViewModel Icon { get; }
    public IReadOnlyList<SetupState> Setups { get; private set; }

    public GameItem(GameDefinition game, IReadOnlyList<SetupState> setups, string wip, string home, Pictures pictures)
    {
        Game = game;
        Setups = setups;
        Wip = wip;
        Description = game.Description ?? "";
        Palette = Palette.For(game.Id);
        Icon = new IconViewModel(game.Title, KeyHints.Game, Palette.Tile);
        LoadIcon(home, pictures);
    }

    /// <summary>What is still missing for a game; the page has its own words for "Work in progress".</summary>
    public static string WipText(string? warning)
    {
        const string prefix = "Work in progress: ";
        return warning is null ? "" : warning.StartsWith(prefix) && warning.Length > prefix.Length ? char.ToUpperInvariant(warning[prefix.Length]) + warning[(prefix.Length + 1)..] : warning;
    }

    /// <summary>The user's picture, else the recipe's, else the one inside the game's program.</summary>
    public void LoadIcon(string home, Pictures pictures)
    {
        Icon.Reset();
        if (pictures.Find(Id, "icon") is { } own) Icon.Use(own);
        else Icon.Load(async () => await new IconCache(home).LoadAsync(Game.Icon, Game.IconSha256, Game.FilePath).ConfigureAwait(false) ?? await pictures.OwnIconAsync(this, home).ConfigureAwait(false));
    }

    /// <summary>The setup the lists speak about: the furthest one.</summary>
    public SetupState? Main => Setups.Count == 0 ? null : Setups.MaxBy(s => (int)s.Stage);
    public int MainIndex => Main is { } m ? Setups.ToList().IndexOf(m) : 0;
    public Stage Stage => Main?.Stage ?? Stage.None;
    public bool InLibrary => Stage != Stage.None;
    public IEnumerable<Bottle> Bottles => Setups.SelectMany(s => s.Bottles).DistinctBy(b => b.Slug);
    public string Stores => string.Join(" or ", Setups.Select(s => s.Store));

    public long? SizeOf(SetupState s, AppMemory memory) =>
        s.SteamApp is { } app ? app.SizeOnDisk : s.Slug is { } slug && memory.Sizes.TryGetValue(slug, out var n) ? n : null;
    public long? Size(AppMemory memory) => Main is { } m ? SizeOf(m, memory) : null;

    /// <summary>Everything about a game that decides how it is shown; when it is the same, nothing has to be drawn again.</summary>
    public static string Signature(IReadOnlyList<SetupState> setups) =>
        string.Join("|", setups.Select(s => $"{s.Recipe}:{s.Stage}:{s.Slug}:{s.Bottles.Count}:{s.Bottle?.Config.RecipeCommit}:{s.Bottle?.Config.Status}:{s.SteamApp?.SizeOnDisk}:{s.NewerRecipe}:{s.Controller}:{s.Bottle?.Config.PerformanceDisplay}"));
}
