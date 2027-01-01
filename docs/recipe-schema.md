# Writing Gamey recipes

> The exact list of keys, values and the format version (`protocol:`) is in [protocol.md](protocol.md). This page is the friendly guide. In VS Code, the extension in [vscode-gamey/](../vscode-gamey/README.md) completes and checks recipes as you type.

A **recipe** describes how to set up a game: which graphics layer to use, a few settings, what to install and what to start. You don't need to be a programmer. Open the recipes folder in VS Code with the [Gamey extension](../vscode-gamey/README.md), run **Gamey: New recipe file…**, and fix whatever it underlines – it tells you what's wrong and how to fix it.

Recipes live in `recipes/`. Components you can use (graphics layers, Wine) are **runtimes** in `recipes/runtimes/`.
Every file follows one style (header, key order, quoting): see [recipe-style.md](recipe-style.md). To set up another game,
start with [new-game.md](new-game.md). How engines are built: [engines.md](engines.md).

## The basics
```yaml
name: Overwatch 2 (Battle.net)       # shown in lists
description: Overwatch 2 through the Battle.net launcher.
author: Gamey
kind: recipe                         # recipe (default), feature, patch, engine, runtime, test or game

engine: cx-wine-26.3                 # the Wine Gamey builds, with the patches the features need
game_program: Overwatch.exe          # the game's own program; features use it as {game_program}

uses:                                # build on other things
  - recipe: overwatch-base           # another recipe, by file name
  - feature: battlenet-client        # a feature…
  - feature: metal
    options:                         # …and which of its options to switch on
      - hud

setup:                               # done when the bottle is created
  - download:
      url: https://downloader.battle.net/download/installer/win/1.0.69/Battle.net-Setup.exe
      sha256: f4643a2086c0cecb1ab68cc601bf38c1a0a6f7ef5914ad03375cc9449385bec6
      as: Battle.net-Setup.exe
  - install_from_file: Battle.net-Setup.exe
    arguments: --lang=enUS

launch:                              # what Play starts
  program: C:\Program Files (x86)\Battle.net\Battle.net.exe
```
Lines starting with `#` are notes for people. Indent with **spaces** (never tabs).

## All settings
| Setting | Meaning |
|---|---|
| `name`, `description`, `author` | Who and what |
| `protocol` | The recipe format version this file is written in (`1`); left out means 1. See [protocol.md](protocol.md) |
| `kind` | `recipe` (default), `feature`, `patch`, `engine`, `runtime`, `test`, `game` or `lock` (written by Gamey) |
| `engine` | Recipes only: the engine (`recipes/engines/<name>.yml`) Gamey builds and runs the bottle with |
| `game_program` | Recipes only: the file name of the game's program, e.g. `Overwatch.exe`. Features that treat the game specially use it as `{game_program}` (Game Mode, mouselook) |
| `game_engine`, `graphics_api` | Recipes only, optional: what the game is (`unity`, `unreal`, …) and which DirectX it draws with here (`dx11`, `dx12`, or a list). Features whose `scope` says otherwise get a warning (see "Reusing fixes") |
| `shader_warmup` | Recipes only: lets Gamey build the game's graphics pipelines before it starts (`extractor`, `game`, `data`, `blocks`, `version`, `jobs`, `tiers`); needs the `shader-warmup` feature. See [shader-warmup.md](shader-warmup.md) |
| `extends` | Features only: a base feature (`extends: metal ^1`) applied first, then this file adds or overrides |
| `uses` | Recipes (`recipe:`), features (`feature:` + `options:`, optional `version:` range such as `^1` or `1.0`) and runtimes (`runtime:` + `version:` + `options:`) this builds on |
| `wine` | `version` (optional with an `engine`), `sync` (msync is fastest on macOS), `architecture` (64-bit / 32-bit), `windows_version` (Windows 11/10/8.1/8/7/XP), `program` (optional path to a Wine program) – these are what Gamey uses to set up the bottle's Wine |
| `environment` | Settings passed to the game when it starts (`NAME: "value"`) |
| `dll_overrides` | Per component: `native`, `builtin`, `native then builtin`, `builtin then native`, `disabled` |
| `registry` | Windows registry values written when the bottle is set up (see below) |
| `setup` | Steps: `download:` (url, sha256, as) and `install_from_file: <file>` (+ `arguments:`). `install:` and `run:` steps are **not supported yet** and are reported as an error |
| `launch` | `program` and `arguments` |
| `scripts` | **Not supported yet**: reported as an error, because Gamey doesn't run them |

