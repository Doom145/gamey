# Setting up another game

The Overwatch 2, Arknights: Endfield and Petit Planet recipes are built from shared parts, and most of them carry over. This is the
path from nothing to a tested bottle. Follow [recipe-style.md](recipe-style.md) for every file you write.

## 1. A setup recipe

`recipes/<game>-<launcher>.yml`. Start from `overwatch-base.yml` (the parts every Overwatch bottle shares) plus
`overwatch-battlenet.yml` (the launcher), or run **Gamey: New recipe file…** in VS Code with the [Gamey extension](../vscode-gamey/README.md).

```yaml
# ─────────────────────────────────────────────────────────────
#  My Game – via Steam
#  D3DMetal graphics, raw mouse input and Game Mode for My Game.
#  Use:  gamey bottle create <name> --recipe mygame-steam
# ─────────────────────────────────────────────────────────────
name: My Game (Steam)
description: My Game installed and started through Steam.
author: You
kind: recipe

engine: cx-wine-26.3
game_program: MyGame.exe          # the game's own .exe – features use it as {game_program}
game_engine: unity                # optional: lets Gamey flag features made for something else
graphics_api: dx11

wine:
  sync: msync
  architecture: 64-bit
  windows_version: Windows 10

uses:
  - feature: metal
  - feature: rosetta-compat
  - feature: raw-mouse
  - feature: game-mode
  - feature: smooth-registry-save
  - feature: object-directory-fix

launch:
  program: C:\Program Files (x86)\Steam\steam.exe
  arguments:
    - -applaunch
    - "12345"
```

`game_program` is the one game-specific line the generic features need. Without it, a recipe that uses `game-mode` or
`raw-mouse` gets an error that says so.

## 2. Which features, and why

Start with the list for your game: it shows every feature's scope and whether it fits.
```sh
gamey recipe inspect mygame-steam --fits
```
```
  ● raw-mouse                v1   generic
  ○ msync-fixes              v1   sync msync
  ✕ tenprotect-compat        v1   game Endfield.exe, EM-Win64-Shipping.exe · protection tpshell
      it acts on Endfield.exe, EM-Win64-Shipping.exe, and this recipe's game is MyGame.exe
```
`●` used, `○` fits, `✕` made for something else (using it gives a warning). By scope:

