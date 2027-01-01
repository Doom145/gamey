// The Gamey side bar: Games, Bottles and Tools, like the CLI as a menu. All data comes from `gamey … --json`;
// every action is a gamey command (see cli.ts).

import * as fs from "fs";
import * as path from "path";
import * as vscode from "vscode";
import { quick, run, runJson, task, workspaceRecipes } from "./cli";

// ------------------------------------------------------------------ data (the shapes of gamey … --json)

type Platform = "windows" | "macos";
/** Where a game comes from (gamey's Stores table). */
interface StoreUse { name: string; app_id?: string | null }
interface FeatureUse { name: string; options: string[] }
interface BottleInfo {
  slug: string; name: string; recipe: string; game?: string; status: string; running: boolean; folder: string;
  game_program?: string; features: FeatureUse[]; extra_features: FeatureUse[]; debug_tags: string[];
  engine?: string; engine_built?: boolean;
  platform?: Platform; store?: StoreUse; /** Mac games: whether the app is on this Mac. */ app_installed?: boolean;
}
/** Where a setup stands against its lock (gamey recipe status): play-tested as it is now, or what changed since. */
interface Playtest {
  state: "tested" | "changed_since_tested" | "bumped_untested" | "not_locked" | "broken";
  tested?: string; note?: string; wip?: boolean; changes: string[]; problems: string[];
}
interface GameInfo {
  id: string; title: string; description?: string; state: string; installed: boolean; file: string; wip?: string; free?: boolean;
  installs: { name: string; recipe: string; description?: string; bottle?: string; shared_steam?: boolean; steam_app?: string; in_shared_steam?: boolean; steam_name?: string; playtest?: Playtest;
    platform?: Platform; store?: StoreUse; app_installed?: boolean; wip?: string }[];
  bottles: string[];
}
interface SteamAppInfo { appid: string; name: string; installed: boolean; size: number; games: string[]; setups: string[] }
interface SteamInfo { folder: string; installed: boolean; running_in?: string; opens_in?: string; management?: { bottle: string; exists: boolean }; apps: SteamAppInfo[];
  /** The person's own Steam for Mac, which has nothing to do with the shared one. */
  mac?: { installed: boolean; signed_in: boolean; open: boolean; apps: SteamAppInfo[] } }
interface ProgramInfo { number: number; name: string; path: string; arguments: string; source: string; pinned: boolean }
interface DebugTagInfo { feature: string; tag: string; name: string; kind: string; description: string; on: boolean; feature_used: boolean }
/** The bottle Steam runs in: the one holding the lock, or the Steam bottle when it is running (the lock can be gone while Steam still runs). */
function steamRunningIn(m: { steam?: SteamInfo; bottles: BottleInfo[] }): string | undefined {
  return m.steam?.running_in ?? m.bottles.find((b) => b.slug === (m.steam?.management?.bottle ?? "steam") && b.running)?.slug;
}

interface HomeInfo { home: string; bottles: string; problems: string[] }

/** What the side bar shows, fetched from gamey; `changed` fires after every refresh. */
class Model {
  games: GameInfo[] = [];
  bottles: BottleInfo[] = [];
  home?: HomeInfo;
  steam?: SteamInfo;
  /** Why the games or the bottles couldn't be listed (each list on its own: no drive must not hide the games). */
  gamesError?: string;
  bottlesError?: string;
  private readonly emitter = new vscode.EventEmitter<void>();
  readonly changed = this.emitter.event;
  private busy?: Promise<void>;

  refresh(what: "all" | "bottles" = "all"): Promise<void> {
    if (this.busy) return this.busy;
    this.busy = (async () => {
      try {
        const failed = (e: unknown) => ({ error: (e as Error).message });
        const [bottles, games, home, steam] = await Promise.all([
          runJson<BottleInfo[]>(["bottle", "list"]).catch(failed),
          what === "all" || this.games.length === 0 || this.gamesError ? runJson<GameInfo[]>(["games"]).catch(failed) : Promise.resolve(this.games),
          // while the storage folder has a problem (a drive not connected), look again every time: it may be back
          what === "all" || !this.home || this.home.problems.length > 0 ? runJson<HomeInfo>(["home", "show"]).catch(() => undefined) : Promise.resolve(this.home),
          what === "all" || !this.steam ? runJson<SteamInfo>(["steam"]).catch(() => undefined) : Promise.resolve(this.steam),
        ]);
        const apps = () => this.bottles.map((b) => `${b.slug}:${b.app_installed}`).join();
        const appsBefore = apps();
        const before = JSON.stringify([this.bottles, this.games, this.gamesError, this.bottlesError, this.home?.problems]);
        this.steam = steam;
        this.home = home;
        if ("error" in bottles) { this.bottles = []; this.bottlesError = bottles.error; } else { this.bottles = bottles; this.bottlesError = undefined; }
        if ("error" in games) { this.games = []; this.gamesError = games.error; } else { this.games = games; this.gamesError = undefined; }
        if (what === "all" || before !== JSON.stringify([this.bottles, this.games, this.gamesError, this.bottlesError, this.home?.problems])) this.emitter.fire();
        // a Mac game arrived from its store or went: the games and Steam for Mac say something else now
        if (what === "bottles" && appsBefore !== apps()) setTimeout(() => void this.refresh(), 0);
      } finally {
        this.busy = undefined;
      }
    })();
    return this.busy;
  }