Features also take `version`, `scope`, `needs_engine`, `swaps_engine`, `conflicts`, `patches`, `native`, `wine_dlls`, `tests`, `options` and `debug`
(below). Patches, engines, tests and games have their own keys; `recipe-style.md` lists every kind's keys in order.

### Windows or Mac, and which store
`platform: windows` (the default) runs a game in Wine, `platform: macos` starts a Mac app. `store:` says where the game comes from.
Together they tell Windows Steam in Wine (`windows` + `steam`) from Steam for Mac (`macos` + `steam`):

```yaml
store:
  name: steam          # steam, app-store, battlenet, hoyoplay, gryphlink, website
  app_id: "2357570"    # the game's number there (Steam and App Store)
```

A Mac game also needs `protocol: 2` and `launch: app:`; see [new-game.md](new-game.md#7-a-game-that-is-a-mac-app) and the table in [protocol.md](protocol.md#3a-platform-and-store).

## How recipes combine
- A recipe gets everything from what it `uses`, then adds its own. **Your own settings win.**
- Lists (`setup`, `launch.arguments`) are added together (base first); everything else is replaced.
- Recipes can't use each other in a loop – the VS Code extension and `gamey recipe inspect` show the loop if you try.
- The **Effective config** tab shows the final result and which file and line each value came from.

## Writing a runtime
A runtime says what to download, where to put it, and which switches ("options") exist. See `recipes/runtimes/d3dmetal.yml` for a complete one.

Programs Gamey can't legally ship (like Apple's D3DMetal) are *brought by the user*. The recipe only holds a pointer and a checksum, never the file:

```yaml
versions:
  "4.0-beta4":
    download:
      type: login             # the link needs a signed-in account; or "manual" when there is no direct link
      url: https://…/Game_Porting_Toolkit_4.0_beta_4.dmg
      file: Game_Porting_Toolkit_4.0_beta_4.dmg   # the name it has in your Downloads folder
      sha256: 32ce…           # Gamey refuses any other file
      steps: [ plain-English steps for the person ]
    open:                     # disk images inside the disk image, opened in order
      - Evaluation environment for Windows games 4.0 beta 4.dmg
    copy:                     # what to take out of it, and where it goes in Gamey's runtime store
      - from: redist/lib/external/libd3dshared.dylib
        to: lib/external/
    into: engine              # "engine": Wine only finds these inside its own folder, so bottles that use this runtime run on a copy of the built engine with the files merged in (free on APFS). Without it the DLLs go into the bottle's system32.
```

A `login` version without a `url` was taken down by its owner: Gamey no longer offers tested versions that need it, except to people who already have it imported. Take the `url` out when that happens, and keep the rest.

Open-source runtimes that may be passed on (DXVK) say `type: direct`: Gamey downloads the pinned `url` itself, checks the `sha256` and unpacks it (`.tar`, `.tar.gz`, `.tar.xz`, `.tar.zst` or `.dmg`). DLLs copied to `lib/wine/i386-windows/` go into the bottle's `syswow64` (32-bit programs), those in `x86_64-windows`/`aarch64-windows` into `system32`.

`gamey runtime get d3dmetal` opens the link in your browser, waits for the file to appear in Downloads (Gamey never sees your Apple login), checks the checksum and imports it. A bottle whose recipe needs a runtime that isn't imported yet waits in the state `needs-runtime` and tells you what to do. `{runtime:name}` in a feature's settings is the folder of an imported runtime.

## Features: ready-made behaviour
A **feature** (`recipes/features/*.yml`, `kind: feature`) is a named piece of behaviour you switch on with one line:
```yaml
engine: cx-wine-26.3          # which Wine to run (see "Engines" below)
uses:
  - feature: metal            # Apple's D3DMetal graphics
    options: [hud]            # optional extras the feature offers
  - feature: raw-mouse
```
A feature can bring everything a recipe can: `environment`, `dll_overrides`, `registry`, `launch` flags, `setup` steps, other features and runtimes it `uses` – and **patches** to Wine itself. It can also say `needs_engine: [d3dmetal]` (abilities the Wine must have), `swaps_engine: {cx-wine-26.3: cx-wine-26.3-sdl}` (take a variant of the engine) and `conflicts: [other-feature]`. Your recipe's own settings always win over a feature's.

