using System;
using System.Collections.Generic;
using System.Linq;

namespace Dwight.Layout
{
  /// <summary>
  /// Measured quality of a layout (Reorganise layout rework, phase 0; design
  /// the layout rework design of 12 December 2026). The rework's promise - no wire ever runs
  /// backward - is a contract (CLAUDE.md rule 10), so it is counted, never assumed. Headless and GH-free.
  ///
  /// A wire is drawn from the source's output side (its right edge) to the target's input side (its left
  /// edge), at the node centres' heights until the engine knows ports. It is BACKWARD when the target's left
  /// edge is left of the source's right edge (by more than <see cref="Tolerance"/>). Crossings count proper
  /// intersections of those straight segments between wires that share no node; that is a proxy for the
  /// drawn bezier wires, good for comparing two layouts of one graph, not an absolute count.
  /// </summary>
  internal sealed class LayoutMetrics
  {
    /// <summary>Slack in canvas units before a wire counts as backward (float pivots round).</summary>
    public const double Tolerance = 0.5;

    public int Wires;              // distinct node pairs, self-loops skipped
    public int BackwardWires;      // the invariant: 0 after a Reorganise
    public int Crossings;          // straight-segment proxy
    public double TotalLength;     // sum of grip-to-grip lengths
    public double LongestWire;
    public double Width, Height;   // bounding box of all laid-out nodes

    public static LayoutMetrics Of(
      IReadOnlyList<LayoutNode> nodes, IReadOnlyList<LayoutEdge> edges, IReadOnlyDictionary<int, PointD> centres)
    {
      var m = new LayoutMetrics();
      if (nodes == null || centres == null) return m;
      var byId = new Dictionary<int, LayoutNode>();
      foreach (var n in nodes) byId[n.Id] = n;

      double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
      foreach (var n in nodes)
      {
        if (!centres.TryGetValue(n.Id, out var c)) continue;
        minX = Math.Min(minX, c.X - n.Width / 2); maxX = Math.Max(maxX, c.X + n.Width / 2);
        minY = Math.Min(minY, c.Y - n.Height / 2); maxY = Math.Max(maxY, c.Y + n.Height / 2);
      }
      if (maxX >= minX) { m.Width = maxX - minX; m.Height = maxY - minY; }

      var segs = new List<(int A, int B, double X1, double Y1, double X2, double Y2)>();
      var seen = new HashSet<(int, int)>();
      foreach (var e in edges ?? Array.Empty<LayoutEdge>())
      {
        if (e.FromId == e.ToId || !seen.Add((e.FromId, e.ToId))) continue;
        if (!byId.TryGetValue(e.FromId, out var a) || !byId.TryGetValue(e.ToId, out var b)) continue;
        if (!centres.TryGetValue(e.FromId, out var ca) || !centres.TryGetValue(e.ToId, out var cb)) continue;
        var sx = ca.X + a.Width / 2; var tx = cb.X - b.Width / 2;
        m.Wires++;
        if (tx < sx - Tolerance) m.BackwardWires++;
        var len = Math.Sqrt((tx - sx) * (tx - sx) + (cb.Y - ca.Y) * (cb.Y - ca.Y));
        m.TotalLength += len;
        m.LongestWire = Math.Max(m.LongestWire, len);
        segs.Add((e.FromId, e.ToId, sx, ca.Y, tx, cb.Y));
      }

      for (var i = 0; i < segs.Count; i++)
        for (var j = i + 1; j < segs.Count; j++)
        {
          var s = segs[i]; var t = segs[j];
          if (s.A == t.A || s.A == t.B || s.B == t.A || s.B == t.B) continue;
          if (Cross(s.X1, s.Y1, s.X2, s.Y2, t.X1, t.Y1, t.X2, t.Y2)) m.Crossings++;
        }
      return m;
    }

    /// <summary>Count backward wires only (cheap; no crossing pass).</summary>
    public static int Backward(
      IReadOnlyList<LayoutNode> nodes, IReadOnlyList<LayoutEdge> edges, IReadOnlyDictionary<int, PointD> centres)
    {
      var byId = nodes.ToDictionary(n => n.Id);
      var count = 0;
      foreach (var e in edges.Where(e => e.FromId != e.ToId).Distinct())
      {
        if (!byId.TryGetValue(e.FromId, out var a) || !byId.TryGetValue(e.ToId, out var b)) continue;
        if (!centres.TryGetValue(e.FromId, out var ca) || !centres.TryGetValue(e.ToId, out var cb)) continue;
        if (cb.X - b.Width / 2 < ca.X + a.Width / 2 - Tolerance) count++;
      }
      return count;
    }

    public override string ToString() =>
      $"{Wires} wires, {BackwardWires} backward, {Crossings} crossings, total {TotalLength:0} px, longest {LongestWire:0} px, {Width:0} x {Height:0} px";

    private static bool Cross(double ax, double ay, double bx, double by, double cx, double cy, double dx, double dy)
    {
      double O(double px, double py, double qx, double qy, double rx, double ry) => (qx - px) * (ry - py) - (qy - py) * (rx - px);
      var d1 = O(cx, cy, dx, dy, ax, ay); var d2 = O(cx, cy, dx, dy, bx, by);
      var d3 = O(ax, ay, bx, by, cx, cy); var d4 = O(ax, ay, bx, by, dx, dy);
      return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }
  }
}
