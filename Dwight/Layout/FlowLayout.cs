using System;
using System.Collections.Generic;
using System.Linq;

namespace Dwight.Layout
{
  /// <summary>A component for the Flow layout: its stable identity, measured size, how many input and output
  /// params it has (for port heights), whether it is an input widget (slider, toggle, value list, an unfed
  /// panel), and where the author had it (the seed for the vertical order, so a re-run respects their reading).</summary>
  internal readonly struct FlowNode
  {
    public readonly int Id;
    public readonly Guid Key;
    public readonly double Width, Height;
    public readonly int Inputs, Outputs;
    public readonly bool IsInput;
    public readonly double PriorX, PriorY;
    /// <summary>Tidy I/O: <see cref="RoleIn"/> for a group's boundary input param, <see cref="RoleOut"/> for its
    /// boundary output param, <see cref="RoleNone"/> for everything else. Read only with StagedGroups.</summary>
    public readonly int Role;
    public const int RoleNone = 0, RoleIn = 1, RoleOut = 2;
    public FlowNode(int id, Guid key, double width, double height, int inputs = 1, int outputs = 1,
                    bool isInput = false, double priorX = 0, double priorY = 0, int role = RoleNone)
    {
      Id = id; Key = key; Width = width; Height = height;
      Inputs = Math.Max(1, inputs); Outputs = Math.Max(1, outputs);
      IsInput = isInput; PriorX = priorX; PriorY = priorY; Role = role;
    }
    public FlowNode WithRole(int role) => new FlowNode(Id, Key, Width, Height, Inputs, Outputs, IsInput, PriorX, PriorY, role);
  }

  /// <summary>A wire for the Flow layout, with the output index on the source and the input index on the
  /// target (-1 when unknown: the wire then attaches at the node's middle).</summary>
  internal readonly struct FlowEdge : IEquatable<FlowEdge>
  {
    public readonly int FromId, ToId, FromPort, ToPort;
    public FlowEdge(int fromId, int toId, int fromPort = -1, int toPort = -1)
    { FromId = fromId; ToId = toId; FromPort = fromPort; ToPort = toPort; }
    public bool Equals(FlowEdge o) => FromId == o.FromId && ToId == o.ToId && FromPort == o.FromPort && ToPort == o.ToPort;
    public override bool Equals(object obj) => obj is FlowEdge o && Equals(o);
    public override int GetHashCode() => ((FromId * 397) ^ ToId) * 397 ^ (FromPort * 31 + ToPort);
  }

  /// <summary>
  /// The Flow arrangement (Reorganise layout rework, Part B; design
  /// the layout rework design of 12 December 2026). One global layered layout of every component
  /// instead of the two-level "groups first, then boxes" layout, so:
  ///   - every wire runs left to right by construction: each node sits in a column (layer) strictly right of
  ///     every node that feeds it, and columns never overlap;
  ///   - groups are horizontal BANDS: a group's members stay together in every column, a group never
  ///     interleaves with another, and two groups that share columns are stacked with a gap (no box overlap);
  ///     groups on disjoint columns may share height, which keeps the canvas compact;
  ///   - inputs (sliders, toggles, value lists) sit one column before what they feed, or - with the inputs
  ///     column - in one column at the left of their group;
  ///   - ports count: a wire's height is its param's height on the component, so ordering and straightening
  ///     work on the wires' real ends and chains run straight.
  /// The vertical order is seeded from the author's own layout, then refined by barycentre sweeps, so a re-run
  /// on a laid-out canvas keeps its reading. Deterministic (InstanceGuid tie-breaks), GH-free, net48-safe
  /// (no collection is written while it is enumerated). Returns the same shape as <see cref="ClusterLayout"/>
  /// so the apply path is shared.
  /// </summary>
  internal static class FlowLayout
  {
    private const int Sweeps = 6;

