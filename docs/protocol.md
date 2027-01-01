# Gamey recipe protocol

The reference for what a YAML file under `recipes/` may contain. It is the contract between recipe authors and Gamey.
For a friendly walk-through with examples read [recipe-schema.md](recipe-schema.md); for layout and wording rules read
[recipe-style.md](recipe-style.md). The allowed keys in this document are the ones in `KeyHints.Allowed`
(`src/Gamey.Core/Recipes/KeyHints.cs`); if the two disagree, the code is right and this file has a bug.

**Current protocol: 2.** Files are written in the oldest protocol that can say what they need: 1, or 2 for Mac games (`platform: macos`).

## 1. Versioning

- Every file says `protocol: <whole number>` on the line after `kind:`. Gamey writes 1 into new files and locks (`KeyHints.UsualProtocol`), so older Gameys can read them.
- A file **without** `protocol:` is read as protocol 1, so old and hand-written files keep loading.
- A file with a protocol **higher** than the Gamey knows is an error: *"written for recipe protocol N; this Gamey understands up to M"*. Gamey never guesses at a format it doesn't know.
- A value that is not a whole number from 1 up is an error.
- The number is about the **format**, not about what a feature does. (`version:` on a feature or patch is the behaviour revision, see §5.)
- **When it changes:** adding an optional key, a new kind of value or a new placeholder does **not** bump it. Removing or renaming a key, changing what a key means, or making an optional key required **does**. A bump comes with a migration note below, and old names get a friendly "renamed to X" message for at least one protocol. An optional key also needs a higher protocol when an older Gamey would do the wrong thing by skipping it; then only the files that use it say the higher number.
- Locks, bottles and test reports are not versioned by this number except `kind: lock` files (they carry `protocol:` like every recipe file). `bottle.yml` and `settings.yml` are Gamey's own state, not recipes.

### Changelog

| Protocol | Date | What it is |
|---|---|---|
| 1 | 2026-12-08 | The format as it stood: kinds `recipe, feature, patch, engine, runtime, test, game, lock`; `uses` with `recipe:` / `feature:` / `runtime:`; `scope` + `version` + locks; `registry` with `{ dword: n }`; self-contained scripts and sources; `wip`; `icon`. Plain-English keys only (see §8 for the old names). |
| 2 | 2026-12-31 | Mac games: `platform: macos`, `launch.app`, scope key `platform`. Only files that use them say `protocol: 2`; an older Gamey then asks for an update instead of looking for Wine. Nothing to migrate: protocol 1 files mean what they meant. The optional `store:` came at the same time and is fine in protocol 1. |

## 2. Every file

| Key | Type | Meaning |
|---|---|---|
| `name` | text | Shown in lists. Missing is a warning. |
| `description` | text | One sentence for the player. |
| `author` | text | `Gamey` for our own files. |
| `kind` | `recipe` (default) `feature` `patch` `engine` `runtime` `test` `game` `lock` | What the file is. Anything else is an error. |
| `protocol` | whole number ≥ 1 | Format version (§1). |
| `icon`, `icon_sha256` | text | A file inside `recipes/`, an `https://` link or a `data:` URI; the hash pins a link. ≤ 1 MB, png/jpeg/webp/gif. A bad icon is a warning. |
| `wip` | `true` or text | Recipes and games only. Marks work in progress; the text says what is missing. |

Order of keys: `name, description, author, kind, protocol`, then by kind (§3–§7; the full order is in `recipe-style.md`).
Unknown keys are a **warning** with "did you mean …?" or a rename hint, never silently ignored.
Header banner, quoting and indentation rules: `recipe-style.md`. Indent with spaces.

### Placeholders (in settings, arguments and paths)
`{bottle}` `{prefix}` `{mods}` `{engine}` folders · `{runtime:<name>}` an imported runtime's folder · `{native:<name>}` a library a feature builds · `{game_program}` the recipe's `game_program`. Engine build steps have their own set (`{source} {build} {prefix} {deps} {tools} {install} {engine} {work} {home} {jobs} {sdk}`).

