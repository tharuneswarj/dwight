using System;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Direct;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>
  /// v1.1 step 1 (ADR-112 proposed): the API-mode chat's direct turn and the MCP server are two doors onto ONE tool surface, and
  /// both carry the same working rules. gh_verify's judging half is asserted here without Grasshopper.
  /// </summary>
  public class DirectChatTests
  {
    // ---- one surface, two doors ------------------------------------------------------------------------------------

    [Fact]
    public void The_direct_turn_holds_every_direct_tool_the_mcp_server_serves()
    {
      var chat = AgentLoopCore.ToolsFor(TurnCapability.Direct).Select(t => t.Name).ToList();
      var mcpDirect = McpToolSurface.All().Where(t => McpToolSurface.IsDirect(t.Name)).Select(t => t.Name).ToList();
      Assert.NotEmpty(mcpDirect);
      // v1.1 step 3: the rh_ tools are direct tools too.
      Assert.Equal(mcpDirect, chat.Where(n => n.StartsWith(DirectToolCatalog.Prefix, StringComparison.Ordinal) ||
                                              n.StartsWith(DirectToolCatalog.RhinoPrefix, StringComparison.Ordinal) ||
                                              n.StartsWith(DirectToolCatalog.DwightPrefix, StringComparison.Ordinal)).ToList());
    }

    [Fact]
    public void Every_tool_the_direct_turn_holds_is_on_the_mcp_server_too()
    {
      foreach (var t in AgentLoopCore.ToolsFor(TurnCapability.Direct))
        Assert.True(McpToolSurface.Knows(t.Name), t.Name + " is in the chat but not on the MCP server");
    }

    [Fact]
    public void The_direct_turn_raises_no_card_and_takes_no_guarded_writer()
    {
      var tools = AgentLoopCore.ToolsFor(TurnCapability.Direct);
      Assert.DoesNotContain(tools, t => AgentHostTools.Knows(t.Name));
      Assert.False(AgentLoopCore.IsGranted(TurnCapability.Direct, AgentHostTools.RequestMutation));
      // v1.1 step 5: one family. The catalogue stays on its own turns; its reads reach this turn through the direct tools' folds.
      Assert.DoesNotContain(tools, t => AgentToolCatalog.Knows(t.Name));
      Assert.Equal(DirectToolCatalog.All().Select(t => t.Name), tools.Select(t => t.Name));
      Assert.Equal(Dwight.Mcp.McpToolSurface.All().Select(t => t.Name), tools.Select(t => t.Name));
    }

    [Fact]
    public void No_other_turn_holds_a_direct_tool()
    {
      foreach (TurnCapability c in Enum.GetValues(typeof(TurnCapability)))
      {
        if (c == TurnCapability.Direct) continue;
        Assert.DoesNotContain(AgentLoopCore.ToolsFor(c), t => DirectToolCatalog.Knows(t.Name));
        Assert.DoesNotContain(AgentLoopCore.ToolsFor(c, true), t => DirectToolCatalog.Knows(t.Name));
        Assert.False(AgentLoopCore.IsGranted(c, DirectToolCatalog.AddComponents));
      }
    }

    [Fact]
    public void Both_doors_carry_the_same_working_rules()
    {
      Assert.Contains(AgentGuidelines.Text, AgentGuidelines.ChatPrompt, StringComparison.Ordinal);
      var req = default(McpProtocol.Request);
      Assert.Null(McpProtocol.TryParse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}", out req));
      var r = JsonNode.Parse(McpProtocol.InitializeResponse(req, "1"))["result"];
      Assert.Equal(Dwight.Llm.RhinoHost.Fit(AgentGuidelines.Instructions), (string)r["instructions"]);
      // Brief GN: both doors carry the skill catalogue after the rules.
      Assert.StartsWith(AgentGuidelines.Text, AgentGuidelines.Instructions, StringComparison.Ordinal);
      Assert.EndsWith(SkillLibrary.Catalogue(), AgentGuidelines.Instructions, StringComparison.Ordinal);
      Assert.Contains(SkillLibrary.Catalogue(), AgentGuidelines.Compose("\nSITUATION"), StringComparison.Ordinal);
    }

    [Fact]
    public void The_working_rules_name_only_tools_that_exist()
    {
      var named = System.Text.RegularExpressions.Regex.Matches(AgentGuidelines.ChatPrompt, @"\bgh_[a-z_]+").Select(m => m.Value).Distinct();
      foreach (var n in named) Assert.True(DirectToolCatalog.Knows(n), n + " is named in the guidelines but is no tool");
    }

    [Fact]
    public void A_direct_turn_s_system_text_holds_the_facts_given_and_skips_the_empty_ones()
    {
      var text = AgentGuidelines.Compose("\nSITUATION", "fact one", null, "  ", "fact two");
      Assert.StartsWith(AgentGuidelines.ChatPrompt, text, StringComparison.Ordinal);
      Assert.EndsWith("SITUATION\n\nfact one\n\nfact two", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, "direct")]
    [InlineData("", "direct")]
    [InlineData("nonsense", "direct")]
    [InlineData("Guarded", "guarded")]
    [InlineData(" guarded ", "guarded")]
    public void The_chat_tools_setting_reads_as_direct_unless_it_says_guarded(string value, string expected) =>
      Assert.Equal(expected, ChatToolsMode.Normalise(value));

    // ---- gh_verify ----------------------------------------------------------------------------------------------

    private static JsonObject Args(string json) => (JsonObject)JsonNode.Parse(json);

    [Fact]
    public void Verify_is_served_as_a_solving_tool_that_changes_nothing()
    {
      var d = DirectToolCatalog.Find(DirectToolCatalog.Verify);
      Assert.NotNull(d);
      Assert.True(d.Solves);
      Assert.False(d.Mutates);
    }

    [Fact]
    public void Verify_parses_expectations_with_errors_checked_by_default()
    {
      Assert.True(VerifyCore.TryParse(Args("{\"checks\":[{\"id\":4,\"port\":\"L\",\"count\":10,\"type\":\"Curve\",\"min\":0,\"max\":5}]}"), out var checks, out var err));
      Assert.Null(err);
      var c = Assert.Single(checks);
      Assert.Equal(4, c.Port.Id);
      Assert.Equal("L", c.Port.PortName);
      Assert.Equal(10, c.Count);
      Assert.Equal("Curve", c.Type);
      Assert.True(c.NoErrors);
      Assert.False(c.NoWarnings);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"checks\":[]}")]
    [InlineData("{\"checks\":[{\"port\":0}]}")]
    [InlineData("{\"checks\":[{\"id\":1,\"count\":-1}]}")]
    [InlineData("{\"checks\":[{\"id\":1,\"min\":5,\"max\":1}]}")]
    [InlineData("{\"checks\":[{\"id\":1,\"noErrors\":\"yes\"}]}")]
    [InlineData("{\"checks\":[{\"id\":1,\"type\":\"\"}]}")]
    public void Verify_refuses_a_malformed_check_with_invalid_args(string json)
    {
      Assert.False(VerifyCore.TryParse(Args(json), out _, out var err));
      Assert.Contains(ToolErrors.InvalidArgs, err.ToJson());
    }

    private static VerifyFound Found(int count, params string[] types)
    {
      var f = new VerifyFound { Count = count, Branches = 1 };
      foreach (var t in types) f.AddType(t);
      return f;
    }

    [Fact]
    public void A_check_with_no_expectations_still_fails_on_a_runtime_error()
    {
      var e = new VerifyExpect();
      var f = Found(0);
      Assert.Empty(VerifyCore.Judge(e, f));
      f.Errors.Add("Input parameter C failed to collect data");
      var fail = Assert.Single(VerifyCore.Judge(e, f));
      Assert.Contains("failed to collect data", fail);
    }

    [Fact]
    public void Verify_says_what_it_expected_and_what_it_found()
    {
      var e = new VerifyExpect { Count = 10, Type = "Brep", Min = 0, Max = 1 };
      var f = Found(3, "Curve", "Curve", "Curve");
      f.AddNumber(-2);
      var fails = VerifyCore.Judge(e, f);
      Assert.Contains("expected 10 items, found 3", fails);
      Assert.Contains("expected every item to be Brep, found 3 Curve", fails);
      Assert.Contains("expected nothing below 0, found -2", fails);
    }

    [Fact]
    public void A_range_with_no_numbers_fails_rather_than_passing_vacuously()
    {
      var fails = VerifyCore.Judge(new VerifyExpect { Max = 1 }, Found(2, "Point", "Point"));
      Assert.Contains("expected numbers in a range, found no numbers", fails);
      Assert.Contains("expected Point items, found none", VerifyCore.Judge(new VerifyExpect { Type = "Point" }, Found(0)));
    }

    [Theory]
    [InlineData("Curve", "Curve", true)]
    [InlineData("curve", "Line", true)]
    [InlineData("Curve", "Polyline", true)]
    [InlineData("Number", "Integer", true)]
    [InlineData("Brep", "Surface", false)]
    [InlineData("Point", "Vector", false)]
    public void Type_names_match_as_grasshopper_names_them(string expected, string found, bool match) =>
      Assert.Equal(match, VerifyCore.TypeMatches(expected, found));

    [Fact]
    public void The_verdict_leads_and_counts_the_failures()
    {
      var pass = new JsonObject { ["pass"] = true };
      var fail = new JsonObject { ["pass"] = false };
      var r = VerifyCore.Result(new[] { pass, fail, new JsonObject { ["pass"] = true } });
      Assert.Equal("1 of 3 checks fail.", (string)r["verdict"]);
      Assert.Equal(2, (int)r["passed"]);
      Assert.Equal("The check passes.", (string)VerifyCore.Result(new[] { new JsonObject { ["pass"] = true } })["verdict"]);
    }
  }
}
