using Gamey.Core.Recipes;
using Gamey.Core.Bottles;

namespace Gamey.Core.Tests.Bottles;

public sealed class SharedSteamTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "gamey-steam-" + Guid.NewGuid().ToString("N"));
    private BottleLayout Layout(string slug) => new(Path.Combine(_home, "bottles", slug));

    public SharedSteamTests() => Directory.CreateDirectory(_home);
    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    [Fact]
    public void Link_points_at_the_shared_folder_and_can_be_repeated()
    {
        var a = Layout("a");
        SharedSteam.LinkInto(_home, a);
        SharedSteam.LinkInto(_home, a);
        Assert.Equal(Path.GetFullPath(SharedSteam.Dir(_home)), new DirectoryInfo(SharedSteam.LinkPath(a)).LinkTarget);
    }

    [Fact]
    public void Two_bottles_see_the_same_files()
    {
        SharedSteam.LinkInto(_home, Layout("a"));
        SharedSteam.LinkInto(_home, Layout("b"));
        File.WriteAllText(Path.Combine(SharedSteam.LinkPath(Layout("a")), "steam.exe"), "x");
        Assert.True(File.Exists(Path.Combine(SharedSteam.LinkPath(Layout("b")), "steam.exe")));
        Assert.False(SharedSteam.NeedsInstall(_home));
    }

    [Fact]
    public void A_real_folder_with_files_is_never_replaced()
    {
        var a = Layout("a");
        Directory.CreateDirectory(SharedSteam.LinkPath(a));
        File.WriteAllText(Path.Combine(SharedSteam.LinkPath(a), "mine.txt"), "x");
        Assert.Throws<BottleException>(() => SharedSteam.LinkInto(_home, a));
    }

    [Fact]
    public void Unlink_and_deleting_the_bottle_keep_the_shared_games()
    {
        var a = Layout("a");
        SharedSteam.LinkInto(_home, a);
        var game = Path.Combine(SharedSteam.Dir(_home), "steamapps", "common", "g.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(game)!);
        File.WriteAllText(game, "x");
        SharedSteam.Unlink(a);
        Directory.Delete(a.Root, true);
        Assert.True(File.Exists(game));
    }

    [Fact]
    public void Only_one_bottle_runs_Steam_and_a_dead_holder_is_ignored()
    {
        SharedSteam.Acquire(_home, "a");
        SharedSteam.Acquire(_home, "a");   // the same bottle again is fine
        var ex = Assert.Throws<BottleException>(() => SharedSteam.Acquire(_home, "b"));
        Assert.Contains("'a'", ex.Message);
        SharedSteam.Release(_home, "a");
        SharedSteam.Acquire(_home, "b");

        File.WriteAllText(SharedSteam.LockFile(_home), "2147483000 b");   // a pid that doesn't exist
        Assert.Null(SharedSteam.Holder(_home));
        SharedSteam.Acquire(_home, "c");
    }
}

public sealed class SteamManagementBottleTests : IDisposable
{
    private readonly string _home = Path.Combine(Path.GetTempPath(), "gamey-steam-mgmt-" + Guid.NewGuid().ToString("N"));
    public SteamManagementBottleTests() => Directory.CreateDirectory(_home);
    public void Dispose() { try { Directory.Delete(_home, true); } catch (IOException) { } }

    private static Bottle SteamBottle(string slug)
    {
        var settings = new BottleSettings { Features = [new FeatureUse { Name = SharedSteam.Feature }] };
        var config = new BottleConfig { Name = slug, Slug = slug, Recipe = "x", Status = BottleStatus.Ready, Settings = settings };
        return new Bottle(new BottleLayout("/nowhere/bottles/" + slug), config, null);
    }

    [Fact]
    public void Open_goes_to_the_management_bottle_once_it_exists_whatever_was_used_last()
    {
        var bottles = new[] { SteamBottle("cs2-steam"), SteamBottle("steam") };
        Assert.Equal("steam", SharedSteam.BottleToOpen(_home, bottles)!.Slug);
        Assert.Equal("cs2-steam", SharedSteam.BottleToOpen(_home, bottles, "cs2-steam")!.Slug);   // --bottle still wins
        Assert.Equal("cs2-steam", SharedSteam.BottleToOpen(_home, new[] { SteamBottle("cs2-steam") })!.Slug);   // before it exists: the old way
    }

