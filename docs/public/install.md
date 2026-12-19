# Install

## Requirements

- **Windows**, and **Rhino 7**, **Rhino 8 (8.24 or later)** or **Rhino 9**. Rhino 7 runs on .NET Framework 4.8; Rhino 8 and 9 run the .NET 8 build.
- Something to run on: an API key from a model provider (see [Providers and keys](providers-and-keys.md)), a local Ollama install if you want nothing to leave your machine, or your own installed and signed-in Claude Code or Codex.

## Installing

Dwight is packaged for Rhino's package manager (Yak); the package definition is `packaging/manifest.yml` in the repository. Rhino 7 has its own package and Rhino 8 and 9 share one; install Dwight from the package manager (`_PackageManager`) of each Rhino you use, then restart Rhino and open Grasshopper. A **Dwight** menu appears in Grasshopper's menu bar.

A build from source goes into each Rhino's own package folder, `%APPDATA%\McNeel\Rhinoceros\packages\<7.0|8.0|9.0>\Dwight\<version>-dev\` (`dotnet build Dwight/Dwight.csproj` does this copy for you, and `-p:CI=true` skips it; close Rhino first, because a running Rhino holds the file and the copy then fails). Never copy Dwight into `Grasshopper\Libraries`, which Rhino 7 and 8 both load.

## First run

1. The tour opens the first time. Its **Set up** step asks what Dwight runs on: **API key**, **Claude Code** or **Codex**, and links to MCP mode if you want to connect an outside app ([Dwight over MCP](mcp.md)).
2. With API key, choose **Dwight > Settings...**, pick a provider and paste your key; it is stored in the Windows Credential Manager, never in a plain file. With Claude Code or Codex, Dwight uses the app's own sign-in.
3. Select some components on the canvas.
4. Press **Ctrl+Shift+Right-click** on the canvas. The five verbs appear at the cursor. The same actions are under the **Dwight** menu.

The tour can be closed at any point and replayed from Settings.

If something wedges, **Dwight > Restart Dwight** drops the running task and resets Dwight; a **Stop** button cancels a run in progress.

## What Dwight stores on your machine

- Your API keys: Windows Credential Manager, one entry per provider.
- `%APPDATA%\Dwight\settings.json`: your settings.
- `%APPDATA%\Dwight\sessions\`: your command history and Build conversations, one file per Grasshopper document, so they survive a restart, a move and Save-As.
- `%APPDATA%\Dwight\labelcache.json`: cached region labels, so the same shape of graph is not labelled (and billed) twice.
- `%APPDATA%\Dwight\bin\`: `dwight-mcp.exe`, the relay an outside app starts in MCP mode, and `Dwight.mcpb` for Claude Desktop.
- `%APPDATA%\Dwight\mcp.json`: MCP mode's settings.
- With Projects (preview) on: `%APPDATA%\Dwight\user\` and `%APPDATA%\Dwight\projects\` (see [Projects and memory](projects.md)).