| Fits | Features |
|---|---|
| any game (`generic`) | `rosetta-compat`, `game-mode`, `raw-mouse`, `precise-mouse`, `smooth-registry-save`, `object-directory-fix`, `retina`, `macos-tts`, `metalfx-dlss`, `blur-behind-windows`, `diagnostics`, `game-arguments`, `command-q`, `gamepad` |
| Unity on DirectX 12 | `unity-d3d12` |
| any game on msync | `msync-fixes` |
| DirectX 11 / 12 | `metal`, `d3dmetal-pso-fix` (options: `fix`, `no-aliasing`, `timestamps` DX12; `frame-latency` both) |
| DirectX 11 | `shader-warmup` (alone: what play recorded; Unity games also their whole shader set) |
| DirectX 9 | `mtld3d` + `metal-d3d-host` (DirectX 9 straight to Metal, Apple silicon only; what TrackMania uses), or `dxvk` (DXVK on MoltenVK; needs an engine with `vulkan`: `wine-12.0-rc1-arm64`; drew TrackMania black) |
| 32-bit x86 games on Apple silicon Wine | `x86-emulator` (FEX-Emu; engine `wine-12.0-rc1-arm64`) |
| one launcher | `battlenet-client`, `battlenet-dpi`, `battlenet-services`, `gryphlink-dpi`, `hoyoplay-client`, `hoyoplay-dpi`, `steam-dpi` |
| one anti-cheat | `ace-anticheat` (Tencent ACE) |
| one game | `tenprotect-compat` (its gate patch names Endfield's programs; another tpshell game needs a new patch version with its name) |

| Feature | What it gives | Reuse for |
|---|---|---|
| `metal` | Apple's D3DMetal for DirectX 11/12 (`hud` option: Metal overlay) | any DirectX 11/12 game |
| `rosetta-compat` | AVX under Rosetta, Windows copy-on-write memory | every game (settings only) |
| `raw-mouse` | raw mouse motion for aiming (`input-stats` debug tag) | games with mouse look |
| `precise-mouse` | Recall's precise timing on top of raw-mouse; options `faster-keys`, `high-precision` | try per bottle first |
| `game-mode` | macOS Game Mode via an app bundle, fewer Rosetta freezes | every game |
| `smooth-registry-save`, `object-directory-fix` | no 30 s pauses; a Wine argument fix | every game |
| `retina` | Wine's Retina mode | Macs with a Retina main display |
| `battlenet-client`, `battlenet-dpi`, `battlenet-services` | Battle.net draws, is readable, shows Play instead of Update | Blizzard games |
| `metalfx-dlss` | DLSS calls run on MetalFX (`nvidia` option: look like NVIDIA) | games with DLSS, per bottle |
| `macos-tts` | text read aloud through Windows SAPI uses the Mac's voices (`english` option: US English by default) | games with text-to-speech |
| `d3dmetal-pso-fix` | repairs for D3DMetal: DX12 `fix`, `no-aliasing`, `timestamps`; DX11/12 `frame-latency` (black window before the first frame) | when a game draws wrongly or never shows a frame |
| `diagnostics` | Wine log channels as debug tags | troubleshooting |
| `ace-anticheat` | the kernel functions, `lsass.exe`, timing and Rosetta fault handling Tencent's ACE drivers need (`ace-log` debug tag) | games with ACE (Endfield, …) |
| `tenprotect-compat` | int3 dispatcher stubs for the TenProtect/VMProtect shell; limited to the programs named in the patch | Endfield (add a name to the patch for others) |
| `msync-fixes` | msync wait-for-all rollback, wineserver doesn't grow | any game on `sync: msync` (found with Endfield's Unity job threads) |
| `blur-behind-windows` | rounded, see-through launcher windows without a black frame | launchers like GRYPHLINK |
| `shader-warmup` | builds recorded pipelines before the game starts | DirectX 11 games |
| `command-q` | ⌘Q quits the game or launcher in front (Wine's own is ⌘⌥Q), also a launcher that would rather stay in the tray (it still gets the "session ends" message to save first); every game recipe carries it **off**, a bottle switches it on (`--option on`, `not-in-game` for shooters) or the Bottles tab's switch | every game |
| `gamepad` | the engine with SDL2: the game sees any controller as an Xbox controller ([controller.md](controller.md)) | switched on per bottle, also with the "Controller" switch in the app |
| `game-arguments` | Wine adds arguments to a program by name while it starts (`WINE_APPEND_ARGS_<name>="Game.exe= -arg"`, one variable per feature) | games their own launcher starts, so `launch.arguments` never reach them |
| `hoyoplay-client`, `hoyoplay-dpi` | HoYoPlay draws on the CPU (its window is empty otherwise) and is readable on Retina | HoYoverse games |
| `steam-client` | one Steam for every Steam game: its files, your login and the downloaded games live once under `<Home>/shared/steam` (the per-user folder under `shared/steam-appdata`); each bottle links them in and keeps its own prefix. Steam's window draws on the CPU (black otherwise); only one Steam bottle runs at a time | every game you own on Steam |
| `steam-dpi` | Steam, its overlay and its helper windows get 200% scaling so they are readable with `retina`; the game keeps full resolution | Steam games, together with `retina` |
| `unity-d3d12` | the Unity game starts with DirectX 12 (`-force-d3d12 -use-d3d12`, through `game-arguments`) | Unity games with a D3D12 renderer (Petit Planet, HoYoverse games) |

Features with patches (`raw-mouse`, `game-mode`, `battlenet-*`, `precise-mouse`, …) need an engine build; Gamey
works out which one and shares it between bottles with the same patches.

## 3. Make, build, start

```sh
gamey recipe inspect mygame-steam            # what it adds up to, and any problems
gamey engine build --recipe mygame-steam     # ~6 min with the compiler cache, 20+ the first time
gamey bottle create mygame --recipe mygame-steam --verify
gamey start mygame
```

## 4. Tune one bottle without touching the recipe

```sh
gamey bottle feature add mygame command-q --option on   # ⌘Q quits (add --option not-in-game for a shooter)
gamey bottle feature add mygame precise-mouse          # this bottle only (then: gamey engine build --bottle mygame)
gamey start mygame --try precise-mouse:faster-keys     # an option for one run
gamey start mygame --try metal:hud                     # the frame rate display (in the app: "Performance display")
gamey start mygame --debug input-stats                 # logging for one run
gamey bottle debug on mygame input-stats               # keep a debug tag on
```

When a per-bottle feature has proven itself for every bottle of the game, move it into the recipe's `uses`.

When the game works: `gamey recipe lock mygame-steam --note "what you tested"`, and add the game to `recipes/games/`.
From then on a change to a shared feature tells you that this game needs testing again.

## 5. Something the game needs that no feature has

Write a feature (`recipes/features/<name>.yml`) rather than putting settings straight into the recipe, as soon as
another game could use it. Give it `version: 1` and an honest `scope:`. If an existing feature almost fits, add an
option instead of changing what it does for the games that use it now. Settings go under `environment`/`registry`, choices under `options`, logging and
comparisons under `debug`. Wine source changes are a patch (`recipes/patches/<name>.yml`, pinned by sha256) that the
feature lists under `patches:`. See [recipe-schema.md](recipe-schema.md) for every key.

## 6. Smooth first appearances (DirectX 11 games)

If the game stutters when something new appears, add `- feature: shader-warmup`. Gamey then records what the game draws
and builds those pipelines before the next start. Unity games can also add a `shader_warmup:` block, so that the
game's whole shader set is built and not just what was played. See [shader-warmup.md](shader-warmup.md).

## 7. A game that is a Mac app

Nothing above applies: there is no Wine, engine or prefix. The recipe says so with `platform: macos`, names the store and
the app's bundle id, and uses only features whose scope says `platform: macos`. Example: `wuthering-waves-appstore.yml`.

```yaml
kind: recipe
protocol: 2                       # needed for platform: macos

platform: macos
store:
  name: app-store
  app_id: "6475033368"            # the number in the App Store address

uses:
  - feature: metal-native         # Metal HUD (option hud) and Metal validation (debug tag)

launch:
  app: com.kurogame.wutheringwaves.global
```

The bundle id of an installed app: `mdls -name kMDItemCFBundleIdentifier /Applications/<Game>.app`. Then:

```sh
gamey install <game>              # makes the bottle (settings and logs only)
gamey store <bottle>              # opens the App Store page (or Steam); click Get (Install) there
gamey start <bottle> --try metal-native:hud
```

A game from Steam for Mac needs no `launch:`, its Steam number is enough (example: `helltaker-steam-mac.yml`):

```yaml
platform: macos
store:
  name: steam
  app_id: "1289310"
```

Gamey starts it directly, not through Steam, so that the Metal settings reach the game, and opens Steam first when it is closed.

Gamey can't install from the App Store by itself; it opens the page and notices when the app is complete. Such games are
installed on the Mac's own disk, often much larger than the store says (Wuthering Waves: 3.4 GB in the store, 23 GB installed).
