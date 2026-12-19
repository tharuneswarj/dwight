# Path patterns and common reshapes

## Path Mapper (Lexical) masks
- `{A;B} -> {B;A}` swaps the two levels (rows become columns). Flip Matrix does the same for a simple grid.
- `{A;B} -> {A}` merges every B branch into its A parent (one level up).
- `{A;B}(i) -> {A;B;i}` grafts every item.
- `{A;B}(i) -> {i}` collects item i of every branch into branch i (transpose by item).
- `{A;B} -> {A;B%2}` splits each A into two alternating groups.

## Common reshapes
- Grid of points: Square and Rectangular give one branch per line of the grid. Check which way they run with `gh_data`; Flip Matrix swaps rows and columns.
- Pair each curve with its own divide points: keep the curve list un-grafted; Divide Curve already returns one branch per curve.
- Loft each row of curves: one branch per loft, curves in order in each branch.
- Join per branch: Join Curves works per branch; flatten first to join everything.
- Shift Paths with offset -1 removes the first path index (like Simplify, but explicit).
- Trim Tree with depth 1 removes the last index (merges the innermost branches).

## Reading a path
`{0;3}(5)` is item 5 of branch `{0;3}`. Indices start at 0. Two trees match branch by branch in order, not by name: the fourth branch of one pairs with the fourth branch of the other, whatever their paths say. Paths of different depth still pair, but they are a sign the structures have drifted.