### Merge rules
Child beats what it `uses`; maps merge per key; scalars are replaced. `setup`, `launch.arguments` and `scripts.*` **append** (base first); other lists are replaced. Loops are errors (`a → b → a`). Using a feature twice combines its options.

## 3. Kind `recipe` (a setup)

| Key | Type / allowed values | Meaning |
|---|---|---|
| `platform` | `windows` (default) `macos` | What the game runs on: Windows in Wine, or macOS itself. `macos` needs `protocol: 2` (§3a). |
| `store` | `{ name, app_id }` (§3a) | Where the game comes from. |
| `engine` | file name in `recipes/engines/` | The Wine Gamey builds and runs with. |
| `game_program` | bare `*.exe` name (no slashes) | The game's program; features use `{game_program}`. |
| `game_engine` | text or list (`unity`, `unreal`, `source2`, …) | What the game is made with. Only compared against feature scopes. |
| `graphics_api` | `dx9 dx10 dx11 dx12 vulkan opengl`, or a list | What it draws with here. Only compared against scopes. |
| `uses` | list (§9) | What it builds on. |
| `wine` | mapping (§9) | The bottle's Wine. |
| `shader_warmup` | mapping: `extractor` (default `animestudio`), `game`, `data` (relative, no `..`), `blocks`, `version` (list of globs), `jobs`, `tiers` (`learned` / `common`) | Pipeline warm-up; needs the `shader-warmup` feature. |
| `environment` | map name → quoted text | Passed to the game. |
| `dll_overrides` | map name → `native` `builtin` `native then builtin` `builtin then native` `disabled` | |
| `registry` | map key path → map value → text or `{ dword: n }` | Written when the bottle is made. A bare number is an error. |
| `setup` | list of steps (§9) | Done when the bottle is created. |
| `launch` | `program` (Windows) or `app` (macOS), `arguments` | What Play starts. |
| `scripts` | `after_setup`, `before_launch`, `after_exit` | **Reserved: any use is an error** until script execution exists. |

## 3a. Platform and store

`platform` says what the game runs on, `store` where it comes from. Together they are exact:

| `platform` | `store.name` | Meaning | `app_id` | This Gamey installs it |
|---|---|---|---|---|
| `windows` | `steam` | the shared Windows Steam in Wine | the Steam number, required | yes |
| `macos` | `steam` | Steam for Mac | the Steam number, required | yes: Steam asks, the person clicks Install |
| `macos` | `app-store` | the Mac App Store | the number in the store address, required | yes: opens the page, the person clicks Get |
| `windows` | `battlenet`, `hoyoplay`, `gryphlink` | that launcher in Wine | none | yes |
| `macos` | `battlenet` | Battle.net for Mac | none | not yet |
| `windows` / `macos` | `website` | the maker's own download | none | Windows only |

- The stores are the rows of `Stores.All` (`src/Gamey.Core/Recipes/Stores.cs`). A new launcher starts with a row there; checks and editor follow. Names are the ones `scope: launcher:` uses.
- `store` is optional. Without it, Steam is recognised by the `steam-client` feature and `-applaunch <id>`, as before.
- `store` describes; it brings no feature. A Windows Steam recipe still uses `steam-client` and starts Steam with `-applaunch`. If the two numbers differ, that is a warning.
- **`platform: macos`** needs `launch.app`: the app's bundle id (`com.example.game`). Games with `store: steam` leave it out: Gamey finds them by `app_id` in Steam's library, because many still have the placeholder id of their game engine. With it, `launch.app` picks one app when a game has several. Errors there, because they belong to Wine: `engine`, `game_program`, `wine`, `registry`, `dll_overrides`, `files`, `processes`, `shader_warmup`, `setup`, `launch.program`, runtimes and `DYLD_…` settings (Gamey loads nothing into a Mac app). `environment` and `launch.arguments` work.
- A Mac game's bottle holds only settings and logs. The app belongs to its store: Gamey never changes it, and Stop asks it to quit. Removing the game leaves the app alone, unless the person ticks the box that moves it to the Trash (for Steam games: that has Steam uninstall it).

## 4. Kind `feature`

A feature may use every recipe body key (`uses`, `wine`, `environment`, `dll_overrides`, `registry`, `setup`, `launch`) and adds:

