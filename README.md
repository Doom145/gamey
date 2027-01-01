# Gamey

Gamey starts Mac games from the App Store and Steam for Mac, and makes Wine bottles for Windows games on Apple silicon Macs from **recipes**: small YAML files that say which Wine
to build (with which patches), which graphics layer to use, what to install and what to start. Every bottle can switch
features on for itself, and logging or comparison switches can be used for a single run.

## Get Gamey

With [Homebrew](https://brew.sh), on an Apple silicon Mac with macOS 15 or newer:

```sh
brew install --cask darknebula0/gamey/gamey
```

That installs **Gamey.app** and the `gamey` command. `brew upgrade --cask gamey` gets a new version, `brew uninstall --cask gamey`
removes it (your games stay). Without Homebrew: download the zip from the
[latest release](https://github.com/DarkNebula0/gamey/releases/latest) and move **Gamey.app** to Applications.

Then open Gamey: it guides you through the rest ([For players](#for-players)).

## What is in this repository

- `src/Gamey.Core`: recipes, engine builder, bottles. `src/Gamey.Cli`: the `gamey` command. `src/Gamey.App`: the app.
- `recipes/`: setups, features, patches, engines, runtimes, tests and games. They never contain other people's files,
  only links and checksums.

## For players

You need an Apple Silicon Mac with macOS 15 or newer, and a free Apple Developer account (for Apple's graphics
translation layer, below).

1. [Get Gamey](#get-gamey) and open it. At its first start it fetches the list of games and their recipes, so it needs internet.
2. **First start:** a short animated introduction, then four steps. "Look around first" skips them; a card at the left leads back
   to the step that is missing, also while the engine is built. A short tour shows the window. **Help** has all of it again.
   - **Storage:** games, their Wine engine and downloads are big (Arknights: Endfield is about 130 GB, the engine more than
     10 GB), so pick a drive with room; an external one formatted as APFS is fine. Gamey makes a folder called Gamey there.
   - **Apple parts:** the Command Line Tools, Rosetta and the Game Porting Toolkit 4.0 beta 4. For the toolkit Gamey opens
     Apple's download page and picks the file up from your Downloads folder.
   - **Game engine:** Gamey builds it (20 to 40 minutes the first time); it can be stopped and continued, and you can look around meanwhile.
   - **Steam:** installed once for all Steam games; you sign in once.
3. **Add games**, pick yours and press **Install**. Gamey prepares it, then you download it in Steam or with its own
   launcher: the big button always says what comes next.
4. **Play.** For games with a shader warm-up (Arknights: Endfield, Petit Planet) the first start prepares the game's shaders first: a bar
   shows the progress, it takes about 10 minutes once and you can Skip it. See [docs/shader-warmup.md](docs/shader-warmup.md).

On a game's page, **Overview** has the usual settings (also a switch for playing with a controller) and what to do when something doesn't work. **Versions** lists the newest recipe and every version that was play-tested and locked. A game stays on a
tested version until you pick another; one this Gamey can't reproduce any more is greyed out. "Technical details"
there shows the engine, patches, hashes and every change. **Programs and files** has the other programs in the game's Windows. The list of all bottles is in the
settings.

Recipes are edited in VS Code with the [Gamey extension](vscode-gamey/README.md).

## Make the app

```sh
scripts/package-mac.sh [version]               # → dist/Gamey.app (app + `gamey` command line), dist/Gamey-<version>.zip, for this Mac
scripts/package-mac.sh <version> --notarize    # the same for everybody: opens without a warning
```

What the second one needs is in [docs/release.md](docs/release.md).

Recipes come from, in this order: `GAMEY_RECIPES`; a checkout next to the program (this repository); Gamey's own
copy in `~/Library/Application Support/Gamey/recipes-repo`. The app comes without recipes and fetches that copy from this repository
(or another one, like your fork: Settings › **Where recipes come from**, or `gamey recipe source me/gamey`). On a Mac without git it is
a plain download, which becomes a git clone once the Command Line Tools are installed. Your own folders are never
changed; in Gamey's clone your edits survive updates, and you can turn them into a pull request from that folder.

## Build and test

```sh
dotnet build src/Gamey.Cli        # → src/Gamey.Cli/bin/Debug/net11.0/Gamey.Cli
dotnet test                       # includes checks that every recipe resolves and follows the style
```

## The commands you need most

```sh
gamey install overwatch --via Battle.net               # make a bottle for a game
gamey install endfield --via GRYPHLINK                # Arknights: Endfield through Gryphline's launcher
gamey install petitplanet                           # Petit Planet through HoYoverse's HoYoPlay launcher
gamey engine build --bottle <bottle>                   # build the Wine the bottle needs
gamey start <bottle> [--debug tag,…] [--try feature:option,…]
gamey bottle feature add <bottle> <feature> [--option x]   # this bottle only
gamey debug list <bottle>                              # logging and comparison switches
gamey recipe inspect <recipe>                          # what a recipe adds up to, and where each value comes from
```

`gamey` alone shows how to begin, `gamey help <command>` explains one command with examples, `gamey help all` lists them all.
The texts are in `src/Gamey.Cli/Help/HelpCatalog.cs`; a new command or option goes there too (a test checks it).

## Docs

- [Recipe protocol](docs/protocol.md): the versioned reference of every key
- [VS Code extension](vscode-gamey/README.md): completion, linked features, Gamey's checks and compiled code blocks while you write recipes
- [Writing recipes](docs/recipe-schema.md): every key, features, debug tags, options and `--try`
- [Recipe style](docs/recipe-style.md): one look for every file
- [Setting up another game](docs/new-game.md)
- [Shader warm-up](docs/shader-warmup.md): pipelines built before the game starts, from its own shader files
- [Engines](docs/engines.md): build order, fingerprint, compiler cache, the Game Mode app
- [D3DMetal logging](docs/d3dmetal-logging.md) and the [pipeline shim](docs/d3dmetal-pso-fix.md)

## License

Gamey is under the [MIT license](LICENSE). The patches for Wine in `recipes/patches/` are under Wine's own license, the
LGPL 2.1 or later. What Gamey downloads (Wine, Apple's toolkit, Steam, games) keeps its makers' terms, and
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) lists what is inside the app.
