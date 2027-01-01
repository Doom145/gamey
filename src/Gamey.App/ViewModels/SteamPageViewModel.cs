using System.Windows.Input;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gamey.App.Controls;
using Gamey.Core.Bottles;
using Gamey.Core.Native;
using Gamey.Core.Recipes;

namespace Gamey.App.ViewModels;

public sealed record SteamGame(IconViewModel Icon, string Name, string Text, string Size, string Label, bool Known, bool Enabled, ICommand Open, ICommand Go, ICommand Remove);

/// <summary>The one Steam all games share: open or close it, and see what it has downloaded.</summary>
public sealed partial class SteamPageViewModel(ShellViewModel shell) : ViewModelBase
{
    public ShellViewModel Shell => shell;
    private const int Few = 9;
    /// <summary>Steam's own package of Windows files, not a game.</summary>
    private const string Redistributables = "228980";
    private bool _all;
    [ObservableProperty] public partial string Doing { get; private set; } = "";

    /// <summary>There are two: the Windows Steam that Gamey keeps, and the person's own Steam for Mac.</summary>
    private bool _mac;
    public MacSteamState Mac { get; set; } = MacSteamState.None;
    public IReadOnlyList<Choice> Which { get; private set; } = [];
    public string Title => _mac ? "Steam for Mac" : "Steam";
    public string About => _mac ? "Your own Steam on this Mac, for games that run without Windows. It keeps its games in its own library." : "One Steam for all your Windows games. You sign in once and download each game once.";
    public string Hint => _mac ? "Gamey starts these games directly and opens Steam first when it is closed." : "When you start a game, this Steam closes and opens again together with the game. That is normal.";

    /// <summary>Steam is installed and somebody has signed in. Read with everything else.</summary>
    public bool IsReady { get; set; }
    public bool IsOpen => shell.Running.Contains(SharedSteam.ManagementBottle);
    /// <summary>The game whose bottle runs Steam right now.</summary>
    private (GameItem Game, SetupState Setup)? User => shell.All.SelectMany(g => g.Setups.Where(s => s.Steam && shell.IsRunning(s)).Select(s => ((GameItem, SetupState)?)(g, s))).FirstOrDefault();

    public string State => _mac ? Doing.Length > 0 ? Doing : !Mac.Installed ? "Not installed" : !Mac.SignedIn ? "Sign in there once" : Mac.Open ? "Signed in, open" : "Signed in" : shell.DriveOff ? "Drive not connected" : Doing.Length > 0 ? Doing : !IsReady ? "Not set up yet" : User is { } u ? $"{u.Game.Title} is using it right now" : IsOpen ? "Signed in, open" : "Signed in";
    public IBrush Tone => _mac ? Mac is { Installed: true, SignedIn: true } && Doing.Length == 0 ? Ink.Good : Ink.Wait : IsReady && !shell.DriveOff && Doing.Length == 0 ? Ink.Good : Ink.Wait;
    public string Action => _mac ? !Mac.Installed ? "Get Steam" : Mac.Open ? "Show Steam" : "Open Steam" : !IsReady ? "Set up Steam" : User is not null ? "Stop the game" : IsOpen ? "Close Steam" : "Open Steam";
    public bool CanAct => (_mac || !shell.DriveOff) && Doing.Length == 0 && shell.Loaded;
    public bool ShowsGames => _mac ? Mac.Installed : IsReady && !shell.DriveOff;
    public IReadOnlyList<SteamGame> Games { get; private set; } = [];
    public string Total { get; private set; } = "";
    public string More { get; private set; } = "";
    public bool HasMore => More.Length > 0;
    public bool None => Games.Count == 0;

    private IReadOnlyList<SteamApp> _apps = [];
    private object? _appsOf;

