---
name: gh-scripting
description: "C# and Python script components and one-off scripts on Rhino 7, 8 and 9: ports, access, conversion, which tool to use."
---
# Scripting

## Choose the right tool
- A **script component** (`gh_add_script`, `gh_edit_script`) stays in the definition and recomputes with it. Use it when no installed component does the job.
- A **one-off script** (`gh_run_csharp`, or `gh_run_python` where Python 3 exists) runs once against the open documents and is gone. Use it to inspect or change the canvas or the Rhino document in ways the other tools do not cover (bulk renames, reading a plugin's object model, building many components at once).
- Prefer native components when they exist; a script is harder for the person to read and edit.

## Which languages, which Rhino
- Rhino 8 and 9: C# (Rhino's own script component) and Python 3. Inputs arrive as `object` in C#: convert explicitly (`System.Convert.ToDouble(x)`, `(Curve)x`).
- Rhino 7: C# only through Dwight, and the compiler is C# 5: no `var` pattern matching, no string interpolation `$"..."`, no `?.`, no expression-bodied members, no tuples. Write plain C# 5.
- `gh_run_python` is not offered on Rhino 7.

## Script components
- `gh_add_script` takes `language`, the whole `source`, `inputs` (each `name` and `access`: item, list or tree) and `outputs` (names).
- Access matters: `item` runs the script once per item; `list` hands the whole list; `tree` hands the DataTree. Wrong access is the most common script bug (the script runs a thousand times, or sees one item).
- In C#, assign outputs to the variables named in `outputs`. In Python, assign the output names.
- After placing or editing, call `gh_solve`: compile errors and runtime errors come back there.
- `gh_edit_script` with only `source` keeps ports and id. With `inputs` or `outputs` it rebuilds the component: the id changes (the answer gives the new one), and wires on removed ports are listed as dropped.

## One-off scripts
- `gh_run_csharp`: statements only, no class or Main. `ghdoc` is the Grasshopper document, `rhdoc` the Rhino document, `Print(x)` writes to the result. Add `using` lines first for anything not already imported.
- Give a short `purpose`: it names the undo entry and the history row.
- One Ctrl-Z removes what the script ADDED to the canvas. Other changes (Rhino objects, edited values) are not on Grasshopper's undo stack: checkpoint first (`dw_checkpoint`) when it edits.
- Never record undo events yourself inside a script: a second record breaks Ctrl-Z.

## Good habits
- Validate inputs at the top and return early with a clear message rather than throwing.
- Keep geometry in the document's units and tolerance (`rhdoc.ModelAbsoluteTolerance`).
- Name the script component (`nickname`) after what it does.
- After it runs, `gh_verify` its outputs like any other component.
