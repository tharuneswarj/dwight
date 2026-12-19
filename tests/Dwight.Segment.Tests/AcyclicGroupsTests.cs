using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Dwight.Segment.Tests
{
  /// <summary>
  /// Reorganise rework Part A: the group graph of a partition must be acyclic, because a Grasshopper canvas
  /// has no wire loops and any loop between groups is ours (and becomes a backward wire in the layout). Pins
  /// the split on the smallest cyclic case, that an acyclic partition is untouched, a property test over
  /// random DAGs and random partitions, determinism, the guarded small-piece merge, and that a relay Panel is
  /// no longer a hub.
  /// </summary>
  public class AcyclicGroupsTests
  {
    private static Guid G(int i) => new Guid(i, 0, 0, new byte[8]);
    private static SegEdge E(int a, int b) => new SegEdge(a, b);
    private static Dictionary<int, Guid> Keys(IEnumerable<int> ids) => ids.ToDictionary(i => i, G);

    [Fact]
    public void Two_groups_that_feed_each_other_are_split_until_the_group_graph_is_acyclic()
    {
      // A = {1,2}, B = {3,4}; 1 -> 3 and 4 -> 2. Each group is internally unwired, yet A feeds B and B feeds A.
      var edges = new List<SegEdge> { E(1, 3), E(4, 2) };
      var macro = new Dictionary<int, int> { [1] = 0, [2] = 0, [3] = 1, [4] = 1 };
      Assert.False(AcyclicGroups.IsAcyclic(macro, edges));

      var next = 2;
      var split = AcyclicGroups.Enforce(macro, edges, Keys(macro.Keys), minSize: 1, ref next);

      Assert.True(split > 0);
      Assert.True(AcyclicGroups.IsAcyclic(macro, edges));
    }

    [Fact]
    public void A_path_that_leaves_a_group_and_comes_back_splits_that_group()
    {
      // A = {1,2,3} with 1 -> 2 inside, and 2 -> 9 -> 3 through B = {9}. A is not convex.
      var edges = new List<SegEdge> { E(1, 2), E(2, 9), E(9, 3) };
      var macro = new Dictionary<int, int> { [1] = 0, [2] = 0, [3] = 0, [9] = 1 };
      var next = 2;
      AcyclicGroups.Enforce(macro, edges, Keys(macro.Keys), minSize: 1, ref next);

      Assert.True(AcyclicGroups.IsAcyclic(macro, edges));
      Assert.Equal(macro[1], macro[2]);        // the part before the detour stays together
      Assert.NotEqual(macro[2], macro[3]);     // the part after the detour is its own group
    }

    [Fact]
    public void An_acyclic_partition_is_left_exactly_as_it_was()
    {
      var edges = new List<SegEdge> { E(1, 2), E(2, 3), E(3, 4), E(1, 4) };
      var macro = new Dictionary<int, int> { [1] = 0, [2] = 0, [3] = 1, [4] = 1 };
      var before = new Dictionary<int, int>(macro);
      var next = 2;
      Assert.Equal(0, AcyclicGroups.Enforce(macro, edges, Keys(macro.Keys), minSize: 5, ref next));
      Assert.Equal(before, macro);
      Assert.Equal(2, next);
    }

    [Fact]
    public void Random_dags_with_random_groupings_always_end_acyclic_and_deterministic()
    {
      var rng = new Random(20261212);
      var cyclicBefore = 0;
      for (var trial = 0; trial < 300; trial++)
      {
        var n = rng.Next(4, 40);
        var edges = new List<SegEdge>();
        for (var a = 0; a < n; a++)
          for (var b = a + 1; b < n; b++)
            if (rng.NextDouble() < 0.12) edges.Add(E(a, b));   // a < b: a DAG, as every Grasshopper canvas is
        var groups = rng.Next(1, 7);
        var macro = Enumerable.Range(0, n).ToDictionary(i => i, _ => rng.Next(groups));
        if (!AcyclicGroups.IsAcyclic(macro, edges)) cyclicBefore++;
        var min = rng.Next(1, 4);

        var copy = new Dictionary<int, int>(macro);
        var next1 = groups; var next2 = groups;
        AcyclicGroups.Enforce(macro, edges, Keys(macro.Keys), min, ref next1);
        AcyclicGroups.Enforce(copy, edges, Keys(copy.Keys), min, ref next2);

        Assert.True(AcyclicGroups.IsAcyclic(macro, edges), $"trial {trial}: group graph still cyclic");
        Assert.Equal(macro, copy);
      }
      Assert.True(cyclicBefore > 100, "the property test must actually exercise cyclic groupings");
    }

    [Fact]
    public void Small_pieces_merge_back_only_where_no_cycle_returns()
    {
      // A chain 1->2->3->4->5 grouped {1,3,5} and {2,4}: every split piece is one node. Merging any piece back
      // into a wired neighbour must never recreate a cycle.
      var edges = new List<SegEdge> { E(1, 2), E(2, 3), E(3, 4), E(4, 5) };
      var macro = new Dictionary<int, int> { [1] = 0, [3] = 0, [5] = 0, [2] = 1, [4] = 1 };
      var next = 2;
      AcyclicGroups.Enforce(macro, edges, Keys(macro.Keys), minSize: 3, ref next);
      Assert.True(AcyclicGroups.IsAcyclic(macro, edges));
      Assert.True(macro.Values.Distinct().Count() < 5, "some pieces should merge back");
    }

    [Fact]
    public void A_relay_panel_with_an_input_is_not_lifted_as_a_hub()
    {
      // 0 feeds the panel 1 (a UI leaf), which fans out to eight consumers. It is a relay, not an input.
      var nodes = new List<SegNode> { new SegNode(0, G(0), false), new SegNode(1, G(1), isLeafType: true) };
      var edges = new List<SegEdge> { E(0, 1) };
      for (var i = 2; i < 10; i++) { nodes.Add(new SegNode(i, G(i), false)); edges.Add(E(1, i)); }
      var hubs = DataflowGraph.Hubs(new SegInput(nodes, edges), new SegOptions { HubMinOutDegree = 4 });
      Assert.DoesNotContain(1, hubs);

      // the same fan-out from a source (a slider with no input) is still a hub
      var source = nodes.Where(n => n.Id != 0).ToList();
      var hubs2 = DataflowGraph.Hubs(new SegInput(source, edges.Where(e => e.FromId != 0).ToList()), new SegOptions { HubMinOutDegree = 4 });
      Assert.Contains(1, hubs2);
    }

    [Fact]
    public void The_segmenter_never_returns_a_cyclic_group_graph()
    {
      var rng = new Random(7);
      for (var trial = 0; trial < 60; trial++)
      {
        var n = rng.Next(10, 60);
        var nodes = Enumerable.Range(0, n).Select(i => new SegNode(i, G(i), rng.NextDouble() < 0.15)).ToList();
        var edges = new List<SegEdge>();
        for (var a = 0; a < n; a++)
          for (var b = a + 1; b < n; b++)
            if (rng.NextDouble() < 0.08) edges.Add(E(a, b));
        var r = new Segmenter().Segment(new SegInput(nodes, edges));
        Assert.True(AcyclicGroups.IsAcyclic(r.Macro.ToDictionary(kv => kv.Key, kv => kv.Value), edges), $"trial {trial}");
      }
    }
  }
}