Lists (`setup`, `launch.arguments`) are added together, features first. Using the same feature twice is fine; its options are combined.

### Per-program overrides (`processes:`)
A program a launcher starts (the game, started by HoYoPlay) can be started through a wrapper program instead, without changing game or launcher files. Written per program file name, in a recipe or a feature:

```yaml
processes:
  "{game_program}":                           # a file name, or {game_program}
    wrap: C:\windows\system32\steam.exe       # full Windows path of the wrapper
    wrap_args: [--close, HYP.exe, --restart, 'C:\Program Files\HoYoPlay\launcher.exe']
```
The wrapper is started with `wrap_args` followed by the program's own command line, so it is the program's parent process. Gamey turns each entry into one `WINE_WRAP_PROGRAM_<NAME>` setting (`recipes/patches/wine-kernelbase-wrap-game-program.yml` reads it; the feature needs that patch), so a recipe overrides a feature by writing the same program name, and `gamey recipe inspect` shows the result. A missing wrapper means the program starts normally; a wrapper is never wrapped again. Arguments can't contain `;` or `"`. `recipes/features/steam-stand-in.yml` is the example (the wrapper there is a small Windows program built from the feature's own `native:` source and installed with `install:`).

### Mac libraries a feature builds (`native:`)
A feature can bring a small Mac library as C source. Like test programs, the code is part of the YAML, never a file next to it:
```yaml
native:
  - name: d3dm-pso-shim        # small letters, digits, dashes
    arch: x86_64               # x86_64 (Wine runs under Rosetta) or arm64
    source: |
      #include <stdio.h>
      …
environment:
  DYLD_INSERT_LIBRARIES: "{native:d3dm-pso-shim}"
```
`DYLD_INSERT_LIBRARIES` is the one environment setting that adds up: every feature's libraries are loaded, in the order the features are used. All other settings: the last one wins. Registry values can use `{bottle}`, `{native:<name>}` and the other words in braces too.

Gamey builds it with Xcode's compiler (`xcrun clang -dynamiclib`) when a bottle is made, refreshed or recreated, into `<storage>/tools/native/<name>-<fingerprint>.dylib`. The fingerprint covers the source and settings, so an edit builds a new file and equal sources share one. `{native:<name>}` in settings is that file. If it's missing when the bottle starts, Gamey says to run `gamey bottle refresh`. Two different libraries with the same name are an error. `recipes/features/d3dmetal-pso-fix.yml` is the example.

### Debug tags: logging and switches only when you want them
A feature can offer **debug tags**: logging (`kind: log`, only observes) or switches for comparing (`kind: flag`, changes
behaviour). They are off until you switch them on, and they work in **any** bottle. If the bottle doesn't use the tag's
feature, the feature is brought in for it, including its `native:` libraries.
```yaml
debug:
  compute:
    description: Logs every compute shader.     # required: one line, shown in gamey debug list
    kind: log                                    # log (default) or flag
    environment:                                 # like options: environment / dll_overrides / launch
      GAMEY_PSO_LOG_COMPUTE: "1"
```
- `gamey debug list [<bottle>]` lists every tag (feature, kind, description). With a bottle, `●` marks the ones that are on.
- **For one run**: `gamey start <bottle> --debug caps,compute`, or `gamey run --debug … <bottle> <program>`. Nothing is saved.
- **For a bottle**: `gamey bottle debug on <bottle> <tag>…` and `… off …`. Stored in `bottle.yml` (`debug_tags`) and kept
  across refresh and recreate. Other bottles are not affected.
- Name a tag as `feature:tag`, or just `tag` when only one feature has it. Tags are applied last, so they win over the
  recipe. Tags that set the same variable (e.g. the `WINEDEBUG` ones in `diagnostics`) don't combine: the last one wins.
  For your own mix there is `--wine-debug` / `--env`.