    public static ClusterLayout.Result Layout(
      IReadOnlyList<FlowNode> nodes, IReadOnlyList<FlowEdge> edges, IReadOnlyDictionary<int, int> groups,
      LayoutOptions options = null, bool inputsColumn = true)
    {
      options = options ?? LayoutOptions.Default;
      var result = new ClusterLayout.Result();
      if (nodes == null || nodes.Count == 0) return result;

      var byId = new Dictionary<int, FlowNode>();
      foreach (var n in nodes) byId[n.Id] = n;
      var wires = (edges ?? Array.Empty<FlowEdge>())
        .Where(e => e.FromId != e.ToId && byId.ContainsKey(e.FromId) && byId.ContainsKey(e.ToId))
        .Distinct()
        .OrderBy(e => byId[e.FromId].Key).ThenBy(e => byId[e.ToId].Key).ThenBy(e => e.FromPort).ThenBy(e => e.ToPort)
        .ToList();

      // Every node has a band: its real group, or a band of its own (negative id, never boxed).
      var band = new Dictionary<int, int>();
      var realGroup = new HashSet<int>();
      var solo = -1;
      foreach (var n in byId.Values.OrderBy(n => n.Key))
      {
        if (groups != null && groups.TryGetValue(n.Id, out var g) && g >= 0) { band[n.Id] = g; realGroup.Add(g); }
        else band[n.Id] = solo--;
      }

      // Blocks: weakly connected over wires AND group membership, so one group is never split across blocks.
      var blocks = Blocks(byId, wires, band);
      var placed = new List<PlacedBlock>();
      foreach (var block in blocks)
        placed.Add(LayoutBlock(block, byId, wires, band, options, inputsColumn));

      Stack(placed, options);

      foreach (var pb in placed)
        foreach (var kv in pb.Centres)
          result.Centers[kv.Key] = new PointD(kv.Value.X + pb.OffsetX, kv.Value.Y + pb.OffsetY);

      // group boxes from the final member rectangles (the header band above them is reserved by the layout)
      foreach (var g in realGroup.OrderBy(x => x))
      {
        var members = band.Where(kv => kv.Value == g).Select(kv => kv.Key).OrderBy(id => byId[id].Key).ToList();
        var box = new ClusterLayout.ClusterBox { Id = g, Members = members.OrderBy(x => x).ToList() };
        box.MinX = members.Min(m => result.Centers[m].X - byId[m].Width / 2);
        box.MaxX = members.Max(m => result.Centers[m].X + byId[m].Width / 2);
        box.MinY = members.Min(m => result.Centers[m].Y - byId[m].Height / 2);
        box.MaxY = members.Max(m => result.Centers[m].Y + byId[m].Height / 2);
        result.Clusters.Add(box);
      }
      return result;
    }

    /// <summary>Longest-path layers, sources pulled right to just before their first consumer, and the inputs column.</summary>
    private static Dictionary<int, int> FreeLayers(List<int> ids, Dictionary<int, FlowNode> byId,
      Dictionary<int, List<FlowEdge>> pred, Dictionary<int, List<FlowEdge>> succ, Dictionary<int, int> band,
      List<int> order, Func<FlowEdge, bool> Forward, bool inputsColumn)
    {
      var layer = ids.ToDictionary(i => i, i => 0);
      foreach (var v in order)
        foreach (var e in succ[v])
          if (Forward(e) && layer[v] + 1 > layer[e.ToId]) layer[e.ToId] = layer[v] + 1;
      // ... then pull every node with no inputs right, to just before its first consumer, so a slider sits next
      // to what it feeds instead of at the far left (the effect network-simplex layering has on sources).
      foreach (var v in order.AsEnumerable().Reverse())
      {
        if (pred[v].Any(Forward) || succ[v].Count == 0) continue;
        var target = succ[v].Where(Forward).Select(e => layer[e.ToId]).DefaultIfEmpty(layer[v] + 1).Min() - 1;
        if (target > layer[v]) layer[v] = target;
      }
      // inputs column: an input widget sits in one column at the left of its group, when that keeps it left of
      // everything it feeds.
      if (inputsColumn)
      {
        var groupMin = new Dictionary<int, int>();
        foreach (var v in ids)
        {
          if (byId[v].IsInput && pred[v].Count == 0) continue;
          var g = band[v];
          if (g < 0) continue;
          groupMin[g] = groupMin.TryGetValue(g, out var m) ? Math.Min(m, layer[v]) : layer[v];
        }
        foreach (var v in order)
        {
          if (!byId[v].IsInput || pred[v].Count > 0 || !groupMin.TryGetValue(band[v], out var gm)) continue;
          var firstUse = succ[v].Where(Forward).Select(e => layer[e.ToId]).DefaultIfEmpty(int.MaxValue).Min();
          layer[v] = Math.Min(gm - 1, firstUse - 1);
        }
      }
      return layer;
    }

