// Gamey Recipes for VS Code: starts `gamey lsp` (the language server inside Gamey's own command line) for the YAML
// files under a recipes/ folder, and adds a few commands. Everything Gamey knows about the format (keys, checks,
// features) comes from the server, so this file stays small.

import * as cp from "child_process";
import * as fs from "fs";
import * as path from "path";
import * as vscode from "vscode";
import { LanguageClient, LanguageClientOptions, ServerOptions, TransportKind } from "vscode-languageclient/node";
import { cliEnv, findCli, output, recipesRootOf as recipesRoot, setOutput } from "./cli";
import { registerSidebar } from "./sidebar";
import { registerBlocks } from "./blocks";

let client: LanguageClient | undefined;
/** The language client writes here; "Gamey" stays plain text for command output. */
let serverLog: vscode.LogOutputChannel;

const selector = [{ scheme: "file", language: "yaml", pattern: "**/recipes/**/*.yml" }];

export async function activate(context: vscode.ExtensionContext) {
  setOutput(vscode.window.createOutputChannel("Gamey"));
  serverLog = vscode.window.createOutputChannel("Gamey Language Server", { log: true });
  context.subscriptions.push(serverLog);
  registerSidebar(context);
  registerBlocks(context, () => client);
  context.subscriptions.push(
    output,
    vscode.commands.registerCommand("gamey.inspectRecipe", () => runOnRecipe(false)),
    vscode.commands.registerCommand("gamey.checkFit", () => runOnRecipe(true)),
    vscode.commands.registerCommand("gamey.newFile", (folder?: vscode.Uri) => newFile(folder)),
    vscode.commands.registerCommand("gamey.openProtocol", openProtocol),
    vscode.commands.registerCommand("gamey.restartServer", async () => {
      await client?.stop();
      client = undefined;
      await start(context);
    }),
    vscode.workspace.onDidChangeConfiguration(async (e) => {
      if (e.affectsConfiguration("gamey.cliPath") || e.affectsConfiguration("gamey.checkCode")) {
        await vscode.commands.executeCommand("gamey.restartServer");
      }
    }),
  );
  await start(context);
}

export async function deactivate() {
  await client?.stop();
}

async function start(context: vscode.ExtensionContext) {
  const cli = findCli();
  if (!cli) {
    const pick = await vscode.window.showWarningMessage(
      "Gamey Recipes needs the gamey program. Build it (dotnet build src/Gamey.Cli), install Gamey.app, or set its path.",
      "Set path",
    );
    if (pick) await vscode.commands.executeCommand("workbench.action.openSettings", "gamey.cliPath");
    return;
  }
  output.appendLine(`Starting ${cli} lsp`);
  const server: ServerOptions = { command: cli, args: ["lsp"], transport: TransportKind.stdio };
  const config = vscode.workspace.getConfiguration("gamey");
  const options: LanguageClientOptions = {
    documentSelector: selector,
    outputChannel: serverLog,
    initializationOptions: { checkCode: config.get<boolean>("checkCode", true) },
    synchronize: { fileEvents: vscode.workspace.createFileSystemWatcher("**/recipes/**/*.yml") },
    middleware: {
      provideInlayHints: (doc, range, token, next) =>
        vscode.workspace.getConfiguration("gamey").get<boolean>("showDescriptions", true) ? next(doc, range, token) : [],
    },
  };
  client = new LanguageClient("gamey", "Gamey Recipes", server, options);
  context.subscriptions.push(client);
  await client.start();
}

/** `gamey recipe inspect <setup> [--fits]` for the open setup, shown in the Gamey output. */
async function runOnRecipe(fits: boolean) {
  const editor = vscode.window.activeTextEditor;
  const cli = findCli();
  if (!editor || !cli) return;
  const file = editor.document.uri.fsPath;
  const root = recipesRoot(file);
  if (!root || path.dirname(file) !== root) {
    vscode.window.showInformationMessage("Open a setup recipe (a file directly in recipes/, like overwatch-steam.yml) to inspect it.");
    return;
  }
  if (editor.document.isDirty) await editor.document.save();
  const name = path.basename(file, ".yml");
  const args = ["recipe", "inspect", name, ...(fits ? ["--fits"] : [])];
  output.clear();
  output.show(true);
  output.appendLine(`$ gamey ${args.join(" ")}\n`);
  const proc = cp.spawn(cli, args, { env: { ...cliEnv(), GAMEY_RECIPES: root } });
  proc.stdout.on("data", (d) => output.append(d.toString()));
  proc.stderr.on("data", (d) => output.append(d.toString()));
}

const kinds: { label: string; folder: string; description: string }[] = [
  { label: "Setup recipe", folder: "", description: "How one game from one store is set up, for Windows or Mac games (most common)" },
  { label: "Game", folder: "games", description: "What the Library shows; points at its setups" },
  { label: "Feature", folder: "features", description: "A ready-made behaviour setups switch on" },
  { label: "Test", folder: "tests", description: "A measurement or check run inside a bottle" },
];

/** Asks what to make and how to call it, creates the file in the right folder and offers its template. */
async function newFile(folder?: vscode.Uri) {
  const start = folder?.fsPath ?? vscode.window.activeTextEditor?.document.uri.fsPath;
  let root = start ? recipesRoot(start + path.sep + "x") ?? recipesRoot(start) : undefined;
  if (!root) {
    const found = await vscode.workspace.findFiles("**/recipes/features/*.yml", "**/{dist,node_modules}/**", 1);
    root = found.length ? path.dirname(path.dirname(found[0].fsPath)) : undefined;
  }
  if (!root) {
    vscode.window.showWarningMessage("No recipes folder found in this workspace.");
    return;
  }
  const kind = await vscode.window.showQuickPick(kinds, { placeHolder: "What do you want to make?" });
  if (!kind) return;
  const name = await vscode.window.showInputBox({
    prompt: "File name (small letters, digits and dashes), e.g. mygame-steam",
    validateInput: (v) => (/^[a-z0-9][a-z0-9-]*$/.test(v) ? undefined : "Use small letters, digits and dashes"),
  });
  if (!name) return;
  const file = path.join(root, kind.folder, name + ".yml");
  if (fs.existsSync(file)) {
    vscode.window.showWarningMessage(`${path.relative(root, file)} exists already.`);
    return;
  }
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, "");
  const doc = await vscode.workspace.openTextDocument(file);
  await vscode.window.showTextDocument(doc);
  // the server offers "New <kind> file" first in an empty file
  setTimeout(() => vscode.commands.executeCommand("editor.action.triggerSuggest"), 400);
}

async function openProtocol() {
  const found = await vscode.workspace.findFiles("**/docs/protocol.md", "**/node_modules/**", 1);
  if (found.length) await vscode.commands.executeCommand("markdown.showPreview", found[0]);
  else vscode.window.showInformationMessage("docs/protocol.md is in the Gamey repository.");
}