    public void Update()
    {
        if (!ReferenceEquals(_appsOf, shell.All)) { _appsOf = shell.All; _apps = shell.DriveOff ? [] : SteamApps.Installed(shell.Work.Home).Where(a => a.Installed && a.AppId != Redistributables).OrderByDescending(a => a.SizeOnDisk).ToList(); }
        Which = new[] { (false, "Windows games"), (true, "Mac games") }.Select(w => new Choice(w.Item2, _mac == w.Item1, new RelayCommand(() => { (_mac, _all) = (w.Item1, false); Update(); }))).ToList();
        var apps = _mac ? Mac.Games.OrderByDescending(a => a.SizeOnDisk).ToList() : _apps;
        Games = (_all ? apps : apps.Take(Few)).Select(a =>
        {
            var hit = shell.All.SelectMany(g => g.Setups.Select((s, n) => (Game: g, Setup: s, Index: n))).FirstOrDefault(x => _mac ? x.Setup.FromMacSteam && x.Setup.StoreAppId == a.AppId : x.Setup.SteamAppId == a.AppId);
            if (hit.Game is not { } g)
            {
                var icon = new IconViewModel(a.Name, KeyHints.Game);
                return new SteamGame(icon, a.Name, "Gamey has no recipe for it yet", Format.Size(a.SizeOnDisk), "", false, true, new RelayCommand(() => { }), new RelayCommand(() => { }), Delete(a, icon));
            }
            var running = shell.IsRunning(hit.Setup);
            var ready = hit.Setup.Stage == Stage.Ready;
            return new SteamGame(g.Icon, g.Title, "", Format.Size(a.SizeOnDisk), running ? "Stop" : ready ? "Play" : "Set up", true, shell.JobOf(hit.Setup) is null,
                new RelayCommand(() => shell.OpenGame(g, hit.Index)),
                new AsyncRelayCommand(async () =>
                {
                    if (!running && !ready) { shell.Install(g, hit.Index); return; }
                    shell.OpenGame(g, hit.Index);   // its page shows how the start goes
                    await (running ? shell.Game.StopAsync(g, hit.Setup) : shell.Game.PlayAsync(g, hit.Setup));
                }),
                hit.Setup.Bottle is null ? Delete(a, g.Icon) : new RelayCommand(() => shell.AskRemove([g])));
        }).ToList();
        Total = apps.Count == 0 ? "" : $"{Format.Games(apps.Count)}, {Format.Size(apps.Sum(a => a.SizeOnDisk))}";
        More = apps.Count <= Few ? "" : _all ? "Show fewer" : $"Show all {Format.Games(apps.Count)}";
        OnPropertyChanged(string.Empty);
    }

    /// <summary>For a download no bottle uses. Steam for Mac asks itself, for the Windows Steam Gamey does.</summary>
    private ICommand Delete(SteamApp a, IconViewModel icon) => !_mac ? new RelayCommand(() => shell.AskDelete(a, icon)) : new AsyncRelayCommand(async () =>
    {
        if (await shell.TryAsync(() => NativeApps.Shared.OpenSteamUninstallAsync(a.AppId))) shell.Say($"Steam now asks to uninstall {a.Name}. Say yes there.");
    });

    [RelayCommand]
    private void FlipMore() { _all = !_all; Update(); }

    [RelayCommand]
    private async Task Act()
    {
        if (_mac) { await shell.TryAsync(() => NativeApps.Shared.OpenSteamAsync()); return; }
        if (!IsReady) { shell.Setup.OpenSteam(); return; }
        var user = User;
        Doing = user is not null || IsOpen ? "Closing…" : "Opening…";
        shell.ShowAll();
        await shell.TryAsync(async () =>
        {
            if (user?.Setup.Slug is { } game) await Task.Run(() => shell.Work.Service.StopAsync(game));
            else if (IsOpen) await Task.Run(() => shell.Work.Service.StopAsync(SharedSteam.ManagementBottle));
            else await OpenAsync([]);
        });
        Doing = "";
        await shell.RefreshAsync();
    }

    /// <summary>Opens Steam in its own bottle, which is made on first use; installs Steam there first when it is missing.</summary>
    public async Task OpenAsync(IReadOnlyList<string> arguments, Action<string>? say = null)
    {
        var service = shell.Work.Service;
        await Task.Run(async () =>
        {
            if (SharedSteam.Holder(service.Home) is { } h && !SharedSteam.IsManagement(h.Bottle)) throw new BottleException("Steam is in use by a game that is still running. Quit the game first.");
            var bottle = await SharedSteam.EnsureManagementAsync(service, null, say);
            if (SharedSteam.NeedsInstall(service.Home))
            {
                var steps = await BottleSetup.RunAsync(service, bottle.Slug, null, GamePageViewModel.Throttle(t => say?.Invoke(t)));
                if (steps.FirstOrDefault(s => s.ExitCode is > 0) is { } bad) throw new BottleException($"Steam’s installer reported a problem. Try again. Details: {bad.LogFile}");
                if (SharedSteam.NeedsInstall(service.Home)) throw new BottleException("Steam isn’t installed yet: its installer was closed early. Try again and click through it.");
            }
            await service.StartAsync(bottle.Slug, SharedSteam.SteamExe, arguments, new RunOptions { SkipWarmup = true });
        });
    }
}
