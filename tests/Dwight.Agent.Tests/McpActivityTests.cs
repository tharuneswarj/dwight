using System;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>PR B: the live MCP Activity list - one row per call, named by app, in plain words, newest first.</summary>
  [Collection("McpActivity")]
  public class McpActivityTests
  {
    [Fact]
    public void A_call_is_a_running_row_then_ends_with_its_summary()
    {
      McpActivity.Clear();
      var id = McpActivity.Start("Claude Code", "gh_add_components", true, new DateTime(2026, 12, 17, 13, 5, 9));
      Assert.Equal("Claude Code", McpActivity.Working);
      var v = JsonNode.Parse(McpActivity.ViewJson(true, false));
      Assert.Equal("running", (string)v["rows"][0]["state"]);
      Assert.Equal("Added components", (string)v["rows"][0]["what"]);
      Assert.Equal("13:05:09", (string)v["rows"][0]["time"]);
      McpActivity.Finish(id, true, "added 4 components", new[] { Guid.NewGuid() });
      v = JsonNode.Parse(McpActivity.ViewJson(true, false));
      Assert.Equal("ok", (string)v["rows"][0]["state"]);
      Assert.True((bool)v["rows"][0]["select"]);
      Assert.Equal(1, (int)v["count"]);
      Assert.Null(McpActivity.Working);
    }

    [Fact]
    public void Reads_show_only_when_asked_and_newest_comes_first()
    {
      McpActivity.Clear();
      McpActivity.Finish(McpActivity.Start("Codex", "gh_read_document", false, DateTime.Now), true, "read");
      McpActivity.Finish(McpActivity.Start("Codex", "gh_connect", true, DateTime.Now), false, "No such id");
      Assert.Single(JsonNode.Parse(McpActivity.ViewJson(true, false))["rows"].AsArray());
      var all = JsonNode.Parse(McpActivity.ViewJson(true, true))["rows"].AsArray();
      Assert.Equal(2, all.Count);
      Assert.Equal("refused", (string)all[0]["state"]);
      Assert.Equal(0, (int)JsonNode.Parse(McpActivity.ViewJson(true, true))["count"]);
    }

    [Fact]
    public void The_list_keeps_the_last_200()
    {
      McpActivity.Clear();
      for (var i = 0; i < McpActivity.Max + 25; i++) McpActivity.Start("A", "gh_move", true, DateTime.Now);
      Assert.Equal(McpActivity.Max, JsonNode.Parse(McpActivity.ViewJson(true, true))["rows"].AsArray().Count);
    }

    [Theory]
    [InlineData("claude-code", null, "Claude Code")]
    [InlineData(null, "claude-code/2.1.0 (cli)", "Claude Code")]
    [InlineData("codex-mcp-client", null, "Codex")]
    [InlineData("claude-ai", null, "Claude Desktop")]
    [InlineData(null, "claude-ai via dwight-mcp", "Claude Desktop")]
    [InlineData(null, "claude-code via dwight-mcp", "Claude Code")]
    [InlineData(null, "codex-mcp-client via dwight-mcp", "Codex")]
    [InlineData(null, "cursor via dwight-mcp", "cursor")]
    [InlineData(null, "dwight-mcp/1.0", "An agent")]
    [InlineData("cursor-vscode", null, "cursor-vscode")]
    [InlineData(null, null, "An agent")]
    public void The_app_is_named_from_what_it_sends(string client, string agent, string expected) =>
      Assert.Equal(expected, McpActivity.AppName(client, agent));

    [Fact]
    public void Only_numbers_under_id_keys_are_read_as_ids()
    {
      var ids = McpActivity.CollectIds("{\"ids\":[3,4],\"value\":7,\"from\":{\"id\":5,\"param\":1}}", "{\"ok\":true,\"result\":{\"added\":[{\"id\":9,\"x\":120}],\"count\":2}}");
      Assert.Equal(new[] { 3, 4, 5, 9 }, ids.ToArray());
    }

    [Fact]
    public void Mode_off_says_how_to_turn_it_on() =>
      Assert.Contains("Settings > MCP", (string)JsonNode.Parse(McpActivity.ViewJson(false, false))["empty"]);
  }
}
