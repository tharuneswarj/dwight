---
name: gh-data-out
description: "Get numbers and text out: panels, schedules, CSV through scripts, user text, reading values back."
---
# Getting data out

## Show it on the canvas
- A Panel wired to an output shows its values; nickname it after what it shows.
- For a quick answer to the person, read the values yourself with `gh_data` (paged; `branch` narrows to one branch) and tell them. No canvas change needed.

## Build a schedule
- Compute the columns as parallel lists with matching item counts: names, areas, levels.
- Text Join or Concatenate builds one line per row; Format turns numbers into fixed decimals.
- Check the columns line up: `gh_verify` each with the same `count`. Mismatched counts are the usual error (`gh-data-trees`).
- Areas and volumes come from Area and Volume components; their numbers are in the document's units squared or cubed (`rh_read` gives the units).

## Write a file
- Only when the person asks, and only to a path they name or agree to.
- CSV: a C# script component (`gh_add_script`) with list access on each column and a Boolean Toggle input named "Write", so the file is written when the person flips it, not on every solve. Use `System.IO.File.WriteAllLines` and invariant culture for numbers.
- A one-off export of current values: `gh_run_csharp` reading the outputs from `ghdoc` and writing once.
- Excel: write CSV (Excel opens it), unless an Excel plugin is installed (`gh-plugins`).

## Attach data to Rhino objects
`rh_bake` with `userText` puts key and value pairs on each object, which Rhino's own tables and schedules can read.

## Check
- Read the file back (`gh_run_csharp` printing the first lines) or `gh_data` the strings before writing.
- Tell the person the path and the row count.
