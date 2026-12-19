---
name: gh-document-a-definition
description: "Make a definition readable for someone else: layout, groups, names, notes, a handover check."
---
# Documenting a definition

A readable definition is one a colleague can open, understand and change without asking. Dwight's Explain and Reorganise verbs do parts of this; these are the rules when you do it with tools.

## Layout
- Inputs on the left, outputs on the right, wires running forward. `gh_arrange` (mode flow, `inputsColumn: true`) does this for a selection or the whole canvas; it only moves things and refuses a move that would change the result.
- One group per step of the logic (`gh_group` with a name that says what the step does: "Floor plates", "Facade grid").
- Keep related groups close; leave space between stages.

## Names
- Nickname every input the person will touch after what it means: "Floor height (m)", not "N".
- Nickname script components and anything whose type does not say what it does here (`gh_set_properties`, `nickname`).
- Name outputs that leave the definition (baked or exported) after what they are.

## Notes
- A Panel with a short sentence at the top left: what the definition does, its inputs, its outputs, the units.
- A short Panel beside any step that is not obvious: why it is done this way.
- Do not narrate every component. Explain intent, not mechanics.

## Inputs
- Sliders with sensible domains and units in their names. Integer rounding for counts.
- Constants the person should not change: stored values, not sliders.
- Inputs from Rhino (referenced geometry) in one group, named after the layer or object they come from.

## Handover check
1. `gh_solve`: no errors; any warning left is explained in a note.
2. `gh_test` the main inputs at a couple of other values.
3. Disabled or orphaned components removed (`gh_delete` after `gh_trace` shows nothing depends on them), or explained.
4. The top note lists required plugins (`gh-plugins`).

Ask before deleting anything you did not add.
