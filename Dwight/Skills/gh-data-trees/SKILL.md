---
name: gh-data-trees
description: "Data trees: graft, flatten, simplify, paths, list matching and the usual count mismatches."
---
# Data trees

Every Grasshopper port holds a tree: branches named by paths like `{0;2}`, each holding a list of items. Most wrong results are tree problems, not geometry problems.

## Look before you fix

- `gh_data` on an output shows its branches, their paths and item counts. Read both sides of a wire that misbehaves.
- `gh_verify` can check `branches` and `count` as well as type.

## The four port switches

Set with `gh_set_properties` on a port (`mapping`, `simplify`, `reverse`):

- **graft** (`mapping: "graft"`): every item gets its own branch. Use it when each item should be treated on its own downstream, e.g. one point per branch so each point pairs with a whole list.
- **flatten** (`mapping: "flatten"`): everything into one branch `{0}`. Use it when the structure no longer matters, e.g. before a Bounding Box of everything. It throws away the pairing information.
- **simplify** (`simplify: true`): drops the path indices every branch shares. Use it when paths grew long (`{0;0;0;1}`) and stop matching a neighbour.
- **reverse** (`reverse: true`): reverses each list.

Prefer setting the switch on the input that needs it. A Graft Tree or Flatten Tree component does the same, visibly; use one when the person should see the step.

## How components match their inputs

- Lists of different length: by default the shortest is repeated at its last item (longest list). Longest List, Shortest List and Cross Reference components change that.
- Two trees: branches pair by index, not by path name. The last branch repeats if one side has fewer.
- One list against many branches: the single list is reused for each branch.

So: ten start points and ten end points into Line give ten lines, item by item. Graft the start points and each one meets the whole list of end points: a hundred lines.

## The usual mismatches

| Symptom | Likely cause | Fix |
| --- | --- | --- |
| Far more results than expected | A tree met a list item by item where you wanted one per branch | Graft the single item or flatten the other side |
| Far fewer results, last item repeated | Lists of unequal length, longest list padding | Check counts with `gh_data`; trim or Cross Reference |
| Results pair the wrong items | Paths differ in depth | Simplify both inputs, or Path Mapper / Trim Tree |
| One branch per item where you wanted lists | An upstream graft | Flatten or Trim Tree before the component |
| Null items in output | Unequal branches, or a failed item | `gh_verify` with `noNulls`; Clean Tree removes nulls |

## Components that reshape trees

Find them with `gh_find_components`: Graft Tree, Flatten Tree, Simplify Tree, Trim Tree, Path Mapper, Partition List, Shift Paths, Clean Tree, Entwine, Explode Tree, Merge, Flip Matrix, Tree Branch, Tree Statistics.

Path Mapper patterns and common reshapes are in `references/paths.md` (read it with `dw_guide` and `file: "references/paths.md"`).

## Verify

After a tree change, `gh_verify` the output with `branches` and `count` (or `minCount`) so a wrong structure fails loudly.
