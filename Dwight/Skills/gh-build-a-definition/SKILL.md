---
name: gh-build-a-definition
description: "Build or extend a definition: find installed components, place them with values and wires in one call, name, arrange, verify."
---
# Building a definition

## Plan first
1. Read what is there (`gh_read_document`, concise on a big file) and find where the new part connects.
2. Sketch the chain in words: inputs -> steps -> outputs, with what each output should hold (see `dwight-working-loop`).
3. Prefer native components. Script only when nothing installed does the job or the person asks (`gh-scripting`).

## Find the components
- `gh_find_components` with a few words ("divide curve", "loft") before placing anything you are not certain of. Use the exact name it returns.
- When a name is shared (e.g. several plugins have "Offset"), use the qualified form "Category > Subcategory > Name" it gives.
- Never invent a component. Plugins may not be installed; see `gh-plugins`.

## Place in one call
`gh_add_components` takes a list of components and the wires between them:
- Refer to a component added in the same call by its index: `{"new": 0, "port": "C"}`. Refer to an existing one by id: `{"id": 12, "port": "G"}`.
- Ports go by name, nickname or 0-based index. A standalone parameter (slider, panel) has one output: omit `port`.
- Set starting values in the same call: `slider` with `min`, `max`, `value` (and `rounding: "integer"` for counts), `text` for a Panel, `value` for a parameter or an unwired input.
- Omit `x` and `y` to let Dwight place them beside what is there; arrange afterwards.
- The answer gives each new id and its ports. Keep them for later calls.

## Inputs the person will touch
- Expose real design inputs as Number Sliders with sensible domains and nicknames ("Floor count", "Bay width").
- A count is an integer slider; a length uses the document's units (check with `rh_read`).
- Constants that never change can be stored values on the input rather than sliders.

## After placing
1. `gh_verify` the outputs you care about.
2. Name with `gh_set_properties` (`nickname`) anything whose purpose is not obvious from its type.
3. `gh_arrange` the new ids (mode flow) so wires run left to right; `gh_group` the finished step with a name.
4. If the definition feeds Rhino geometry the person will use, check it (`rhino-checks`).

## Changing what exists
- Swap a component for another and keep its wires: `gh_replace`.
- Rewire: `gh_disconnect` then `gh_connect`, or `gh_connect` alone to add.
- Values: `gh_set_inputs`. Data mapping (graft, flatten): `gh_set_properties` (`gh-data-trees`).
- Remove: `gh_delete` - check first with `gh_trace` (downstream) what depends on it.

## Patterns worth knowing
- Panels show data; a Panel downstream of an output is the quickest way for the person to see a value.
- A Boolean Toggle in front of a heavy branch lets the person switch it off (see `gh-performance`).
- Repeat a step per item by giving it a list or tree, not by copying components.
