using Gamey.Core.Engines;
using Gamey.Core.Recipes;
using YamlDotNet.Serialization;

namespace Gamey.Core.Games;

/// <summary>One way to get a game running – points at a setup recipe.</summary>
public sealed class GameInstall
{
    public string? Name { get; set; }
    public string? Recipe { get; set; }
    public string? Description { get; set; }
}

/// <summary>
/// recipes/games/&lt;name&gt;.yml – what a normal person sees: a name, a picture and the ways to install the game.
/// It only points at things (setup recipes, an icon link). Gamey never ships a game's files or pictures.
/// </summary>
public sealed class GameDefinition
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string? Author { get; set; }
    public string? Icon { get; set; }
    public string? IconSha256 { get; set; }
    /// <summary>`wip: true` or `wip: "what is missing"`: the game runs but isn't finished (see WorkInProgress).</summary>
    public string? Wip { get; set; }
    /// <summary>`free: true`: costs nothing to get and play. False also means "the file doesn't say".</summary>
    public bool Free { get; set; }
    public List<GameInstall> Installs { get; set; } = new();

    [YamlIgnore] public string Id { get; set; } = "";
    [YamlIgnore] public string FilePath { get; set; } = "";

    public static GameDefinition Parse(string yaml, string filePath)
    {
        var def = DefYaml.De.Deserialize<GameDefinition>(yaml) ?? new GameDefinition();
        def.FilePath = filePath;
        def.Id = Path.GetFileNameWithoutExtension(filePath);
        return def;
    }

    public static GameDefinition Load(string filePath) => Parse(File.ReadAllText(filePath), filePath);

    /// <summary>Every game file under recipes/games, sorted by name. Files that can't be read are skipped.</summary>
    public static IReadOnlyList<GameDefinition> LoadAll(string recipesRoot)
    {
        var dir = Path.Combine(recipesRoot, "games");
        if (!Directory.Exists(dir)) return [];
        var list = new List<GameDefinition>();
        foreach (var f in Directory.EnumerateFiles(dir, "*.yml").Order())
        {
            try { list.Add(Load(f)); } catch (Exception) { /* shown as an error when the file is opened in the Studio */ }
        }
        return list.OrderBy(g => g.Name ?? g.Id, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The warning to show: that of the install asked for, else the game's own flag, else the first one when no install is finished.</summary>
    public string? WipWarning(string recipesRoot, string? via = null)
    {
        if (via is not null && Pick(via)?.Recipe is { } asked && WorkInProgress.ForRecipe(recipesRoot, asked) is { } its) return its;
        if (WorkInProgress.FromValue(Wip) is { } own) return own;
        var picked = via is null ? Installs : Installs.Where(i => string.Equals(i.Name, via, StringComparison.OrdinalIgnoreCase)).ToList();
        return picked.Count > 0 && picked.All(i => i.Recipe is not null && WorkInProgress.ForRecipe(recipesRoot, i.Recipe) is not null)
            ? WorkInProgress.ForRecipe(recipesRoot, picked[0].Recipe!) : null;
    }

    public string Title => string.IsNullOrWhiteSpace(Name) ? Id : Name!;

    /// <summary>The install to use: the one asked for by name (case-insensitive) or the first.</summary>
    public GameInstall? Pick(string? via) =>
        via is null ? Installs.FirstOrDefault() : Installs.FirstOrDefault(i => string.Equals(i.Name, via, StringComparison.OrdinalIgnoreCase));

    public IReadOnlyList<DefinitionProblem> Validate(string recipesRoot)
    {
        var p = new List<DefinitionProblem>();
        if (string.IsNullOrWhiteSpace(Name)) p.Add(new(true, "The game has no name.", "Add a line like:  name: Overwatch 2"));
        if (Installs.Count == 0)
            p.Add(new(true, "The game has no way to install it.", "Add one or more under 'installs:', each with a name and the recipe that sets it up."));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var known = Directory.Exists(recipesRoot)
            ? Directory.EnumerateFiles(recipesRoot, "*.yml").Select(f => Path.GetFileNameWithoutExtension(f)!).Order().ToArray()
            : [];
        foreach (var i in Installs)
        {
            if (string.IsNullOrWhiteSpace(i.Name)) p.Add(new(true, "An install has no name.", "Give it a name such as 'Steam' or 'Battle.net'."));
            else if (!names.Add(i.Name)) p.Add(new(true, $"Two installs are called '{i.Name}'."));
            if (string.IsNullOrWhiteSpace(i.Recipe))
            {
                p.Add(new(true, $"The install '{i.Name}' doesn't say which recipe sets it up.", "Add:  recipe: overwatch-battlenet"));
                continue;
            }
            if (!known.Contains(i.Recipe))
                p.Add(new(true, $"There is no recipe called '{i.Recipe}'.",
                    KeyHints.Suggest(i.Recipe, known) is { } s ? $"Did you mean '{s}'?" : $"Recipes you can use: {(known.Length == 0 ? "none" : string.Join(", ", known))}"));
            else if (KindOf(Path.Combine(recipesRoot, i.Recipe + ".yml")) != KeyHints.Recipe)
                p.Add(new(true, $"'{i.Recipe}' isn't a setup recipe.", "An install must point at a file with kind: recipe."));
        }
        if (Icons.IconSource.Describe(Icon, FilePath) is { } problem) p.Add(new(false, problem));
        return p;
    }

    private static string KindOf(string file)
    {
        foreach (var line in File.ReadLines(file).Take(60))
            if (line.StartsWith("kind:")) return line[5..].Trim().Trim('"');
        return KeyHints.Recipe;
    }
}