    [Fact]
    public void Only_the_management_Steam_is_taken_over_by_a_game()
    {
        SharedSteam.Acquire(_home, "steam");
        Assert.True(SharedSteam.ManagementHolds(_home));
        SharedSteam.Release(_home, "steam");
        SharedSteam.Acquire(_home, "cs2-steam");
        Assert.False(SharedSteam.ManagementHolds(_home));   // a game's Steam is never closed for another
        Assert.Throws<BottleException>(() => SharedSteam.Acquire(_home, "steam"));
    }
}

public sealed class SteamBottleFollowsTheRecipesTests : BottleTestBase
{
    private const string Old = "4.0-beta3", New = "4.0-beta4";
    private string RuntimeOf(string slug) => Service().Get(slug).Config.Settings.Runtimes.Single(r => r.Name == "d3dmetal").Version;

    /// <summary>The Steam bottle as a Mac has it that made it while the recipes still used beta 3.</summary>
    private async Task MakeWithTheOldVersion(bool imported)
    {
        var metal = Path.Combine(Recipes, "features", "metal.yml");
        var now = File.ReadAllText(metal);
        Assert.Contains(New, now);
        File.WriteAllText(metal, now.Replace(New, Old));
        if (imported) ImportRuntime("d3dmetal", Old);
        var b = await Service().CreateAsync("Steam", SharedSteam.ManagementRecipe);
        Assert.Equal((imported ? BottleStatus.Ready : BottleStatus.NeedsRuntime, Old), (b.Status, RuntimeOf("steam")));
        File.WriteAllText(metal, now);   // the recipes were updated
    }

    [Fact]
    public async Task An_unfinished_Steam_bottle_does_not_go_on_asking_for_a_version_Apple_took_down()
    {
        await MakeWithTheOldVersion(imported: false);
        var b = await SharedSteam.EnsureManagementAsync(Service());
        Assert.Equal((BottleStatus.Ready, New), (b.Status, RuntimeOf("steam")));
    }

    [Fact]
    public async Task A_ready_Steam_bottle_takes_newer_recipes_in_when_it_is_opened()
    {
        await MakeWithTheOldVersion(imported: true);
        var b = await SharedSteam.EnsureManagementAsync(Service());
        Assert.Equal((BottleStatus.Ready, New), (b.Status, RuntimeOf("steam")));
        Assert.False(Service().CanApplyRecipeNow("steam"));   // once
    }

    [Fact]
    public async Task A_ready_Steam_bottle_stays_as_it_is_while_the_new_files_are_missing()
    {
        await MakeWithTheOldVersion(imported: true);
        RemoveRuntime("d3dmetal", New);
        var b = await SharedSteam.EnsureManagementAsync(Service());
        Assert.Equal((BottleStatus.Ready, Old), (b.Status, RuntimeOf("steam")));
    }

    [Fact]
    public async Task A_running_Steam_is_not_changed()
    {
        await MakeWithTheOldVersion(imported: true);
        SharedSteam.Acquire(Home, "steam");
        await SharedSteam.EnsureManagementAsync(Service());
        Assert.Equal(Old, RuntimeOf("steam"));
    }
}

public sealed class SteamLoginStateTests
{
    private const string UserReg = """
        WINE REGISTRY Version 2
        ;; All keys relative to \\User\\S-1-5-21-0-0-0-1000

        [Software\\Valve\\Steam] 1733600000
        #time=1db1234567890ab
        "AutoLoginUser"="someone"
        "CompletedOOBEStage1"=dword:00000001
        "Language"="german"
        "RememberPassword"=dword:00000001
        "SteamExe"="c:/program files (x86)/steam/steam.exe"

        [Software\\Valve\\Steam\\ActiveProcess] 1733600001
        #time=1db1234567890ac
        "pid"=dword:00000020

        [Software\\Valve\\Steam\\ConnectCache] 1733600002
        #time=1db1234567890ad
        "a1b2c3d4"=hex:01,02,03,04,\
          05,06,07,08
        "e5f6a7b8"=hex:0a,0b

        [Software\\Wine\\Mac Driver] 1733600003
        "RetinaMode"="Y"

        """;

