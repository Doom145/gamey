using Gamey.Core.Bottles;
using Gamey.Core.Games;

namespace Gamey.Cli.Commands;

/// <summary>The games in the library.</summary>
internal static class GamesCommands
{
    public static int List(CliContext c, bool json)
    {
        var games = GameDefinition.LoadAll(c.Recipes);
        // The games come from the recipes; only which are installed needs the storage folder. Without it (drive not
        // connected) they are still listed, none installed.
        string? where = null;
        string? problem = null;
        try { where = c.Home(); }
        catch (BottleException ex) { problem = ex.Message; }
        var bottles = where is null ? [] : c.Service().List();
        if (json)
        {
            Console.WriteLine(StatusJson.Write(StatusJson.Games(games, bottles, c.Recipes, where)));
            return 0;
        }
        if (problem is not null) Console.WriteLine($"({problem.Split('\n')[0]} Showing the games without what is installed.)\n");
        if (games.Count == 0) { Console.WriteLine($"No games found in {Path.Combine(c.Recipes, "games")}."); return 0; }
        foreach (var g in games)
        {
            Console.WriteLine($"{g.Id,-16} {g.Title,-24} {Library.StateOf(g, bottles, Library.InstallStates(g, bottles, c.Recipes, where))}");
            Console.WriteLine($"{"",-16} installs: {string.Join(", ", g.Installs.Select(i => i.Name))}{(g.Free ? "  (free)" : "")}");
        }
        Console.WriteLine("\nSet one up:  gamey install <game>     Play one you have:  gamey start <bottle>  (names: gamey bottle list)");
        return 0;
    }

    /// <summary>Opens the game's page in the store it comes from (Mac games).</summary>
    public static async Task<int> Store(CliContext c, string bottle)
    {
        Console.WriteLine(await c.Service().OpenStoreAsync(bottle, c.Cancel));
        Console.WriteLine($"When the download is done:  gamey start {bottle}");
        return 0;
    }

    public static async Task<int> Install(CliContext c, string game, string? via)
    {
        var all = GameDefinition.LoadAll(c.Recipes);
        var def = all.FirstOrDefault(g => string.Equals(g.Id, game, StringComparison.OrdinalIgnoreCase) || string.Equals(g.Title, game, StringComparison.OrdinalIgnoreCase))
            ?? throw new BottleException($"There is no game called '{game}'. Games: {(all.Count == 0 ? "none" : string.Join(", ", all.Select(g => g.Id)))}");
        var service = c.Service();
        Terminal.Wip(def.WipWarning(c.Recipes, via ?? def.Pick(null)?.Name));
        Console.WriteLine($"Installing {def.Title} ({(def.Pick(via)?.Name ?? via)}) in {service.Home}…");
        var b = await Library.InstallAsync(service, def, via);
        BottleCommands.Print(b);
        NextStep.Print(service, c.Recipes, b);
        return b.Status == BottleStatus.Failed ? 1 : 0;
    }
}
