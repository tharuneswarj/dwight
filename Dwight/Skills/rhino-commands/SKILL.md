---
name: rhino-commands
description: "Run Rhino commands with rh_command: scriptable forms, no dialogs, layers, units, reading results."
---
# Rhino commands

`rh_command` runs a command line in this Rhino as if typed. It works with no Grasshopper definition open.

## Write the scriptable form
- Prefix the command with `-` so no dialog opens, and `_` so it works in any language: `-_Layer`, `-_Export`, `-_Box`.
- Give every option on the line and end each prompt with `_Enter`: `-_Layer _New "Walls" _Enter _Enter`.
- Put names with spaces in double quotes.
- Coordinates are `x,y,z` in the document's units: `-_Box 0,0,0 10,10,0 5`.
- To act on objects, select them first: `-_SelID <guid>` or `-_SelLayer "Walls"`, then the command, then `-_SelNone` to finish clean.

## When a command is the wrong tool
- For work a command line does badly (many objects, computed positions, attributes, user text, layer settings), use `rh_run_csharp`: C# statements with `rhdoc` as the Rhino document, one Rhino Undo for the whole run, and the added objects returned with ids for `rh_read`.

## If it stops
- The answer says when a dialog opened or a command is waiting for input. Do not send more commands to push it through: stop and tell the person what is waiting.
- A command on the ask-first list (delete, purge, save, export, open, new, close, exit, as the person set them) is refused until the person says yes in this conversation. Ask, then call again with `personApproved: true`.

## Read the result
- The answer lists the objects the command added, deleted or changed, with ids (r1, r2 ...) for `rh_read`.
- `rh_read` reads objects by `ids`, `selection`, `type`, `layer` or `name`, with bounding boxes and key facts (length, solid or not, mesh counts).
- To look at the result, `rh_capture` saves a picture of a viewport.

## Units and tolerances
- `rh_read` with no filter returns the document's units and tolerances first. Read them before building geometry with numbers in it.
- Do not change units or tolerance without the person's say: `-_DocumentProperties` changes affect everything already modelled.

## Layers
- Create: `-_Layer _New "Site::Massing" _Enter` (a full path with `::` makes the parents).
- Make current: `-_Layer _Current "Site::Massing" _Enter`.
- Many layers or layer properties at once are easier and safer with `gh_run_csharp` against `rhdoc.Layers`.

## Undo
Rhino's own Undo reverses a command. Grasshopper's Ctrl-Z does not: tell the person when a step lives in Rhino's undo, not Grasshopper's.