| Key | Type | Meaning |
|---|---|---|
| `version` | `major.minor`, a whole number means `N.0` (**required**) | Behaviour revision. Minor: compatible change; major: may break games using it. Wording changes don't count. |
| `extends` | `<feature> [range]` | A base feature applied first (features only). |
| `scope` | `generic`, or mapping (§5) (**required** by style tests) | What the fix is for. |
| `needs_engine` | list of text | Abilities the Wine must have. |
| `swaps_engine` | `{ <engine>: <engine> }` | Takes a variant of the recipe's engine (e.g. one with SDL2) in bottles that use the feature. |
| `conflicts` | list of feature names | Can't be combined. |
| `patches` | list of `- patch: <name>` | Wine source patches; make Gamey build a special engine. |
| `tests` | list of test names | Check tests that prove it (`gamey bottle verify`). |
| `native` | list of `{ name, arch, source, language?, output? }` | Mac library as C source. `name` = `^[a-z0-9][a-z0-9-]{0,39}$`, `arch` = `x86_64` or `arm64`. Use as `{native:<name>}`. |
| `wine_dlls` | list of `{ name, from, unix? }` | Wine DLLs under another name. `name` ends in `.dll .exe .drv .sys`. |
| `options` | map name → `{ description, scope?, environment?, dll_overrides?, registry?, launch? }` | Switchable behaviour worth keeping. |
| `debug` | map tag → `{ description (required), kind: log \| flag (default log), environment?, dll_overrides?, launch? }` | Logging/comparison switches, off by default. |

`description` of a log tag starts with "Logs/Records/Saves"; of a flag with "For one run,". A tag never repeats an option.

## 5. `scope`

`scope: generic`, or a mapping with any of: `platform` (`windows` `macos`), `game` (list of program names), `game_engine`, `graphics_api` (one or list), `sync` (`msync` `esync` `none`), `launcher`, `anticheat`, `protection`.
Compared with the recipe: `game` ↔ `game_program`, `game_engine`, `graphics_api`, `sync` ↔ `wine.sync`. The last three are descriptive only. A mismatch is a **warning**, except for `platform`: a feature for the other platform is an **error**. A feature that names no platform is for Windows games, `scope: generic` too; one for Mac apps says `platform: macos` (or both) and `protocol: 2`. A key the recipe doesn't state is never compared. Options may carry their own `scope`.

## 6. Kind `patch`, `engine`, `runtime`

**patch** (`recipes/patches/`): `version` (required), `scope`, `target` (default `wine`), `base` (**required**: which engine base), `license` (missing = warning), `source`, `after` (patches that must come first, added automatically), `provides`.
`source` has exactly one of `url` · `file` · `diff: |` (text in the YAML), plus `sha256` (**required**, 64 hex; for `diff` it must match the text) and `strip` (default 1, ≥ 0).

**engine** (`recipes/engines/`): `base` (`id`, `url`, `sha256`, `subtree`), `architecture` (`x86_64` default / `arm64`), `needs` (tools to install), `dependencies`, `build`, `environment`, `provides`.
- dependency: `name`, `role` (`tool` / `library`), exactly one of `url` (+ `sha256`, `subtree`) or `from_base`, `steps`.
- build step: `name`, exactly one of `run` (+ `arguments`) or `script`, `environment`, `arch` (`x86_64` or empty), `cwd` (`source` default / `build`).

**runtime** (`recipes/runtimes/`): `license_notice`, `versions` map. Each version: `download` (`type` `login` / `manual`, `url`, `file`, `volume_name`, `steps`, `sha256`), `open` (nested disk images), `copy` (`from`, `to`), `into` (`engine` or default), `options` map (`description`, `dlls`, `environment`). Programs we may not ship are only pointed at, with a checksum.

## 7. Kind `test`, `game`, `lock`

**test** (`recipes/tests/`): `program: |` (C source in the YAML), `driver: |` (Swift, optional), `libraries`, and either
- compare (default): `input` (`rate_hz`, `seconds`, `dx`, `dy`), `runs`, `arms` (`name`, `description`, `environment`, `hardware`; first is the baseline), `metrics` (`name`, `label`, `better` `lower|higher`, `unit`);
- `type: check`: `checks` list of `{ id, level: required | advisory }`. Result: USABLE / NOT USABLE / NOT PROVEN.

