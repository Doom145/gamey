using System.Text.RegularExpressions;
using Gamey.Core.Bottles;

namespace Gamey.Core.Icons;

/// <summary>
/// Pictures of a game that are on this Mac anyway: the wide picture Steam keeps for its library, and the icon inside the
/// game's program. Nothing is downloaded, and nothing is written into the game or Steam.
/// </summary>
public static class GameArt
{
    /// <summary>Steam's wide library picture of a game; Steam has it once the game was shown in its library.</summary>
    public static string? Cover(string home, string appId) => CoverIn(SharedSteam.Dir(home), appId);

    /// <summary>The same picture in any Steam folder, such as that of Steam for Mac.</summary>
    public static string? CoverIn(string steam, string appId)
    {
        if (!Regex.IsMatch(appId, @"^\d+$")) return null;
        var dir = Path.Combine(steam, "appcache", "librarycache", appId);
        return Files(dir, "library_hero.jpg", 1).FirstOrDefault();
    }

    /// <summary>The icon of the game's program under <paramref name="folder"/>, kept in <paramref name="cache"/> once it was found.</summary>
    public static byte[]? Icon(string cache, string game, string folder, string program, int depth = 8)
    {
        var cached = Path.Combine(cache, $"{game}.ico");
        try
        {
            if (File.Exists(cached)) return File.ReadAllBytes(cached);
            var icon = Files(folder, program, depth).Select(ProgramIcon.Read).FirstOrDefault(i => i is not null);
            if (icon is null) return null;
            Directory.CreateDirectory(cache);
            File.WriteAllBytes(cached, icon);
            return icon;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>The icon of a Mac app as Finder shows it, kept in <paramref name="cache"/> once it was read.</summary>
    public static async Task<byte[]?> MacIconAsync(string cache, string game, Native.NativeApps apps, Native.NativeApp app)
    {
        var cached = Path.Combine(cache, $"{game}-mac.png");
        try
        {
            if (!File.Exists(cached))
            {
                Directory.CreateDirectory(cache);
                await apps.SaveIconAsync(app, cached).ConfigureAwait(false);
            }
            return File.Exists(cached) ? await File.ReadAllBytesAsync(cached).ConfigureAwait(false) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Links are not followed: a bottle's folders lead to the Mac's own disk.</summary>
    private static IEnumerable<string> Files(string folder, string name, int depth) => !Directory.Exists(folder) ? [] :
        Directory.EnumerateFiles(folder, name, new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = depth, IgnoreInaccessible = true, MatchCasing = MatchCasing.CaseInsensitive, AttributesToSkip = FileAttributes.ReparsePoint });
}
