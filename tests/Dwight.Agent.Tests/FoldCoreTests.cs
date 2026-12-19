using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>v1.1 step 5 (Brief GF): every catalogue read the default surface stopped serving is reached through a direct tool, with
  /// the read's own arguments and its own answer.</summary>
  public class FoldCoreTests
  {
    private static JsonObject J(string s) => (JsonObject)JsonNode.Parse(s);

    private static FoldStep OnlyStep(string tool, string args)
    {
      var steps = FoldCore.Plan(tool, J(args), out var refusal);
      Assert.Null(refusal);
      Assert.NotNull(steps);
      return Assert.Single(steps);
    }

    [Fact]
    public void A_plain_read_and_a_plain_search_are_not_folds()
    {
      Assert.Null(FoldCore.Plan(DirectToolCatalog.ReadDocument, J("{}"), out var r1)); Assert.Null(r1);
      Assert.Null(FoldCore.Plan(DirectToolCatalog.ReadDocument, J("{\"view\":\"objects\",\"ids\":[3]}"), out _));
      Assert.Null(FoldCore.Plan(DirectToolCatalog.FindComponents, J("{\"query\":\"loft\"}"), out _));
      Assert.Null(FoldCore.Plan(DirectToolCatalog.AddComponents, J("{}"), out _));
    }

    [Fact]
    public void The_read_views_run_the_catalogue_reads_they_name()
    {
      Assert.Equal(AgentToolCatalog.GetOverview, OnlyStep(DirectToolCatalog.ReadDocument, "{\"view\":\"regions\"}").Tool);
      var region = OnlyStep(DirectToolCatalog.ReadDocument, "{\"view\":\"region\",\"id\":4}");
      Assert.Equal(AgentToolCatalog.GetRegion, region.Tool);
      Assert.Equal("{\"id\":4}", region.Args.ToJsonString());
      Assert.Equal(AgentToolCatalog.GetCluster, OnlyStep(DirectToolCatalog.ReadDocument, "{\"view\":\"cluster\",\"id\":9}").Tool);
      Assert.Equal(AgentToolCatalog.GetCanvasLayout, OnlyStep(DirectToolCatalog.ReadDocument, "{\"view\":\"layout\"}").Tool);

      var session = FoldCore.Plan(DirectToolCatalog.ReadDocument, J("{\"view\":\"session\"}"), out _);
      Assert.Equal(new[] { AgentToolCatalog.GetDocumentUnits, AgentToolCatalog.GetInstalledPlugins, AgentToolCatalog.GetFileState },
        session.Select(s => s.Tool));
      Assert.Equal(new[] { "units", "plugins", "file" }, session.Select(s => s.Key));
    }

    [Fact]
    public void A_view_that_needs_an_id_or_does_not_exist_is_refused_with_the_choices()
    {
      var steps = FoldCore.Plan(DirectToolCatalog.ReadDocument, J("{\"view\":\"region\"}"), out var refusal);
      Assert.Empty(steps);
      Assert.Equal(ToolErrors.InvalidArgs, refusal.Code);
      FoldCore.Plan(DirectToolCatalog.ReadDocument, J("{\"view\":\"everything\"}"), out refusal);
      Assert.Contains("regions, region, cluster, layout, session", refusal.Message);
    }

    [Fact]
    public void Types_on_find_components_is_the_port_lookup()
    {
      var step = OnlyStep(DirectToolCatalog.FindComponents, "{\"types\":[\"Loft\",\"Divide Curve\"]}");
      Assert.Equal(AgentToolCatalog.KbLookup, step.Tool);
      Assert.Equal("{\"types\":[\"Loft\",\"Divide Curve\"]}", step.Args.ToJsonString());
      FoldCore.Plan(DirectToolCatalog.FindComponents, J("{\"types\":[]}"), out var refusal);
      Assert.NotNull(refusal);
    }

    [Fact]
    public void Diagnose_runs_the_fault_scan_and_adds_timing_only_when_asked()
    {
      var plain = FoldCore.Plan(DirectToolCatalog.Diagnose, J("{\"ids\":[1,2]}"), out _);
      Assert.Equal(AgentToolCatalog.Diagnose, Assert.Single(plain).Tool);
      Assert.Equal("{\"ids\":[1,2]}", plain[0].Args.ToJsonString());

      var timed = FoldCore.Plan(DirectToolCatalog.Diagnose, J("{\"timing\":true,\"limit\":5}"), out _);
      Assert.Equal(new[] { AgentToolCatalog.Diagnose, AgentToolCatalog.GetSolveTiming }, timed.Select(s => s.Tool));
      Assert.Equal("{\"limit\":5}", timed[1].Args.ToJsonString());
      Assert.Equal("{}", timed[0].Args.ToJsonString());
    }

    [Fact]
    public void Every_geometry_check_is_one_of_the_seven_reads_with_the_rest_of_the_arguments()
    {
      Assert.Equal(7, FoldCore.GeometryChecks.Count);
      foreach (var (check, tool) in FoldCore.GeometryChecks)
      {
        var step = OnlyStep(DirectToolCatalog.Geometry, "{\"check\":\"" + check + "\",\"id\":7,\"param\":\"B\",\"limit\":3}");
        Assert.Equal(tool, step.Tool);
        Assert.Equal("{\"id\":7,\"param\":\"B\",\"limit\":3}", step.Args.ToJsonString());
      }
      var schema = DirectToolCatalog.Find(DirectToolCatalog.Geometry).InputSchema;
      Assert.Equal(FoldCore.GeometryChecks.Select(g => g.Check), schema["properties"]["check"]["enum"].AsArray().Select(n => (string)n));

      FoldCore.Plan(DirectToolCatalog.Geometry, J("{\"id\":7}"), out var refusal);
      Assert.Contains("\"check\" is required", refusal.Message);
      FoldCore.Plan(DirectToolCatalog.Geometry, J("{\"check\":\"volume\",\"id\":7}"), out refusal);
      Assert.Contains("summary, mesh, brep, naked_edges, intersections, mass, spatial", refusal.Message);
    }

    [Fact]
    public void The_read_views_in_the_schema_are_the_ones_the_fold_knows()
    {
      var schema = DirectToolCatalog.Find(DirectToolCatalog.ReadDocument).InputSchema;
      Assert.Equal(FoldCore.Views, schema["properties"]["view"]["enum"].AsArray().Select(n => (string)n));
    }

    [Fact]
    public void Show_is_show_on_canvas()
    {
      var step = OnlyStep(DirectToolCatalog.Show, "{\"ids\":[3],\"dim\":true}");
      Assert.Equal(AgentToolCatalog.ShowOnCanvas, step.Tool);
      Assert.Equal("{\"ids\":[3],\"dim\":true}", step.Args.ToJsonString());
    }

    [Fact]
    public void One_step_answers_exactly_what_the_read_answered()
    {
      var steps = FoldCore.Plan(DirectToolCatalog.Show, J("{\"ids\":[3]}"), out _);
      var env = ToolResult.Fail(ToolErrors.UnknownId, "No component 3.").ToJson();
      Assert.Equal(env, FoldCore.Merge(steps, new[] { env }));
    }

    [Fact]
    public void Several_steps_merge_under_their_keys_and_a_failed_main_read_is_the_answer()
    {
      var steps = FoldCore.Plan(DirectToolCatalog.Diagnose, J("{\"timing\":true}"), out _);
      var ok = ToolResult.Success(new JsonObject { ["faults"] = 0 }).ToJson();
      var notSolved = ToolResult.Fail(ToolErrors.PreconditionRefused, "Not solved yet.").ToJson();

      var merged = JsonNode.Parse(FoldCore.Merge(steps, new[] { ok, notSolved }));
      Assert.True((bool)merged["ok"]);
      Assert.Equal(0, (int)merged["result"]["faults"]["faults"]);
      Assert.Equal("Not solved yet.", (string)merged["result"]["timing"]["error"]["message"]);

      Assert.Equal(notSolved, FoldCore.Merge(steps, new[] { notSolved, ok }));
    }

    [Fact]
    public void Every_catalogue_tool_is_folded_or_named_as_retired()
    {
      var folded = new[]
      {
        AgentToolCatalog.GetOverview, AgentToolCatalog.GetRegion, AgentToolCatalog.GetCluster, AgentToolCatalog.GetCanvasLayout,
        AgentToolCatalog.GetDocumentUnits, AgentToolCatalog.GetInstalledPlugins, AgentToolCatalog.GetFileState, AgentToolCatalog.KbLookup,
        AgentToolCatalog.Diagnose, AgentToolCatalog.GetSolveTiming, AgentToolCatalog.ShowOnCanvas,
      }.Concat(FoldCore.GeometryChecks.Select(g => g.Tool));
      // Retired with the direct tool that does the work instead: gh_read_document by ids (component, connections, search),
      // gh_data (tree signature), gh_solve (solve_and_check), gh_add_components and gh_set_inputs (the guarded builders).
      var retired = new[]
      {
        AgentToolCatalog.GetComponent, AgentToolCatalog.GetConnections, AgentToolCatalog.Search, AgentToolCatalog.GetTreeSignature,
        AgentToolCatalog.SolveAndCheck, AgentToolCatalog.BuildRegion, AgentToolCatalog.ProposeScaffold, AgentToolCatalog.GetScaffoldMap,
        AgentToolCatalog.SetValue,
      };
      Assert.Equal(AgentToolCatalog.All().Select(t => t.Name).OrderBy(n => n), folded.Concat(retired).OrderBy(n => n));
    }
  }
}
