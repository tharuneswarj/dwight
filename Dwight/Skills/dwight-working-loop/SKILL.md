---
name: dwight-working-loop
description: "The loop for any change to a definition: read, expect, checkpoint, change, verify, tidy, and how to recover when a step goes wrong."
---
# The working loop

Use this for every request that changes the canvas. It is the long form of the working rules.

## 1. Read

- Start with `gh_read_document`. On a large definition, ask for `detail: "concise"` first, then read the part you need by `ids`.
- If the person points at something ("this", "these"), read with `selection: true`.
- Work only from the ids a read returned. Ids stay stable for the document; never guess one.
- To see what a component actually produced, use `gh_data` on its output. `gh_read_document` shows structure, not data.

## 2. Say what you expect

Before changing anything, write down for each output you care about:
- how many items, and how many branches;
- what type (Curve, Brep, Point, Number, Mesh ...);
- the number range, if it is numeric.

These become the `checks` of `gh_verify`. If you cannot say what you expect, read more first.

## 3. Checkpoint big changes

Before a change that touches more than a few components, or that you might want to undo as a whole, call `dw_checkpoint` with a short name ("before the facade grid"). Tell the person you did.

## 4. Change in few calls

- Place components with their values and wires in one `gh_add_components` call.
- Batch wiring in `gh_connect`, values in `gh_set_inputs`, mappings and nicknames in `gh_set_properties`.
- Each changing call is one Ctrl-Z for the person. Fewer, coherent calls make undo meaningful.

## 5. Verify

- Call `gh_verify` with the expectations from step 2. A change is not done until it passes.
- For a quick look at every error and warning, `gh_solve`.
- Before you hand back something the person will use, `gh_test` its main inputs with other values and `gh_sweep` any slider whose range could break it.

## 6. Tidy and report

- `gh_arrange` the components you placed (mode flow), and `gh_group` a finished step with a name.
- Report in a few lines: what you changed, what the check found.

## Recovering

- A check fails: read what was found, fix the cause, verify again. Do not stack a second fix on an unread failure.
- Several fixes in and it is getting worse: `dw_rollback` to the checkpoint and take a different approach. `dw_compare` shows what changed since the checkpoint.
- An error you do not understand: follow the skill `gh-debug`.
- A tool refuses: its message says what to change. Fix the call; do not repeat it unchanged.
- Never save, open or close a file unless the person asked (`gh_documents`).