  bottle(slug: string) {
    return this.bottles.find((b) => b.slug === slug);
  }
  get anyRunning() {
    return this.bottles.some((b) => b.running);
  }
}

// ------------------------------------------------------------------ tree nodes

type Node =
  | { kind: "game"; game: GameInfo }
  | { kind: "install"; game: GameInfo; install: GameInfo["installs"][number]; bottle?: BottleInfo }
  | { kind: "bottle"; bottle: BottleInfo }
  | { kind: "group"; bottle: BottleInfo; group: "programs" | "features" | "debug" }
  | { kind: "program"; bottle: BottleInfo; program: ProgramInfo }
  | { kind: "feature"; bottle: BottleInfo; feature: FeatureUse; own: boolean }
  | { kind: "debugFeature"; bottle: BottleInfo; feature: string; tags: DebugTagInfo[] }
  | { kind: "debugTag"; bottle: BottleInfo; tag: DebugTagInfo }
  | { kind: "steamApp"; app: SteamAppInfo }
  | { kind: "tool"; id: string; label: string; description?: string; tooltip?: string; icon: string; command?: vscode.Command; context?: string }
  | { kind: "message"; label: string; icon?: string };

const statusLook: Record<string, { icon: string; color?: string; text: string }> = {
  running: { icon: "circle-filled", color: "charts.green", text: "running" },
  ready: { icon: "pass", color: "charts.green", text: "ready" },
  created: { icon: "circle-outline", text: "created" },
  "needs-wine": { icon: "warning", color: "charts.yellow", text: "needs Wine" },
  "needs-engine": { icon: "tools", color: "charts.yellow", text: "needs its engine built" },
  "needs-runtime": { icon: "cloud-download", color: "charts.yellow", text: "needs Apple's D3DMetal" },
  failed: { icon: "error", color: "charts.red", text: "setup failed" },
};

const isMac = (x: { platform?: Platform }) => x.platform === "macos";
/** A Mac game that Gamey has set up but that isn't on the Mac yet. */
const waitsForStore = (b: BottleInfo) => isMac(b) && b.app_installed === false && !b.running;
const storeTitles: Record<string, string> = { "app-store": "the App Store", steam: "Steam for Mac" };
const storeOf = (b: BottleInfo) => storeTitles[b.store?.name ?? ""] ?? "its store";

function look(b: BottleInfo) {
  if (waitsForStore(b)) return { icon: "cloud-download", color: "charts.yellow", text: `get it from ${storeOf(b)}` };
  return statusLook[b.running ? "running" : b.status] ?? { icon: "circle-outline", text: b.status };
}

function icon(name: string, color?: string) {
  return new vscode.ThemeIcon(name, color ? new vscode.ThemeColor(color) : undefined);
}

function featureFile(name: string): vscode.Uri | undefined {
  const root = workspaceRecipes();
  const f = root && path.join(root, "features", name + ".yml");
  return f && fs.existsSync(f) ? vscode.Uri.file(f) : undefined;
}

function recipeFile(name: string): vscode.Uri | undefined {
  const root = workspaceRecipes();
  const f = root && path.join(root, name + ".yml");
  return f && fs.existsSync(f) ? vscode.Uri.file(f) : undefined;
}

/** A setup's play-test state for the tree (short) and its tooltip (markdown). */
function playtestWords(setup: string, p?: Playtest): { short: string; long: string } | undefined {
  if (!p) return undefined;
  const list = (xs: string[]) => xs.map((x) => `- ${x}`).join("\n");
  const note = p.note ? `\n\n_${p.note}_` : "";
  switch (p.state) {
    case "tested":
      return { short: `✓ play-tested ${p.tested ?? ""}`.trim(), long: `**Play-tested** ${p.tested ?? ""}: it uses exactly what it was tested with.${note}` };
    case "changed_since_tested":
      return { short: "⚠ changed since tested", long: `**Changed since it was play-tested** (${p.tested ?? "?"}):\n\n${list(p.changes)}\n\nPlay it, then: \`gamey recipe lock ${setup}\`${note}` };
    case "bumped_untested":
      return { short: "⚠ bumped, not played yet", long: `**Bumped to newer versions, not played yet.**${note}` };
    case "not_locked":
      return { short: p.wip ? "" : "not locked", long: `**Not locked yet:** no play-test recorded. After playing it: \`gamey recipe lock ${setup}\`.` };
    default:
      return { short: "✗ broken", long: `**Broken:**\n\n${list(p.problems)}` };
  }
}

// ------------------------------------------------------------------ providers

class GamesProvider implements vscode.TreeDataProvider<Node> {
  private readonly emitter = new vscode.EventEmitter<Node | undefined>();
  readonly onDidChangeTreeData = this.emitter.event;
  constructor(private readonly model: Model) {
    model.changed(() => this.emitter.fire(undefined));
  }

  getChildren(node?: Node): Node[] {
    if (!node) {
      if (this.model.gamesError) return [{ kind: "message", label: this.model.gamesError, icon: "error" }];
      return this.model.games.map((game) => ({ kind: "game", game }));
    }
    if (node.kind === "game")
      return node.game.installs.map((install) => ({
        kind: "install", game: node.game, install,
        bottle: this.model.bottles.find((b) => b.slug === install.bottle) ?? this.model.bottles.find((b) => node.game.bottles.includes(b.slug) && b.recipe === install.recipe),
      }));
    return [];
  }

