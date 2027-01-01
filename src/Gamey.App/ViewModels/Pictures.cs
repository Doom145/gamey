using Avalonia.Media.Imaging;
using Gamey.Core.Icons;
using Gamey.Core.Storage;

namespace Gamey.App.ViewModels;

/// <summary>Icons and covers the user chose for games, copied to Gamey's settings folder. Gamey ships none itself: without a choice it shows what the game and Steam brought along (<see cref="GameArt"/>).</summary>
public sealed class Pictures(SettingsStore settings)
{
    private string Dir => Path.Combine(settings.Directory, "pictures");

    /// <param name="kind">"icon" or "cover".</param>
    public string? Find(string game, string kind) =>
        Directory.Exists(Dir) ? Directory.EnumerateFiles(Dir, $"{game}-{kind}.*").FirstOrDefault() : null;

    public void Set(string game, string kind, string file)
    {
        if (TryLoad(file) is not { } picture) throw new Core.Bottles.BottleException("That file isn't a picture Gamey can show. Use a PNG or JPEG.");
        picture.Dispose();
        Directory.CreateDirectory(Dir);
        var bytes = File.ReadAllBytes(file);   // read first: it may be the very file that is replaced
        Clear(game, kind);
        File.WriteAllBytes(Path.Combine(Dir, $"{game}-{kind}{Path.GetExtension(file).ToLowerInvariant()}"), bytes);
    }

    public void Clear(string game, string kind)
    {
        while (Find(game, kind) is { } old) File.Delete(old);
    }

    /// <summary>The icon inside the game's own program, wherever it is installed.</summary>
    public async Task<byte[]?> OwnIconAsync(GameItem game, string home)
    {
        foreach (var s in game.Setups.Where(s => s is { Stage: Stage.Ready, MacAppId: not null }))
        {
            var apps = Core.Native.NativeApps.Shared;
            if (await apps.FindAsync(s.MacAppId!).ConfigureAwait(false) is { } app && await GameArt.MacIconAsync(Path.Combine(Dir, "from-games"), game.Id, apps, app).ConfigureAwait(false) is { } icon) return icon;
        }
        foreach (var s in game.Setups.Where(s => s is { Stage: Stage.Ready, Bottle.Config.Settings.GameProgram: not null }))
        {
            var folder = s.SteamApp is { InstallDir: { Length: > 0 } dir } ? Path.Combine(Core.Bottles.SharedSteam.Dir(home), "steamapps", "common", dir) : Path.Combine(s.Bottle!.Layout.Prefix, "drive_c");
            if (GameArt.Icon(Path.Combine(Dir, "from-games"), game.Id, folder, s.Bottle!.Config.Settings.GameProgram!) is { } icon) return icon;
        }
        return null;
    }

    /// <summary>Steam's own icon, once Steam is there.</summary>
    public byte[]? SteamIcon(string home) => GameArt.Icon(Path.Combine(Dir, "from-games"), "steam-client", Core.Bottles.SharedSteam.Dir(home), "steam.exe", 0);

    /// <summary>The cover to show: the user's, else Steam's.</summary>
    public string? CoverOf(GameItem game, string home) =>
        Find(game.Id, "cover") ?? game.Setups.Select(s => s.SteamAppId).OfType<string>().Select(id => GameArt.Cover(home, id)).FirstOrDefault(f => f is not null)
        ?? game.Setups.Where(s => s is { FromMacSteam: true, StoreAppId: not null }).Select(s => GameArt.CoverIn(Core.Native.NativeApps.Shared.Steam.Dir, s.StoreAppId!)).FirstOrDefault(f => f is not null);

    public static Bitmap? TryLoad(string file)
    {
        try { using var s = File.OpenRead(file); return Bitmap.DecodeToWidth(s, 1600); }
        catch (Exception) { return null; }   // whatever the decoder says: not a usable picture
    }
}