`program:`/`driver:` pointing at a file is an error: sources are text in the YAML.

**game** (`recipes/games/`): `installs` list of `{ name, recipe, description? }` (first is the default; the recipe must exist and be `kind: recipe`), plus `icon`, `wip` and `free` (`true`: costs nothing to get and play in every install listed; in-game purchases don't count, a demo or trial isn't free; left out means it has to be bought or isn't known). A game only points at setups.

**lock** (`recipes/locks/`, written by `gamey recipe lock` and `gamey recipe bump`, never by hand; it decides which feature versions the setup gets): `recipe`, `tested` (date), `note`, `engine` (`"<id> <hash8>"`), `runtimes`, `features`, `patches` (lists of `feature:` / `patch:` items with `version`, `hash` (12 hex digits of what it does) and `options`, like `uses`). `protocol`, `name`, `author`, `kind`, `icon*`, `version`, `scope`, `debug` and `options` do **not** change a feature's hash.

## 8. Reserved and renamed

| Old | Now |
|---|---|
| `includes` | `uses` |
| `env` | `environment` |
| `install` (top level) | `setup` |
| `id` | `name` |
| `type` (top level) | `kind` |
| `variants` | `options` |
| `uses.provider` | `uses.runtime` |
| `wine.arch` | `wine.architecture` |
| `launch.target` / `launch.args` | `launch.program` / `launch.arguments` |
| `scripts.post_prefix` / `pre_launch` / `post_exit` | `after_setup` / `before_launch` / `after_exit` |
| runtime version `source` / `extract` | `download` / `copy` |

Setup steps `install:` and `run:` and top-level `scripts` are reserved and reported as errors. Typed files (patch, engine, game, test, runtime) tolerate unknown keys when loaded for running; the resolver still warns about them in Studio and `recipe inspect`.

## 9. Shapes used in several places

- `uses` item: `recipe: <file>` · `feature: <name>` (+ `options: [..]`, optional `version` range: see below) · `runtime: <name>` (+ `version`, `options`). One of the three per item.
- Feature versions are `major.minor` (a whole number `N` means `N.0`): a minor step is a compatible fix or addition, a major step may break a game that uses it. A `uses` item asks for a range, npm style: `version: ^1` (any 1.x), `^1.2` (1.2 or a newer 1.x), `1.2` (exactly), or no `version` (the newest). Gamey picks the highest file that fits: the current `features/<name>.yml` or an older variant kept as `features/<name>@<version>.yml`. If an update breaks a game, pin the last good version and keep that file. A setup uses one version of a feature; asks that no single version fits are an error.
- A feature can `extends: <base> [range]` (e.g. `extends: d3dmetal-pso-fix ^1`): the base is applied first, then the file's own settings, options and patches on top.
- `wine`: `version`, `sync` (`msync` `esync` `none`), `architecture` (`64-bit` `32-bit`), `windows_version` (`Windows 11` `10` `8.1` `8` `7` `XP`), `program`.
- `setup` step: `download: { url, sha256 (64 hex), as (plain file name) }` · `install_from_file: <file>` (+ `arguments`).
- `launch`: `program` (Windows path) or, for `platform: macos`, `app` (bundle id); `arguments`.

## 10. Writing a protocol change

1. Change `KeyHints` (and the typed parsers if any) and this file together.
2. If it is breaking, raise `KeyHints.CurrentProtocol` (and `UsualProtocol` when every new file needs it), add a changelog row and the old-name hint in `KeyHints.Renamed`.
3. Update `RecipeStyleTests` order lists, run `dotnet test`, relock only if a hash input really changed.
4. Editor support follows by itself: the VS Code extension (`vscode-gamey/`) gets its keys, help texts and checks from
   `KeyHints` and the resolver through `gamey lsp`. Only a new **kind of value** (a new list of choices, a new
   placeholder, a new code block like `script: |`) needs a line in `src/Gamey.Core/Language/` (and, for a code block,
   in `vscode-gamey/syntaxes/gamey-embedded.json`).
