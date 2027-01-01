# Gamey for VS Code

A **side bar** with your Windows and Mac games and their bottles (like the CLI, as a menu), and help for writing Gamey recipes, the YAML files under `recipes/`. You don't need to be a programmer:
most setups only combine features that already exist, and the editor tells you which ones there are and what they do.

## The side bar

Click the gamepad in the activity bar (left edge). Three lists:

- **Games**: every game in `recipes/games/`, installed or not, and where you can get it (Steam, Battle.net …).
  **Native** marks games with a Mac version, which runs without Wine; **Free** marks free games; **⚠ WIP** marks setups that
  aren't finished, with the reason in the tooltip.
  ▶ plays an installed one, ⬇ installs it (`gamey install <game> --via <where>`), ■ stops it while it runs.
  A Mac game comes from the App Store or Steam for Mac: Gamey opens it there, and the game turns ready when the download is done.
  Each setup also says whether it is play-tested as it is now (✓ play-tested, ⚠ changed since tested, ⚠ bumped, not
  locked); the tooltip lists what changed since the play-test (`gamey recipe status`).
- **Bottles**: every bottle with its state: ● running, ✓ ready, needs its engine built, needs Apple's D3DMetal, failed.
  ▶ / ■ start and stop it. Open a bottle for:
  - **Programs**: what can be started (the recipe's own ★, installed programs, pinned ones). Click one to start it;
    right-click to pin it as a start entry.
  - **Features**: what the bottle uses (click opens the feature's file); **+** adds one for this bottle only.
  - **Debug tags**: tick a box to switch logging or a comparison switch on for this bottle (`gamey bottle debug on/off`).

  Right-click a bottle for the rest: refresh from its recipe (keeps installed games), set up Wine, run its setup
  steps, build its engine, verify, shader warm-up, open its recipe, folder or a log, recreate, delete.
  A Mac game only shows what makes sense without Wine. Deleting it asks whether the game itself should go too.
- **Tools**: **Steam for Windows games** (one Steam for all of them) with the games it has downloaded; its button opens
  Steam itself, without a game (store, downloads, log in), in the bottle Steam already runs in or the one used last
  (`gamey steam open`). The same button sits at the top of Games. **Steam for Mac** is your own Steam, with
  its own games (`gamey steam open --mac`). Then where Gamey keeps everything, the engines your bottles use and whether they are built, installing the
  build tools, getting Apple's D3DMetal, updating recipes, **Play-test status** (how many setups need playing after a
  shared change; opens `gamey recipe status`), the D3DMetal log.

Long actions (install, engine build, starting with a shader warm-up …) run in the terminal panel, where you see the
progress and can stop them with Ctrl+C. Building an engine or warming up shaders asks first when a game is running,
because it uses every core. The list updates itself: when a bottle changes, and every few seconds while the side bar
is open, so a game you start or quit shows up as running or not.

## Writing recipes

- **Completion with explanations.** Press `Ctrl+Space` anywhere. You get the keys that are allowed at that spot, the
  choices for a value (`sync: msync`, `windows_version: Windows 10`, …), every feature after `- feature:`, and the options
  of *that* feature under `options:`. Each entry says what it does in plain words.
- **Descriptions at the end of the line.** After `- feature: raw-mouse` you see what raw-mouse does, and after `- hud`
  under a feature's options you see what the option does. Hover over a name for the full card: version, what it is for,
  its options and debug tags, and which setups use it.
- **Links to other files stand out.** A name that points at another file is underlined and coloured by what it is:
  features teal, recipes blue, patches orange, runtimes and engines purple, tests yellow. A name with no file behind it
  is red. Cmd+click opens it. The colours are a default of `editor.semanticTokenColorCustomizations`; change them
  there (token types `gameyFeature`, `gameyRecipe`, `gameyPatch`, `gameyRuntime`, `gameyEngine`, `gameyTest`).
- **Feature versions.** Under `- feature: fx`, `version:` completes the ranges (`^1`: the newest 1.x) and every version
  there is a file for. The end of the `- feature:` line shows the version the setup gets: `1.0 locked` when its lock
  names it, `1.2 (^1.0)` from the range, and `, 2.0 available` when a newer one exists. Hover over the feature for every
  version, its file (older ones are `features/<name>@<version>.yml`) and which setups are locked on it; hover over the
  range for what it means and what it picks. `extends: fx ^1` completes, links and counts as a use the same way.
- **Go to it.** `F12` (or Cmd+click) on a feature, recipe, patch, runtime, engine or test name opens its file; for a
  feature, the file of the version that line gets.
  `Shift+F12` lists where something is used.
- **Gamey's own checks while you type.** The same diagnostics as `gamey recipe inspect`: unknown or
  renamed keys (with a one-click fix), features that may not fit this game, missing `game_program`, locks that need a
  new play-test, a patch whose sha256 no longer matches (one click pins the new one), a `protocol:` newer than your Gamey.
- **The code inside recipes.** Native libraries (`source: |`, C), test programs (`program: |`, C) and drivers
  (`driver: |`, Swift), engine build steps (`script: |`, shell) and patches (`diff: |`) are coloured in their own
  language. A moment after you stop typing they are **compiled** (never run) and errors appear on the right line:
  - C for the Mac: Xcode's `clang -fsyntax-only`
  - C for Windows: the mingw compiler from `gamey engine prepare`
  - Swift: `swiftc -typecheck`
  - shell: `bash -n`, plus `shellcheck` if it is installed
  - patches: every hunk's line counts
- **Edit code in its own tab.** Above every code block there is a button: *✎ Edit as C (Mac library)*, *C (Windows
  program)*, *Swift* or *shell script*. It opens the code as a real file beside the recipe, without the YAML
  indentation and with full language support (the C/C++ extension gets Gamey's compiler settings: the macOS SDK for
  Mac libraries, mingw's headers for Windows programs). **Every save puts it back into the recipe**, at the right
  indentation; the status bar says which recipe the tab saves into. The copies live in `.gamey-edit/` (not in git);
  the recipe stays the original. Saving the recipe itself refreshes copies you haven't changed.
- **Edit a patch as source, not as a diff.** Above a patch's `diff: |` the button *✎ Edit the change in the Wine
  source* unpacks the engine's source once (about 10 s; `gamey patch edit`), applies the patches it comes after and
  this one, and opens each changed file side by side: before on the left, with the patch on the right. Edit the right
  side; every save turns it back into the diff inside the patch and pins its new sha256 (`gamey patch save`). Saving
  without a change leaves the patch byte for byte as it was. Afterwards raise the patch's `version:` if what it does
  changed, and rebuild the engine.
- **Placeholders** like `{bottle}`, `{engine}`, `{native:d3dm-pso-shim}` or `{game_program}` are highlighted and
  completed after `{`; engine build steps get their own set (`{source}`, `{prefix}`, `{jobs}` …).
- **A new file in two steps.** *Gamey: New recipe file…* (also in the Explorer's right-click menu on the recipes
  folder) asks what you want to make and its name, then offers a complete template; for a setup recipe there is one for
  Windows games, one for Mac games from Steam and one for Mac games from the App Store. In any empty `.yml` under
  `recipes/`, the first suggestion is that template.
- **Commands** (Cmd+Shift+P, "Gamey"): *Inspect recipe* (what the open setup adds up to), *Which features fit this game*,
  *Open the recipe protocol*, *Restart the language server*.

## Install

```sh
cd vscode-gamey
npm install
npm run package                                   # → gamey-recipes.vsix
code --install-extension gamey-recipes.vsix
```

The extension starts `gamey lsp`, the language server inside Gamey's command line. It looks for `gamey` in this
order: the `gamey.cliPath` setting, a build in the open workspace (`dotnet build src/Gamey.Cli`), `/Applications/Gamey.app`,
`gamey` on the PATH. After changing Gamey's C# code, rebuild it and run *Gamey: Restart the language server*.

## Settings

| Setting | Default | |
|---|---|---|
| `gamey.cliPath` | empty | The `gamey` program, if it isn't found by itself |
| `gamey.checkCode` | on | Compile the code inside recipes and show its errors |
| `gamey.showDescriptions` | on | Descriptions at the end of `- feature:` and option lines |

The extension also switches on suggestions inside YAML values and inlay hints for YAML files (`configurationDefaults`).

## How it is built

All knowledge of the format lives in Gamey itself (`src/Gamey.Core/Language/`), built on `KeyHints` and
`RecipeResolver`, so the editor never disagrees with Gamey. This folder only holds the VS Code client, the TextMate
injection grammars for the embedded code and placeholders, and the commands. The protocol it follows is
`docs/protocol.md` in the Gamey repository.
