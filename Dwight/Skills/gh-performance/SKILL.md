---
name: gh-performance
description: "Speed up a slow definition: measure, find the heavy steps, the usual slow patterns and faster forms."
---
# Performance

## Measure before you change
- Checkpoint first (`dw_checkpoint`) so you can compare and roll back.
- `gh_solve` and `gh_sweep` report solve times. Note the starting time; every change must beat it.
- Find what is heavy: item counts are the first suspect. `gh_data` shows how many items flow through each step; a step that turns 100 items into 100,000 is where the time goes.
- For a per-component profile, `gh_run_csharp` can read each object's `ProcessorTime` from `ghdoc.Objects` after a solve.

## The usual slow patterns
| Pattern | Faster form |
| --- | --- |
| A tree multiplies by accident (graft meets a long list) | Fix the matching (`gh-data-trees`); the result is usually also wrong |
| Boolean operations on many breps one by one | Fewer, larger operations; or a mesh route if exact breps are not needed |
| Surface Split / Brep Split with many cutters | Split once with all cutters; trim curves on the surface instead |
| Curve-curve or brep-brep intersection all against all | Filter candidates by bounding box first; use Closest Point where it serves |
| Lofts and sweeps rebuilt on every slider move | Put a Data Dam before them, or freeze the input |
| A script component with item access over thousands of items | List or tree access, one call that loops inside |
| Rendering many previews | Turn preview off on intermediate components (`gh_set_properties`, `preview: false`) |
| Text and panels showing large lists | Remove or collapse panels that show thousands of items |

## Switches for the person
- A Boolean Toggle wired to a Stream Gate or Data Dam lets the person run the expensive tail only when they want.
- Disabling a component (`enabled: false`) stops everything downstream of it; say so if you do.

## Verify you did not change the result
- `dw_compare` against the checkpoint: outputs should hold the same counts and ranges, only faster.
- `gh_verify` the main outputs; `gh_sweep` the slider that was slow.
- Report the before and after times.
