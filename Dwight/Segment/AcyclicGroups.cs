using System;
using System.Collections.Generic;
using System.Linq;

namespace Dwight.Segment
{
  /// <summary>
  /// Make a partition's group graph ACYCLIC (Reorganise layout rework, Part A; design
  /// the layout rework design of 12 December 2026). Grasshopper refuses wire loops, so the
  /// component graph is a DAG and can always be drawn with every wire pointing right. A backward wire after a
  /// Reorganise exists only because the GROUPS depend on each other in a cycle (group A feeds B and B feeds A),
  /// which the two-level layout must then break by drawing one link backward. This pass removes such cycles
  /// at the source, so the layout never has to.
  ///
  /// Method, per strongly-connected component S of the group graph (Tarjan): over the nodes U of S's groups,
  /// take d(m) = the longest path to m inside U where an edge between two groups costs 1 and an edge inside
  /// one group costs 0; then split every group of S by d. Along any edge d never decreases, and across a group
  /// boundary it strictly increases, so every group edge among the pieces goes from a lower d to a higher d:
  /// the pieces are acyclic. Groups outside a cyclic SCC are never touched, and a group whose
  /// members all share one d inside its SCC keeps its id and members. Pieces below the size floor are then merged back into a
  /// wired neighbour only where the merge keeps the group graph acyclic.
  ///
  /// Deterministic (InstanceGuid tie-breaks), GH-free, unit-tested headlessly. If the node graph itself has a
  /// cycle (never true of a Grasshopper canvas), that SCC is left unchanged - the layout's own cycle breaking
  /// still applies there.
  /// </summary>
  internal static class AcyclicGroups
  {
    /// <summary>Rewrites <paramref name="macro"/> (node id -&gt; group id) in place. New group ids are allocated
    /// from <paramref name="nextGroupId"/>. Returns how many groups were split.</summary>
    public static int Enforce(
      Dictionary<int, int> macro, IReadOnlyList<SegEdge> edges, IReadOnlyDictionary<int, Guid> keyById,
      int minSize, ref int nextGroupId)
    {
      if (macro == null || macro.Count == 0) return 0;
      var nodeEdges = (edges ?? Array.Empty<SegEdge>())
        .Where(e => e.FromId != e.ToId && macro.ContainsKey(e.FromId) && macro.ContainsKey(e.ToId))
        .Distinct().ToList();

      var split = 0;
      var cyclic = CyclicComponents(macro, nodeEdges);
      foreach (var scc in cyclic)
      {
        var groups = new HashSet<int>(scc);
        var u = macro.Where(kv => groups.Contains(kv.Value)).Select(kv => kv.Key).ToList();
        var depth = CrossingDepth(u, nodeEdges, macro, keyById);
        if (depth == null) continue;   // the node graph is cyclic here: leave it to the layout

        foreach (var g in scc.OrderBy(x => x))
        {
          var members = u.Where(m => macro[m] == g).ToList();
          var byDepth = members.GroupBy(m => depth[m]).OrderBy(x => x.Key).ToList();
          if (byDepth.Count <= 1) continue;
          split++;
          // the lowest-depth piece keeps the group id; every other piece gets a fresh id
          foreach (var piece in byDepth.Skip(1))
          {
            var id = nextGroupId++;
            foreach (var m in piece) macro[m] = id;
          }
        }
      }

      if (split > 0 && minSize > 1) MergeSmallPieces(macro, nodeEdges, keyById, minSize);
      return split;
    }

    /// <summary>True when the group graph induced by <paramref name="macro"/> has no cycle.</summary>
    public static bool IsAcyclic(IReadOnlyDictionary<int, int> macro, IReadOnlyList<SegEdge> edges)
    {
      var list = (edges ?? Array.Empty<SegEdge>())
        .Where(e => e.FromId != e.ToId && macro.ContainsKey(e.FromId) && macro.ContainsKey(e.ToId)).ToList();
      return CyclicComponents(macro, list).Count == 0;
    }

    // ---- group-graph cycles ------------------------------------------------------------------------

