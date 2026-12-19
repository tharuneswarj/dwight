---
name: rhino-bake-and-export
description: "Bake results to Rhino with layers, names and user text, unbake, reference objects back, export without dialogs."
---
# Baking and exporting

## Bake
- `rh_bake` with the component or parameter `ids`, and optionally one `output`.
- Always give a `layer` by full path ("Site::Massing::Option A"); it is made with its parents if missing. Baking onto whatever layer is current scatters results.
- `name` and `userText` (key and value pairs) travel with every object: use them so the person can find and schedule what was baked ("option": "A", "level": "3").
- `colour` only when the person asks; by layer is the default and the better habit.
- The answer returns the Rhino ids. Check them with `rh_read` (counts, solid or not) before telling the person it is done.

## Undo a bake
- `rh_unbake` with the same canvas ids removes exactly what Dwight baked from them in this session, and nothing else.
- Rhino's Undo also reverses a bake. Grasshopper's Ctrl-Z does not.

## Before baking
- Verify the output (`gh_verify`): baking nulls or invalid geometry makes a mess in the model.
- Run the checks in `rhino-checks` on anything that must be solid or clean.
- Bake once per option; re-baking without unbaking doubles the objects.

## Reference Rhino objects into Grasshopper
- `rh_reference` with Rhino ids (r1, r2 ... from `rh_read` or `rh_command`) puts them into a parameter, like Set one/multiple, so the definition follows them when they change.
- Give `into` to fill an existing free parameter, or let Dwight place a Geometry parameter.

## Export without dialogs
- Select what to export, then the scriptable export: `-_SelLayer "Site::Massing"`, then `-_Export "C:\path\file.dwg" _Enter`, then `-_SelNone`. Formats with options take them on the line; end every prompt with `_Enter`.
- Export is on the ask-first list: ask the person, then call `rh_command` with `personApproved: true`.
- Never overwrite a file the person did not name.

## Saving the Grasshopper file
`gh_documents` with `save` or `saveAs`, only when the person asked in this conversation.