- Where they are: `diagnostics` (Wine channels), `metal` (D3DMetal/Metal logging and switches such as `mtl4-off`),
  `d3dmetal-pso-fix` (the pipeline shim's logs and capability switches), `raw-mouse` (`input-stats`),
  `precise-mouse` (mouse variants for comparing), `game-mode` (`game-mode-off`), `metalfx-dlss` (`metalfx-off`),
  `battlenet-client` (`devtools`), `macos-tts` (`tts-log`).
- Descriptions start with **"Logs …"** (or "Records …" / "Saves …") for `kind: log` and **"For one run, …"** for
  `kind: flag`, so `gamey debug list` reads the same everywhere.

### Options, debug tags and `--try`: which one when
| You want to… | Use | Example |
|---|---|---|
| keep a choice in a bottle or recipe | an **option** of the feature | `options: [faster-keys]`, `gamey bottle feature add <b> precise-mouse --option faster-keys` |
| try an option for one run, without saving it | **`--try feature:option`** | `gamey start <b> --try precise-mouse:faster-keys` |
| try a run **without** an option the recipe or bottle switches on | **`--try -feature:option`** | `gamey start <b> --try -metal:hud` |
| log something, or compare against something that is *not* an option (a switch-off, an old variant) | a **debug tag** | `gamey start <b> --debug input-stats,variant-legacy` |

A debug tag never repeats an option: if a behaviour is worth keeping, it is an option, and `--try` tries it. `--try`
and `--debug` refuse anything that would need another engine build (a feature with patches): switch that on for the
bottle and build the engine instead.

### Wine DLLs under another name (`wine_dlls:`)
Some files a runtime brings have to be found by Windows programs under another name – Apple's `nvngx-on-metalfx.dll` must be `nvngx.dll` for games' DLSS to reach MetalFX. A feature can do that for its bottles only, without touching the shared engine:
```yaml
wine_dlls:
  - name: nvngx.dll                                                   # the name programs ask for
    from: "{engine}/lib/wine/x86_64-windows/nvngx-on-metalfx.dll"     # the file that has it
    unix: "{engine}/lib/external/libd3dshared.dylib"                  # its Mac part (becomes nvngx.so), if it has one
environment:
  WINEDLLPATH: "{engine}/lib/wine:{mods}/wine-dlls"                   # the engine first, then the bottle's links
```
Before each start Gamey links them into `{mods}/wine-dlls/x86_64-windows` and `x86_64-unix` and removes links no feature asks for any more. Example: `features/metalfx-dlss.yml`.
The DLLs are also copied as real files into the prefix's `C:\windows\system32` (a Wine stand-in there is replaced), because NVIDIA's NGX and Streamline load NGXCore by that full path; without the copies Streamline logs `failed to load NGXCore: 126` and the game never offers DLSS (found with PRAGMATA's `sl.log`: debug tag `streamline-log` of `metalfx-dlss`).

### Features for one bottle only, and refreshing a bottle
- `gamey bottle feature add <bottle> <feature> [--option x]` switches a feature on for **that bottle only**. It is saved in the bottle's `bottle.yml` (`extra_features`), applied after the recipe (so it wins), and kept across refresh and recreate. Other bottles made from the same recipe don't get it. `gamey bottle feature remove <bottle> <feature>` switches it off again.
- `gamey bottle refresh <bottle>` takes the recipe as it is now (plus the bottle's own features) into the bottle and builds its `native:` libraries. It **keeps the Wine prefix** (installed games), logs and pinned programs, and lists what changed. `recreate` instead wipes the prefix. If a change only applies when Wine is set up (registry, Windows version, runtimes, engine), refresh says to run `gamey bottle init`.
- **The lock decides.** A setup with a lock in `recipes/locks/<setup>.yml` always gets exactly the feature versions the lock names, so the same recipe gives the same bottle every time (`bottle.lock.yml` records what a bottle was built from). The recipe's `version:` range (`^1`) is only a compatibility bound: a locked version outside it is an error. When a feature gets a new version, keep the old file as `features/<name>@<old version>.yml` for the setups still locked on it; a missing file is an error.
- **Updating, by anyone:**
  1. `gamey recipe outdated <setup>`: locked / wanted (newest the range allows) / latest per feature.
  2. `gamey recipe bump <setup> [<feature>[@<version>]] [--latest]`: moves the lock to newer versions and marks it `tested: bumped (untested)`.
  3. `gamey bottle refresh <bottle>` to try them, play-test.
  4. `gamey recipe lock <setup> --note "what you tested"`, commit, open a pull request.
- **What needs a play-test now?** `gamey recipe status [--md]` (see *Locks* below).
- **What could an update break?** `gamey recipe impact [<feature>] [--md]` lists, per feature, the setups a newer version would reach (major steps first, and changes made without a new version number); `--md` prints a checklist.

## Reusing fixes: `version`, `scope` and locks

Features and patches are shared: a fix written for one game is meant to be picked up by the next. Three things keep
that safe.

**`scope:` says what a fix is for.** `scope: generic` works for any game. Otherwise name what it depends on:
```yaml
scope:
  game:                    # the programs it acts on (checked against game_program)
    - Endfield.exe
  game_engine: unity       # checked against the recipe's game_engine
  graphics_api: dx11       # one or a list; checked against the recipe's graphics_api
  sync: msync              # checked against wine.sync
  launcher: battlenet      # launcher, anticheat, protection: say what it is for, nothing is checked
  anticheat: ace
  protection: tpshell
```
An **option** can have its own scope (the pipeline shim's `fix` is `graphics_api: dx12`, `frame-latency` has none).
If a recipe uses something whose scope doesn't fit its game you get a **warning**, never an error. A key the recipe
doesn't state is never compared. `gamey recipe inspect <setup> --fits` lists every feature and whether it fits that
game. That is the list to start from for a new game.

**`version:` says which behaviour it is.** `version: 1` on every feature and patch. Raise it whenever what it does
changes. Rewording a description or a comment doesn't count. If one game needs *different* behaviour, add an option or
a new patch rather than changing a shared one under the other game.

**Locks say what a setup was tested with.** After play-testing a setup:
```sh
gamey recipe lock endfield-gryphlink --note "an hour in Valley IV, warm-up and ACE fine"
```
This writes `recipes/locks/endfield-gryphlink.yml` (`kind: lock`, never edited by hand). It records the engine, the runtimes,
and every feature (version, options, a hash of what it does) and patch (version, sha256) the setup uses. From then on
the setup warns when something shared changed since, for example *"Changed since endfield-gryphlink was tested
(2026-12-06): feature msync-fixes: v1 → v2"*. The warning shows in `recipe inspect` and `bottle
create/refresh`; the app lists tested versions and what differs on the game's page. A bottle's own features and debug tags are not compared.

**`gamey recipe status [--md]` lists where every setup stands:** play-tested as it is now, changed since tested (with
what changed), bumped but not played yet, not locked, or broken; work-in-progress setups are marked and listed last.
Run it after changing something shared to see which games need a play-test; `--md` prints a table and a checklist for a
pull request. A setup that changed since it was tested doesn't fail `dotnet test`. The tests only require that no setup
is broken and that every finished (not `wip`) setup has a lock.

## Patches and engines
Some behaviour (like reading the mouse directly) needs a change inside Wine's source code. Gamey builds the Wine from source, with exactly the patches your features ask for:
- **engine** (`recipes/engines/*.yml`): where the source comes from (`base.url`, pinned with `sha256`), how to build it (`build:` steps) and what it needs installed (`needs:`).
- **patch** (`recipes/patches/*.yml`): one change to the source, pinned by hash: `source: {url or file, sha256, strip}`, which base it is for (`base:`), what it must come `after:` (those are added automatically) and what it `provides:`.
- Same patches + same engine ⇒ same **fingerprint** ⇒ the built Wine is shared by every bottle that needs it. A feature without patches never changes the engine. The recipe's patches keep its order; a bottle's own features (`gamey bottle feature add`) are taken by name, so the order in which you switched them on doesn't matter.
- Everything is pinned by hash. If a download no longer matches, Gamey stops and says so.

### Building an engine
`gamey engine build --recipe <recipe>` builds the recipe's engine from source into `<storage>/engines/`. What it does is written in the engine file (`recipes/engines/*.yml`):
- `dependencies:` – tools and libraries to prepare first, in order. `role: tool` runs while building and is installed once, shared by all engines (`gamey engine prepare` installs only these). `role: library` is linked into this engine. Source: `url` + `sha256` (+ `subtree`, the folder inside the archive), or `from_base:` to take it from the engine's own source download.
- `build:` – the steps that build Wine itself. A step is a program (`run:` + `arguments:`) or a small shell `script:`; `arch: x86_64` runs it as an Intel program under Rosetta; `cwd:` is `source` (default) or `build`.
- `environment:` – settings every bottle using this engine starts with (for example where its libraries are).
- Placeholders inside steps: `{source}` `{build}` `{prefix}` (where this dependency installs) `{deps}` `{tools}` `{install}` `{engine}` `{work}` `{home}` `{jobs}` `{sdk}`.
- A step the build has finished is not repeated. Edit a step, a patch or a dependency and Gamey redoes that one and everything after it, keeping the earlier work. `--from <step>` forces a restart from a step, `--clean` starts from nothing, and Ctrl+C stops cleanly so you can continue later.
- The finished engine appears all at once (never half-built). Full logs of every step are in `<storage>/work/<engine>/logs/`.

Build order, the compiler cache and the Game Mode app: [engines.md](engines.md).

Handy commands: `gamey recipe inspect <recipe>` (what it adds up to), `gamey engine doctor <engine>` (tools missing for the build), `gamey engine prepare <engine>` (install them into Gamey's own folder), `gamey engine build/status/clean`, `gamey patch check --recipe <recipe>` (do all patches apply?), `gamey patch workspace` / `gamey patch export` (edit a patch with git, then write it back).

## Tests: prove a feature does what it says

A test (`recipes/tests/*.yml`, `kind: test`) measures something inside a bottle and compares **arms**: ways of running,
for example "stock Wine" and "with the mouselook patch". The first arm is the baseline.

```yaml
name: Mouse input
kind: test
program: |                         # the C source text: runs in the bottle (built with the mingw compiler the first time)
  #include <windows.h>
  …
driver: |                          # the Swift source text: runs on the Mac and produces the input
  import Foundation
  …
input: { rate_hz: 1000, seconds: 3, dx: 3 }
runs: 3                            # every arm is run this many times
arms:
  - name: stock
    environment: { WINEMAC_MOUSELOOK: "" }
  - name: mouselook
    environment: { WINEMAC_MOUSELOOK: mouse-probe.exe, WINEMAC_MOUSELOOK_RAW: "0" }
  - name: mouselook-raw
    hardware: true                 # needs a real mouse; skipped by the automatic test
metrics:
  - { name: latency_p50_ms, label: Typical delay, better: lower, unit: ms }
```

Run it: `gamey test run mouse-input --bottle debug-mouse`. Reports are saved in the bottle's `tests/` folder
(`.md` to read, `.yml` for the numbers and the engine fingerprint they were measured on).

How to read a result: **Better / Worse** only appear when the middle value moves by more than 5% *and* every run of one arm
beats every run of the other. Otherwise the answer is "Same – runs overlap, not proven". That is on purpose: a number
that could be luck is not reported as a win.

Known metrics: `delivery_error_pct`, `received_ratio`, `events_per_s`, `interval_p50_ms`, `interval_p99_ms`,
`latency_p50_ms`, `latency_p95_ms`. Limits: the input is *synthetic* (macOS CGEvent), so it reaches Wine's pointer path
but not the raw hardware path of the mouselook patch; and it needs Accessibility permission for your terminal.

**Debug bottles** (`recipes/debug-*.yml`) are small recipes without a game. They build on the same recipes as the
real ones, so they use the same engine and nothing extra is built.

## Games: what people actually install

A **game** (`recipes/games/<name>.yml`, `kind: game`) is the front door. It is what the app's library shows. It only *points* at things:

```yaml
name: Overwatch 2
kind: game
description: Blizzard's team shooter. Choose where you own it.
icon: https://example.com/overwatch.png     # optional, see below
installs:                       # the first one is the default
  - name: Battle.net
    recipe: overwatch-battlenet
  - name: Steam
    recipe: overwatch-steam
```

Everything else stays where it was: **setups** (`recipes/*.yml`, how a bottle is made) and **building blocks** (features, engines, patches, runtimes, tests). You can still make a bottle straight from a setup (`gamey bottle create <name> --recipe <setup>`, or Settings › All bottles). That is meant for developers and debugging.

On the command line: `gamey games` lists games, `gamey install overwatch --via Steam` makes the bottle.

### Free games

`free: true` marks a game that costs nothing to get and play, whichever install is picked. The app shows a “Free” label (next to “Native” for Mac games and the store) and can list only free games under **Not installed**. Leave it out for games that must be bought and for demos and trials; in-game purchases don't matter.

### Work in progress

A game or setup recipe that runs but isn't finished can say so with `wip: true`, or `wip: "what is missing"`, right after `protocol:`. The CLI prints a warning (`gamey install`, `gamey start`, `gamey recipe inspect`) and the app shows a big warning on the game's page. When a game can be installed in several ways, put `wip` into the setup recipe that isn't finished: the warning then belongs to that way only. Remove the line once the setup is play-tested and locked.

### Icons

Every kind of file may have an `icon:`. Three ways to write it:

| Written as | Means |
|---|---|
| `icon: icons/overwatch.png` | a file next to your recipes (must stay inside the recipes folder) |
| `icon: https://example.com/a.png` | a link. Gamey downloads it once, in the background, and keeps a copy |
| `icon: data:image/png;base64,iVBOR…` | the picture itself, written into the file |

Add `icon_sha256: <hash>` to a link to make sure it still gives the same picture. Pictures are limited to 1 MB (png, jpeg, webp, gif; no svg yet). A game without one shows the icon inside its own program once it is installed, and Steam's library picture behind its page. Without any icon, or if it can't be loaded, Gamey shows a coloured square with the initials.

**Recipes never contain other people's files.** No game images, installers or game files go into the recipe repository, only links and checksums that tell Gamey where to get them and how to check them. That keeps recipes free of licence problems and lets anyone fork and update them.

### Check tests: "does it work here, and what is the evidence?"

A test with `type: check` doesn't compare ways of running. It asks yes/no questions about one bottle and keeps the evidence for every answer. `recipes/tests/metal.yml` is the example: is Apple's D3DMetal imported and unchanged, is it really inside the bottle's Wine and loaded in the running program, does DirectX 11 and 12 start on the GPU, does a drawn colour come back, and do the Metal developer tools work?

```yaml
name: Metal is available and usable
kind: test
type: check
program: |                       # the C source itself: runs inside the bottle
driver: |                        # the Swift source itself: runs on the Mac (optional)
checks:
  - id: d3d11_device
    level: required                # a failure here means "does not work"
  - id: dev_metal_compiler
    level: advisory                # good to know, shown as a warning, never decides the result
```

The result is one of **USABLE** (every required check passed), **NOT USABLE** (one failed) or **NOT PROVEN** (nothing failed, but something required couldn't be measured – Gamey never counts "couldn't look" as a pass). Reports are saved in `<bottle>/tests/` as `.md` and `.yml`.

A check test must be able to say no. The Metal test therefore runs the same program on plain Wine as a control, and reports `TEST INVALID` if even that works. `gamey test run metal --bottle <b> --use-base-engine` is a developer switch that runs the whole thing on a bottle without Metal; it must fail.

A feature can name the tests that prove it (`tests: [metal]`). Then `gamey bottle verify <bottle>` runs them all, and `gamey bottle create <name> --recipe <r> --verify` does it right after the bottle is made. `recipes/debug-metal.yml` is a small bottle with no game, made for exactly this.

## Recipes are self-contained

A recipe is the whole recipe. Anything we own – test programs, native libraries, small patches (`source: diff: |`) – is **text inside the YAML** (a multi-line block, `|`). Nothing lies next to the recipe and `program:`/`driver:` never point at a file (that is an error with a fix). Things from the internet are fine, but only as a `download` step with a url and a sha256 – then you can see what comes in and check it. The only other files under `recipes/` are icons and the locks Gamey writes into `recipes/locks/`.

## Also in recipes
- `registry:` – Windows registry values written when the bottle is created:
  ```yaml
  registry:
    HKCU\Software\Wine\Mac Driver:
      RetinaMode: "Y"                  # text (REG_SZ)
      SomeNumber: { dword: 2 }         # number (REG_DWORD); also { dword: 0x10 }
  ```
  A bare number (`SomeNumber: 2`) is refused – say `{ dword: 2 }` for a number or `"2"` for text, so the type is never a guess.
  The key's unnamed default value is written `"(default)": "…"` (Gamey uses `reg add … /ve`).
- `setup:` can **download** a pinned file: `- download: {url: …, sha256: …, as: Setup.exe}`, then `- install_from_file: Setup.exe` (with `arguments:`). `gamey recipe fetch <recipe>` downloads them.
- Placeholders in settings: `{bottle}`, `{prefix}`, `{mods}` and `{engine}` (folders), `{runtime:<name>}` (an
  imported runtime's folder), `{native:<name>}` (a library a feature builds) and `{game_program}` (the recipe's
  `game_program`, filled in when the recipe is read). Engine build steps have their own set (see engines.md).

## Renamed settings
Old names still get a friendly message: `includes`→`uses`, `env`→`environment`, `install`→`setup`, `id`→`name`, `type`→`kind`, `variants`→`options`, `launch.target`→`launch.program`, `launch.args`→`launch.arguments`, `scripts.post_prefix/pre_launch/post_exit`→`after_setup/before_launch/after_exit` (scripts themselves aren't supported yet).
