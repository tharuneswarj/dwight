---
name: rhino-checks
description: "Check geometry before trusting or baking it: units, tolerance, closed and valid breps, naked edges, sizes."
---
# Geometry checks

Run these before baking, exporting or handing geometry to someone who will build from it.

## Units and tolerance
- `rh_read` (no filter) gives the document's units and absolute tolerance. Numbers in the definition must agree with them: a 3000 that means millimetres is 3 kilometres in a metres file.
- Geometry smaller than the tolerance, or gaps larger than it, cause failed joins and booleans.

## Inside Grasshopper
- `gh_verify` with `type` ("Brep", "Mesh", "Curve") and `noNulls: true` on the output.
- `gh_data` shows each item's kind, and for breps whether they are solid.
- Is Solid / Brep Closed, Brep Edges (naked edges), Deconstruct Brep, Mesh components and Bounding Box find what is wrong; find them with `gh_find_components`.
- Expected size: `gh_data` on a Bounding Box or Dimensions output and compare with what the person described.

## In Rhino
- `rh_read` on baked ids gives each object's bounding box, a brep's face count and whether it is solid, a mesh's counts.
- For the full report, `rh_command` with `-_SelID <id>` then `-_Check`, or `-_ShowEdges` for naked edges (selection first, `-_SelNone` after).
- `-_SelDup` finds duplicates; deleting them is the person's call (delete is on the ask-first list).

## What good looks like
- Solids are closed, valid, with no naked edges, and positive volume.
- Curves are not degenerate (length above tolerance) and closed where a region is meant.
- Counts match what the logic says (one floor plate per level, one panel per grid cell).
- The bounding box matches the site or the person's numbers.

Report what you checked and what you found, including anything you could not check.
