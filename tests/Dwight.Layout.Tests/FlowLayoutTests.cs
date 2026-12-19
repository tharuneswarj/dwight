using System;
using System.Collections.Generic;
using System.Linq;
using Dwight.Segment;
using Xunit;
using Xunit.Abstractions;

namespace Dwight.Layout.Tests
{
  /// <summary>
  /// The Flow arrangement (Reorganise rework Part B). The guarantees are measured, never assumed: every wire
  /// runs left to right on any grouping (acyclic or not), no two components overlap, no two group boxes
  /// (header band included) overlap, the layout is deterministic and independent of the pivot-derived ids,
  /// inputs sit in their group's left column, sources sit next to what they feed, and a chain runs straight.
  /// </summary>
  public class FlowLayoutTests
  {
    private readonly ITestOutputHelper _out;
    public FlowLayoutTests(ITestOutputHelper output) { _out = output; }

    private static Guid G(int i) => new Guid(i, 0, 0, new byte[8]);

    private sealed class Case
    {
      public List<FlowNode> Nodes; public List<FlowEdge> Edges; public Dictionary<int, int> Groups;
    }

    private static Case Random(Random rng, bool acyclicGroups)
    {
      var n = rng.Next(6, 60);
      var nodes = Enumerable.Range(0, n).Select(i =>
        new FlowNode(i, G(i), 40 + rng.Next(140), 24 + rng.Next(70), rng.Next(1, 5), rng.Next(1, 4),
                     isInput: rng.NextDouble() < 0.2, priorX: rng.Next(3000), priorY: rng.Next(3000))).ToList();
      var edges = new List<FlowEdge>();
      for (var a = 0; a < n; a++)
        for (var b = a + 1; b < n; b++)
          if (rng.NextDouble() < 2.5 / n) edges.Add(new FlowEdge(a, b, rng.Next(nodes[a].Outputs), rng.Next(nodes[b].Inputs)));
      var groups = Enumerable.Range(0, n).Where(_ => rng.NextDouble() < 0.9).ToDictionary(i => i, _ => rng.Next(1, 6));
      if (acyclicGroups)
      {
        var next = 100;
        AcyclicGroups.Enforce(groups, edges.Select(e => new SegEdge(e.FromId, e.ToId)).ToList(),
          nodes.ToDictionary(x => x.Id, x => x.Key), 2, ref next);
      }
      return new Case { Nodes = nodes, Edges = edges, Groups = groups };
    }

    private static List<LayoutNode> AsLayoutNodes(Case c) => c.Nodes.Select(n => new LayoutNode(n.Id, n.Key, n.Width, n.Height)).ToList();
    private static List<LayoutEdge> AsLayoutEdges(Case c) => c.Edges.Select(e => new LayoutEdge(e.FromId, e.ToId)).ToList();

    private static bool Overlap(double ax0, double ay0, double ax1, double ay1, double bx0, double by0, double bx1, double by1)
      => ax0 < bx1 - 0.01 && bx0 < ax1 - 0.01 && ay0 < by1 - 0.01 && by0 < ay1 - 0.01;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_backward_wire_no_overlap_on_any_grouping(bool inputsColumn)
    {
      var rng = new Random(2026);
      var o = LayoutOptions.Default;
      for (var t = 0; t < 200; t++)
      {
        var c = Random(rng, acyclicGroups: t % 2 == 0);   // Flow needs no acyclic grouping for the invariant
        var r = FlowLayout.Layout(c.Nodes, c.Edges, c.Groups, o, inputsColumn);
        Assert.Equal(c.Nodes.Count, r.Centers.Count);
        Assert.Equal(0, LayoutMetrics.Backward(AsLayoutNodes(c), AsLayoutEdges(c), r.Centers));

        var rects = c.Nodes.Select(n => (n.Id, x0: r.Centers[n.Id].X - n.Width / 2, y0: r.Centers[n.Id].Y - n.Height / 2,
                                          x1: r.Centers[n.Id].X + n.Width / 2, y1: r.Centers[n.Id].Y + n.Height / 2)).ToList();
        for (var i = 0; i < rects.Count; i++)
          for (var j = i + 1; j < rects.Count; j++)
            Assert.False(Overlap(rects[i].x0, rects[i].y0, rects[i].x1, rects[i].y1, rects[j].x0, rects[j].y0, rects[j].x1, rects[j].y1),
              $"trial {t}: nodes {rects[i].Id} and {rects[j].Id} overlap");

        var boxes = r.Clusters;
        for (var i = 0; i < boxes.Count; i++)
          for (var j = i + 1; j < boxes.Count; j++)
            Assert.False(Overlap(boxes[i].MinX, boxes[i].MinY - o.HeaderHeight, boxes[i].MaxX, boxes[i].MaxY,
                                 boxes[j].MinX, boxes[j].MinY - o.HeaderHeight, boxes[j].MaxX, boxes[j].MaxY),
              $"trial {t}: groups {boxes[i].Id} and {boxes[j].Id} overlap");
        // ungrouped components stay out of every group box
        foreach (var rc in rects.Where(x => !c.Groups.ContainsKey(x.Id)))
          foreach (var b in boxes)
            Assert.False(Overlap(rc.x0, rc.y0, rc.x1, rc.y1, b.MinX, b.MinY - o.HeaderHeight, b.MaxX, b.MaxY),
              $"trial {t}: loose node {rc.Id} inside group {b.Id}");
      }
    }

