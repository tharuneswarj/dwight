---
name: gh-debug
description: "Find why an output is wrong, empty or red: trace upstream to the first fault, read the data, fix the cause, verify."
---
# Debugging a definition

## 1. Name the symptom
Ask or read what is wrong: an error (red), a warning (orange), an empty output, the wrong count, the wrong geometry, or too slow (see `gh-performance`).

## 2. See every message
`gh_solve` lists every component's errors and warnings. On a big file, start here rather than reading everything.

## 3. Go to the first fault
- `gh_trace` from the component whose output is wrong, `direction: "upstream"`. It lists what feeds it, nearest first, and names `firstFault`: the nearest object with an error (else a warning).
- Errors downstream of the first fault are usually consequences. Fix the first one, solve, and look again.

## 4. Read the data on both sides
- `gh_data` on the input of the faulty component and on the output that feeds it. Compare item counts, branches and types.
- Most faults are one of:
  - **No data**: an input is empty because something upstream produced nothing or a wire is missing (`gh_read_document` shows the wires).
  - **Wrong type**: a conversion failed ("Data conversion failed from Text to Curve"). Look for a Panel or a script output feeding a geometry input.
  - **Tree mismatch**: counts multiply or shrink unexpectedly (`gh-data-trees`).
  - **Invalid geometry**: a degenerate curve, a zero-length vector, a self-intersecting loft. Read the warning text.
  - **Values out of range**: a slider at 0 where a count or a divisor is needed.
  - **Disabled component**: `enabled: false` stops a branch silently.

## 5. Fix the cause, not the symptom
- Change the smallest thing that removes the cause: a wire, a mapping, a value, a component.
- Checkpoint first (`dw_checkpoint`) if the fix is more than one call.
- Do not suppress an error by disabling the component or by cleaning nulls away unless that is truly what is wanted - say so if you do.

## 6. Verify and explain
- `gh_verify` the output that was wrong, with what it should hold.
- `gh_sweep` the slider that triggered the fault, if one did, to show the fix holds over its range.
- Tell the person in a sentence or two what was wrong and what you changed.

## When nothing is wrong on the canvas
- Units: a definition built in millimetres run in metres gives tiny or huge results (`rh_read` shows the document's units; see `rhino-checks`).
- Referenced Rhino geometry changed or was deleted: parameters that hold Rhino references go empty.
- A plugin is missing: its components show as missing objects (`gh-plugins`).
