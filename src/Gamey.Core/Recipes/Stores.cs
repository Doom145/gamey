using System.Text.RegularExpressions;

namespace Gamey.Core.Recipes;

/// <summary>What a game runs on: Windows (in Wine) or macOS itself (`platform:` in a recipe).</summary>
public static class Platforms
{
    public const string Windows = "windows";
    public const string MacOS = "macos";
    public static readonly string[] All = [Windows, MacOS];
}

/// <summary>Where a setup gets its game from, as written in a recipe (`store:`): the store's name and the game's id there.</summary>
public sealed record StoreUse(string Name, string? AppId);

/// <summary>A place games come from. <paramref name="Platforms"/>: what it can be used with; <paramref name="Ready"/>: what this Gamey can install from it.</summary>
/// <param name="IdPattern">What an `app_id` looks like there; null: the store has none Gamey uses.</param>
public sealed record Store(string Name, string Title, string Help, string[] Platforms, string[] Ready, string? IdPattern = null, bool NeedsId = false)
{
    public bool IsId(string id) => IdPattern is not null && Regex.IsMatch(id, IdPattern);
}

/// <summary>
/// Every store and launcher a recipe can name. A new one starts with a row here: the checks, the editor and the help follow.
/// The names are the ones `scope: launcher:` uses. Together with the platform a name is exact: steam on windows is the
/// shared Steam in Wine, steam on macos is Steam for Mac.
/// </summary>
public static class Stores
{
    public const string Steam = "steam";
    public const string AppStore = "app-store";

    private static readonly string[] Win = [Platforms.Windows], Mac = [Platforms.MacOS];

    public static readonly IReadOnlyList<Store> All =
    [
        new(Steam, "Steam", "Steam: the shared Windows Steam, or Steam for Mac with platform: macos", [Platforms.Windows, Platforms.MacOS], [Platforms.Windows, Platforms.MacOS], "^[0-9]{1,12}$", NeedsId: true),
        new(AppStore, "Mac App Store", "Apple's Mac App Store (platform: macos)", Mac, Mac, "^[0-9]{6,12}$", NeedsId: true),
        new("battlenet", "Battle.net", "Blizzard's launcher", [Platforms.Windows, Platforms.MacOS], Win),
        new("hoyoplay", "HoYoPlay", "HoYoverse's launcher", Win, Win),
        new("gryphlink", "GRYPHLINK", "Gryphline's launcher", Win, Win),
        new("website", "the maker's website", "The maker's own download, without a store", [Platforms.Windows, Platforms.MacOS], Win),
    ];

    public static Store? Find(string? name) => All.FirstOrDefault(s => s.Name == name);
}