    /// <summary>
    /// Tidy I/O's stages: each group is laid out on its own columns, its boundary input params alone in its first
    /// column and its boundary output params alone in its last, and every group starts to the right of every group
    /// that feeds it. So a group reads as one module, inputs at its left edge and outputs at its right, and every
    /// wire still runs left to right (inside a group by longest path, between groups because the target group starts
    /// after the source group ends). Null when the groups feed each other in a loop, which leaves the free layers.
    /// </summary>
    private static Dictionary<int, int> StagedLayers(List<int> ids, Dictionary<int, FlowNode> byId, List<FlowEdge> wires,
      Dictionary<int, int> band, List<int> order, Func<FlowEdge, bool> Forward)
    {
      var bands = ids.Select(i => band[i]).Distinct().OrderBy(b => b).ToList();
      var hasIn = new HashSet<int>(ids.Where(i => byId[i].Role == FlowNode.RoleIn).Select(i => band[i]));

      // inside each group: longest path over the group's own wires; inputs at 0, the rest from 1 when there are inputs
      var local = ids.ToDictionary(i => i, i => byId[i].Role == FlowNode.RoleIn ? 0 : hasIn.Contains(band[i]) ? 1 : 0);
      var intraSucc = ids.ToDictionary(i => i, i => new List<int>());
      foreach (var e in wires)
        if (band[e.FromId] == band[e.ToId] && Forward(e)) intraSucc[e.FromId].Add(e.ToId);
      foreach (var v in order)
        if (byId[v].Role != FlowNode.RoleOut)
          foreach (var t in intraSucc[v])
            if (local[v] + 1 > local[t]) local[t] = local[v] + 1;
      // a node with nothing feeding it inside its group sits just before its first use there
      var hasIntraPred = new HashSet<int>(wires.Where(e => band[e.FromId] == band[e.ToId] && Forward(e)).Select(e => e.ToId));
      foreach (var v in order.AsEnumerable().Reverse())
      {
        if (byId[v].Role != FlowNode.RoleNone || hasIntraPred.Contains(v) || intraSucc[v].Count == 0) continue;
        var target = intraSucc[v].Min(t => local[t]) - 1;
        if (target > local[v]) local[v] = target;
      }
      // outputs alone in the group's last column
      var inner = new Dictionary<int, int>();
      foreach (var v in ids)
        if (byId[v].Role != FlowNode.RoleOut)
          inner[band[v]] = inner.TryGetValue(band[v], out var m) ? Math.Max(m, local[v]) : local[v];
      foreach (var v in ids)
        if (byId[v].Role == FlowNode.RoleOut) local[v] = (inner.TryGetValue(band[v], out var m) ? m : -1) + 1;
      var width = bands.ToDictionary(b => b, b => ids.Where(i => band[i] == b).Max(i => local[i]) + 1);

      // the groups in order: Kahn over the group graph; a loop means no stages
      var gSucc = bands.ToDictionary(b => b, b => new HashSet<int>());
      var indeg = bands.ToDictionary(b => b, b => 0);
      foreach (var e in wires)
      {
        var a = band[e.FromId]; var c = band[e.ToId];
        if (a != c && gSucc[a].Add(c)) indeg[c]++;
      }
      var offset = bands.ToDictionary(b => b, b => 0);
      var ready = new SortedSet<int>(bands.Where(b => indeg[b] == 0));
      var done = 0;
      while (ready.Count > 0)
      {
        var b = ready.Min; ready.Remove(b); done++;
        foreach (var c in gSucc[b])
        {
          offset[c] = Math.Max(offset[c], offset[b] + width[b]);
          if (--indeg[c] == 0) ready.Add(c);
        }
      }
      if (done < bands.Count) return null;
      return ids.ToDictionary(i => i, i => offset[band[i]] + local[i]);
    }

    // ---- blocks --------------------------------------------------------------------------------------

