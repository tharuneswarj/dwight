using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>One relay entry for every open Rhino (17 Dec): the union tool list, the "rhino" argument, routing and refusals.</summary>
  public class McpRhinoRouterTests
  {
    private sealed class Servers
    {
      public readonly Dictionary<int, string[]> Tools = new Dictionary<int, string[]>();
      public readonly List<(int major, string body)> Sent = new List<(int, string)>();
      public McpLauncherCore.HttpReply Post(int major, string body, IDictionary<string, string> h)
      {
        Sent.Add((major, body));
        if (!Tools.ContainsKey(major)) return new McpLauncherCore.HttpReply(0, null);
        var req = JsonNode.Parse(body);
        var method = (string)req["method"];
        var id = req["id"]?.ToJsonString() ?? "null";
        if (method == "tools/list")
        {
          var list = string.Join(",", Tools[major].Select(n => "{\"name\":\"" + n + "\",\"inputSchema\":{\"type\":\"object\",\"properties\":{\"x\":{\"type\":\"number\"}}}}"));
          return new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"tools\":[" + list + "]}}");
        }
        if (method == "initialize")
          return new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"instructions\":\"Rules.\"}}");
        return new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"result\":{\"from\":" + major + "}}");
      }
    }

    private static (McpRhinoRouter router, Servers s) Make(params int[] live)
    {
      var s = new Servers();
      foreach (var m in live) s.Tools[m] = m == 7 ? new[] { "gh_solve" } : new[] { "gh_solve", "gh_run_python" };
      return (new McpRhinoRouter(s.Post, () => live.ToList()), s);
    }

    [Fact]
    public void Tool_list_is_the_union_and_every_tool_takes_rhino()
    {
      var (r, _) = Make(7, 8);
      var rep = JsonNode.Parse(r.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", new Dictionary<string, string>()).Body);
      var tools = rep["result"]["tools"].AsArray();
      Assert.Equal(new[] { "gh_solve", "gh_run_python" }, tools.Select(t => (string)t["name"]).ToArray());
      Assert.Equal(new[] { 7, 8 }, tools[0]["inputSchema"]["properties"]["rhino"]["enum"].AsArray().Select(v => (int)v).ToArray());
      Assert.Equal(new[] { 8 }, tools[1]["inputSchema"]["properties"]["rhino"]["enum"].AsArray().Select(v => (int)v).ToArray());
      Assert.Contains("Required", (string)tools[0]["inputSchema"]["properties"]["rhino"]["description"]);
      Assert.NotNull(tools[0]["inputSchema"]["properties"]["x"]);
    }

    [Fact]
    public void A_call_naming_a_rhino_goes_there_without_the_argument()
    {
      var (r, s) = Make(7, 8);
      var rep = JsonNode.Parse(r.Post("{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_solve\",\"arguments\":{\"rhino\":7,\"x\":1.50}}}", new Dictionary<string, string>()).Body);
      Assert.Equal(7, (int)rep["result"]["from"]);
      var sent = s.Sent.Last();
      Assert.Equal(7, sent.major);
      Assert.Null(JsonNode.Parse(sent.body)["params"]["arguments"]["rhino"]);
      Assert.Contains("1.50", sent.body);
    }

    [Fact]
    public void With_several_open_a_call_naming_none_is_refused_with_the_list()
    {
      var (r, s) = Make(7, 8);
      var rep = JsonNode.Parse(r.Post("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"tools/call\",\"params\":{\"name\":\"gh_solve\",\"arguments\":{}}}", new Dictionary<string, string>()).Body);
      Assert.True((bool)rep["result"]["isError"]);
      Assert.Contains("7, 8", (string)rep["result"]["content"][0]["text"]);
      Assert.Empty(s.Sent);
      var closed = JsonNode.Parse(r.Post("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_solve\",\"arguments\":{\"rhino\":9}}}", new Dictionary<string, string>()).Body);
      Assert.True((bool)closed["result"]["isError"]);
    }

    [Fact]
    public void With_one_open_a_call_naming_none_goes_there_and_other_methods_go_to_rhino_8_first()
    {
      var (one, _) = Make(7);
      Assert.Equal(7, (int)JsonNode.Parse(one.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_solve\"}}", new Dictionary<string, string>()).Body)["result"]["from"]);
      var (two, _) = Make(7, 8, 9);
      Assert.Equal(8, (int)JsonNode.Parse(two.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}", new Dictionary<string, string>()).Body)["result"]["from"]);
      var init = JsonNode.Parse(two.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}", new Dictionary<string, string>()).Body);
      Assert.StartsWith("Rules.", (string)init["result"]["instructions"]);
      Assert.Contains("Open Rhinos: 7, 8, 9", (string)init["result"]["instructions"]);
      Assert.Equal(9, McpRhinoRouter.Preferred(new List<int> { 7, 9 }));
    }

    [Fact]
    public void None_open_reads_as_unreachable_and_a_new_rhino_announces_the_list_again()
    {
      var (r, _) = Make();
      Assert.Equal(0, r.Post("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/list\"}", new Dictionary<string, string>()).Status);
      var core = new McpLauncherCore((b, h) => new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}"));
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\"}");
      var fp = "8";
      Assert.Null(core.Poll(() => true, () => fp));
      fp = "7,8";
      Assert.Equal(McpLauncherCore.ToolsListChanged, core.Poll(() => true, () => fp));
      Assert.Null(core.Poll(() => true, () => fp));
    }

    [Fact]
    public void The_desktop_entry_for_every_rhino_has_no_arguments()
    {
      Assert.Empty(DesktopConnect.Args(0));
      var man = JsonNode.Parse(DesktopConnect.Manifest("dwight", 0, "1.1.0"));
      Assert.Equal("Dwight", (string)man["display_name"]);
      Assert.Empty(man["server"]["mcp_config"]["args"].AsArray());
    }
  }
}
