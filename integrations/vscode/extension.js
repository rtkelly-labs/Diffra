// The extension runs the diffra program and shows what it says. It has no logic of its own and no dependency.
const vscode = require("vscode");
const { execFile } = require("node:child_process");
const path = require("node:path");

const SCHEMA = "diffra-schema://schema/root-file.json";

function run(folder, args) {
  const program = vscode.workspace.getConfiguration("diffra").get("path");
  return new Promise((resolve) => {
    execFile(program, args, { cwd: folder, maxBuffer: 64 * 1024 * 1024 }, (error, stdout, stderr) => {
      resolve({ code: error ? (typeof error.code === "number" ? error.code : -1) : 0, stdout, stderr: error && typeof error.code !== "number" ? error.message : stderr });
    });
  });
}

function folderOf() {
  const active = vscode.window.activeTextEditor && vscode.workspace.getWorkspaceFolder(vscode.window.activeTextEditor.document.uri);
  const folder = active || (vscode.workspace.workspaceFolders || [])[0];
  return folder && folder.uri.fsPath;
}

async function check(folder, problems) {
  const file = path.join(folder, "diffra.yml");
  const ran = await run(folder, ["check", "--json"]);
  let found = [];
  if (ran.code !== 0) {
    try {
      found = JSON.parse(ran.stdout).problems;
    } catch {
      found = [ran.stderr.split("\n")[0]];
    }
  }
  problems.set(vscode.Uri.file(file), found.map((message) => new vscode.Diagnostic(new vscode.Range(0, 0, 0, 1), message, vscode.DiagnosticSeverity.Error)));
  return found.length;
}

// The report has no script, and this panel would not run one.
async function show(result) {
  const report = await vscode.workspace.fs.readFile(vscode.Uri.file(path.join(result, "report.html")));
  const panel = vscode.window.createWebviewPanel("diffra", "Diffra", vscode.ViewColumn.Beside, { enableScripts: false, localResourceRoots: [] });
  panel.webview.html = Buffer.from(report).toString("utf8");
}

async function activate(context) {
  const problems = vscode.languages.createDiagnosticCollection("diffra");
  context.subscriptions.push(
    problems,
    vscode.commands.registerCommand("diffra.check", async () => {
      const folder = folderOf();
      if (folder && (await check(folder, problems)) === 0) {
        vscode.window.showInformationMessage("diffra.yml is valid.");
      }
    }),
    vscode.commands.registerCommand("diffra.compare", async () => {
      const folder = folderOf();
      if (!folder) {
        return;
      }
      const target = vscode.workspace.getConfiguration("diffra").get("target");
      const out = path.join(folder, "diffra-result");
      const ran = await run(folder, ["compare", "--target", target, "-o", out]);
      if (ran.code === 0 || ran.code === 3) {
        await show(out);
      } else {
        vscode.window.showErrorMessage(ran.stderr.split("\n")[0] || "diffra compare failed.");
      }
    }),
    vscode.commands.registerCommand("diffra.open", async () => {
      const chosen = await vscode.window.showOpenDialog({ canSelectFolders: true, canSelectFiles: false, openLabel: "Open the result" });
      if (chosen) {
        await show(chosen[0].fsPath).catch(() => vscode.window.showErrorMessage("That folder has no report.html."));
      }
    }),
    vscode.workspace.onDidSaveTextDocument((document) => {
      const folder = vscode.workspace.getWorkspaceFolder(document.uri);
      if (folder && document.uri.fsPath === path.join(folder.uri.fsPath, "diffra.yml")) {
        check(folder.uri.fsPath, problems);
      }
    }),
  );

  // The schema comes from the installed program, so it is always the one that program follows.
  const yaml = vscode.extensions.getExtension("redhat.vscode-yaml");
  const api = yaml && (await yaml.activate());
  if (api && api.registerContributor) {
    api.registerContributor(
      "diffra",
      (resource) => (/\/diffra\.ya?ml$/.test(resource) ? SCHEMA : undefined),
      async () => (await run(folderOf(), ["schema"])).stdout,
    );
  }
}

module.exports = { activate, deactivate() {} };