    private static List<List<int>> Blocks(Dictionary<int, FlowNode> byId, List<FlowEdge> wires, Dictionary<int, int> band)
    {
      var parent = byId.Keys.ToDictionary(k => k, k => k);
      int Find(int x) { while (parent[x] != x) x = parent[x]; return x; }   // no path compression: no writes while reading
      void Union(int a, int b)
      {
        var ra = Find(a); var rb = Find(b);
        if (ra == rb) return;
        if (byId[ra].Key.CompareTo(byId[rb].Key) < 0) parent[rb] = ra; else parent[ra] = rb;
      }
      foreach (var e in wires) Union(e.FromId, e.ToId);
      foreach (var grp in band.GroupBy(kv => kv.Value).Where(g => g.Key >= 0))
      {
        var first = -1;
        foreach (var kv in grp.OrderBy(kv => byId[kv.Key].Key)) { if (first < 0) first = kv.Key; else Union(first, kv.Key); }
      }
      var ids = byId.Keys.OrderBy(k => byId[k].Key).ToList();
      var roots = ids.ToDictionary(k => k, Find);
      return ids.GroupBy(k => roots[k])
        .Select(g => g.ToList())
        .OrderBy(b => b.Min(i => byId[i].PriorY)).ThenBy(b => byId[b[0]].Key)
        .ToList();
    }

    private sealed class PlacedBlock
    {
      public Dictionary<int, PointD> Centres = new Dictionary<int, PointD>();
      public double Width, Height, OffsetX, OffsetY;
      public bool Single;
      public Guid Key;
    }

    // ---- one block -------------------------------------------------------------------------------------

