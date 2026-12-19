using System;
using System.Collections.Generic;
using System.Linq;

namespace Dwight.Layout
{
  /// <summary>
  /// gh_arrange's group plan, GH-free so it is tested headless. The tool lays out what is already on the canvas without
  /// creating or naming groups (that is Reorganise's work), so the only question is which components move together:
  /// "keep" holds each component with the smallest Grasshopper group it is in; "ignore" lays everything out as loose
  /// components. Flow takes loose components as they are; the other arrangements place clusters, so there every loose
  /// component joins the loose components it is wired to, and each such island becomes a cluster.
  /// </summary>
  internal static class ArrangeGroups
  {
    public static bool TryParseMode(string s, out ArrangementMode mode)
    {
      switch ((s ?? "flow").Trim().ToLowerInvariant())
      {
        case "flow": mode = ArrangementMode.Flow; return true;
        case "compact": mode = ArrangementMode.Compact; return true;
        case "hchain": case "horizontal": mode = ArrangementMode.HorizontalChain; return true;
        case "vertical": mode = ArrangementMode.Vertical; return true;
        case "grid": mode = ArrangementMode.Grid; return true;
        default: mode = ArrangementMode.Flow; return false;
      }
    }

    /// <summary>The cluster map the layout takes. <paramref name="groupOf"/> holds each grouped component's group
    /// (0 or more); a component missing from it is loose. Cluster ids are dense from 0, groups first.</summary>
    public static Dictionary<int, int> Plan(ArrangementMode mode, IReadOnlyList<int> ids,
      IReadOnlyList<(int From, int To)> wires, IReadOnlyDictionary<int, int> groupOf)
    {
      var map = new Dictionary<int, int>();
      var dense = new Dictionary<int, int>();
      foreach (var id in ids)
      {
        if (groupOf == null || !groupOf.TryGetValue(id, out var g) || g < 0) continue;
        if (!dense.TryGetValue(g, out var c)) { c = dense.Count; dense[g] = c; }
        map[id] = c;
      }
      if (mode == ArrangementMode.Flow) return map;   // Flow lays loose components out on their own

      // the other arrangements place clusters: loose components wired to each other form one island each
      var loose = ids.Where(id => !map.ContainsKey(id)).ToList();
      var index = new Dictionary<int, int>();
      for (var i = 0; i < loose.Count; i++) index[loose[i]] = i;
      var parent = Enumerable.Range(0, loose.Count).ToArray();
      int Find(int x) { while (parent[x] != x) { parent[x] = parent[parent[x]]; x = parent[x]; } return x; }
      foreach (var (a, b) in wires ?? Array.Empty<(int, int)>())
        if (index.TryGetValue(a, out var ia) && index.TryGetValue(b, out var ib))
        { var ra = Find(ia); var rb = Find(ib); if (ra != rb) parent[Math.Max(ra, rb)] = Math.Min(ra, rb); }

      var next = dense.Count;
      var islandCluster = new Dictionary<int, int>();
      for (var i = 0; i < loose.Count; i++)
      {
        var r = Find(i);
        if (!islandCluster.TryGetValue(r, out var c)) { c = next++; islandCluster[r] = c; }
        map[loose[i]] = c;
      }
      return map;
    }
  }
}
