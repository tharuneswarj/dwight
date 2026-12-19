using System;
using System.Collections.Generic;
using System.Linq;
using Dwight.Segment;
using Xunit;

namespace Dwight.Layout.Tests
{
  /// <summary>
  /// Reorganise rework Part A, end to end and measured: once the grouping's group graph is acyclic, the
  /// nested cluster layout draws every wire left to right (LayoutMetrics counts zero backward wires) in each
  /// left-to-right arrangement. The control proves the metric sees the problem: the same random groupings,
  /// left cyclic, do produce backward wires. Vertical is excluded on purpose - it flows top to bottom.
  /// </summary>
  public class FlowInvariantTests
  {
    private static Guid G(int i) => new Guid(i, 0, 0, new byte[8]);

    private static (List<LayoutNode> nodes, List<LayoutEdge> edges, Dictionary<int, int> macro) Random(Random rng)
    {
      var n = rng.Next(6, 36);
      var nodes = Enumerable.Range(0, n).Select(i => new LayoutNode(i, G(i), 40 + rng.Next(120), 30 + rng.Next(60))).ToList();
      var edges = new List<LayoutEdge>();
      for (var a = 0; a < n; a++)
        for (var b = a + 1; b < n; b++)
          if (rng.NextDouble() < 0.12) edges.Add(new LayoutEdge(a, b));
      var groups = rng.Next(2, 6);
      var macro = Enumerable.Range(0, n).ToDictionary(i => i, _ => rng.Next(groups));
      return (nodes, edges, macro);
    }

    private static void MakeAcyclic(Dictionary<int, int> macro, List<LayoutEdge> edges, List<LayoutNode> nodes)
    {
      var next = macro.Values.Max() + 1;
      AcyclicGroups.Enforce(macro, edges.Select(e => new SegEdge(e.FromId, e.ToId)).ToList(),
        nodes.ToDictionary(x => x.Id, x => x.Key), minSize: 2, ref next);
    }

    [Theory]
    [InlineData((int)ArrangementMode.Compact)]
    [InlineData((int)ArrangementMode.HorizontalChain)]
    [InlineData((int)ArrangementMode.Grid)]
    public void Acyclic_groups_lay_out_with_zero_backward_wires(int modeValue)
    {
      var mode = (ArrangementMode)modeValue;
      var rng = new Random(1212);
      for (var trial = 0; trial < 80; trial++)
      {
        var (nodes, edges, macro) = Random(rng);
        MakeAcyclic(macro, edges, nodes);
        var r = ClusterLayout.Layout(nodes, edges, macro, null, new LayoutOptions { Arrangement = mode });
        var back = LayoutMetrics.Backward(nodes, edges, r.Centers);
        Assert.True(back == 0, $"{mode} trial {trial}: {back} backward wire(s)");
      }
    }

    [Fact]
    public void Control_cyclic_groups_do_produce_backward_wires()
    {
      var rng = new Random(1212);
      var total = 0;
      for (var trial = 0; trial < 80; trial++)
      {
        var (nodes, edges, macro) = Random(rng);
        var r = ClusterLayout.Layout(nodes, edges, macro, null, new LayoutOptions { Arrangement = ArrangementMode.Compact });
        total += LayoutMetrics.Backward(nodes, edges, r.Centers);
      }
      Assert.True(total > 0, "the random groupings should include cyclic ones the old path draws backward");
    }

    [Fact]
    public void Metrics_count_a_backward_wire_and_a_crossing()
    {
      var nodes = new List<LayoutNode> { new LayoutNode(1, G(1), 20, 10), new LayoutNode(2, G(2), 20, 10),
                                         new LayoutNode(3, G(3), 20, 10), new LayoutNode(4, G(4), 20, 10) };
      var centres = new Dictionary<int, PointD>
      {
        [1] = new PointD(0, 0), [2] = new PointD(100, 100),     // 1 -> 2 forward, going down
        [3] = new PointD(0, 100), [4] = new PointD(100, 0),     // 3 -> 4 forward, going up: crosses 1 -> 2
      };
      var edges = new List<LayoutEdge> { new LayoutEdge(1, 2), new LayoutEdge(3, 4), new LayoutEdge(2, 1) };
      var m = LayoutMetrics.Of(nodes, edges, centres);
      Assert.Equal(3, m.Wires);
      Assert.Equal(1, m.BackwardWires);   // 2 -> 1 runs right to left
      Assert.True(m.Crossings >= 1);
    }
  }
}
