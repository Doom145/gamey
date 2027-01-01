namespace Gamey.Cli.Help;

/// <summary>Every command with its help. A new command goes here too; a test checks that its options and an example are described.</summary>
internal static class HelpCatalog
{
    private static readonly (string, string) Json = ("--json", "print it as JSON, for other programs");
    private static readonly (string, string) Debug = ("--debug <tag,…>", "debug tags for this run only (see: gamey debug list <bottle>)");
    private static readonly (string, string) Try = ("--try <feature:option,…>", "a feature's option for this run only; -feature:option switches one off");
    private static readonly (string, string) Env = ("--env <NAME=value>", "an environment variable for the program; can be given more than once");
    private const string Which = "The bottle's name is the one that  gamey bottle list  shows.";

    public static readonly HelpSection[] Sections =
    [
        new("Play",
        [
            new("games", "", "the games Gamey knows, and which are installed")
            {
                Details = "The first word of each line is the name to use with  gamey install.",
                Options = [Json], Examples = ["gamey games"],
            },
            new("install", "<game>", "set a game up: makes its bottle")
            {
                Details = "Makes a bottle for the game and tells you what to do next. The game itself is then downloaded by its own launcher (Steam, Battle.net…), with your account.",
                Options = [("--via <install>", "where you own the game, e.g. Steam; gamey games  lists the choices, the first is the default")],
                Examples = ["gamey install overwatch", "gamey install overwatch --via Steam"],
            },
            new("start", "<bottle> [program]", "start a game")
            {
                Details = "Without a program it starts the game or its launcher. A program can be a number or name from gamey programs <bottle>, or the path of any .exe. " + Which,
                Options =
                [
                    ("--args \"…\"", "arguments for the program"), Debug, Try, Env,
                    ("--no-warmup", "don't prepare the shaders first: starts sooner, may stutter"),
                    ("--wine-debug <channels>", "Wine's own logging, e.g. +loaddll"),
                ],
                Examples = ["gamey start overwatch-2-steam", "gamey start overwatch-2-steam 2"],
            },
            new("store", "<bottle>", "open a Mac game in the App Store or Steam for Mac")
            {
                Details = "For Mac games. You install the game there yourself; Gamey finds it when the download is done.",
                Examples = ["gamey store wuthering-waves-mac-app-store"],
            },
            new("stop", "<bottle> | --all", "close everything running in a bottle")
            {
                Details = "Closes the game right away, without saving (a Mac game is asked to quit instead). Use it when a game hangs or its launcher won't quit.",
                Options = [("--all", "close every running bottle, and Wine processes that were left behind")],
                Examples = ["gamey stop overwatch-2-steam", "gamey stop --all"],
            },
            new("steam", "", "the Steam all bottles share, and its games")
            {
                Details = "Steam for Windows games is installed once, and every one of them finds its downloads there. Your own Steam for Mac is listed below it.",
                Options = [Json], Examples = ["gamey steam"],
            },
            new("steam open", "", "open Steam itself: store, downloads, settings")
            {
                Details = "Opens it in a bottle of its own called 'steam', which is made the first time.",
                Options = [("--bottle <bottle>", "open it in this bottle instead"), ("--mac", "open your own Steam for Mac")],
                Examples = ["gamey steam open"],
            },
            new("steam stop", "", "close the Steam opened with  gamey steam open")
            {
                Details = "The Steam a game started closes with that game's bottle:  gamey stop <bottle>",
                Examples = ["gamey steam stop"],
            },
        ]),
        new("Bottles",
        [
            new("bottle list", "", "your bottles, and which are running") { Options = [Json], Examples = ["gamey bottle list"] },
            new("bottle show", "<bottle>", "a bottle's state, settings and setup log, and what to do next") { Examples = ["gamey bottle show overwatch-2-steam"] },
            new("bottle setup", "<bottle>", "run the launcher's installer in a bottle")
            {
                Details = "Downloads the installer (e.g. Battle.net's), checks it and opens it. Needed once per bottle.",
                Examples = ["gamey bottle setup overwatch-2-battle-net"],
            },
            new("bottle init", "<bottle>", "set Wine up in a bottle, or set it up again")
            {
                Details = "Needed after the engine was built, or when  gamey bottle refresh  says so. Installed programs stay.",
                Examples = ["gamey bottle init overwatch-2-steam"],
            },
            new("bottle refresh", "<bottle>", "take the newest recipe into a bottle; games stay installed")
            {
                Details = "Do this after  gamey recipe update.", Examples = ["gamey bottle refresh overwatch-2-steam"],
            },
            new("bottle recreate", "<bottle>", "start a bottle over: WIPES what is installed in it")
            {
                Details = "Asks first. Deletes the Windows part with everything installed in it and sets it up again. Mods and snapshots are kept. To only take recipe changes, use  gamey bottle refresh.",
                Options = [("--yes", "don't ask")],
                Examples = ["gamey bottle recreate overwatch-2-steam"],
            },
            new("bottle delete", "<bottle>", "delete a bottle and everything in it")
            {
                Details = "Asks first. The shared Steam and its games are not deleted.",
                Options = [("--yes", "don't ask"), ("--with-game", "a Mac game itself too: Steam asks to uninstall it, any other goes to the Trash")],
                Examples = ["gamey bottle delete overwatch-2-steam"],
            },
            new("bottle create", "<name> --recipe <recipe>", "make a bottle from any recipe")
            {
                Details = "For a game Gamey knows,  gamey install <game>  is easier.",
                Options = [("--recipe <recipe>", "the setup to make it from (a file in recipes/, without .yml)"), ("--verify", "then run the checks its features come with")],
                Examples = ["gamey bottle create \"My game\" --recipe overwatch-steam"],
            },
            new("bottle verify", "<bottle>", "check that a bottle's graphics and other features work") { Examples = ["gamey bottle verify overwatch-2-steam"] },
            new("bottle feature add", "<bottle> <feature>", "switch a feature on for one bottle")
            {
                Details = "Other bottles of the same recipe stay as they are.  gamey recipe inspect <recipe> --fits  lists the features.",
                Options = [("--option <option>", "one of the feature's options; can be given more than once")],
                Examples = ["gamey bottle feature add devil-may-cry-5-steam controller"],
            },
            new("bottle feature remove", "<bottle> <feature>", "switch it off again") { Examples = ["gamey bottle feature remove devil-may-cry-5-steam controller"] },
            new("programs", "<bottle>", "everything you can start in a bottle") { Options = [Json], Examples = ["gamey programs overwatch-2-steam"] },
            new("pin", "<bottle> <number or name>", "keep a program at the top of that list")
            {
                Options = [("--name \"…\"", "call it something else")], Examples = ["gamey pin overwatch-2-steam 2 --name \"Settings\""],
            },
            new("unpin", "<bottle> <name>", "take a pinned program off again") { Examples = ["gamey unpin overwatch-2-steam Settings"] },
        ]),
        new("Gamey itself",
        [
            new("home show", "", "where Gamey keeps bottles, engines and downloads") { Options = [Json], Examples = ["gamey home show"] },
            new("home set", "<folder>", "keep them somewhere else, e.g. on another drive")
            {
                Details = "Checks the drive first. What is already in the old folder is not moved.", Examples = ["gamey home set /Volumes/MyDrive/Gamey"],
            },
            new("recipe update", "", "get the newest recipes")
            {
                Details = "Your own edits are kept. Then take them into a bottle with  gamey bottle refresh <bottle>.", Examples = ["gamey recipe update"],
            },
            new("engine build", "--bottle <bottle> | --recipe <recipe>", "build the Wine a bottle needs")
            {
                Details = "Compiles Wine on this Mac. This takes a while, the first time most of all. You can stop it with Ctrl+C; the same command goes on where it left off.",
                Options =
                [
                    ("--bottle <bottle>", "the engine this bottle needs"), ("--recipe <recipe>", "the engine this recipe needs"),
                    ("--jobs <N>", "how many things to compile at once (default: every processor core)"),
                    ("--force", "build it again from the start, although it is finished"), ("--clean", "forget the steps already done"),
                    ("--from <step>", "redo everything from the first step with this in its name"), ("--no-ccache", "don't reuse files compiled before"),
                ],
                Examples = ["gamey engine build --bottle overwatch-2-steam"],
            },
            new("engine status", "--bottle <bottle> | --recipe <recipe>", "is that engine built, and how far did it get")
            {
                Options = [("--bottle <bottle>", "the engine this bottle needs"), ("--recipe <recipe>", "the engine this recipe needs")],
                Examples = ["gamey engine status --bottle overwatch-2-steam"],
            },
            new("engine prepare", "<engine>", "install the tools that building needs")
            {
                Details = "They go into Gamey's own folder, not into your system.", Examples = ["gamey engine prepare cx-wine-26.3"],
            },
            new("engine doctor", "<engine>", "check whether those tools are there") { Examples = ["gamey engine doctor cx-wine-26.3"] },
            new("runtime get", "<runtime>", "get a file you must download yourself, e.g. Apple's D3DMetal")
            {
                Details = "Opens the download page in your browser, waits for the file, checks it and imports it.",
                Options = [("--version <version>", "which version; needed when there are several")],
                Examples = ["gamey runtime get d3dmetal"],
            },
            new("runtime import", "<runtime> <file or folder>", "import one you have already downloaded")
            {
                Options = [("--version <version>", "which version; needed when there are several")],
                Examples = ["gamey runtime import d3dmetal ~/Downloads/toolkit.dmg"],
            },
        ]),
        new("Something is wrong",
        [
            new("ps", "", "the Wine processes on this Mac, by bottle")
            {
                Details = "A stray process is one of Gamey's that was left behind. Other apps' Wine is shown but never closed.",
                Options = [("--kill", "close the stray ones"), ("--dry-run", "with --kill: only say what would be closed"), Json],
                Examples = ["gamey ps", "gamey ps --kill"],
            },
            new("debug list", "[<bottle>]", "switches for extra logging, and which are on") { Options = [Json], Examples = ["gamey debug list overwatch-2-steam"] },
            new("bottle debug", "on|off <bottle> <tag>…", "switch such logging on or off for a bottle")
            {
                Details = "For one start only, use  gamey start <bottle> --debug <tag>.", Examples = ["gamey bottle debug off overwatch-2-steam gpu-capture"],
            },
            new("gpu-log", "", "what Apple's D3DMetal complained about, per game")
            {
                Options =
                [
                    ("--last <time>", "how far back to look (default: 30m)"), ("--bottle <bottle>", "also what Gamey's graphics fix logged in this bottle"),
                    ("--raw", "every different message in full"),
                ],
                Examples = ["gamey gpu-log --last 10m"],
            },
            new("gpu-capture", "<bottle>", "record a frame of the running game for Xcode")
            {
                Details = "The game must have been started with  --debug gpu-capture.",
                Options = [("--in <seconds>", "wait first, so you can switch to the game"), ("--ms <N>", "how long to record (default: 150)"), ("--name <name>", "name of the recording")],
                Examples = ["gamey gpu-capture overwatch-2-steam --in 20"],
            },
            new("run", "<bottle> <program.exe> [arguments…]", "run a program and wait for its output")
            {
                Details = "Options go before the bottle; everything after the program is passed on to it.",
                Options = [Env, Debug, Try], Examples = ["gamey run overwatch-2-steam cmd.exe /c ver"],
            },
            new("test list", "", "the measurements and checks Gamey can run") { Examples = ["gamey test list"] },
            new("test run", "<test> --bottle <bottle>", "run one in a bottle")
            {
                Options =
                [
                    ("--bottle <bottle>", "where to run it"), ("--runs <N>", "how often, for a measurement"),
                    ("--use-base-engine", "a check without Gamey's patches; expected to fail (for developers)"),
                ],
                Examples = ["gamey test run metal --bottle overwatch-2-steam"],
            },
        ]),
        new("Shader warm-up (gamey start does it by itself)",
        [
            new("warmup status", "<bottle>", "how far a game's shaders are prepared") { Examples = ["gamey warmup status endfield-gryphlink"] },
            new("warmup ensure", "<bottle>", "prepare them now") { Examples = ["gamey warmup ensure endfield-gryphlink"] },
            new("warmup purge", "<bottle>", "delete what was prepared")
            {
                Options = [("--all", "also what was learned while playing")], Examples = ["gamey warmup purge endfield-gryphlink"],
            },
            new("warmup extract", "<bottle> --data <folder> --game <name>", "step 1 by hand: read the shaders")
            {
                Options = [("--data <folder>", "the game's data folder (…/StreamingAssets/VFS)"), ("--game <name>", "the name the extractor knows"), ("--blocks <a,b>", "only these blocks")],
                Examples = ["gamey warmup extract endfield-gryphlink --data /path/to/VFS --game ArknightsEndfield"],
            },
            new("warmup plan", "<bottle>", "step 2 by hand: plan what to compile")
            {
                Options =
                [
                    ("--assets <folder>", "read the shaders from here"), ("--tiers <a,b>", "learned, common or both (default: both)"),
                    ("--layouts <N>", "vertex layouts per shader (default: 1)"),
                ],
                Examples = ["gamey warmup plan endfield-gryphlink"],
            },
            new("warmup run", "<bottle> --program <game.exe>", "step 3 by hand: compile the plan")
            {
                Options = [("--program <game.exe>", "the game's program"), ("--jobs <N>", "how many at once (default: 8)")],
                Examples = ["gamey warmup run endfield-gryphlink --program Endfield.exe"],
            },
        ]),
        new("Writing recipes",
        [
            new("recipe inspect", "<recipe>", "everything a recipe adds up to, and where it comes from")
            {
                Options = [("--fits", "list every feature and whether it fits this game")], Examples = ["gamey recipe inspect overwatch-steam", "gamey recipe inspect overwatch-steam --fits"],
            },
            new("recipe status", "", "which setups are play-tested, and which changed since")
            {
                Options = [("--md", "as a Markdown table"), Json], Examples = ["gamey recipe status"],
            },
            new("recipe lock", "<setup>", "after playing: record what it was tested with")
            {
                Options = [("--note \"…\"", "how it went")], Examples = ["gamey recipe lock overwatch-steam --note \"an hour, no problems\""],
            },
            new("recipe outdated", "<setup>", "tested and newest version of each feature") { Examples = ["gamey recipe outdated overwatch-steam"] },
            new("recipe bump", "<setup> [<feature>[@<version>]]", "use newer versions; untested until locked again")
            {
                Options = [("--latest", "also versions the recipe doesn't ask for yet")], Examples = ["gamey recipe bump overwatch-steam"],
            },
            new("recipe impact", "[<feature>]", "which setups a change to a feature reaches")
            {
                Options = [("--md", "as a Markdown table")], Examples = ["gamey recipe impact"],
            },
            new("recipe source", "[<git url>|default]", "which recipes are in use, and where updates come from")
            {
                Options = [("--branch <branch>", "the branch to follow, with a url")], Examples = ["gamey recipe source", "gamey recipe source me/gamey --branch my-games", "gamey recipe source default"],
            },
            new("recipe fetch", "<recipe>", "download the files a recipe's setup needs") { Examples = ["gamey recipe fetch overwatch-battlenet"] },
            new("engine fetch", "<engine>", "download an engine's source") { Examples = ["gamey engine fetch cx-wine-26.3"] },
            new("engine clean", "<engine>", "delete an engine's build files; the built engine stays") { Examples = ["gamey engine clean cx-wine-26.3"] },
            new("patch check", "--recipe <recipe>", "do all patches of a recipe apply")
            {
                Options = [("--recipe <recipe>", "the recipe")], Examples = ["gamey patch check --recipe overwatch-steam"],
            },
            new("patch edit", "<patch>", "open Wine's source with a patch applied, to change it")
            {
                Details = "Then  gamey patch save <patch>  turns your changes into the patch.", Options = [Json], Examples = ["gamey patch edit wine-mouselook"],
            },
            new("patch save", "<patch>", "make those changes the patch") { Examples = ["gamey patch save wine-mouselook"] },
            new("patch workspace", "--recipe <recipe> --out <folder>", "the source with all patches, one git commit each")
            {
                Options = [("--recipe <recipe>", "the recipe"), ("--out <folder>", "a new or empty folder")],
                Examples = ["gamey patch workspace --recipe overwatch-steam --out /tmp/wine"],
            },
            new("patch export", "<patch> --workspace <folder>", "write a commit from there back into the patch")
            {
                Options = [("--workspace <folder>", "the folder from  gamey patch workspace")], Examples = ["gamey patch export wine-mouselook --workspace /tmp/wine"],
            },
            new("schema export", "", "the recipe format as JSON") { Examples = ["gamey schema export"] },
            new("lsp", "", "the language server the VS Code extension talks to") { Examples = ["gamey lsp"] },
        ]),
    ];

    public static readonly (string Word, string Meaning)[] Glossary =
    [
        ("bottle", "a separate little Windows, usually for one game"),
        ("recipe", "a file that says how to make a bottle for a game; also called a setup"),
        ("feature", "a ready-made fix or extra that recipes switch on, e.g. a controller"),
        ("engine", "the Wine that runs the Windows programs, built for the recipe"),
        ("runtime", "a part Gamey may not ship, so you download it yourself, e.g. Apple's D3DMetal"),
        ("stray", "a Wine process that kept running after its bottle was closed"),
    ];

    public static readonly HelpEntry[] All = Sections.SelectMany(s => s.Entries).ToArray();
}