    [Fact]
    public void Deterministic_and_independent_of_the_pivot_ids()
    {
      var rng = new Random(77);
      for (var t = 0; t < 40; t++)
      {
        var c = Random(rng, true);
        var a = FlowLayout.Layout(c.Nodes, c.Edges, c.Groups);
        var b = FlowLayout.Layout(c.Nodes, c.Edges, c.Groups);
        Assert.Equal(a.Centers.OrderBy(k => k.Key), b.Centers.OrderBy(k => k.Key));

        // reassign ids (as a moved canvas does), keep keys: same position per key
        int Map(int id) => 1000 - id;
        var nodes2 = c.Nodes.Select(n => new FlowNode(Map(n.Id), n.Key, n.Width, n.Height, n.Inputs, n.Outputs, n.IsInput, n.PriorX, n.PriorY)).Reverse().ToList();
        var edges2 = c.Edges.Select(e => new FlowEdge(Map(e.FromId), Map(e.ToId), e.FromPort, e.ToPort)).ToList();
        var groups2 = c.Groups.ToDictionary(kv => Map(kv.Key), kv => kv.Value);
        var r2 = FlowLayout.Layout(nodes2, edges2, groups2);
        foreach (var n in c.Nodes)
        {
          Assert.Equal(a.Centers[n.Id].X, r2.Centers[Map(n.Id)].X, 6);
          Assert.Equal(a.Centers[n.Id].Y, r2.Centers[Map(n.Id)].Y, 6);
        }
      }
    }

    [Fact]
    public void Inputs_sit_in_one_column_at_the_left_of_their_group()
    {
      // group 0: sliders 1, 2 feed 3 -> 4 -> 5 ; slider 6 feeds 5 directly (deep in the group)
      var nodes = new List<FlowNode>
      {
        new FlowNode(1, G(1), 80, 20, 0, 1, isInput: true), new FlowNode(2, G(2), 120, 20, 0, 1, isInput: true),
        new FlowNode(3, G(3), 60, 40, 2, 1), new FlowNode(4, G(4), 60, 40), new FlowNode(5, G(5), 60, 40, 2, 1),
        new FlowNode(6, G(6), 90, 20, 0, 1, isInput: true),
      };
      var edges = new List<FlowEdge> { new FlowEdge(1, 3, 0, 0), new FlowEdge(2, 3, 0, 1), new FlowEdge(3, 4), new FlowEdge(4, 5, 0, 0), new FlowEdge(6, 5, 0, 1) };
      var groups = nodes.ToDictionary(n => n.Id, _ => 0);
      double Left(ClusterLayout.Result r, int id) => r.Centers[id].X - nodes.First(n => n.Id == id).Width / 2;

      var col = FlowLayout.Layout(nodes, edges, groups, null, inputsColumn: true);
      Assert.Equal(Left(col, 1), Left(col, 6), 6);
      Assert.True(Left(col, 6) < Left(col, 3));

      var near = FlowLayout.Layout(nodes, edges, groups, null, inputsColumn: false);
      Assert.True(Left(near, 6) > Left(near, 3), "without the column, a slider sits just before what it feeds");
      Assert.True(Left(near, 6) < Left(near, 5));
    }

    [Fact]
    public void A_single_wire_chain_runs_straight()
    {
      var nodes = Enumerable.Range(0, 5).Select(i => new FlowNode(i, G(i), 70, 40, priorY: 100 * i)).ToList();
      var edges = Enumerable.Range(0, 4).Select(i => new FlowEdge(i, i + 1, 0, 0)).ToList();
      var r = FlowLayout.Layout(nodes, edges, nodes.ToDictionary(n => n.Id, _ => 0));
      foreach (var n in nodes) Assert.Equal(r.Centers[0].Y, r.Centers[n.Id].Y, 6);
    }

    [Fact]
    public void Measured_against_todays_compact_layout()
    {
      var rng = new Random(9);
      long flowCross = 0, compactCross = 0, flowBack = 0, compactBack = 0; double flowLen = 0, compactLen = 0;
      for (var t = 0; t < 60; t++)
      {
        var c = Random(rng, acyclicGroups: true);
        var ln = AsLayoutNodes(c); var le = AsLayoutEdges(c);
        var macro = c.Nodes.ToDictionary(n => n.Id, n => c.Groups.TryGetValue(n.Id, out var g) ? g : -1 - n.Id);
        var flow = LayoutMetrics.Of(ln, le, FlowLayout.Layout(c.Nodes, c.Edges, c.Groups).Centers);
        var compact = LayoutMetrics.Of(ln, le, ClusterLayout.Layout(ln, le, macro, null).Centers);
        flowCross += flow.Crossings; compactCross += compact.Crossings;
        flowBack += flow.BackwardWires; compactBack += compact.BackwardWires;
        flowLen += flow.TotalLength; compactLen += compact.TotalLength;
      }
      _out.WriteLine($"flow: {flowBack} backward, {flowCross} crossings, {flowLen:0} px; compact: {compactBack} backward, {compactCross} crossings, {compactLen:0} px");
      Assert.Equal(0, flowBack);
      Assert.True(flowCross < compactCross, "Flow should cross fewer wires than the two-level layout");
      Assert.True(flowLen < compactLen, "Flow should draw shorter wires than the two-level layout");
    }
  }
}
