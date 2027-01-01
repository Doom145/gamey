using System.Text.Json;
using System.Text.Json.Nodes;

namespace Gamey.Cli.Tests;

/// <summary>What the VS Code extension reads (the interfaces in vscode-gamey/src/sidebar.ts): these names and types must stay.</summary>
public class JsonShapeTests : CliTestBase
{
    private static void Has(JsonNode? node, params string[] fields)
    {
        foreach (var f in fields)
        {
            var (name, kind) = (f.Split(':')[0], f.Split(':')[1]);
            var v = node![name];
            Assert.True(v is not null, $"'{name}' is missing in {node.ToJsonString()}");
            var k = v!.GetValueKind();
            Assert.True(kind switch
            {
                "text" => k == JsonValueKind.String, "yes/no" => k is JsonValueKind.True or JsonValueKind.False,
                "number" => k == JsonValueKind.Number, "list" => k == JsonValueKind.Array, _ => k == JsonValueKind.Object,
            }, $"'{name}' is {k}, not {kind}");
        }
    }

    [Fact]
    public async Task Bottles()
    {
        await Bottle();
        Has(Assert.Single((await Ok("bottle", "list", "--json")).Json.AsArray()),
            "slug:text", "name:text", "recipe:text", "status:text", "running:yes/no", "folder:text", "features:list", "extra_features:list", "debug_tags:list");
    }

    [Fact]
    public async Task Games_with_their_installs_and_playtests()
    {
        var games = (await Ok("games", "--json")).Json.AsArray();
        Assert.NotEmpty(games);
        foreach (var g in games)
        {
            Has(g, "id:text", "title:text", "state:text", "installed:yes/no", "file:text", "installs:list", "bottles:list", "free:yes/no");
            foreach (var i in g!["installs"]!.AsArray()) Has(i, "name:text", "recipe:text", "platform:text");
        }
        var states = games.SelectMany(g => g!["installs"]!.AsArray()).Select(i => i!["playtest"]).OfType<JsonNode>().ToList();
        Assert.NotEmpty(states);
        Assert.All(states, p => Has(p, "state:text", "changes:list", "problems:list"));
    }

    [Fact]
    public async Task Programs_and_debug_tags_of_a_bottle()
    {
        await Bottle();
        Has((await Ok("programs", "g", "--json")).Json[0], "number:number", "name:text", "path:text", "arguments:text", "source:text", "pinned:yes/no");
        foreach (var t in (await Ok("debug", "list", "g", "--json")).Json.AsArray())
            Has(t, "feature:text", "tag:text", "name:text", "kind:text", "description:text", "on:yes/no", "feature_used:yes/no");
        Assert.NotEmpty((await Ok("debug", "list", "--json")).Json.AsArray());
    }

    [Fact]
    public async Task Home_steam_and_schema()
    {
        var home = (await Ok("home", "show", "--json")).Json;
        Has(home, "home:text", "bottles:text", "problems:list");
        Assert.Equal(Path.GetFullPath(Home), (string?)home["home"]);
        var steam = (await Ok("steam", "--json")).Json;
        Has(steam, "folder:text", "installed:yes/no", "management:map", "apps:list", "mac:map");
        Has(steam["mac"], "installed:yes/no", "signed_in:yes/no", "open:yes/no", "apps:list");
        Has((await Ok("schema", "export")).Json, "protocol:number", "kinds:list", "places:map", "renamed:list", "values:map", "help:map");
    }

    [Fact]
    public async Task A_mac_game_waits_for_its_store_then_goes_with_its_app()
    {
        WriteRecipe("macgame", "name: M\nkind: recipe\nprotocol: 2\nplatform: macos\nstore:\n  name: steam\n  app_id: \"123\"\n");
        await Ok("bottle", "create", "m", "--recipe", "macgame");
        var b = Assert.Single((await Ok("bottle", "list", "--json")).Json.AsArray());
        Has(b, "platform:text", "store:map", "app_installed:yes/no");
        Assert.False((bool)b!["app_installed"]!);

        MacDownload("123", "Mac Game");
        Assert.True((bool)(await Ok("bottle", "list", "--json")).Json[0]!["app_installed"]!);
        var app = Assert.Single((await Ok("steam", "--json")).Json["mac"]!["apps"]!.AsArray());
        Has(app, "appid:text", "name:text", "installed:yes/no", "size:number", "games:list", "setups:list");
        await Ok("steam", "open", "--mac");
        Assert.Contains(Ran, r => r.StartsWith("open ") && r.EndsWith("Steam.app"));

        Assert.Contains("Steam asks to uninstall", (await Ok("bottle", "delete", "m", "--yes", "--with-game")).Out);
        Assert.Contains("open steam://uninstall/123", Ran);
        Assert.Empty((await Ok("bottle", "list", "--json")).Json.AsArray());

        await Bottle();
        await Fails("--with-game is for Mac games", "bottle", "delete", "g", "--yes", "--with-game");
        Assert.Single((await Ok("bottle", "list", "--json")).Json.AsArray());
    }

    [Fact]
    public async Task Recipe_status()
    {
        var all = (await Ok("recipe", "status", "--json")).Json;
        Assert.Contains("dmc5-steam", all.ToJsonString());
        string[] known = ["tested", "changed_since_tested", "bumped_untested", "not_locked", "broken"];
        Assert.All(all.AsArray(), s => Assert.Contains((string?)s!["state"], known));
    }
}