  getTreeItem(node: Node): vscode.TreeItem {
    switch (node.kind) {
      case "game": {
        const g = node.game;
        const running = this.model.bottles.some((b) => g.bottles.includes(b.slug) && b.running);
        const item = new vscode.TreeItem(g.title, vscode.TreeItemCollapsibleState.Collapsed);
        const mine = this.model.bottles.filter((b) => g.bottles.includes(b.slug));
        const waiting = mine.length > 0 && mine.every(waitsForStore);
        const native = g.installs.some(isMac);
        const state = running ? "running" : waiting ? look(mine[0]).text : g.state;
        item.description = [state, native ? "Native" : "", g.free ? "Free" : "", g.wip ? "⚠ WIP" : ""].filter((x) => x).join(" · ");
        const facts = [native ? "**Native**: there is a Mac version, which runs without Wine." : "", g.free ? "**Free** to play." : "", g.wip ? `⚠ ${g.wip}` : ""].filter((x) => x);
        item.tooltip = new vscode.MarkdownString([`**${g.title}**`, g.description ?? "", ...facts].join("\n\n"));
        item.iconPath = running ? icon("circle-filled", "charts.green") : waiting ? icon("cloud-download", "charts.yellow") : g.installed ? icon("device-desktop", "charts.green") : icon("cloud-download");
        item.contextValue = g.installed ? (running ? "game-running" : waiting ? "game-waiting" : "game-installed") : "game";
        return item;
      }
      case "install": {
        const i = node.install;
        const item = new vscode.TreeItem(i.name, vscode.TreeItemCollapsibleState.None);
        const steam = i.shared_steam ? (i.in_shared_steam ? "in shared Steam ✓" : "not downloaded in Steam yet") : undefined;
        if (node.bottle) {
          const l = look(node.bottle);
          item.description = [node.bottle.slug, l.text, steam].filter((x) => x).join(" · ");
          item.iconPath = icon(l.icon, l.color);
          item.contextValue = node.bottle.running ? "install-running" : waitsForStore(node.bottle) ? "install-waiting" : "install-installed";
        } else if (i.in_shared_steam) {
          item.description = "in shared Steam ✓ · needs a bottle (no download)";
          item.iconPath = icon("library", "charts.blue");
          item.contextValue = "install";
        } else {
          item.description = `not installed · ${i.recipe}`;
          item.iconPath = icon("cloud-download");
          item.contextValue = "install";
        }
        const pt = playtestWords(i.recipe, i.playtest);
        item.description = [isMac(i) ? "Native" : "", item.description, pt?.short, i.wip ? "⚠ WIP" : ""].filter((x) => x).join(" · ");
        const lines = [i.description ?? `Setup: ${i.recipe}`];
        lines.push(isMac(i) ? `A Mac game from ${storeTitles[i.store?.name ?? ""] ?? "its own store"}. It runs without Wine.` : "A Windows game, in Wine.");
        if (i.wip) lines.push(`⚠ ${i.wip}`);
        if (pt) lines.push(pt.long);
        if (i.shared_steam)
          lines.push(i.in_shared_steam
            ? `${i.steam_name ?? "The game"} (Steam app ${i.steam_app}) is downloaded in the shared Steam, which every Steam bottle links in.`
            : `Steam app ${i.steam_app ?? "?"} isn't downloaded in the shared Steam yet: start the bottle and install it in Steam once.`);
        item.tooltip = new vscode.MarkdownString(lines.join("\n\n"));
        return item;
      }
      case "message": {
        const item = new vscode.TreeItem(node.label);
        if (node.icon) item.iconPath = icon(node.icon);
        return item;
      }
      default:
        return new vscode.TreeItem("?");
    }
  }
}

class BottlesProvider implements vscode.TreeDataProvider<Node> {
  private readonly emitter = new vscode.EventEmitter<Node | undefined>();
  readonly onDidChangeTreeData = this.emitter.event;
  constructor(private readonly model: Model) {
    model.changed(() => this.emitter.fire(undefined));
  }

  async getChildren(node?: Node): Promise<Node[]> {
    if (!node) {
      // a storage problem (drive not connected) says what to do; any other failure shows its message
      const problems = this.model.home?.problems ?? [];
      if (problems.length > 0) return problems.map((p) => ({ kind: "message" as const, label: p, icon: "warning" }));
      if (this.model.bottlesError) return [{ kind: "message", label: this.model.bottlesError, icon: "error" }];
      return this.model.bottles.map((bottle) => ({ kind: "bottle", bottle }));
    }
    switch (node.kind) {
      case "bottle":
        // a Mac game is one app: there are no programs to choose from
        return (isMac(node.bottle) ? ["features", "debug"] as const : ["programs", "features", "debug"] as const).map((group) => ({ kind: "group", bottle: node.bottle, group }));
      case "group":
        if (node.group === "features")
          return [
            ...node.bottle.features.filter((f) => !node.bottle.extra_features.some((x) => x.name === f.name))
              .map((feature) => ({ kind: "feature" as const, bottle: node.bottle, feature, own: false })),
            ...node.bottle.extra_features.map((feature) => ({ kind: "feature" as const, bottle: node.bottle, feature, own: true })),
          ];
        if (node.group === "programs") {
          try {
            const list = await runJson<ProgramInfo[]>(["programs", node.bottle.slug]);
            if (list.length === 0) return [{ kind: "message", label: "Nothing installed yet" }];
            return list.map((program) => ({ kind: "program", bottle: node.bottle, program }));
          } catch (e) {
            return [{ kind: "message", label: (e as Error).message, icon: "error" }];
          }
        }
        try {
          const all = await runJson<DebugTagInfo[]>(["debug", "list", node.bottle.slug]);
          const tags = isMac(node.bottle) ? all.filter((t) => t.feature_used) : all;   // the others are for Wine
          if (tags.length === 0) return [{ kind: "message", label: "No debug tags for this game" }];
          const byFeature = new Map<string, DebugTagInfo[]>();
          for (const t of tags) byFeature.set(t.feature, [...(byFeature.get(t.feature) ?? []), t]);
          return [...byFeature].map(([feature, list]) => ({ kind: "debugFeature", bottle: node.bottle, feature, tags: list }));
        } catch (e) {
          return [{ kind: "message", label: (e as Error).message, icon: "error" }];
        }
      case "debugFeature":
        return node.tags.map((tag) => ({ kind: "debugTag", bottle: node.bottle, tag }));
      default:
        return [];
    }
  }

