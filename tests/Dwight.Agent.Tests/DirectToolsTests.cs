using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Direct;
using Dwight.Mcp;
using Dwight.Simplify;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief FX (ADR-111): the direct tools' published surface and their argument parsing, GH-free.</summary>
  public class DirectToolsTests
  {
    private static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json);

    // ---- the published surface ------------------------------------------------------------------------------------

    [Fact]
    public void Every_direct_tool_starts_with_gh_and_no_catalogue_tool_does()
    {
      // v1.1 step 3: the Rhino tools are direct tools too, under their own prefix.
      Assert.All(DirectToolCatalog.All(), d => Assert.True(d.Name.StartsWith(DirectToolCatalog.Prefix) || d.Name.StartsWith(DirectToolCatalog.RhinoPrefix) || d.Name.StartsWith(DirectToolCatalog.DwightPrefix), d.Name));
      Assert.All(AgentToolCatalog.All(), d => Assert.False(d.Name.StartsWith(DirectToolCatalog.Prefix) || d.Name.StartsWith(DirectToolCatalog.RhinoPrefix) || d.Name.StartsWith(DirectToolCatalog.DwightPrefix)));
      var names = McpToolSurface.All().Select(d => d.Name).ToList();
      Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void Every_direct_schema_is_a_closed_object_with_a_description()
    {
      foreach (var d in DirectToolCatalog.All())
      {
        Assert.False(string.IsNullOrWhiteSpace(d.Description), d.Name);
        Assert.Equal("object", (string)d.InputSchema["type"]);
        Assert.False((bool)d.InputSchema["additionalProperties"], d.Name);
        // every required name is a declared property
        if (d.InputSchema["required"] is JsonArray req)
          foreach (var r in req) Assert.NotNull(d.InputSchema["properties"][(string)r]);
      }
    }

    [Theory]
    [InlineData("gh_read_document", false, false)]
    [InlineData("gh_find_components", false, false)]
    [InlineData("gh_add_components", true, false)]
    [InlineData("gh_connect", true, false)]
    [InlineData("gh_disconnect", true, false)]
    [InlineData("gh_set_inputs", true, false)]
    [InlineData("gh_delete", true, false)]
    [InlineData("gh_move", true, false)]
    [InlineData("gh_group", true, false)]
    [InlineData("gh_arrange", true, false)]
    [InlineData("gh_add_script", true, false)]
    [InlineData("gh_edit_script", true, false)]
    [InlineData("gh_solve", false, true)]
    [InlineData("gh_run_python", true, false)]
    [InlineData("gh_run_csharp", true, false)]
    [InlineData("gh_documents", true, false)]
    [InlineData("rh_read", false, false)]
    [InlineData("rh_command", true, false)]
    [InlineData("rh_bake", true, false)]
    [InlineData("rh_unbake", true, false)]
    [InlineData("rh_reference", true, false)]
    [InlineData("rh_capture", false, false)]
    [InlineData("dw_checkpoint", false, false)]
    [InlineData("dw_rollback", true, false)]
    [InlineData("dw_compare", false, false)]
    [InlineData("gh_test", false, true)]
    [InlineData("gh_sweep", false, true)]
    public void Each_tool_says_whether_it_changes_or_solves(string name, bool mutates, bool solves)
    {
      var d = DirectToolCatalog.Find(name);
      Assert.NotNull(d);
      Assert.Equal(mutates, d.Mutates);
      Assert.Equal(solves, d.Solves);
      Assert.Equal(mutates || solves, McpToolSurface.Acts(name));
      Assert.True(McpToolSurface.IsDirect(name));
    }

    [Fact]
    public void The_surface_knows_one_family_and_routes_acts_by_its_facts()
    {
      Assert.True(McpToolSurface.Knows("gh_add_components"));
      Assert.True(McpToolSurface.Acts("gh_add_components"));
      Assert.True(McpToolSurface.IsDirect("dw_geometry"));
      Assert.False(McpToolSurface.Acts("dw_diagnose"));
      // v1.1 step 5: the catalogue is no longer served, its reads and its guarded builders alike.
      Assert.False(McpToolSurface.Knows("get_overview"));
      Assert.False(McpToolSurface.Knows("build_region"));
      Assert.False(McpToolSurface.Knows("run_script"));
      Assert.False(McpToolSurface.Knows("request_mutation"));
    }

    // ---- add components -------------------------------------------------------------------------------------------

    [Fact]
    public void Add_components_parses_types_positions_states_values_and_wires_to_new_and_existing()
    {
      var args = J(@"{""components"":[
          {""type"":""Number Slider"",""nickname"":""R"",""slider"":{""min"":0,""max"":10,""value"":4,""rounding"":""integer""}},
          {""type"":""Circle"",""x"":100,""y"":200},
          {""type"":""Panel"",""text"":""hello""},
          {""type"":""Number"",""value"":[1,2.5]}],
        ""wires"":[{""from"":{""new"":0},""to"":{""new"":1,""port"":""R""}},{""from"":{""new"":1,""port"":0},""to"":{""id"":42,""port"":""Geometry""}}]}");
      Assert.True(DirectArgs.TryAddComponents(args, out var comps, out var wires, out var err), err?.Message);
      Assert.Equal(4, comps.Count);
      Assert.Equal(BuildStateKind.Slider, comps[0].State.Kind);
      Assert.Equal(4m, comps[0].State.Value);
      Assert.Equal(SliderRounding.Integer, comps[0].State.Rounding);
      Assert.Equal("R", comps[0].Nickname);
      Assert.Equal(100f, comps[1].X);
      Assert.Equal(BuildStateKind.PanelText, comps[2].State.Kind);
      Assert.Equal(2, comps[3].Value.Items.Count);
      Assert.Equal(2, wires.Count);
      Assert.Equal(0, wires[0].From.New);
      Assert.False(wires[0].From.HasPort);
      Assert.Equal("R", wires[0].To.PortName);
      Assert.Equal(0, wires[1].From.PortIndex);
      Assert.Equal(42, wires[1].To.Id);
    }

    [Theory]
    [InlineData(@"{""components"":[]}", "at least one")]
    [InlineData(@"{""components"":[{""nickname"":""x""}]}", "type")]
    [InlineData(@"{""components"":[{""type"":""Circle"",""x"":1}]}", "both")]
    [InlineData(@"{""components"":[{""type"":""Number Slider"",""slider"":{""min"":0,""max"":10,""value"":2.5,""rounding"":""integer""}}]}", "2.5")]
    [InlineData(@"{""components"":[{""type"":""Panel"",""text"":""a"",""value"":1}]}", "more than one")]
    [InlineData(@"{""components"":[{""type"":""Circle""}],""wires"":[{""from"":{""new"":3},""to"":{""id"":1}}]}", "index")]
    [InlineData(@"{""components"":[{""type"":""Circle""}],""wires"":[{""from"":{""new"":0,""id"":2},""to"":{""id"":1}}]}", "exactly one")]
    public void Add_components_refuses_what_it_cannot_place_naming_the_field(string json, string says)
    {
      Assert.False(DirectArgs.TryAddComponents(J(json), out _, out _, out var err));
      Assert.Equal(ToolErrors.InvalidArgs, err.Code);
      Assert.Contains(says, err.Message);
    }

    [Fact]
    public void One_call_is_bounded_and_the_refusal_says_to_split_it()
    {
      var many = new JsonArray(Enumerable.Range(0, DirectToolCatalog.MaxItemsPerCall + 1).Select(_ => (JsonNode)new JsonObject { ["type"] = "Circle" }).ToArray());
      Assert.False(DirectArgs.TryAddComponents(new JsonObject { ["components"] = many }, out _, out _, out var err));
      Assert.Contains("Split", err.Message);
    }

    // ---- wires ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Connect_refuses_new_because_only_add_components_has_new_components()
    {
      Assert.False(DirectArgs.TryWires(J(@"{""wires"":[{""from"":{""new"":0},""to"":{""id"":1}}]}"), "wires", true, false, 0, out _, out var err));
      Assert.Contains("gh_add_components", err.Message);
    }

    [Fact]
    public void A_port_given_as_digits_in_text_is_an_index()
    {
      Assert.True(DirectArgs.TryWires(J(@"{""wires"":[{""from"":{""id"":3,""port"":""1""},""to"":{""id"":4,""port"":""Radius""}}]}"), "wires", true, false, 0, out var w, out _));
      Assert.Equal(1, w[0].From.PortIndex);
      Assert.Null(w[0].From.PortName);
      Assert.Equal("Radius", w[0].To.PortName);
    }

    [Fact]
    public void Disconnect_takes_inputs_to_clear()
    {
      Assert.True(DirectArgs.TryInputs(J(@"{""inputs"":[{""id"":9,""port"":""P""}]}"), "inputs", out var inputs, out _));
      Assert.Equal(9, inputs[0].Id);
      Assert.Equal("P", inputs[0].PortName);
    }

    // ---- settings -------------------------------------------------------------------------------------------------

    [Fact]
    public void A_port_label_as_find_components_shows_it_splits_into_name_and_nickname()
    {
      Assert.True(DirectArgs.TryPortLabel("Points (P)", out var n, out var k));
      Assert.Equal("Points", n); Assert.Equal("P", k);
      Assert.True(DirectArgs.TryPortLabel("Base Plane (Pl)", out n, out k));
      Assert.Equal("Base Plane", n); Assert.Equal("Pl", k);
      Assert.False(DirectArgs.TryPortLabel("Points", out _, out _));
    }

    [Fact]
    public void A_float_slider_gets_three_places_or_the_decimals_asked_and_an_integer_one_none()
    {
      Assert.True(DirectArgs.TrySettings(J(@"{""settings"":[
          {""id"":1,""slider"":{""min"":1,""max"":30,""value"":10,""rounding"":""float""}},
          {""id"":2,""slider"":{""min"":0,""max"":1,""value"":0.5,""decimals"":5}},
          {""id"":3,""slider"":{""min"":0,""max"":10,""value"":4,""rounding"":""integer""}}]}"), out var s, out var err), err?.Message);
      Assert.Equal(3, s[0].State.DecimalPlaces);
      Assert.Equal(5, s[1].State.DecimalPlaces);
      Assert.Equal(0, s[2].State.DecimalPlaces);
      Assert.False(DirectArgs.TrySettings(J(@"{""settings"":[{""id"":1,""slider"":{""min"":0,""max"":1,""value"":0.25,""decimals"":1}}]}"), out _, out err));
      Assert.Contains("decimals", err.Message);
    }

    [Fact]
    public void Settings_take_exactly_one_kind_of_value_each()
    {
      Assert.True(DirectArgs.TrySettings(J(@"{""settings"":[
          {""id"":1,""slider"":{""min"":0,""max"":1,""value"":0.25}},
          {""id"":2,""text"":""note""},
          {""id"":3,""toggle"":true},
          {""id"":4,""port"":""Radius"",""value"":5},
          {""id"":5,""value"":[""a"",""b""]}]}"), out var s, out var err), err?.Message);
      Assert.Equal(5, s.Count);
      Assert.Equal(3, s[0].State.DecimalPlaces);   // a float slider gets Grasshopper's default 3 places, not just what 0.25 needs
      Assert.True(s[2].Toggle);
      Assert.Equal("Radius", s[3].Port.PortName);
      Assert.Equal(5L, s[3].Value.Items[0]);
      Assert.Equal(new object[] { "a", "b" }, s[4].Value.Items);

      Assert.False(DirectArgs.TrySettings(J(@"{""settings"":[{""id"":1}]}"), out _, out err));
      Assert.Contains("exactly one", err.Message);
      Assert.False(DirectArgs.TrySettings(J(@"{""settings"":[{""id"":1,""port"":""A"",""toggle"":true}]}"), out _, out err));
      Assert.Contains("takes \"value\"", err.Message);
    }

    [Fact]
    public void A_value_holds_numbers_text_and_booleans_and_refuses_objects()
    {
      Assert.True(DirectArgs.TryValue(JsonNode.Parse("[1, 2.5, \"x\", true]"), "v", out var v, out _));
      Assert.Equal(new object[] { 1L, 2.5, "x", true }, v.Items);
      Assert.False(DirectArgs.TryValue(JsonNode.Parse("[{\"a\":1}]"), "v", out _, out var err));
      Assert.Contains("not a number", err.Message);
      Assert.False(DirectArgs.TryValue(JsonNode.Parse("[]"), "v", out _, out _));
    }

    // ---- moves, groups, ids ---------------------------------------------------------------------------------------

    [Fact]
    public void Moves_and_ids_and_colours_parse()
    {
      Assert.True(DirectArgs.TryMoves(J(@"{""moves"":[{""id"":1,""x"":10,""y"":-5.5}]}"), out var m, out _));
      Assert.Equal(-5.5f, m[0].Y);
      Assert.True(DirectArgs.TryIds(J(@"{""ids"":[3,3,4]}"), "ids", true, out var ids, out _));
      Assert.Equal(new[] { 3, 4 }, ids);
      Assert.False(DirectArgs.TryIds(J(@"{""ids"":[]}"), "ids", true, out _, out _));
      Assert.True(DirectArgs.TryColour(J(@"{""colour"":""#FF8800""}"), out var c, out _));
      Assert.Equal(unchecked((int)0x96FF8800), c);
      Assert.True(DirectArgs.TryColour(J(@"{""colour"":""#40FF8800""}"), out c, out _));
      Assert.Equal(0x40FF8800, c);
      Assert.False(DirectArgs.TryColour(J(@"{""colour"":""orange""}"), out _, out _));
    }

    // ---- scripts --------------------------------------------------------------------------------------------------

    [Fact]
    public void A_script_parses_language_ports_and_access()
    {
      Assert.True(DirectArgs.TryScript(J(@"{""language"":""csharp"",""source"":""A = x;"",""inputs"":[{""name"":""x""},{""name"":""pts"",""access"":""list""}],""outputs"":[""A""]}"), out var s, out var err), err?.Message);
      Assert.Equal(ScriptLanguage.CSharp, s.Language);
      Assert.Equal(ScriptAccess.List, s.Inputs[1].Access);
      Assert.Equal(new[] { "A" }, s.Outputs);
      Assert.True(DirectArgs.TryScript(J(@"{""language"":""python"",""source"":""a = 1""}"), out s, out _));
      Assert.Equal(ScriptLanguage.Python3, s.Language);
    }

    [Theory]
    [InlineData(@"{""language"":""ruby"",""source"":""x""}", "language")]
    [InlineData(@"{""language"":""python"",""source"":"" ""}", "source")]
    [InlineData(@"{""language"":""python"",""source"":""x"",""inputs"":[{""name"":""2x""}]}", "variable name")]
    [InlineData(@"{""language"":""python"",""source"":""x"",""outputs"":[""out""]}", "print stream")]
    [InlineData(@"{""language"":""python"",""source"":""x"",""inputs"":[{""name"":""a""}],""outputs"":[""a""]}", "repeats")]
    public void A_script_refuses_what_would_not_build(string json, string says)
    {
      Assert.False(DirectArgs.TryScript(J(json), out _, out var err));
      Assert.Contains(says, err.Message);
    }

    // ---- find -----------------------------------------------------------------------------------------------------

    [Fact]
    public void Search_needs_every_word_and_ranks_a_whole_name_first()
    {
      Assert.True(DirectArgs.TryFind(J(@"{""query"":""Loft""}"), out var words, out var limit, out _));
      Assert.Equal(15, limit);
      var loft = DirectArgs.Score(words, "Loft", "Surface", "Freeform", "Create a lofted surface");
      var options = DirectArgs.Score(words, "Loft Options", "Surface", "Freeform", "Loft options");
      var other = DirectArgs.Score(words, "Extrude", "Surface", "Freeform", "Extrude curves");
      Assert.True(loft > options);
      Assert.Equal(0, other);
      Assert.True(DirectArgs.TryFind(J(@"{""query"":""divide curve"",""limit"":500}"), out words, out limit, out _));
      Assert.Equal(DirectToolCatalog.MaxFindResults, limit);
      Assert.True(DirectArgs.Score(words, "Divide Curve", "Curve", "Division", "") > 0);
      Assert.Equal(0, DirectArgs.Score(words, "Divide Domain", "Maths", "Domain", ""));
    }
  }
}
