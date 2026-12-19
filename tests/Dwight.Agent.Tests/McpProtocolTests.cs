using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>
  /// The MCP wire (ADR-109), asserted without a socket. These guard a surface strangers call: a schema that
  /// advertises what the parser refuses, or a refusal that arrives as a transport error, is a public defect.
  /// </summary>
  public class McpProtocolTests
  {
    private static McpProtocol.Request Parse(string body)
    {
      var bad = McpProtocol.TryParse(body, out var req);
      Assert.Null(bad);
      return req;
    }

    private static JsonObject Obj(string json) => (JsonObject)JsonNode.Parse(json);

    [Theory]
    [InlineData("2025-06-18")]
    [InlineData("2025-03-26")]
    [InlineData("2024-11-05")]
    public void Initialize_answers_a_version_it_speaks_with_that_version(string version)
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + version + "\"}}");
      var r = Obj(McpProtocol.InitializeResponse(req, "1.2.3"))["result"];
      Assert.Equal(version, (string)r["protocolVersion"]);
      Assert.Equal("dwight", (string)r["serverInfo"]["name"]);
      Assert.Equal("1.2.3", (string)r["serverInfo"]["version"]);
      Assert.NotNull(r["capabilities"]["tools"]);
    }

    [Theory]
    [InlineData("2099-01-01")]
    [InlineData("")]
    public void Initialize_falls_back_to_the_newest_version_for_one_it_does_not_speak(string version)
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + version + "\"}}");
      Assert.Equal("2025-06-18", (string)Obj(McpProtocol.InitializeResponse(req, "1"))["result"]["protocolVersion"]);
    }

    [Fact]
    public void Initialize_with_no_params_still_answers()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\"}");
      var o = Obj(McpProtocol.InitializeResponse(req, "1"));
      Assert.Equal("a", (string)o["id"]);
      Assert.Equal("2025-06-18", (string)o["result"]["protocolVersion"]);
    }

    [Fact]
    public void Tools_list_is_the_direct_tools_one_to_one_with_the_annotations()
    {
      // ADR-111: the direct tools (14 with v1.1 step 1's gh_verify, 18 with step 2 part A, 19 with gh_arrange, 20 with part B's gh_run_csharp, 23 with step 3 part A's gh_documents, rh_read and rh_command, 27 with part B's rh_bake, rh_unbake, rh_reference and rh_capture, 32 with step 4's dw_checkpoint, dw_rollback, dw_compare, gh_test and gh_sweep, 35 with step 5's dw_diagnose, dw_geometry and gh_show, 36 with phase 15's dw_guide, 37 with dw_memory, 38 with rh_run_csharp). Step 5 (Brief GF): the catalogue's 27 are no longer served beside them; their reads are folded in.
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
      var tools = (JsonArray)Obj(McpProtocol.ToolsListResponse(req))["result"]["tools"];
      var catalogue = Dwight.Direct.DirectToolCatalog.All().ToList();

      Assert.Equal(38, Dwight.Direct.DirectToolCatalog.All().Count);
      Assert.Equal(27, AgentToolCatalog.All().Count);
      Assert.Equal(38, tools.Count);
      Assert.Equal(catalogue.Count, tools.Count);
      for (var i = 0; i < catalogue.Count; i++)
      {
        var d = catalogue[i];
        var t = tools[i];
        Assert.Equal(d.Name, (string)t["name"]);
        Assert.Equal(d.Description, (string)t["description"]);
        Assert.Equal(d.InputSchemaJson, t["inputSchema"].ToJsonString());
        var a = t["annotations"];
        Assert.Equal(!d.Mutates && !d.Solves, (bool)a["readOnlyHint"]);
        Assert.Equal(d.Mutates, (bool)a["destructiveHint"]);
        Assert.False((bool)a["idempotentHint"]);
        Assert.False((bool)a["openWorldHint"]);
      }
    }

    [Fact]
    public void Tools_list_serves_one_family_and_never_the_guarded_builders_or_the_host_tools()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
      var names = ((JsonArray)Obj(McpProtocol.ToolsListResponse(req))["result"]["tools"]).Select(t => (string)t["name"]).ToList();
      foreach (var served in new[] { "gh_read_document", "gh_add_components", "gh_connect", "gh_run_python", "dw_diagnose", "dw_geometry", "gh_show" }) Assert.Contains(served, names);
      Assert.StartsWith("gh_", names[0]);
      foreach (var never in new[] { "request_mutation", "run_script", "web_search", "build_region", "propose_scaffold", "get_scaffold_map", "set_value" })
        Assert.DoesNotContain(never, names);
      foreach (var catalogue in AgentToolCatalog.All()) Assert.DoesNotContain(catalogue.Name, names);
      Assert.Equal(names.Count, names.Distinct().Count());
    }

    [Fact]
    public void A_write_tool_is_marked_destructive_and_a_read_is_marked_read_only()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}");
      var tools = ((JsonArray)Obj(McpProtocol.ToolsListResponse(req))["result"]["tools"]).Cast<JsonObject>().ToDictionary(t => (string)t["name"]);
      Assert.True((bool)tools["gh_add_components"]["annotations"]["destructiveHint"]);
      Assert.False((bool)tools["gh_add_components"]["annotations"]["readOnlyHint"]);
      Assert.True((bool)tools["gh_read_document"]["annotations"]["readOnlyHint"]);
      Assert.False((bool)tools["gh_read_document"]["annotations"]["destructiveHint"]);
      Assert.True((bool)tools["dw_geometry"]["annotations"]["readOnlyHint"]);
      // a solve is neither read-only nor destructive
      Assert.False((bool)tools["gh_solve"]["annotations"]["readOnlyHint"]);
      Assert.False((bool)tools["gh_solve"]["annotations"]["destructiveHint"]);
    }

    [Fact]
    public void An_unknown_tool_is_invalid_params_naming_the_available_ones()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"make_coffee\",\"arguments\":{}}}");
      var bad = McpProtocol.ParseCall(req, out _, out _);
      Assert.NotNull(bad);
      var e = Obj(bad)["error"];
      Assert.Equal(-32602, (int)e["code"]);
      var available = ((JsonArray)e["data"]["available"]).Select(n => (string)n).ToList();
      Assert.Equal(Dwight.Direct.DirectToolCatalog.All().Select(d => d.Name), available);
      Assert.Equal(3, (int)Obj(bad)["id"]);
    }

    [Fact]
    public void A_call_with_a_known_name_yields_its_arguments_text()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_data\",\"arguments\":{\"id\":4}}}");
      Assert.Null(McpProtocol.ParseCall(req, out var name, out var args));
      Assert.Equal("gh_data", name);
      Assert.Equal(4, (int)JsonNode.Parse(args)["id"]);
    }

    [Fact]
    public void A_call_with_no_arguments_gets_an_empty_object_and_a_non_object_is_refused()
    {
      var none = Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\"}}");
      Assert.Null(McpProtocol.ParseCall(none, out _, out var args));
      Assert.Equal("{}", args);

      var wrong = Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\",\"arguments\":[1]}}");
      Assert.Equal(-32602, (int)Obj(McpProtocol.ParseCall(wrong, out _, out _))["error"]["code"]);

      var nameless = Parse("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{}}");
      Assert.Equal(-32602, (int)Obj(McpProtocol.ParseCall(nameless, out _, out _))["error"]["code"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{not json")]
    [InlineData("{\"jsonrpc\":\"2.0\",")]
    public void A_malformed_body_is_a_parse_error(string body)
    {
      var bad = McpProtocol.TryParse(body, out var req);
      Assert.Null(req);
      Assert.Equal(-32700, (int)Obj(bad)["error"]["code"]);
      Assert.Null(Obj(bad)["id"]);
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}]")]
    [InlineData("\"hello\"")]
    [InlineData("{\"id\":1,\"method\":\"ping\"}")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":1}")]
    [InlineData("{\"jsonrpc\":\"2.0\",\"id\":{\"a\":1},\"method\":\"ping\"}")]
    public void A_body_that_is_not_one_request_is_an_invalid_request(string body)
    {
      var bad = McpProtocol.TryParse(body, out var req);
      Assert.Null(req);
      Assert.Equal(-32600, (int)Obj(bad)["error"]["code"]);
    }

    [Fact]
    public void A_notification_is_recognised_so_that_it_gets_no_body()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
      Assert.True(req.IsNotification);
      var withId = Parse("{\"jsonrpc\":\"2.0\",\"id\":0,\"method\":\"ping\"}");
      Assert.False(withId.IsNotification);
    }

    [Fact]
    public void Ping_answers_an_empty_result_with_the_callers_id()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":\"p-1\",\"method\":\"ping\"}");
      var o = Obj(McpProtocol.PongResponse(req));
      Assert.Equal("p-1", (string)o["id"]);
      Assert.Empty((JsonObject)o["result"]);
    }

    [Fact]
    public void Envelope_mapping_marks_a_success_as_not_an_error_and_carries_the_envelope_twice()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\"}}");
      var envelope = "{\"ok\":true,\"result\":{\"n\":3}}";
      var r = Obj(McpProtocol.CallResponse(req, envelope))["result"];
      Assert.False((bool)r["isError"]);
      Assert.Equal("text", (string)r["content"][0]["type"]);
      Assert.Equal(JsonNode.Parse(envelope).ToJsonString(), (string)r["content"][0]["text"]);
      Assert.Equal(JsonNode.Parse(envelope).ToJsonString(), r["structuredContent"].ToJsonString());
    }

    [Fact]
    public void Envelope_mapping_marks_a_dwight_refusal_as_an_error_result_not_a_transport_error()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\"}}");
      var envelope = ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper document is open.").ToJson();
      var o = Obj(McpProtocol.CallResponse(req, envelope));
      Assert.Null(o["error"]);
      Assert.True((bool)o["result"]["isError"]);
      Assert.False((bool)o["result"]["structuredContent"]["ok"]);
      Assert.Equal(JsonNode.Parse(envelope).ToJsonString(), (string)o["result"]["content"][0]["text"]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    [InlineData("{\"ok\":\"yes\"}")]
    [InlineData("{\"result\":{}}")]
    public void An_envelope_that_is_not_plainly_ok_true_is_an_error_result(string envelope)
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\"}}");
      var r = Obj(McpProtocol.CallResponse(req, envelope))["result"];
      Assert.True((bool)r["isError"]);
      Assert.NotNull(r["structuredContent"]);
    }

    [Fact]
    public void The_busy_and_timeout_envelopes_say_what_the_brief_says_and_map_to_errors()
    {
      var req = Parse("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"build_region\"}}");
      var busy = Obj(McpProtocol.CallResponse(req, McpProtocol.BusyEnvelope()))["result"];
      Assert.True((bool)busy["isError"]);
      Assert.Equal("Dwight is busy with another operation; try again when it finishes.",
        (string)busy["structuredContent"]["error"]["message"]);

      var late = Obj(McpProtocol.CallResponse(req, McpProtocol.TimeoutEnvelope(150)))["result"];
      Assert.True((bool)late["isError"]);
      Assert.Equal("Dwight did not finish this call in 150 seconds; the canvas may still be solving.",
        (string)late["structuredContent"]["error"]["message"]);
    }

    [Fact]
    public void The_history_summary_is_plain_bounded_and_defaults_to_applied()
    {
      Assert.Equal("applied", McpProtocol.HistorySummary("{\"ok\":true,\"result\":{}}"));
      Assert.Equal("applied", McpProtocol.HistorySummary("garbage"));
      Assert.Equal("5 components placed", McpProtocol.HistorySummary("{\"ok\":true,\"result\":{\"summary\":\"5 components placed\"}}"));
      var longOne = McpProtocol.HistorySummary("{\"ok\":true,\"result\":{\"verdict\":{\"note\":\"" + new string('x', 400) + "\"}}}");
      Assert.Equal(McpProtocol.HistoryLineMax, longOne.Length);
      Assert.Equal(140, longOne.Length);
      Assert.EndsWith("...", longOne);
    }

    // The three mutating tools' REAL result shapes (SetValueCore.Verdict, BuildVerdict.Build,
    // GhProposeScaffold.Verdict), as the envelope carries them: ok + result.
    [Fact]
    public void The_history_line_of_set_value_names_the_target_and_the_before_and_after()
    {
      var env = "{\"ok\":true,\"result\":{\"status\":\"applied\",\"target\":{\"id\":3,\"type\":\"Number Slider\",\"nick\":\"s1\"}," +
                "\"before\":\"2 (0 to 10, integer)\",\"after\":\"6 (0 to 10, integer)\",\"preserved\":true,\"complete\":true," +
                "\"undo\":\"one Ctrl-Z restores the previous value\"}}";
      Assert.Equal("s1: 2 (0 to 10, integer) -> 6 (0 to 10, integer)", McpProtocol.HistorySummary(env));

      var noNick = "{\"ok\":true,\"result\":{\"target\":{\"id\":4,\"type\":\"Panel\"},\"before\":\"\\\"a\\\"\",\"after\":\"\\\"b\\\"\"}}";
      Assert.Equal("Panel: \"a\" -> \"b\"", McpProtocol.HistorySummary(noNick));
    }

    [Fact]
    public void The_history_line_of_build_region_counts_what_was_placed_and_wired()
    {
      var env = "{\"ok\":true,\"result\":{\"status\":\"applied\",\"placed\":[11,12],\"wired\":1,\"preserved\":true,\"complete\":true," +
                "\"asked\":{\"components\":2,\"wires\":1},\"newErrors\":0,\"errors\":[],\"checked\":\"Checked: every declared component is placed and wired as declared.\"}}";
      Assert.Equal("placed 2 components, 1 wire; no new errors", McpProtocol.HistorySummary(env));

      var one = "{\"ok\":true,\"result\":{\"placed\":[5],\"wired\":0,\"newErrors\":2,\"region\":\"Heights\"}}";
      Assert.Equal("placed 1 component, 0 wires in Heights; 2 new errors", McpProtocol.HistorySummary(one));
    }

    [Fact]
    public void The_history_line_of_propose_scaffold_counts_the_regions()
    {
      var env = "{\"ok\":true,\"result\":{\"applied\":true,\"preserved\":true,\"regions\":[{\"address\":\"A\"},{\"address\":\"B\"},{\"address\":\"C\"}]," +
                "\"undo\":\"one Ctrl-Z removes the whole map\",\"unplaceable\":[\"x\"]}}";
      Assert.Equal("map laid down: 3 regions; 1 not placed", McpProtocol.HistorySummary(env));
      Assert.Equal("map laid down: 1 region", McpProtocol.HistorySummary("{\"ok\":true,\"result\":{\"regions\":[{}]}}"));
    }

    [Fact]
    public void The_envelope_ok_reading_is_true_only_for_ok_true()
    {
      Assert.True(McpProtocol.EnvelopeOk("{\"ok\":true,\"result\":{}}"));
      Assert.False(McpProtocol.EnvelopeOk("{\"ok\":false,\"error\":{}}"));
      Assert.False(McpProtocol.EnvelopeOk("nonsense"));
      Assert.False(McpProtocol.EnvelopeOk(null));
    }

    [Fact]
    public void An_unknown_method_is_a_method_not_found_error_from_the_server()
    {
      var server = new McpServer(3999, "t", "1", (n, a, c) => "{\"ok\":true,\"result\":{}}");
      var o = Obj(server.Dispatch("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"resources/list\"}", default));
      Assert.Equal(-32601, (int)o["error"]["code"]);
      Assert.Equal(9, (int)o["id"]);
    }

    [Fact]
    public void A_notification_through_the_server_gets_no_body()
    {
      var server = new McpServer(3999, "t", "1", (n, a, c) => "{\"ok\":true,\"result\":{}}");
      Assert.Null(server.Dispatch("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", default));
      Assert.Null(server.Dispatch("{\"jsonrpc\":\"2.0\",\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\"}}", default));
    }
  }
}