    [Fact]
    public void Only_the_saved_login_is_taken_and_written_as_a_reg_file()
    {
        var reg = SharedSteam.LoginStateFrom(UserReg)!;
        Assert.StartsWith("Windows Registry Editor Version 5.00\r\n\r\n[HKEY_CURRENT_USER\\Software\\Valve\\Steam]\r\n", reg);
        Assert.Contains("\"AutoLoginUser\"=\"someone\"", reg);
        Assert.Contains("\"RememberPassword\"=dword:00000001", reg);
        Assert.Contains("\"CompletedOOBEStage1\"=dword:00000001", reg);
        Assert.Contains("[HKEY_CURRENT_USER\\Software\\Valve\\Steam\\ConnectCache]\r\n\"a1b2c3d4\"=hex:01,02,03,04,\\\r\n  05,06,07,08\r\n\"e5f6a7b8\"=hex:0a,0b", reg);
        // what belongs to this prefix stays behind
        Assert.DoesNotContain("SteamExe", reg);
        Assert.DoesNotContain("Language", reg);
        Assert.DoesNotContain("ActiveProcess", reg);
        Assert.DoesNotContain("pid", reg);
        Assert.DoesNotContain("RetinaMode", reg);
        Assert.DoesNotContain("#time", reg);
    }

    [Fact]
    public void A_prefix_without_a_saved_login_gives_nothing()
    {
        Assert.Null(SharedSteam.LoginStateFrom("WINE REGISTRY Version 2\n\n[Software\\\\Valve\\\\Steam] 1\n\"RememberPassword\"=dword:00000001\n\n"));
        Assert.Null(SharedSteam.LoginStateFrom("WINE REGISTRY Version 2\n\n[Software\\\\Valve\\\\Steam\\\\ConnectCache] 1\n#time=1\n\n"));
    }

    [Fact]
    public void Capture_keeps_a_good_login_and_never_replaces_it_with_nothing()
    {
        var home = Path.Combine(Path.GetTempPath(), "gamey-login-" + Guid.NewGuid().ToString("N"));
        try
        {
            var layout = new BottleLayout(Path.Combine(home, "bottles", "a"));
            Directory.CreateDirectory(layout.Prefix);
            File.WriteAllText(Path.Combine(layout.Prefix, "user.reg"), UserReg);
            Assert.True(SharedSteam.CaptureLogin(home, layout));
            var saved = File.ReadAllText(SharedSteam.LoginStateFile(home));

            var fresh = new BottleLayout(Path.Combine(home, "bottles", "b"));          // a new prefix: no login yet
            Directory.CreateDirectory(fresh.Prefix);
            File.WriteAllText(Path.Combine(fresh.Prefix, "user.reg"), "WINE REGISTRY Version 2\n\n");
            Assert.False(SharedSteam.CaptureLogin(home, fresh));
            Assert.Equal(saved, File.ReadAllText(SharedSteam.LoginStateFile(home)));

            var args = SharedSteam.RestoreLoginArguments(home)!;
            Assert.Equal(["reg", "import"], args.Take(2));
            Assert.StartsWith("Z:\\", args[2]);
        }
        finally { try { Directory.Delete(home, true); } catch (IOException) { } }
    }

    [Fact]
    public void The_per_user_folder_is_linked_even_when_the_Steam_folder_already_was()
    {
        var home = Path.Combine(Path.GetTempPath(), "gamey-appdata2-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new BottleLayout(Path.Combine(home, "bottles", "a"));
            SharedSteam.LinkInto(home, a);                                           // before the wine user exists: only Steam itself
            var local = Path.Combine(a.DriveC, "users", "crossover", "AppData", "Local");
            Directory.CreateDirectory(local);                                         // the prefix has made its user folder since
            SharedSteam.LinkInto(home, a);
            Assert.Equal(Path.GetFullPath(SharedSteam.AppDataDir(home)), new DirectoryInfo(Path.Combine(local, "Steam")).LinkTarget);
        }
        finally { try { Directory.Delete(home, true); } catch (IOException) { } }
    }