    /// <summary>The non-trivial strongly-connected components of the group graph (Tarjan, iterative), each as
    /// its list of group ids, in a deterministic order.</summary>
    private static List<List<int>> CyclicComponents(IReadOnlyDictionary<int, int> macro, IReadOnlyList<SegEdge> edges)
    {
      var succ = new Dictionary<int, SortedSet<int>>();
      foreach (var g in macro.Values.Distinct()) succ[g] = new SortedSet<int>();
      foreach (var e in edges)
      {
        var a = macro[e.FromId]; var b = macro[e.ToId];
        if (a != b) succ[a].Add(b);
      }

      var index = new Dictionary<int, int>();
      var low = new Dictionary<int, int>();
      var onStack = new HashSet<int>();
      var stack = new Stack<int>();
      var result = new List<List<int>>();
      var next = 0;

      foreach (var root in succ.Keys.OrderBy(x => x))
      {
        if (index.ContainsKey(root)) continue;
        var work = new Stack<(int node, IEnumerator<int> it)>();
        index[root] = low[root] = next++; stack.Push(root); onStack.Add(root);
        work.Push((root, succ[root].GetEnumerator()));
        while (work.Count > 0)
        {
          var (v, it) = work.Peek();
          if (it.MoveNext())
          {
            var w = it.Current;
            if (!index.ContainsKey(w))
            {
              index[w] = low[w] = next++; stack.Push(w); onStack.Add(w);
              work.Push((w, succ[w].GetEnumerator()));
            }
            else if (onStack.Contains(w)) low[v] = Math.Min(low[v], index[w]);
          }
          else
          {
            work.Pop();
            if (work.Count > 0) { var p = work.Peek().node; low[p] = Math.Min(low[p], low[v]); }
            if (low[v] == index[v])
            {
              var comp = new List<int>();
              int w;
              do { w = stack.Pop(); onStack.Remove(w); comp.Add(w); } while (w != v);
              if (comp.Count > 1) { comp.Sort(); result.Add(comp); }
            }
          }
        }
      }
      return result.OrderBy(c => c[0]).ToList();
    }

    /// <summary>Longest path over the nodes <paramref name="u"/> where a cross-group edge costs 1 and a
    /// same-group edge costs 0. Null when the induced node graph has a cycle.</summary>
    private static Dictionary<int, int> CrossingDepth(
      List<int> u, IReadOnlyList<SegEdge> edges, IReadOnlyDictionary<int, int> macro, IReadOnlyDictionary<int, Guid> keyById)
    {
      var inU = new HashSet<int>(u);
      var succ = u.ToDictionary(n => n, n => new List<int>());
      var indeg = u.ToDictionary(n => n, n => 0);
      foreach (var e in edges)
      {
        if (!inU.Contains(e.FromId) || !inU.Contains(e.ToId)) continue;
        succ[e.FromId].Add(e.ToId); indeg[e.ToId]++;
      }
      Guid Key(int n) => keyById != null && keyById.TryGetValue(n, out var k) ? k : Guid.Empty;

      var depth = u.ToDictionary(n => n, n => 0);
      var ready = new SortedSet<(Guid, int)>(u.Where(n => indeg[n] == 0).Select(n => (Key(n), n)));
      var seen = 0;
      while (ready.Count > 0)
      {
        var first = ready.Min; ready.Remove(first);
        var n = first.Item2; seen++;
        foreach (var m in succ[n])
        {
          var w = macro[n] == macro[m] ? 0 : 1;
          if (depth[n] + w > depth[m]) depth[m] = depth[n] + w;
          if (--indeg[m] == 0) ready.Add((Key(m), m));
        }
      }
      return seen == u.Count ? depth : null;
    }

    /// <summary>Fold pieces smaller than <paramref name="minSize"/> into the neighbour group they share the
    /// most wires with, trying neighbours in order of wire count (ties by the neighbour's smallest member key),
    /// and only where the group graph stays acyclic. A piece with no safe neighbour stays as it is.</summary>
    private static void MergeSmallPieces(
      Dictionary<int, int> macro, IReadOnlyList<SegEdge> edges, IReadOnlyDictionary<int, Guid> keyById, int minSize)
    {
      Guid Key(int n) => keyById != null && keyById.TryGetValue(n, out var k) ? k : Guid.Empty;
      for (var pass = 0; pass < minSize; pass++)
      {
        var changed = false;
        var sizes = macro.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Count());
        foreach (var small in sizes.Where(kv => kv.Value < minSize).Select(kv => kv.Key).OrderBy(x => x).ToList())
        {
          var members = macro.Where(kv => kv.Value == small).Select(kv => kv.Key).ToList();
          if (members.Count == 0 || members.Count >= minSize) continue;
          var set = new HashSet<int>(members);
          var strength = new Dictionary<int, int>();
          foreach (var e in edges)
          {
            int other;
            if (set.Contains(e.FromId) && !set.Contains(e.ToId)) other = macro[e.ToId];
            else if (set.Contains(e.ToId) && !set.Contains(e.FromId)) other = macro[e.FromId];
            else continue;
            strength[other] = strength.TryGetValue(other, out var s) ? s + 1 : 1;
          }
          var minKey = macro.GroupBy(kv => kv.Value).ToDictionary(g => g.Key, g => g.Min(kv => Key(kv.Key)));
          foreach (var target in strength.OrderByDescending(kv => kv.Value).ThenBy(kv => minKey[kv.Key]).Select(kv => kv.Key))
          {
            foreach (var m in members) macro[m] = target;
            if (IsAcyclic(macro, edges)) { changed = true; break; }
            foreach (var m in members) macro[m] = small;   // undo: this merge would close a cycle
          }
        }
        if (!changed) break;
      }
    }
  }
}