    private static PlacedBlock LayoutBlock(
      List<int> ids, Dictionary<int, FlowNode> byId, List<FlowEdge> allWires, Dictionary<int, int> band,
      LayoutOptions o, bool inputsColumn)
    {
      var set = new HashSet<int>(ids);
      var wires = allWires.Where(e => set.Contains(e.FromId) && set.Contains(e.ToId)).ToList();
      Guid K(int id) => byId[id].Key;

      var succ = ids.ToDictionary(i => i, i => new List<FlowEdge>());
      var pred = ids.ToDictionary(i => i, i => new List<FlowEdge>());
      foreach (var e in wires) { succ[e.FromId].Add(e); pred[e.ToId].Add(e); }

      // 1. topological order (Kahn, guid ties). A Grasshopper canvas has no wire loops; if one is ever found,
      // the remaining nodes are appended in key order and their back wires are simply ignored for layering.
      var order = Topological(ids, wires, K);
      var rank = new Dictionary<int, int>();
      for (var i = 0; i < order.Count; i++) rank[order[i]] = i;
      bool Forward(FlowEdge e) => rank[e.FromId] < rank[e.ToId];

      // 2. layers. Tidy I/O lays each group out as one stage (StagedLayers); otherwise longest path from the sources ...
      var layer = o.StagedGroups ? StagedLayers(ids, byId, wires, band, order, Forward) : null;
      if (layer == null) layer = FreeLayers(ids, byId, pred, succ, band, order, Forward, inputsColumn);
      var minLayer = layer.Values.Min();
      foreach (var v in ids) layer[v] -= minLayer;   // ids is a separate list, so this writes no collection being read
      var layers = layer.Values.Max() + 1;

      // 3-6 run in two rounds: the first orders and places every band on its own wires, seeded by the author's
      // layout; the second re-orders bands and columns against where the first round put everything else, so
      // the wires BETWEEN groups pull their ends together too.
      var bands = ids.Select(i => band[i]).Distinct().ToList();
      var bandMembers = bands.ToDictionary(b => b, b => ids.Where(i => band[i] == b).ToList());
      var bandKey = bands.ToDictionary(b => b, b => bandMembers[b].Min(K));
      var bandLinks = bands.ToDictionary(b => b, b => new List<int>());
      foreach (var e in wires)
      {
        var a = band[e.FromId]; var c = band[e.ToId];
        if (a == c) continue;
        bandLinks[a].Add(c); bandLinks[c].Add(a);
      }
      var bandLo = bands.ToDictionary(b => b, b => bandMembers[b].Min(v => layer[v]));
      var bandHi = bands.ToDictionary(b => b, b => bandMembers[b].Max(v => layer[v]));
      var bandHeader = bands.ToDictionary(b => b, b => b >= 0 ? o.HeaderHeight : 0.0);

      // 4. columns: one per layer, as wide as its widest node; every wire goes to a later column.
      var colWidth = new double[layers];
      foreach (var v in ids) colWidth[layer[v]] = Math.Max(colWidth[layer[v]], byId[v].Width);
      var colX = new double[layers];
      for (var l = 1; l < layers; l++) colX[l] = colX[l - 1] + colWidth[l - 1] + o.LayerSeparation;
      double Left(int v) => colX[layer[v]];

      double PortY(FlowNode n, int port, int count, double top) =>
        port < 0 || port >= count ? top + n.Height / 2 : top + n.Height * (port + 0.5) / count;

      Dictionary<int, double> abs = null;   // node top on the block, from the previous round
      var local = new Dictionary<int, double>();   // node top, relative to its band's body
      var bandHeight = new Dictionary<int, double>();
      var bandTop = new Dictionary<int, double>();
      List<int> bandOrder = null;
      var gap = o.BlockBuffer * 0.5;

      for (var round = 0; round < 2; round++)
      {
        // 3. band order: seeded by the author's layout (round 0) or the last round (round 1), then sweeps.
        var seed = round == 0
          ? bands.ToDictionary(b => b, b => bandMembers[b].Average(i => byId[i].PriorY))
          : bands.ToDictionary(b => b, b => bandMembers[b].Average(i => abs[i] + byId[i].Height / 2));
        bandOrder = bands.OrderBy(b => seed[b]).ThenBy(b => bandKey[b]).ToList();
        for (var s = 0; s < Sweeps; s++)
        {
          var idx = new Dictionary<int, double>();
          for (var i = 0; i < bandOrder.Count; i++) idx[bandOrder[i]] = i;
          var bc = bands.ToDictionary(b => b, b => bandLinks[b].Count == 0 ? idx[b] : 0.5 * idx[b] + 0.5 * bandLinks[b].Average(x => idx[x]));
          bandOrder = bands.OrderBy(b => bc[b]).ThenBy(b => idx[b]).ToList();
        }

        // 5. inside each band: order each column by port barycentre, then place.
        var prevBase = abs == null ? null : bands.ToDictionary(b => b, b => bandTop[b] + bandHeader[b]);
        foreach (var b in bandOrder)
        {
          var mem = bandMembers[b];
          // a neighbour's top in this band's frame: its own band's local (same band) or last round's (other band)
          bool Known(int u) => band[u] == b ? local.ContainsKey(u) : abs != null;
          double TopIn(int u) => band[u] == b ? local[u] : abs[u] - prevBase[b];

          var cols = mem.GroupBy(v => layer[v]).OrderBy(g => g.Key)
            .Select(g => g.OrderBy(v => round == 0 ? byId[v].PriorY : abs[v]).ThenBy(K).ToList()).ToList();

          void StackCol(List<int> col)
          {
            var y = 0.0;
            foreach (var v in col) { local[v] = y; y += byId[v].Height + o.NodeSeparation; }
          }
          foreach (var v in mem) local.Remove(v);
          foreach (var col in cols) StackCol(col);

          for (var s = 0; s < Sweeps; s++)
          {
            var down = s % 2 == 0;
            var seq = down ? cols : cols.AsEnumerable().Reverse().ToList();
            foreach (var col in seq)
            {
              var bcy = new Dictionary<int, double>();
              foreach (var v in col)
              {
                var ys = new List<double>();
                foreach (var e in down ? pred[v] : succ[v])
                {
                  var u = down ? e.FromId : e.ToId;
                  if (!Known(u)) continue;
                  var nu = byId[u];
                  ys.Add(down ? PortY(nu, e.FromPort, nu.Outputs, TopIn(u)) : PortY(nu, e.ToPort, nu.Inputs, TopIn(u)));
                }
                bcy[v] = ys.Count > 0 ? ys.Average() : local[v] + byId[v].Height / 2;
              }
              var pos = new Dictionary<int, int>();
              for (var i = 0; i < col.Count; i++) pos[col[i]] = i;
              var sorted = col.OrderBy(v => bcy[v]).ThenBy(v => pos[v]).ToList();
              col.Clear(); col.AddRange(sorted);
              StackCol(col);
            }
          }

          // straighten: left to right, pull each node so its main input lines up with its source's output,
          // keeping the column's order and gaps; then shift the band so its top is 0.
          foreach (var col in cols)
          {
            var want = new List<double>();
            foreach (var v in col)
            {
              var n = byId[v];
              var ys = new List<double>();
              foreach (var e in pred[v])
              {
                var u = e.FromId;
                if (band[u] != b || layer[u] >= layer[v]) continue;
                var nu = byId[u];
                ys.Add(PortY(nu, e.FromPort, nu.Outputs, local[u]) - PortY(n, e.ToPort, n.Inputs, 0));
              }
              ys.Sort();
              want.Add(ys.Count > 0 ? ys[ys.Count / 2] : local[v]);
            }
            Fit(col, want, v => byId[v].Height, o.NodeSeparation, local);
          }
          var top = mem.Min(v => local[v]);
          foreach (var v in mem) local[v] -= top;
          bandHeight[b] = bandHeader[b] + mem.Max(v => local[v] + byId[v].Height);
        }

        // 6. pack the bands: each band goes below every earlier band whose columns it shares (skyline), so
        // boxes never overlap; bands on disjoint columns share height.
        bandTop.Clear();
        var placedBands = new List<int>();
        foreach (var b in bandOrder)
        {
          var t = 0.0;
          foreach (var p in placedBands)
            if (bandLo[p] <= bandHi[b] && bandLo[b] <= bandHi[p])
              t = Math.Max(t, bandTop[p] + bandHeight[p] + (p >= 0 || b >= 0 ? gap : o.NodeSeparation));
          bandTop[b] = t;
          placedBands.Add(b);
        }
        abs = ids.ToDictionary(v => v, v => bandTop[band[v]] + bandHeader[band[v]] + local[v]);
      }
      var pb = new PlacedBlock { Key = ids.Min(K), Single = ids.Count == 1 };
      foreach (var v in ids)
      {
        var n = byId[v];
        pb.Centres[v] = new PointD(Left(v) + n.Width / 2, abs[v] + n.Height / 2);
      }
      pb.Width = ids.Max(v => pb.Centres[v].X + byId[v].Width / 2);
      pb.Height = bands.Max(b => bandTop[b] + bandHeight[b]);
      return pb;
    }