  getTreeItem(node: Node): vscode.TreeItem {
    switch (node.kind) {
      case "bottle": {
        const b = node.bottle;
        const l = look(b);
        const item = new vscode.TreeItem(b.slug, vscode.TreeItemCollapsibleState.Collapsed);
        item.id = "bottle:" + b.slug;
        item.description = `${l.text} · ${b.recipe}`;
        item.iconPath = icon(l.icon, l.color);
        const lines = [`**${b.name}**  ·  ${l.text}`, `Setup: \`${b.recipe}\``];
        if (b.game) lines.push(`Game: ${b.game}`);
        if (isMac(b)) lines.push(`A Mac game from ${storeOf(b)}, without Wine${b.app_installed === false ? " (**not installed yet**)" : ""}`);
        if (b.engine) lines.push(`Engine: ${b.engine} ${b.engine_built ? "(built)" : "(**not built**)"}`);
        if (b.debug_tags.length) lines.push(`Debug tags on: ${b.debug_tags.join(", ")}`);
        lines.push(`Folder: ${b.folder}`);
        item.tooltip = new vscode.MarkdownString(lines.join("\n\n"));
        item.contextValue = `bottle-${isMac(b) ? "mac-" : ""}${b.running ? "running" : waitsForStore(b) ? "waiting" : b.status}`;
        return item;
      }
      case "group": {
        const labels = { programs: "Programs", features: "Features", debug: "Debug tags" };
        const icons = { programs: "run-all", features: "extensions", debug: "debug" };
        const item = new vscode.TreeItem(labels[node.group], vscode.TreeItemCollapsibleState.Collapsed);
        item.id = `group:${node.bottle.slug}:${node.group}`;
        item.iconPath = icon(icons[node.group]);
        item.contextValue = `group-${node.group}`;
        if (node.group === "features") item.description = String(node.bottle.features.length);
        if (node.group === "debug" && node.bottle.debug_tags.length) item.description = `${node.bottle.debug_tags.length} on`;
        return item;
      }
      case "program": {
        const p = node.program;
        const item = new vscode.TreeItem(p.name);
        item.description = p.source + (p.pinned ? " · pinned" : "");
        item.tooltip = `${p.path}${p.arguments ? "  " + p.arguments : ""}`;
        item.iconPath = icon(p.source === "Recipe" ? "star-full" : p.pinned ? "pinned" : "file-binary");
        item.contextValue = p.pinned ? "program-pinned" : "program";
        item.command = { command: "gamey.program.start", title: "Start", arguments: [node] };
        return item;
      }
      case "feature": {
        const f = node.feature;
        const item = new vscode.TreeItem(f.name);
        item.description = [f.options.join(", "), node.own ? "this bottle only" : ""].filter((x) => x).join(" · ");
        item.iconPath = icon(node.own ? "add" : "extensions");
        item.contextValue = node.own ? "feature-own" : "feature";
        const file = featureFile(f.name);
        if (file) item.command = { command: "vscode.open", title: "Open", arguments: [file] };
        return item;
      }
      case "debugFeature": {
        const on = node.tags.filter((t) => t.on).length;
        const item = new vscode.TreeItem(node.feature, vscode.TreeItemCollapsibleState.Collapsed);
        item.description = (on ? `${on} on` : "") + (node.tags[0]?.feature_used ? "" : (on ? " · " : "") + "not used by this bottle");
        item.iconPath = icon("extensions");
        return item;
      }
      case "debugTag": {
        const t = node.tag;
        const item = new vscode.TreeItem(t.tag);
        item.description = t.kind;
        item.tooltip = t.description + (t.feature_used ? "" : `\n\nSwitching it on brings the feature ${t.feature} into this bottle.`);
        item.checkboxState = t.on ? vscode.TreeItemCheckboxState.Checked : vscode.TreeItemCheckboxState.Unchecked;
        item.contextValue = "debugTag";
        return item;
      }
      case "message": {
        const item = new vscode.TreeItem(node.label);
        if (node.icon) item.iconPath = icon(node.icon);
        return item;
      }
      default:
        return new vscode.TreeItem("?");
    }
  }
}

class ToolsProvider implements vscode.TreeDataProvider<Node> {
  private readonly emitter = new vscode.EventEmitter<Node | undefined>();
  readonly onDidChangeTreeData = this.emitter.event;
  constructor(private readonly model: Model) {
    model.changed(() => this.emitter.fire(undefined));
  }

