# Dwight over MCP

MCP mode opens Grasshopper and Rhino to an app you already use: Claude Code, Codex or Claude Desktop. The app can read and change the definition you have open with the same 38 tools Dwight's own Build chat uses. It listens on this machine only. It is off until you turn it on.

MCP mode and **Run on** are separate switches. Run on chooses what answers Dwight's own tools; MCP mode lets an outside app in. You can use either, both or neither.

## Turn it on and connect an app

1. In Grasshopper open **Dwight > Settings... > MCP** and turn on **MCP mode**. The server starts now and with every Grasshopper from then on.
2. Click **Connect** beside **Claude Code**, **Codex** or **Claude Desktop**. Dwight lists the apps it finds installed.
3. Restart the app if it was open.

Claude Desktop connects through an extension, `Dwight.mcpb`. If Windows opens it, Desktop shows its install window. If not, Explorer opens on the file, and you install it in Desktop under **Settings > Extensions > Advanced settings > Install Extension**. Desktop says the extension is not verified by Anthropic; that is shown for every extension installed from a file.

Claude Code gets Dwight as a plugin, with Dwight's skills. Codex gets one marked block in `~/.codex/config.toml` and Dwight's skills in `~/.agents/skills`.

Once an app is connected its button reads **Disconnect**, which takes out only what Dwight added. An installed Desktop extension is Desktop's to remove, and the line under the button says where.

## How the connection works

Every app starts `dwight-mcp.exe`, a small relay Dwight keeps in `%APPDATA%\Dwight\bin` for your Windows account. It needs no admin rights and no token. The relay finds each Rhino that has Dwight's server running, so one entry reaches Rhino 7, 8 and 9. With more than one open, name the one you mean ("in Rhino 8"); each tool call says which Rhino it is for.

If Windows reserves Dwight's port or another program holds it, Dwight moves to another port and the command line says why. The relay follows it.

## What the app can do

The 38 tools, in families:

- **Read the definition**: `gh_read_document` (the whole definition, a selection, regions, a cluster, the layout, the session), `gh_find_components`, `gh_data`, `gh_trace`, `gh_documents`.
- **Change it**: `gh_add_components`, `gh_connect`, `gh_disconnect`, `gh_set_inputs`, `gh_set_properties`, `gh_replace`, `gh_delete`, `gh_move`, `gh_group`, `gh_arrange`.
- **Scripts**: `gh_add_script`, `gh_edit_script`, `gh_run_csharp`, `gh_run_python` (Python is not offered on Rhino 7).
- **Check its work**: `gh_solve`, `gh_verify`, `gh_test`, `gh_sweep`, `dw_diagnose`, `dw_geometry`, `gh_show`.
- **History**: `dw_checkpoint`, `dw_rollback`, `dw_compare`.
- **Rhino**: `rh_read`, `rh_command`, `rh_bake`, `rh_unbake`, `rh_reference`, `rh_capture`, `rh_run_csharp`. These work with no Grasshopper definition open. A few commands ask you first; the list is `CommandsAskFirst` in `%APPDATA%\Dwight\settings.json`.
- **Dwight's guides and memory**: `dw_guide` (the skills), `dw_memory` (with Projects (preview) on, see [Projects and memory](projects.md)).

A tool that names a component that is not installed, or a port that is not there, changes nothing and says what is installed or which ports exist.

## What Dwight does on every call

- Each change is **one undo step** (Ctrl-Z). `rh_run_csharp` is one Rhino undo step.
- Every change returns **what it changed**, and any error. The tools report; the app reads the result and calls `gh_solve` or `gh_verify` to check.
- `gh_run_python` and `gh_run_csharp` are the exception to one Ctrl-Z: Ctrl-Z removes what the script added to the canvas, but anything else it changed is not on Grasshopper's undo stack. Take a `dw_checkpoint` first when that matters.
- **Activity** in Dwight's dock lists each call: the app, what it did, and for a change, the components it touched. Click a row to select them. Turn on **Show reads** to see what the app inspected.
- **One change at a time.** While the app changes the canvas, Dwight's own tools wait, and the other way round. Reads can run alongside a change and answer once its solve has finished.

## Over MCP, the app is the gate

Over MCP Dwight raises no card. The app's own approvals are the ones that count: Claude Code, Codex or Desktop asks you before a tool that writes, unless you told it not to.

## What an app with other tools can read

The tools return what full control needs: stored values, panel text and script sources, and a script tool can read anything in the open Rhino and Grasshopper documents. An app with tools of its own - a file reader, a shell, another MCP server - can read more, such as the saved `.gh` file itself. That is between that app and you, not something Dwight sees or controls.
