using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Dwight.Layout.Tests
{
  /// <summary>gh_arrange's group plan: which components move together. Flow leaves loose components loose; the cluster
  /// arrangements need every component in a cluster, so loose ones form one cluster per wired island; and a plan with
  /// groups kept and no loose components is the same in every mode.</summary>
  public class ArrangeGroupsTests
  {
    [Theory]
    [InlineData("flow", true)] [InlineData(null, true)] [InlineData("Compact", true)] [InlineData("hchain", true)]
    [InlineData("vertical", true)] [InlineData("grid", true)] [InlineData("spiral", false)]
    public void Modes_parse_and_flow_is_the_default(string s, bool ok)
    {
      Assert.Equal(ok, ArrangeGroups.TryParseMode(s, out var mode));
      if (s == null) Assert.Equal(ArrangementMode.Flow, mode);
    }

    [Fact]
    public void Flow_keeps_groups_dense_and_leaves_loose_components_out()
    {
      var ids = new[] { 1, 2, 3, 4 };
      var groupOf = new Dictionary<int, int> { [1] = 7, [2] = 7, [3] = 2 };
      var plan = ArrangeGroups.Plan(ArrangementMode.Flow, ids, new[] { (1, 2), (2, 4) }, groupOf);
      Assert.Equal(3, plan.Count);
      Assert.Equal(plan[1], plan[2]);
      Assert.NotEqual(plan[1], plan[3]);
      Assert.False(plan.ContainsKey(4));
      Assert.Equal(new[] { 0, 1 }, plan.Values.Distinct().OrderBy(v => v).ToArray());
    }

    [Fact]
    public void Cluster_modes_put_every_component_in_a_cluster_with_one_per_wired_island()
    {
      var ids = new[] { 1, 2, 3, 4, 5, 6 };
      var groupOf = new Dictionary<int, int> { [1] = 0 };
      var wires = new[] { (1, 2), (2, 3), (4, 5) };   // 2-3 wired, 4-5 wired, 6 alone; 1-2 crosses into the group
      var plan = ArrangeGroups.Plan(ArrangementMode.Compact, ids, wires, groupOf);
      Assert.Equal(ids.Length, plan.Count);
      Assert.Equal(plan[2], plan[3]);
      Assert.Equal(plan[4], plan[5]);
      Assert.NotEqual(plan[2], plan[4]);
      Assert.NotEqual(plan[6], plan[2]);
      Assert.NotEqual(plan[6], plan[4]);
      Assert.NotEqual(plan[1], plan[2]);                // a grouped component never joins a loose island
      Assert.Equal(4, plan.Values.Distinct().Count());   // the group, two islands, the lone one
    }

    [Fact]
    public void Ignoring_groups_lays_everything_out_loose()
    {
      var ids = new[] { 1, 2, 3 };
      Assert.Empty(ArrangeGroups.Plan(ArrangementMode.Flow, ids, new[] { (1, 2) }, null));
      var compact = ArrangeGroups.Plan(ArrangementMode.Grid, ids, new[] { (1, 2) }, new Dictionary<int, int>());
      Assert.Equal(compact[1], compact[2]);
      Assert.NotEqual(compact[1], compact[3]);
    }

    [Fact]
    public void A_flow_plan_lays_out_with_every_wire_forward()
    {
      // two groups wired both ways round through loose components still lay out forward: the engine's guarantee holds
      // on whatever grouping the tool hands it
      var nodes = Enumerable.Range(1, 6).Select(i => new FlowNode(i, Guid.NewGuid(), 120, 60, 1, 1, false, 0, 0)).ToList();
      var edges = new List<FlowEdge> { new FlowEdge(1, 2, 0, 0), new FlowEdge(2, 3, 0, 0), new FlowEdge(3, 4, 0, 0), new FlowEdge(4, 5, 0, 0), new FlowEdge(5, 6, 0, 0) };
      var groupOf = new Dictionary<int, int> { [1] = 0, [5] = 0, [3] = 1 };
      var plan = ArrangeGroups.Plan(ArrangementMode.Flow, nodes.Select(n => n.Id).ToList(), edges.Select(e => (e.FromId, e.ToId)).ToList(), groupOf);
      var layout = FlowLayout.Layout(nodes, edges, plan, new LayoutOptions { Arrangement = ArrangementMode.Flow }, true);
      var lnodes = nodes.Select(n => new LayoutNode(n.Id, n.Key, n.Width, n.Height)).ToList();
      var ledges = edges.Select(e => new LayoutEdge(e.FromId, e.ToId)).ToList();
      Assert.Equal(6, layout.Centers.Count);
      Assert.Equal(0, LayoutMetrics.Backward(lnodes, ledges, layout.Centers));
    }
  }
}