    [Fact]
    public void Steams_per_user_files_are_shared_and_survive_deleting_a_prefix()
    {
        var home = Path.Combine(Path.GetTempPath(), "gamey-appdata-" + Guid.NewGuid().ToString("N"));
        try
        {
            var a = new BottleLayout(Path.Combine(home, "bottles", "a"));
            var local = Path.Combine(a.DriveC, "users", "crossover", "AppData", "Local");
            Directory.CreateDirectory(Path.Combine(local, "Steam"));
            File.WriteAllText(Path.Combine(local, "Steam", "local.vdf"), "token");   // what the prefix made on its own
            SharedSteam.LinkInto(home, a);
            Assert.Equal(Path.GetFullPath(SharedSteam.AppDataDir(home)), new DirectoryInfo(Path.Combine(local, "Steam")).LinkTarget);
            Assert.Equal("token", File.ReadAllText(Path.Combine(SharedSteam.AppDataDir(home), "local.vdf")));   // the first prefix hands it over

            SharedSteam.Unlink(a);
            Directory.Delete(a.Root, true);
            Assert.Equal("token", File.ReadAllText(Path.Combine(SharedSteam.AppDataDir(home), "local.vdf")));
        }
        finally { try { Directory.Delete(home, true); } catch (IOException) { } }
    }
}

/// <summary>Valve's installer refuses a folder that isn't empty, hidden files included.</summary>
public sealed class SteamInstallerFolderTests : BottleTestBase
{
    private sealed class InstallerRunner(string home, FakeWineRunner wine) : IWineRunner
    {
        public string[]? Seen { get; private set; }
        public Task<WineResult> RunAsync(WineCommand command, CancellationToken ct = default)
        {
            if (command.Args[0].EndsWith("SteamSetup.exe", StringComparison.Ordinal))
                Seen = Directory.EnumerateFileSystemEntries(SharedSteam.Dir(home)).Select(f => Path.GetFileName(f)!).ToArray();
            return wine.RunAsync(command, ct);
        }
    }

    private async Task<string[]?> InstallAsync(params string[] leftovers)
    {
        var feature = Path.Combine(Recipes, "features", "steam-client.yml");
        var installer = Path.Combine(SetupDownloads.DownloadsDir(Home), "SteamSetup.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(installer)!);
        File.WriteAllText(installer, "installer");
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(installer))).ToLowerInvariant();
        File.WriteAllText(feature, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(feature), "sha256: [0-9a-f]{64}", "sha256: " + sha));

        var runner = new InstallerRunner(Home, Wine);
        var service = Service(runner: runner);
        Assert.Equal(BottleStatus.Ready, (await service.CreateAsync("Steam", SharedSteam.ManagementRecipe)).Status);
        foreach (var name in leftovers) File.WriteAllText(Path.Combine(SharedSteam.Dir(Home), name), "left");
        await BottleSetup.RunAsync(service, "steam");
        return runner.Seen;
    }

    [Fact]
    public async Task The_installer_gets_an_empty_folder() => Assert.Empty((await InstallAsync())!);

    [Fact]
    public async Task What_an_older_Gamey_and_the_Finder_left_there_is_cleared_first() =>
        Assert.Empty((await InstallAsync(".machine-guid", ".gamey-lock", ".gamey-login.reg", ".DS_Store"))!);

    [Fact]
    public void Files_of_an_older_Gamey_keep_their_content_when_they_move_out()
    {
        const string guid = "6f1c1f0e-3c57-4a53-9d0e-0d5f3b1f7a11";
        Directory.CreateDirectory(SharedSteam.Dir(Home));
        File.WriteAllText(Path.Combine(SharedSteam.Dir(Home), ".machine-guid"), guid + "\n");
        File.WriteAllText(Path.Combine(SharedSteam.Dir(Home), ".gamey-login.reg"), "login");
        File.WriteAllText(Path.Combine(SharedSteam.Dir(Home), ".gamey-lock"), $"{Environment.ProcessId} cs2-steam");
        Assert.Equal(guid, SharedSteam.MachineGuid(Home));   // another id would make Steam ask for the login again
        Assert.Equal(guid, SharedSteam.MachineGuid(Home));
        Assert.Equal("login", File.ReadAllText(SharedSteam.LoginStateFile(Home)));
        Assert.Equal("cs2-steam", SharedSteam.Holder(Home)?.Bottle);
        Assert.Empty(Directory.EnumerateFileSystemEntries(SharedSteam.Dir(Home)));
    }
}
