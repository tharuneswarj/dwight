using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Dwight.Layout.Tests
{
  /// <summary>Tidy I/O's staged Flow: each group is one module, its input params alone in its first column and its
  /// output params alone in its last, every group right of what feeds it, and every wire still forward.</summary>
  public class FlowStagedTests
  {
    private static readonly LayoutOptions Staged = new LayoutOptions { Arrangement = ArrangementMode.Flow, StagedGroups = true };

    // three groups A -> B -> C, and A -> C, each crossing through an output param on the source group and an input
    // param on the target group, as Tidy I/O inserts them
    private static (List<FlowNode> nodes, List<FlowEdge> edges, Dictionary<int, int> groups) Modules()
    {
      var nodes = new List<FlowNode>();
      var groups = new Dictionary<int, int>();
      var edges = new List<FlowEdge>();
      var rng = new Random(7);
      FlowNode N(int id, int g, int role = FlowNode.RoleNone, bool input = false)
      {
        var n = new FlowNode(id, new Guid(id, 0, 0, new byte[8]), role == FlowNode.RoleNone ? 100 + rng.Next(80) : 60, 40 + rng.Next(40),
          2, 1, input, rng.Next(800), rng.Next(800), role);
        nodes.Add(n); groups[id] = g; return n;
      }
      void W(int a, int b) => edges.Add(new FlowEdge(a, b));
      // group 0: slider 1 -> 2 -> 3, output param 10 from 3
      N(1, 0, input: true); N(2, 0); N(3, 0); N(10, 0, FlowNode.RoleOut); W(1, 2); W(2, 3); W(3, 10);
      // group 1: input 20 (from 10) -> 21 -> 22, a slider 23 -> 22; output 24 from 22
      N(20, 1, FlowNode.RoleIn); N(21, 1); N(22, 1); N(23, 1, input: true); N(24, 1, FlowNode.RoleOut);
      W(10, 20); W(20, 21); W(21, 22); W(23, 22); W(22, 24);
      // group 2: inputs 30 (from 24) and 31 (from 10) -> 32 -> 33
      N(30, 2, FlowNode.RoleIn); N(31, 2, FlowNode.RoleIn); N(32, 2); N(33, 2);
      W(24, 30); W(10, 31); W(30, 32); W(31, 32); W(32, 33);
      return (nodes, edges, groups);
    }

    private static double L(ClusterLayout.Result r, FlowNode n) => r.Centers[n.Id].X - n.Width / 2;
    private static double R(ClusterLayout.Result r, FlowNode n) => r.Centers[n.Id].X + n.Width / 2;

    [Fact]
    public void Every_wire_runs_left_to_right()
    {
      var (nodes, edges, groups) = Modules();
      var r = FlowLayout.Layout(nodes, edges, groups, Staged, true);
      var byId = nodes.ToDictionary(n => n.Id);
      foreach (var e in edges) Assert.True(L(r, byId[e.ToId]) >= R(r, byId[e.FromId]) - 0.5, e.FromId + "->" + e.ToId);
    }

    [Fact]
    public void Inputs_sit_alone_at_the_left_edge_and_outputs_alone_at_the_right()
    {
      var (nodes, edges, groups) = Modules();
      var r = FlowLayout.Layout(nodes, edges, groups, Staged, true);
      foreach (var g in groups.Values.Distinct())
      {
        var mem = nodes.Where(n => groups[n.Id] == g).ToList();
        var ins = mem.Where(n => n.Role == FlowNode.RoleIn).ToList();
        var outs = mem.Where(n => n.Role == FlowNode.RoleOut).ToList();
        var rest = mem.Where(n => n.Role == FlowNode.RoleNone).ToList();
        foreach (var i in ins) Assert.True(R(r, i) <= rest.Min(n => L(r, n)) + 0.5, "input " + i.Id + " left of its group's body");
        foreach (var o in outs) Assert.True(L(r, o) >= rest.Max(n => R(r, n)) - 0.5, "output " + o.Id + " right of its group's body");
        if (ins.Count > 1) Assert.Single(ins.Select(i => Math.Round(L(r, i))).Distinct());   // one column
      }
    }

    [Fact]
    public void Each_group_starts_right_of_every_group_that_feeds_it()
    {
      var (nodes, edges, groups) = Modules();
      var r = FlowLayout.Layout(nodes, edges, groups, Staged, true);
      double Lo(int g) => nodes.Where(n => groups[n.Id] == g).Min(n => L(r, n));
      double Hi(int g) => nodes.Where(n => groups[n.Id] == g).Max(n => R(r, n));
      Assert.True(Lo(1) >= Hi(0));
      Assert.True(Lo(2) >= Hi(1));
    }

    [Fact]
    public void Without_roles_or_with_a_group_loop_it_falls_back_to_the_free_layers()
    {
      var (nodes, edges, groups) = Modules();
      var plain = nodes.Select(n => n.WithRole(FlowNode.RoleNone)).ToList();
      var free = FlowLayout.Layout(plain, edges, groups, new LayoutOptions { Arrangement = ArrangementMode.Flow }, true);
      var byId = plain.ToDictionary(n => n.Id);
      foreach (var e in edges) Assert.True(L(free, byId[e.ToId]) >= R(free, byId[e.FromId]) - 0.5);

      // groups 0 and 1 feed each other (a component of group 0 downstream of group 1): no stages, still forward
      var loopGroups = new Dictionary<int, int>(groups) { [33] = 0 };
      var r = FlowLayout.Layout(nodes, edges, loopGroups, Staged, true);
      var all = nodes.ToDictionary(n => n.Id);
      foreach (var e in edges) Assert.True(L(r, all[e.ToId]) >= R(r, all[e.FromId]) - 0.5);
    }
  }
}
