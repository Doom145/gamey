# Recipe style

Every file under `recipes/` looks the same, so any of them can be copied as the start of a new one. The rules are
checked by `tests/Gamey.Core.Tests/RecipeStyleTests.cs` (`dotnet test`); the VS Code extension and
`gamey recipe inspect` check that the content is right.

## 1. Header: a short banner

```yaml
# ─────────────────────────────────────────────────────────────
#  Raw mouse input
#  Needs the mouselook patch (patches/wine-mouselook.yml), so Gamey builds a special engine.
# ─────────────────────────────────────────────────────────────
```

- First line is the rule, then the **title**, then **what it is and what it needs** (1–3 lines). A `Use:` line only when the usage isn't obvious from the file name
  (options, a companion feature, a command). Don't repeat `description:`, the file name or how the format works.
- At most 12 lines including both rules. Background, measurements and history go into `docs/`
  (example: `docs/d3dmetal-pso-fix.md`), not into the header.
- Patches have no title line of their own; they say what they change, which files they touch, and where they come from:

```yaml
# ─────────────────────────────────────────────────────────────
#  Services keep their security descriptor; forward-slash program paths are kept.
#  Touches: dlls/sechost/service.c, programs/services/rpc.c
#  From Recall (AsherJN).
# ─────────────────────────────────────────────────────────────
```

A game's banner is only its title:

```yaml
# ─────────────────────────────────────────────────────────────
#  Arknights: Endfield
# ─────────────────────────────────────────────────────────────
```

Comments further down are for what the editor can't tell you: why a value is set or left out, an order that
matters, a workaround and its cause. Don't repeat what a line or the extension's hover already says
(`sync: msync # fastest way…`, `- hud # shows the overlay`), and don't explain the format.

## 2. Keys in a fixed order

`name`, `description`, `author`, `kind`, `protocol` always come first, then by kind:

| Kind | Order after the first four |
|---|---|
| recipe | `wip`, `icon`, `platform`, `store`, `engine`, `game_program`, `game_engine`, `graphics_api`, `wine`, `uses`, `shader_warmup`, `environment`, `registry`, `dll_overrides`, `setup`, `launch` |
| feature | `version`, `scope`, `icon`, `uses`, `needs_engine`, `swaps_engine`, `conflicts`, `patches`, `native`, `wine_dlls`, `wine`, `environment`, `registry`, `dll_overrides`, `setup`, `launch`, `tests`, `options`, `debug` |
| patch | `version`, `scope`, `target`, `base`, `license`, `source`, `after`, `provides` |
| game | `wip`, `free`, `icon`, `installs` |
| lock | written by `gamey recipe lock`: `recipe`, `tested`, `note`, `engine`, `runtimes`, `features`, `patches` |

Engines and tests follow the order of their build and their test (sources and programs come last).

## 3. Words

- `name`: what it is, in a few words. A patch's name describes the change ("Mac driver: raw mouse motion"), not the
  feature that uses it.
- `description`: **one sentence** about what it does for the player. Details belong in the header.
- `author`: `Gamey` for our own files; the original author for taken-over work (`AsherJN (Recall project)`).
- Option descriptions say what changes and name the variable in parentheses:
  `Switches off AppKit's display-synced event loop (WINEMAC_APPKIT_UPDATE_CYCLE=0), so …`
- Debug tag descriptions start with **"Logs …"** (or "Records …", "Saves …") for `kind: log`, and with
  **"For one run, …"** for `kind: flag`.
- Names of features, options, debug tags and patches are `kebab-case`.
- Name and describe a fix by **what it does**, not by the game it was found in. Name the game as an example
  ("found with Endfield") or, if the fix really only works for that game, in its `scope` and its description
  ("acts only on Endfield.exe").

## 3a. Version and scope

- Every feature and patch has `version: 1` and a `scope:` (checked by `RecipeStyleTests`).
- Raise `version` when what it does changes (settings, source, patch content, an option's settings). Not for words.
- `scope: generic` only when it really works for any game. Otherwise name the game program, game engine, DirectX
  version, sync mode, launcher, anti-cheat or protection it depends on. Options that only work with one DirectX get
  their own `scope`.
- After play-testing a setup: `gamey recipe lock <setup> --note "…"`. Commit the lock with the change.
- After changing something shared: `gamey recipe status` lists the setups that need a play-test (and what changed for each).

## 4. Values

- Environment values are **always quoted strings**: `"1"`, `"precise"`, `"{bottle}/logs/input"`.
  Double quotes, except Windows paths, which use single quotes so backslashes stay as they are:
  `WINE_D3DKMT_DRIVERSTORE: 'C:\windows\system32'`.
- A description that contains `: ` needs double quotes (YAML would read it as a key otherwise).
- Lists are written as blocks, one item per line (`- hud`), not `[hud]`.
- Game-specific values never go into generic features: the recipe says `game_program: Overwatch.exe` once and features
  write `"{game_program}"`.

## 5. Options, debug tags, `--try`

- **Option**: a behaviour worth keeping. The only place a behaviour is defined.
- **Debug tag**: logging, or a comparison that is *not* an option (a switch-off like `game-mode-off`, an old variant
  like `variant-legacy`). A tag never repeats an option.
- **`--try feature:option`** tries an option for one run; `--try -feature:option` leaves one out.

## A complete feature

```yaml
# ─────────────────────────────────────────────────────────────
#  macOS Game Mode
#  Starts the recipe's game_program from an app bundle Gamey makes in the engine,
#  so macOS turns Game Mode on. Needs  game_program:  in the recipe.
#  Use:  - feature: game-mode
# ─────────────────────────────────────────────────────────────
name: macOS Game Mode
description: Starts the game from an app bundle so macOS turns Game Mode on, and removes long freezes under Rosetta.
author: Gamey
kind: feature
version: 1
scope: generic

patches:
  - patch: wine-ntdll-syscall-log

environment:
  WINE_GAME_MODE: "{game_program}"

debug:
  game-mode-off:
    description: For one run, starts the game without macOS Game Mode (WINE_GAME_MODE empty), to compare input.
    kind: flag
    environment:
      WINE_GAME_MODE: ""
```
