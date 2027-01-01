using System.Globalization;
using System.Text;

namespace Gamey.Core.Games;

/// <summary>
/// The Library's search: every word typed must appear somewhere in the game – its title, description, id, "free", or the
/// names and recipes of the ways to install it ("overwatch steam", "battle.net", "blizzard"). Case and accents don't matter.
/// </summary>
public static class GameSearch
{
    public static bool Matches(GameDefinition game, string? query)
    {
        if (string.IsNullOrWhiteSpace(query)) return true;
        var text = Fold(string.Join(' ', new[] { game.Title, game.Description, game.Id, game.Free ? "free" : null }
            .Concat(game.Installs.SelectMany(i => new[] { i.Name, i.Recipe, i.Description }))
            .Where(s => !string.IsNullOrEmpty(s))));
        return query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => text.Contains(Fold(word), StringComparison.Ordinal));
    }

    private static string Fold(string? s)
    {
        var decomposed = (s ?? "").ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(c);
        return sb.ToString();
    }
}