    /// <summary>Place a column's nodes in their order as close to their wanted tops as the gaps allow
    /// (a forward pass pushing down, then a backward pass pulling up where there is room).</summary>
    private static void Fit(List<int> col, List<double> want, Func<int, double> height, double sep, Dictionary<int, double> top)
    {
      var y = new double[col.Count];
      for (var i = 0; i < col.Count; i++)
        y[i] = i == 0 ? want[i] : Math.Max(want[i], y[i - 1] + height(col[i - 1]) + sep);
      for (var i = col.Count - 2; i >= 0; i--)
      {
        var limit = y[i + 1] - sep - height(col[i]);
        if (y[i] > limit) y[i] = limit;
      }
      for (var i = 0; i < col.Count; i++) top[col[i]] = y[i];
    }

    private static List<int> Topological(List<int> ids, List<FlowEdge> wires, Func<int, Guid> key)
    {
      var indeg = ids.ToDictionary(i => i, i => 0);
      var succ = ids.ToDictionary(i => i, i => new List<int>());
      foreach (var e in wires) { succ[e.FromId].Add(e.ToId); indeg[e.ToId]++; }
      var ready = new SortedSet<(Guid, int)>(ids.Where(i => indeg[i] == 0).Select(i => (key(i), i)));
      var order = new List<int>();
      var done = new HashSet<int>();
      while (ready.Count > 0)
      {
        var first = ready.Min; ready.Remove(first);
        order.Add(first.Item2); done.Add(first.Item2);
        foreach (var m in succ[first.Item2])
          if (--indeg[m] == 0) ready.Add((key(m), m));
      }
      foreach (var i in ids.Where(i => !done.Contains(i)).OrderBy(key)) order.Add(i);   // a cycle: never on a GH canvas
      return order;
    }

    // ---- stacking blocks -------------------------------------------------------------------------------

    /// <summary>Connected blocks are stacked top to bottom in the author's order; lone unwired components are
    /// gathered in rows below them, so they never stretch the canvas.</summary>
    private static void Stack(List<PlacedBlock> blocks, LayoutOptions o)
    {
      var y = 0.0;
      foreach (var b in blocks.Where(b => !b.Single))
      {
        b.OffsetX = 0; b.OffsetY = y;
        y += b.Height + o.BlockBuffer;
      }
      var singles = blocks.Where(b => b.Single).ToList();
      if (singles.Count == 0) return;
      var rowWidth = Math.Max(blocks.Where(b => !b.Single).Select(b => b.Width).DefaultIfEmpty(0).Max(), 600);
      double x = 0, rowH = 0;
      foreach (var b in singles)
      {
        if (x > 0 && x + b.Width > rowWidth) { x = 0; y += rowH + o.NodeSeparation; rowH = 0; }
        b.OffsetX = x; b.OffsetY = y;
        x += b.Width + o.NodeSeparation * 2;
        rowH = Math.Max(rowH, b.Height);
      }
    }
  }
}