  getChildren(node?: Node): Node[] {
    if (node?.kind === "tool" && node.id === "steam") return (this.model.steam?.apps ?? []).map((app) => ({ kind: "steamApp", app }));
    if (node?.kind === "tool" && node.id === "steam-mac") return (this.model.steam?.mac?.apps ?? []).map((app) => ({ kind: "steamApp", app }));
    if (node) return [];
    const m = this.model;
    const items: Node[] = [];
    if (m.steam)
      items.push({
        kind: "tool", id: "steam", label: "Steam for Windows games",
        description: !m.steam.installed ? "not installed yet"
          : (steamRunningIn(m) ? `running in ${steamRunningIn(m)} · ` : "") + `${m.steam.apps.filter((a) => a.installed).length} downloaded`,
        icon: steamRunningIn(m) ? "circle-filled" : "library", context: "tool-steam",
        tooltip: `One Steam for every Windows game from Steam: ${m.steam.folder}. Each Steam bottle links it in, so you log in and download each game once.`,
      });
    const mac = m.steam?.mac;
    if (mac)
      items.push({
        kind: "tool", id: "steam-mac", label: "Steam for Mac",
        description: !mac.installed ? "not installed" : `${mac.signed_in ? "" : "not signed in · "}${mac.apps.length} downloaded`,
        icon: "library", context: "tool-steam-mac",
        tooltip: "Your own Steam on this Mac, for games that run without Wine. It has its own library, apart from the Steam for Windows games.",
      });
    if (m.home)
      items.push({
        kind: "tool", id: "home", label: "Storage", description: m.home.home, icon: m.home.problems.length ? "warning" : "database",
        tooltip: m.home.problems.length ? m.home.problems.join("\n") : "Where Gamey keeps bottles, engines and downloads",
        command: { command: "revealFileInOS", title: "Show", arguments: [vscode.Uri.file(m.home.home)] },
      });
    // engines the bottles use, and whether they are built
    const engines = new Map<string, { built: boolean; bottle: string }>();
    for (const b of m.bottles)
      if (b.engine) {
        const e = engines.get(b.engine);
        if (!e || (!b.engine_built && e.built)) engines.set(b.engine, { built: !!b.engine_built, bottle: b.slug });
      }
    for (const [name, e] of engines)
      items.push({
        kind: "tool", id: "engine:" + name, label: name, description: e.built ? "engine built" : "engine needs building",
        icon: e.built ? "pass" : "tools", context: "tool-engine",
        tooltip: e.built ? "Every bottle's engine of this kind is built." : `At least one bottle (${e.bottle}) needs this engine built.`,
        command: { command: "gamey.engine.build", title: "Build", arguments: [e.bottle] },
      });
    items.push(
      { kind: "tool", id: "prepare", label: "Install build tools", description: "gamey engine prepare", icon: "package",
        command: { command: "gamey.tools.prepare", title: "Prepare" } },
      { kind: "tool", id: "d3dmetal", label: "Get Apple's D3DMetal", description: "gamey runtime get d3dmetal", icon: "cloud-download",
        command: { command: "gamey.tools.d3dmetal", title: "Get" } },
      { kind: "tool", id: "update", label: "Update recipes", description: "gamey recipe update", icon: "sync",
        command: { command: "gamey.tools.updateRecipes", title: "Update" } },
      playtestTool(m.games),
      { kind: "tool", id: "gpulog", label: "D3DMetal log (last 30 min)", description: "gamey gpu-log", icon: "output",
        command: { command: "gamey.tools.gpuLog", title: "Show" } },
    );
    return items;
  }

  getTreeItem(node: Node): vscode.TreeItem {
    if (node.kind === "steamApp") {
      const a = node.app;
      const item = new vscode.TreeItem(a.name);
      item.description = `${a.size < 1e9 ? Math.round(a.size / 1e6) + " MB" : (a.size / 1e9).toFixed(1) + " GB"}${a.games.length ? " · " + a.games.join(", ") : ""}${a.installed ? "" : " · downloading / needs update"}`;
      item.tooltip = `Steam app ${a.appid}${a.setups.length ? "\nStarted by: " + a.setups.join(", ") : ""}`;
      item.iconPath = icon(a.installed ? "pass" : "sync", a.installed ? "charts.green" : "charts.yellow");
      return item;
    }
    if (node.kind !== "tool") return new vscode.TreeItem("?");
    const item = new vscode.TreeItem(node.label, node.id === "steam" || node.id === "steam-mac" ? vscode.TreeItemCollapsibleState.Expanded : vscode.TreeItemCollapsibleState.None);
    item.description = node.description;
    item.tooltip = node.tooltip;
    item.iconPath = icon(node.icon);
    item.command = node.command ?? (node.id === "steam" && this.model.steam ? { command: "revealFileInOS", title: "Show", arguments: [vscode.Uri.file(this.model.steam.folder)] } : undefined);
    item.contextValue = node.context;
    return item;
  }
}

