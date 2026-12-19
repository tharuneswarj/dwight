using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>One catalogue call a folded tool makes, and the field its answer goes under when there are several.</summary>
  internal sealed class FoldStep
  {
    public string Tool { get; set; }
    public JsonObject Args { get; set; }
    public string Key { get; set; }
  }

  /// <summary>
  /// v1.1 STEP 5, ONE TOOL FAMILY (direction section 2, Brief GF): the catalogue's reads are no longer served beside the direct tools.
  /// Each one is reached through a direct tool instead, and this says which: a folded call becomes one or more catalogue calls with
  /// the same arguments, so the answers are the ones the reads already give, measured and tested since phase 9. GH-free: the plan and
  /// the merge are asserted without Grasshopper; <c>FoldedTools</c> runs the plan through <c>AgentTools.InvokeAsync</c>.
  ///
  /// The folds: gh_read_document's "view" (regions, region, cluster, layout, session); gh_find_components' "types" (kb_lookup, with
  /// ports); dw_diagnose (diagnose, and get_solve_timing with "timing"); dw_geometry's "check" (the seven geometry reads); gh_show
  /// (show_on_canvas). Retired with no fold: build_region, propose_scaffold, get_scaffold_map and set_value (gh_add_components and
  /// gh_set_inputs do that work), get_component, get_connections and search (gh_read_document by ids), get_tree_signature (gh_data),
  /// solve_and_check (gh_solve).
  /// </summary>
  internal static class FoldCore
  {
    /// <summary>gh_read_document's views. "objects" (the default) is gh_read_document's own read; the rest are folds.</summary>
    public static readonly IReadOnlyList<string> Views = new[] { "objects", "regions", "region", "cluster", "layout", "session" };

    /// <summary>dw_geometry's checks, each with the catalogue read it runs.</summary>
    public static readonly IReadOnlyList<(string Check, string Tool)> GeometryChecks = new[]
    {
      ("summary", AgentToolCatalog.GetGeometrySummary),
      ("mesh", AgentToolCatalog.CheckMesh),
      ("brep", AgentToolCatalog.CheckBrep),
      ("naked_edges", AgentToolCatalog.GetNakedEdges),
      ("intersections", AgentToolCatalog.FindIntersecting),
      ("mass", AgentToolCatalog.GetMassProperties),
      ("spatial", AgentToolCatalog.SpatialQuery),
    };

    /// <summary>Tools whose every call is a fold. gh_read_document and gh_find_components fold only some calls (see <see cref="Plan"/>).</summary>
    public static bool AlwaysFolds(string name) =>
      Is(name, DirectToolCatalog.Diagnose) || Is(name, DirectToolCatalog.Geometry) || Is(name, DirectToolCatalog.Show);

    /// <summary>
    /// The catalogue calls this direct call makes, or null when it is not a fold (the direct applier answers it). A call that is a fold
    /// but cannot be planned sets <paramref name="refusal"/> and returns an empty list.
    /// </summary>
    public static IReadOnlyList<FoldStep> Plan(string name, JsonObject args, out ToolResult refusal)
    {
      refusal = null;
      args = args ?? new JsonObject();

      if (Is(name, DirectToolCatalog.ReadDocument))
      {
        var view = Str(args, "view");
        if (view == null || Is(view, "objects")) return null;
        switch (view.ToLowerInvariant())
        {
          case "regions": return One(AgentToolCatalog.GetOverview, new JsonObject());
          case "region":
          case "cluster":
            if (!(args["id"] is JsonValue)) return Refuse(out refusal, "view \"" + view + "\" needs \"id\": " +
              (view == "region" ? "a region id from view \"regions\"." : "the cluster component's id."));
            return One(view == "region" ? AgentToolCatalog.GetRegion : AgentToolCatalog.GetCluster, new JsonObject { ["id"] = args["id"].DeepClone() });
          case "layout": return One(AgentToolCatalog.GetCanvasLayout, new JsonObject());
          case "session":
            return new[]
            {
              new FoldStep { Tool = AgentToolCatalog.GetDocumentUnits, Args = new JsonObject(), Key = "units" },
              new FoldStep { Tool = AgentToolCatalog.GetInstalledPlugins, Args = new JsonObject(), Key = "plugins" },
              new FoldStep { Tool = AgentToolCatalog.GetFileState, Args = new JsonObject(), Key = "file" },
            };
          default:
            return Refuse(out refusal, "Unknown view \"" + view + "\". Use one of: " + string.Join(", ", Views) + ".");
        }
      }

      if (Is(name, DirectToolCatalog.FindComponents))
      {
        if (args["types"] == null) return null;
        if (!(args["types"] is JsonArray types) || types.Count == 0)
          return Refuse(out refusal, "\"types\" is a list of one or more component type names.");
        return One(AgentToolCatalog.KbLookup, new JsonObject { ["types"] = types.DeepClone() });
      }

      if (Is(name, DirectToolCatalog.Diagnose))
      {
        var diagnose = new JsonObject();
        if (args["ids"] != null) diagnose["ids"] = args["ids"].DeepClone();
        var steps = new List<FoldStep> { new FoldStep { Tool = AgentToolCatalog.Diagnose, Args = diagnose, Key = "faults" } };
        if (args["timing"] is JsonValue t && t.TryGetValue<bool>(out var timing) && timing)
        {
          var timingArgs = new JsonObject();
          if (args["limit"] != null) timingArgs["limit"] = args["limit"].DeepClone();
          steps.Add(new FoldStep { Tool = AgentToolCatalog.GetSolveTiming, Args = timingArgs, Key = "timing" });
        }
        return steps;
      }

      if (Is(name, DirectToolCatalog.Geometry))
      {
        var check = Str(args, "check");
        var hit = GeometryChecks.FirstOrDefault(g => Is(g.Check, check));
        if (hit.Tool == null)
          return Refuse(out refusal, (check == null ? "\"check\" is required" : "Unknown check \"" + check + "\"") +
            ". Use one of: " + string.Join(", ", GeometryChecks.Select(g => g.Check)) + ".");
        var rest = new JsonObject();
        foreach (var kv in args) if (!Is(kv.Key, "check")) rest[kv.Key] = kv.Value?.DeepClone();
        return One(hit.Tool, rest);
      }

      if (Is(name, DirectToolCatalog.Show)) return One(AgentToolCatalog.ShowOnCanvas, (JsonObject)args.DeepClone());

      return null;
    }

    /// <summary>
    /// The folded call's answer from its steps' envelopes, in order. One step: its envelope as it is, so a fold answers exactly what
    /// the read answers. Several: ok when the first (the main read) is ok, with each step's result, or its error, under its key.
    /// </summary>
    public static string Merge(IReadOnlyList<FoldStep> steps, IReadOnlyList<string> envelopes)
    {
      if (steps == null || envelopes == null || steps.Count == 0 || envelopes.Count != steps.Count)
        return ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool returned nothing.").ToJson();
      if (steps.Count == 1) return envelopes[0];

      var result = new JsonObject();
      for (var i = 0; i < steps.Count; i++)
      {
        JsonObject env = null;
        try { env = JsonNode.Parse(envelopes[i] ?? "") as JsonObject; } catch { }
        var ok = env?["ok"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        if (i == 0 && !ok) return envelopes[0];
        result[steps[i].Key] = ok ? env["result"]?.DeepClone() : new JsonObject { ["error"] = env?["error"]?.DeepClone() };
      }
      return ToolResult.Success(result).ToJson();
    }

    private static IReadOnlyList<FoldStep> One(string tool, JsonObject args) =>
      new[] { new FoldStep { Tool = tool, Args = args, Key = "result" } };

    private static IReadOnlyList<FoldStep> Refuse(out ToolResult refusal, string message)
    {
      refusal = ToolResult.Fail(ToolErrors.InvalidArgs, message);
      return Array.Empty<FoldStep>();
    }

    private static string Str(JsonObject args, string key) =>
      args[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static bool Is(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
  }
}
