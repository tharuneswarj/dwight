using System;
using System.Collections.Generic;
using System.Linq;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Dwight.Data;

namespace Dwight.Layout
{
  /// <summary>
  /// The Grasshopper adapter for the layout engine (Phase 6 WP-A): turns a <see cref="DwightGraph"/> + the
  /// live document into the headless <see cref="LayoutNode"/>/<see cref="LayoutEdge"/> input, reading each
  /// component's REAL measured size from <c>Attributes.Bounds</c>. Feeding the real size is the phase doc's
  /// hard requirement - fixed rectangles break no-overlap on the wide/tall real components. Runs on the UI
  /// thread (live bounds are only valid there); GH-only, so it is not part of the headless test set.
  /// </summary>
  internal static class GhLayout
  {
    private const double FallbackSize = 50.0;

    /// <summary>Build the engine input for a subset of graph nodes (the selection, or every node for a
    /// whole-canvas lay-out). Edges are those of the graph that fall entirely within the subset, so a
    /// selection lays out only on its internal wiring.</summary>
    public static (List<LayoutNode> nodes, List<LayoutEdge> edges) BuildInput(DwightGraph graph, GH_Document doc, ISet<int> ids)
    {
      var nodes = new List<LayoutNode>();
      foreach (var n in graph.Nodes)
      {
        if (!ids.Contains(n.Id)) continue;
        var (w, h) = MeasuredSize(doc, n.Guid);
        nodes.Add(new LayoutNode(n.Id, n.Guid, w, h));   // guid is the stable ordering key (re-run determinism)
      }

      var edges = new List<LayoutEdge>();
      foreach (var e in graph.Edges)
        if (ids.Contains(e.FromNode) && ids.Contains(e.ToNode))
          edges.Add(new LayoutEdge(e.FromNode, e.ToNode));

      return (nodes, edges);
    }

    /// <summary>Build the Flow layout's input (Reorganise rework Part B) for a subset of graph nodes: each node's
    /// measured size, how many input and output params it has, whether it is an input widget, and where the author
    /// had it; each wire with its output index on the source and input index on the target, read from the live
    /// params so a wire attaches at its param's height. UI thread only (live attributes and params).</summary>
    public static (List<FlowNode> nodes, List<FlowEdge> edges) BuildFlowInput(DwightGraph graph, GH_Document doc, ISet<int> ids)
    {
      var nodes = new List<FlowNode>();
      var edges = new List<FlowEdge>();
      foreach (var n in graph.Nodes)
      {
        if (!ids.Contains(n.Id)) continue;
        var (w, h) = MeasuredSize(doc, n.Guid);
        IGH_DocumentObject obj = null;
        try { obj = doc?.FindObject(n.Guid, true); } catch { }
        var (ins, outs) = PortCounts(obj);
        double px = 0, py = 0;
        try { var b = obj?.Attributes?.Bounds; if (b.HasValue) { px = b.Value.X + b.Value.Width / 2; py = b.Value.Y + b.Value.Height / 2; } } catch { }
        nodes.Add(new FlowNode(n.Id, n.Guid, w, h, ins, outs, IsInputWidget(obj), px, py));

        // wires INTO this node, with both param indices
        try
        {
          var inputs = InputParams(obj);
          for (var i = 0; i < inputs.Count; i++)
          {
            var ip = inputs[i];
            if (ip?.Sources == null) continue;
            foreach (var src in ip.Sources)
            {
              var owner = src?.Attributes?.GetTopLevel?.DocObject;
              if (owner == null) continue;
              var from = graph.NodeByGuid(owner.InstanceGuid);
              if (from == null || !ids.Contains(from.Id)) continue;
              var outIdx = owner is IGH_Component oc ? oc.Params.Output.IndexOf(src) : 0;
              edges.Add(new FlowEdge(from.Id, n.Id, outIdx, obj is IGH_Component ? i : 0));
            }
          }
        }
        catch { /* fail safe: a node whose params cannot be read lays out with the wires it has */ }
      }
      return (nodes, edges);
    }

    private static IList<IGH_Param> InputParams(IGH_DocumentObject obj)
    {
      if (obj is IGH_Component c) return c.Params.Input;
      if (obj is IGH_Param p) return new List<IGH_Param> { p };
      return new List<IGH_Param>();
    }

    private static (int inputs, int outputs) PortCounts(IGH_DocumentObject obj)
    {
      try
      {
        if (obj is IGH_Component c) return (c.Params.Input.Count, c.Params.Output.Count);
      }
      catch { }
      return (1, 1);   // a floating param, slider, panel: one grip each side
    }

    /// <summary>An input widget: a slider, toggle, value list, swatch, button or MD slider, or a panel or bare
    /// param with nothing wired into it (it holds the data it feeds).</summary>
    private static bool IsInputWidget(IGH_DocumentObject obj)
    {
      switch (obj)
      {
        case GH_NumberSlider _:
        case GH_BooleanToggle _:
        case GH_ValueList _:
        case GH_ColourSwatch _:
        case GH_ButtonObject _:
        case GH_MultiDimensionalSlider _:
          return true;
        case IGH_Param p:
          try { return p.SourceCount == 0 && p.Recipients.Count > 0; } catch { return false; }
        default:
          return false;
      }
    }

    /// <summary>The component's measured width/height from its live attributes, falling back to a small
    /// square when the bound is zero/uncomputed (a fresh or collapsed object) so layout never collapses.</summary>
    private static (double w, double h) MeasuredSize(GH_Document doc, Guid guid)
    {
      try
      {
        var b = doc?.FindObject(guid, true)?.Attributes?.Bounds;
        if (b.HasValue && b.Value.Width > 1 && b.Value.Height > 1) return (b.Value.Width, b.Value.Height);
      }
      catch { /* fail safe - degrade to the fallback size */ }
      return (FallbackSize, FallbackSize);
    }
  }
}