/** "Play-test status": how many setups changed since they were play-tested; opens `gamey recipe status`. */
function playtestTool(games: GameInfo[]): Node {
  const seen = new Map<string, Playtest>();
  for (const g of games) for (const i of g.installs) if (i.playtest) seen.set(i.recipe, i.playtest);
  const all = [...seen.values()];
  const count = (s: Playtest["state"]) => all.filter((p) => p.state === s && !p.wip).length;
  const attention = count("changed_since_tested") + count("bumped_untested") + count("broken");
  const description = attention > 0 ? `${attention} need a play-test` : `${count("tested")} play-tested`;
  return {
    kind: "tool", id: "playtest", label: "Play-test status", description, icon: attention > 0 ? "warning" : "pass",
    tooltip: `${count("tested")} play-tested, ${count("changed_since_tested")} changed since tested, ${count("bumped_untested")} bumped, ${count("not_locked")} not locked, ${count("broken")} broken; ${all.filter((p) => p.wip).length} work in progress.\nOpens gamey recipe status.`,
    command: { command: "gamey.tools.playtestStatus", title: "Show" },
  };
}

// ------------------------------------------------------------------ registration and actions

export function registerSidebar(context: vscode.ExtensionContext) {
  const model = new Model();
  const games = new GamesProvider(model);
  const bottles = new BottlesProvider(model);
  const tools = new ToolsProvider(model);
  const bottleView = vscode.window.createTreeView("gamey.bottles", { treeDataProvider: bottles, showCollapseAll: true });
  context.subscriptions.push(
    vscode.window.createTreeView("gamey.games", { treeDataProvider: games }),
    bottleView,
    vscode.window.createTreeView("gamey.tools", { treeDataProvider: tools }),
  );

  const refresh = () => model.refresh();
  /** Runs a long command as a task, then refreshes. */
  const long = async (title: string, args: string[], reveal = true) => {
    const code = await task(title, args, reveal);
    await refresh();
    return code;
  };
  const bottleOf = (n?: Node): BottleInfo | undefined =>
    n && "bottle" in n && n.bottle ? n.bottle : undefined;
  /** Engine builds and warm-ups use every core: ask first if a game is running. */
  const okWhilePlaying = async (what: string) => {
    if (!model.anyRunning) return true;
    const running = model.bottles.filter((b) => b.running).map((b) => b.slug).join(", ");
    const pick = await vscode.window.showWarningMessage(
      `${running} is running. ${what} uses all cores and can make the game stutter. Go on anyway?`, { modal: true }, "Go on");
    return pick === "Go on";
  };
  const pickBottle = async (n?: Node, which: (b: BottleInfo) => boolean = () => true) => {
    const b = bottleOf(n);
    if (b) return b;
    const pick = await vscode.window.showQuickPick(model.bottles.filter(which).map((x) => ({ label: x.slug, description: `${look(x).text} · ${x.recipe}`, bottle: x })), { placeHolder: "Which bottle?" });
    return pick?.bottle;
  };

  const reg = (id: string, fn: (...args: any[]) => unknown) => context.subscriptions.push(vscode.commands.registerCommand(id, fn));

  reg("gamey.refresh", refresh);

  /** Opens a Mac game in the App Store or Steam for Mac, and says what to click there. */
  const openStore = async (b: BottleInfo) => {
    try { vscode.window.showInformationMessage((await run(["store", b.slug])).split("\n")[0]); }
    catch (e) { vscode.window.showErrorMessage((e as Error).message); }
  };
  reg("gamey.game.store", async (n?: Node) => {
    const b = n?.kind === "game" ? model.bottles.find((x) => n.game.bottles.includes(x.slug) && waitsForStore(x)) : await pickBottle(n, waitsForStore);
    if (b) await openStore(b);
  });

  // games
  reg("gamey.game.install", async (n?: Node) => {
    let game: GameInfo | undefined, via: string | undefined;
    if (n?.kind === "install") { game = n.game; via = n.install.name; }
    else if (n?.kind === "game") game = n.game;
    else game = (await vscode.window.showQuickPick(model.games.map((g) => ({ label: g.title, description: g.state, g })), { placeHolder: "Which game?" }))?.g;
    if (!game) return;
    if (!via && game.installs.length > 1)
      via = (await vscode.window.showQuickPick(game.installs.map((i) => ({ label: i.name, description: [isMac(i) ? "Native" : "Windows", i.wip ? "⚠ work in progress" : "", i.recipe].filter((x) => x).join(" · ") })), { placeHolder: "Where do you own it?" }))?.label;
    if (!via && game.installs.length > 1) return;
    if (await long(`Install ${game.title}`, ["install", game.id, ...(via ? ["--via", via] : [])]) !== 0) return;
    // a Mac game comes from its store: Gamey only has to show it there
    const recipe = (game.installs.find((i) => i.name === via) ?? game.installs[0])?.recipe;
    const b = model.bottles.find((x) => x.recipe === recipe && waitsForStore(x));
    if (b) await openStore(b);
  });
  reg("gamey.game.play", async (n?: Node) => {
    let slug: string | undefined;
    if (n?.kind === "install" && n.bottle) slug = n.bottle.slug;
    else if (n?.kind === "game") {
      const mine = model.bottles.filter((b) => n.game.bottles.includes(b.slug) && !waitsForStore(b));
      slug = mine.length === 1 ? mine[0].slug : (await vscode.window.showQuickPick(mine.map((b) => ({ label: b.slug, description: b.recipe }))))?.label;
    }
    if (slug) await long(`Start ${slug}`, ["start", slug], false);
  });
  reg("gamey.game.stop", async (n?: Node) => {
    const slugs = n?.kind === "install" && n.bottle ? [n.bottle.slug]
      : n?.kind === "game" ? model.bottles.filter((b) => n.game.bottles.includes(b.slug) && b.running).map((b) => b.slug) : [];
    for (const s of slugs) await quick(`Stop ${s}`, ["stop", s]);
    await refresh();
  });
  reg("gamey.game.open", (n?: Node) => {
    if (n?.kind === "game") vscode.window.showTextDocument(vscode.Uri.file(n.game.file));
    else if (n?.kind === "install") { const f = recipeFile(n.install.recipe); if (f) vscode.window.showTextDocument(f); }
  });

  // bottles
  reg("gamey.bottle.start", async (n?: Node) => {
    const b = await pickBottle(n);
    if (b) await long(`Start ${b.slug}`, ["start", b.slug], false);
  });
  reg("gamey.bottle.stop", async (n?: Node) => {
    const b = await pickBottle(n);
    if (b && await quick(`Stop ${b.slug}`, ["stop", b.slug])) await refresh();
  });
  reg("gamey.bottle.create", async () => {
    const root = workspaceRecipes();
    const setups = root ? fs.readdirSync(root).filter((f) => f.endsWith(".yml")).map((f) => f.slice(0, -4)) : [];
    const recipe = (await vscode.window.showQuickPick(setups, { placeHolder: "Which setup recipe?" }));
    if (!recipe) return;
    const name = await vscode.window.showInputBox({ prompt: "Name of the new bottle", value: recipe });
    if (name) await long(`Create ${name}`, ["bottle", "create", name, "--recipe", recipe]);
  });
  const bottleTask = (id: string, title: string, args: (slug: string) => string[], confirm?: string, heavy?: string, forMac = false) =>
    reg(id, async (n?: Node) => {
      const b = await pickBottle(n, (x) => forMac || !isMac(x));
      if (!b) return;
      if (confirm && (await vscode.window.showWarningMessage(confirm.replace("{b}", b.slug), { modal: true }, "Yes")) !== "Yes") return;
      if (heavy && !(await okWhilePlaying(heavy))) return;
      await long(`${title} ${b.slug}`, args(b.slug));
    });
  bottleTask("gamey.bottle.refreshRecipe", "Refresh", (s) => ["bottle", "refresh", s], undefined, undefined, true);
  bottleTask("gamey.bottle.init", "Set up Wine for", (s) => ["bottle", "init", s]);
  bottleTask("gamey.bottle.setup", "Run setup steps of", (s) => ["bottle", "setup", s]);
  bottleTask("gamey.bottle.verify", "Verify", (s) => ["bottle", "verify", s]);
  bottleTask("gamey.bottle.recreate", "Recreate", (s) => ["bottle", "recreate", s, "--yes"],
    "Recreate {b}? This wipes its Wine prefix, including installed games. Its own features and debug tags are kept.");
  bottleTask("gamey.engine.build", "Build engine for", (s) => ["engine", "build", "--bottle", s], undefined, "Building the engine");
  bottleTask("gamey.bottle.warmup", "Shader warm-up", (s) => ["warmup", "ensure", s], undefined, "The shader warm-up");
  bottleTask("gamey.bottle.inspect", "Inspect", (s) => ["bottle", "show", s], undefined, undefined, true);
  reg("gamey.bottle.delete", async (n?: Node) => {
    const b = await pickBottle(n);
    if (!b) return;
    if (isMac(b)) {
      const both = "Delete the game too", only = "Only Gamey's settings";
      const how = b.store?.name === "steam" ? "Steam asks you to confirm." : "It goes to the Trash.";
      const pick = await vscode.window.showWarningMessage(`Delete ${b.name}?`,
        { modal: true, detail: b.app_installed ? `Gamey can delete the game itself too. ${how}` : "The game isn't installed. This removes Gamey's settings for it." },
        ...(b.app_installed ? [both, only] : [only]));
      if (pick && await quick(`Delete ${b.slug}`, ["bottle", "delete", b.slug, "--yes", ...(pick === both ? ["--with-game"] : [])])) await refresh();
      return;
    }
    const pick = await vscode.window.showWarningMessage(`Delete the bottle ${b.slug}? Its folder, the Wine prefix and everything installed in it are removed.`, { modal: true }, "Delete");
    if (pick === "Delete" && await quick(`Delete ${b.slug}`, ["bottle", "delete", b.slug, "--yes"])) await refresh();
  });
  reg("gamey.bottle.openFolder", async (n?: Node) => {
    const b = await pickBottle(n);
    if (b) vscode.commands.executeCommand("revealFileInOS", vscode.Uri.file(path.join(b.folder, "bottle.yml")));
  });
  reg("gamey.bottle.openLogs", async (n?: Node) => {
    const b = await pickBottle(n);
    if (!b) return;
    const logs = path.join(b.folder, "logs");
    const files = fs.existsSync(logs) ? fs.readdirSync(logs).map((f) => ({ f, t: fs.statSync(path.join(logs, f)).mtimeMs })).filter((x) => fs.statSync(path.join(logs, x.f)).isFile()).sort((a, c) => c.t - a.t) : [];
    if (files.length === 0) { vscode.window.showInformationMessage(`${b.slug} has no logs yet.`); return; }
    const pick = await vscode.window.showQuickPick(files.map((x) => ({ label: x.f, description: new Date(x.t).toLocaleString() })), { placeHolder: "Which log? (newest first)" });
    if (pick) vscode.window.showTextDocument(vscode.Uri.file(path.join(logs, pick.label)));
  });
  reg("gamey.bottle.openRecipe", async (n?: Node) => {
    const b = await pickBottle(n);
    const f = b && recipeFile(b.recipe);
    if (f) vscode.window.showTextDocument(f);
  });
  reg("gamey.bottle.addFeature", async (n?: Node) => {
    const b = await pickBottle(n);
    const root = workspaceRecipes();
    if (!b || !root) return;
    const have = new Set(b.features.map((f) => f.name));
    const all = fs.readdirSync(path.join(root, "features")).filter((f) => f.endsWith(".yml")).map((f) => f.slice(0, -4)).filter((f) => !have.has(f));
    const items = all.flatMap((f) => {
      const text = fs.readFileSync(path.join(root, "features", f + ".yml"), "utf8");
      // a feature that names no platform is for Windows games
      const platforms = /^ +platform:\s*(.*)$/m.exec(text)?.[1] ?? "windows";
      if (!platforms.includes(isMac(b) ? "macos" : "windows")) return [];
      return [{ label: f, detail: /^description:\s*(.*)$/m.exec(text)?.[1]?.replace(/^"|"$/g, "") }];
    });
    const pick = await vscode.window.showQuickPick(items, { placeHolder: `Switch a feature on for ${b.slug} only`, matchOnDetail: true });
    if (pick && await quick(`Add ${pick.label}`, ["bottle", "feature", "add", b.slug, pick.label])) await refresh();
  });
  reg("gamey.bottle.removeFeature", async (n?: Node) => {
    if (n?.kind !== "feature") return;
    if (await quick(`Remove ${n.feature.name}`, ["bottle", "feature", "remove", n.bottle.slug, n.feature.name])) await refresh();
  });

  // programs
  reg("gamey.program.start", async (n?: Node) => {
    if (n?.kind !== "program") return;
    await long(`Start ${n.program.name}`, ["start", n.bottle.slug, String(n.program.number)], false);
  });
  reg("gamey.program.pin", async (n?: Node) => {
    if (n?.kind !== "program") return;
    const name = await vscode.window.showInputBox({ prompt: "Name for the start entry", value: n.program.name });
    if (name && await quick("Pin", ["pin", n.bottle.slug, String(n.program.number), "--name", name])) await refresh();
  });
  reg("gamey.program.unpin", async (n?: Node) => {
    if (n?.kind === "program" && await quick("Unpin", ["unpin", n.bottle.slug, n.program.name])) await refresh();
  });

  // debug tags: the checkbox switches them on and off for the bottle
  context.subscriptions.push(bottleView.onDidChangeCheckboxState(async (e) => {
    for (const [n, state] of e.items) {
      if (n.kind !== "debugTag") continue;
      const on = state === vscode.TreeItemCheckboxState.Checked;
      await quick(`Debug tag ${n.tag.name}`, ["bottle", "debug", on ? "on" : "off", n.bottle.slug, n.tag.name]);
    }
    await refresh();
  }));

  // tools
  reg("gamey.steam.open", async () => {
    await long("Open Steam", ["steam", "open"]);
  });
  reg("gamey.steam.openMac", () => long("Open Steam for Mac", ["steam", "open", "--mac"], false));
  reg("gamey.steam.stop", () => long("Close Steam", ["steam", "stop"]));
  reg("gamey.steam.openIn", async () => {
    const steamBottles = model.bottles.filter((b) => b.features.some((f) => f.name === "steam-client"));
    const pick = await vscode.window.showQuickPick(steamBottles.map((b) => ({ label: b.slug, description: `${look(b).text} · ${b.recipe}` })), { placeHolder: "Open Steam in which game bottle? (Steam normally opens in its own bottle; a game closes it when it starts)" });
    if (pick) await long(`Open Steam (${pick.label})`, ["steam", "open", "--bottle", pick.label]);
  });
  reg("gamey.tools.prepare", async () => {
    const engine = model.bottles.find((b) => b.engine)?.engine ?? "cx-wine-26.3";
    if (await okWhilePlaying("Installing the build tools")) await long("Install build tools", ["engine", "prepare", engine]);
  });
  reg("gamey.tools.d3dmetal", () => long("Get Apple's D3DMetal", ["runtime", "get", "d3dmetal"]));
  reg("gamey.tools.updateRecipes", () => long("Update recipes", ["recipe", "update"]));
  reg("gamey.tools.gpuLog", () => long("D3DMetal log", ["gpu-log"]));
  reg("gamey.tools.playtestStatus", () => long("Play-test status", ["recipe", "status"]));

  // keep it fresh: after a bottle.yml changes, and the running state every few seconds while the side bar is visible
  model.changed(() => {
    const home = model.home?.bottles;
    if (home && !watcher) {
      watcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(vscode.Uri.file(home), "*/bottle.yml"));
      watcher.onDidChange(() => model.refresh("bottles"));
      watcher.onDidCreate(() => model.refresh("all"));
      watcher.onDidDelete(() => model.refresh("all"));
      context.subscriptions.push(watcher);
    }
  });
  let watcher: vscode.FileSystemWatcher | undefined;
  const timer = setInterval(() => {
    if (bottleView.visible) model.refresh("bottles");
  }, 5000);
  context.subscriptions.push({ dispose: () => clearInterval(timer) });
  context.subscriptions.push(bottleView.onDidChangeVisibility((e) => { if (e.visible) model.refresh("bottles"); }));

  refresh();
  return { refresh };
}

