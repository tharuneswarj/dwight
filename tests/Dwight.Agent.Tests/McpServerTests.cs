using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Dwight.Agent;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>
  /// The door and the listener (ADR-109), against a live <see cref="McpServer"/> on a free loopback port with a
  /// fake tool runner. No Grasshopper. The token below is a test value made up for this file; it is not a
  /// real one and never leaves the test process.
  /// </summary>
  public class McpServerTests : IDisposable
  {
    private static readonly string Token = "test-" + new string('7', 40);   // built, not written whole: a made-up value, and not a shape the public-tree scan reads as a key
    private const string Ok = "{\"ok\":true,\"result\":{\"ran\":true}}";

    private readonly List<McpServer> _servers = new List<McpServer>();
    private readonly HttpClient _http = new HttpClient();

    public void Dispose()
    {
      foreach (var s in _servers) s.Stop();
      _http.Dispose();
    }

    private static int FreePort()
    {
      var l = new TcpListener(IPAddress.Loopback, 0);
      l.Start();
      var port = ((IPEndPoint)l.LocalEndpoint).Port;
      l.Stop();
      return port;
    }

    private (McpServer server, int port, List<string> log, List<string> ran) Start(
      Func<bool> isBusy = null, Func<string, string> run = null)
    {
      var port = FreePort();
      var log = new List<string>();
      var ran = new List<string>();
      var server = new McpServer(port, Token, "9.9.9",
        (name, args, ct) => { lock (ran) ran.Add(name); return run != null ? run(name) : Ok; },
        isBusy, line => { lock (log) log.Add(line); });
      _servers.Add(server);
      Assert.True(server.Start(out var err), err);
      return (server, port, log, ran);
    }

    private async Task<HttpResponseMessage> Post(int port, string body, string token = "<server token>", string origin = null, string host = null)
    {
      if (token == "<server token>") token = Token;   // a default cannot be a runtime value; null means "send none"
      var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/mcp")
      {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
      };
      if (token != null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
      if (origin != null) req.Headers.TryAddWithoutValidation("Origin", origin);
      if (host != null) req.Headers.Host = host;
      return await _http.SendAsync(req);
    }

    private const string Init = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}";

    private static string Call(string tool) =>
      "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":{}}}";

    [Fact]
    public async Task A_good_initialize_is_200_with_json()
    {
      var (_, port, _, _) = Start();
      var r = await Post(port, Init);
      Assert.Equal(HttpStatusCode.OK, r.StatusCode);
      var o = JsonNode.Parse(await r.Content.ReadAsStringAsync());
      Assert.Equal("dwight", (string)o["result"]["serverInfo"]["name"]);
      Assert.Equal("9.9.9", (string)o["result"]["serverInfo"]["version"]);
    }

    [Fact]
    public async Task No_token_is_401_and_the_tool_never_ran()
    {
      var (server, port, _, ran) = Start();
      var r = await Post(port, Call("gh_read_document"), token: null);
      Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
      Assert.Empty(ran);
      Assert.Equal(1, server.RefusalCount);
    }

    [Fact]
    public async Task A_wrong_token_is_401()
    {
      var (_, port, _, ran) = Start();
      var r = await Post(port, Call("gh_read_document"), token: "not-the-token");
      Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
      Assert.Empty(ran);
    }

    [Fact]
    public async Task A_token_that_is_a_prefix_of_the_real_one_is_401()
    {
      var (_, port, _, _) = Start();
      Assert.Equal(HttpStatusCode.Unauthorized, (await Post(port, Init, token: Token.Substring(0, Token.Length - 1))).StatusCode);
      Assert.Equal(HttpStatusCode.Unauthorized, (await Post(port, Init, token: Token + "x")).StatusCode);
    }

    [Fact]
    public async Task A_request_with_an_Origin_header_is_403_even_with_the_right_token()
    {
      var (_, port, _, ran) = Start();
      var r = await Post(port, Call("gh_read_document"), origin: "http://evil.example");
      Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode);
      Assert.Empty(ran);
      Assert.False(r.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task A_foreign_Host_never_reaches_a_tool()
    {
      // http.sys may answer a Host that matches no prefix with its own 400 before our code runs; either way
      // the request is refused. The 403 itself is pinned on the door in Door_refuses_a_foreign_host_with_403.
      var (_, port, _, ran) = Start();
      var r = await Post(port, Call("gh_read_document"), host: "evil.example:" + port);
      Assert.NotEqual(HttpStatusCode.OK, r.StatusCode);
      Assert.True(r.StatusCode == HttpStatusCode.Forbidden || r.StatusCode == HttpStatusCode.BadRequest, r.StatusCode.ToString());
      Assert.Empty(ran);
    }

    [Fact]
    public async Task GET_is_405()
    {
      var (_, port, _, _) = Start();
      var req = new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:" + port + "/mcp");
      req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
      var r = await _http.SendAsync(req);
      Assert.Equal(HttpStatusCode.MethodNotAllowed, r.StatusCode);
    }

    [Fact]
    public async Task Another_path_is_404()
    {
      var (_, port, _, _) = Start();
      var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/other")
      {
        Content = new StringContent(Init, Encoding.UTF8, "application/json"),
      };
      req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
      Assert.Equal(HttpStatusCode.NotFound, (await _http.SendAsync(req)).StatusCode);
    }

    [Fact]
    public async Task A_notification_is_202_with_no_body()
    {
      var (_, port, _, _) = Start();
      var r = await Post(port, "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
      Assert.Equal(HttpStatusCode.Accepted, r.StatusCode);
      Assert.Equal("", await r.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_malformed_body_is_200_with_a_parse_error_envelope()
    {
      var (_, port, _, _) = Start();
      var r = await Post(port, "{nope");
      Assert.Equal(HttpStatusCode.OK, r.StatusCode);
      Assert.Equal(-32700, (int)JsonNode.Parse(await r.Content.ReadAsStringAsync())["error"]["code"]);
    }

    [Fact]
    public async Task No_log_line_holds_the_token_or_an_offered_one()
    {
      var (_, port, log, _) = Start();
      await Post(port, Init);
      await Post(port, Init, token: null);
      await Post(port, Init, token: "a-wrong-token-that-must-not-be-logged");
      await Post(port, Init, origin: "http://evil.example");
      await Post(port, Call("gh_read_document"));
      lock (log)
      {
        Assert.NotEmpty(log);
        Assert.DoesNotContain(log, l => l.Contains(Token) || l.Contains("a-wrong-token-that-must-not-be-logged") || l.Contains("Bearer"));
      }
    }

    [Fact]
    public void A_second_start_on_the_same_port_fails_with_a_sentence_naming_the_port()
    {
      var (first, port, _, _) = Start();
      var second = new McpServer(port, Token, "1", (n, a, c) => Ok);
      _servers.Add(second);
      Assert.False(second.Start(out var error));
      Assert.Contains(port.ToString(), error);
      Assert.Contains("already in use", error);
      Assert.True(first.IsRunning);
      Assert.False(second.IsRunning);
    }

    [Fact]
    public async Task Stopping_closes_the_door()
    {
      var (server, port, _, _) = Start();
      Assert.Equal(HttpStatusCode.OK, (await Post(port, Init)).StatusCode);
      server.Stop();
      Assert.False(server.IsRunning);
      await Assert.ThrowsAnyAsync<HttpRequestException>(() => Post(port, Init));
    }

    // ---- the call path --------------------------------------------------------------------------

    [Fact]
    public async Task A_call_runs_the_injected_tool_and_returns_its_envelope()
    {
      var (_, port, _, ran) = Start();
      var r = await Post(port, Call("gh_read_document"));
      var res = JsonNode.Parse(await r.Content.ReadAsStringAsync())["result"];
      Assert.False((bool)res["isError"]);
      Assert.True((bool)res["structuredContent"]["result"]["ran"]);
      Assert.Equal(new[] { "gh_read_document" }, ran);
    }

    [Fact]
    public async Task A_dwight_refusal_comes_back_as_an_error_result_with_status_200()
    {
      var (_, port, _, _) = Start(run: n => ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper document is open.").ToJson());
      var r = await Post(port, Call("gh_read_document"));
      Assert.Equal(HttpStatusCode.OK, r.StatusCode);
      var o = JsonNode.Parse(await r.Content.ReadAsStringAsync());
      Assert.Null(o["error"]);
      Assert.True((bool)o["result"]["isError"]);
    }

    [Fact]
    public async Task A_runner_that_throws_is_an_error_result_not_a_dropped_connection()
    {
      var (_, port, _, _) = Start(run: n => throw new InvalidOperationException("boom"));
      var r = await Post(port, Call("gh_read_document"));
      Assert.Equal(HttpStatusCode.OK, r.StatusCode);
      Assert.True((bool)JsonNode.Parse(await r.Content.ReadAsStringAsync())["result"]["isError"]);
    }

    [Fact]
    public async Task Busy_refuses_a_mutating_call_and_serves_a_read()
    {
      var (_, port, _, ran) = Start(isBusy: () => true);

      var write = JsonNode.Parse(await (await Post(port, Call("gh_add_components"))).Content.ReadAsStringAsync())["result"];
      Assert.True((bool)write["isError"]);
      Assert.Equal("Dwight is busy with another operation; try again when it finishes.",
        (string)write["structuredContent"]["error"]["message"]);

      var solve = JsonNode.Parse(await (await Post(port, Call("gh_solve"))).Content.ReadAsStringAsync())["result"];
      Assert.True((bool)solve["isError"]);

      Assert.Empty(ran);   // neither reached the tool

      var read = JsonNode.Parse(await (await Post(port, Call("gh_read_document"))).Content.ReadAsStringAsync())["result"];
      Assert.False((bool)read["isError"]);
      Assert.Equal(new[] { "gh_read_document" }, ran);
    }

    [Fact]
    public async Task A_second_mutating_call_in_flight_is_refused_while_a_read_still_runs()
    {
      var gate = new ManualResetEventSlim(false);
      var entered = new ManualResetEventSlim(false);
      var (_, port, _, _) = Start(run: n =>
      {
        if (n == "gh_add_components") { entered.Set(); gate.Wait(10000); }
        return Ok;
      });

      var first = Post(port, Call("gh_add_components"));
      Assert.True(entered.Wait(10000));

      var second = JsonNode.Parse(await (await Post(port, Call("gh_set_inputs"))).Content.ReadAsStringAsync())["result"];
      Assert.True((bool)second["isError"]);
      Assert.Contains("busy", (string)second["structuredContent"]["error"]["message"]);

      var read = JsonNode.Parse(await (await Post(port, Call("gh_read_document"))).Content.ReadAsStringAsync())["result"];
      Assert.False((bool)read["isError"]);

      gate.Set();
      Assert.False((bool)JsonNode.Parse(await (await first).Content.ReadAsStringAsync())["result"]["isError"]);

      // the flag is released: a later write is served
      var later = JsonNode.Parse(await (await Post(port, Call("gh_set_inputs"))).Content.ReadAsStringAsync())["result"];
      Assert.False((bool)later["isError"]);
    }

    // ---- the door as a function: each rule pinned without a socket --------------------------------

    [Fact]
    public void Door_passes_a_loopback_host_with_the_token_and_no_origin()
    {
      Assert.Equal(0, McpDoor.Check("127.0.0.1:3017", null, "Bearer " + Token, 3017, Token, out _));
      Assert.Equal(0, McpDoor.Check("localhost:3017", null, "Bearer " + Token, 3017, Token, out _));
    }

    [Theory]
    [InlineData("evil.example:3017")]
    [InlineData("127.0.0.1:3018")]
    [InlineData("127.0.0.1")]
    [InlineData("localhost.evil.example:3017")]
    [InlineData(null)]
    public void Door_refuses_a_foreign_host_with_403(string host)
    {
      Assert.Equal(403, McpDoor.Check(host, null, "Bearer " + Token, 3017, Token, out var reason));
      Assert.NotNull(reason);
    }

    [Fact]
    public void Door_refuses_any_Origin_with_403_even_an_empty_one()
    {
      Assert.Equal(403, McpDoor.Check("127.0.0.1:3017", "http://127.0.0.1:3017", "Bearer " + Token, 3017, Token, out _));
      Assert.Equal(403, McpDoor.Check("127.0.0.1:3017", "", "Bearer " + Token, 3017, Token, out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Bearer ")]
    [InlineData("Bearer wrong")]
    [InlineData("Basic abc")]
    [InlineData("just-a-token-with-no-scheme")]
    public void Door_refuses_a_missing_or_wrong_token_with_401(string authorization)
    {
      Assert.Equal(401, McpDoor.Check("127.0.0.1:3017", null, authorization, 3017, Token, out _));
    }

    [Fact]
    public void Door_refuses_everything_when_the_server_has_no_token()
    {
      Assert.Equal(401, McpDoor.Check("127.0.0.1:3017", null, "Bearer ", 3017, "", out _));
      Assert.Equal(401, McpDoor.Check("127.0.0.1:3017", null, "Bearer anything", 3017, null, out _));
    }

    [Fact]
    public void A_refusal_reason_never_holds_the_offered_or_the_real_token()
    {
      McpDoor.Check("127.0.0.1:3017", null, "Bearer offered-secret", 3017, Token, out var reason);
      Assert.DoesNotContain("offered-secret", reason);
      Assert.DoesNotContain(Token, reason);
    }
  }

  /// <summary>The settings file and the connect command (ADR-109). Temp directories only.</summary>
  public class McpSettingsTests
  {
    private static string TempFile()
    {
      var dir = Path.Combine(Path.GetTempPath(), "dwight-mcp-test-" + Guid.NewGuid().ToString("N"));
      return Path.Combine(dir, "mcp.json");
    }

    [Fact]
    public void A_missing_file_reads_as_defaults_and_writes_nothing()
    {
      var path = TempFile();
      var s = McpSettings.Load(path);
      Assert.Equal(3017, s.Port);
      Assert.Equal("", s.Token);
      Assert.False(s.AutoStart);
      Assert.False(File.Exists(path));
    }

    [Fact]
    public void The_token_is_made_once_as_64_hex_characters_and_kept_across_loads()
    {
      var path = TempFile();
      var s = McpSettings.Load(path);
      Assert.True(s.EnsureToken(path));
      Assert.Matches("^[0-9a-f]{64}$", s.Token);

      var again = McpSettings.Load(path);
      Assert.Equal(s.Token, again.Token);
      Assert.False(again.EnsureToken(path));   // an existing token is left alone
      Assert.Equal(s.Token, McpSettings.Load(path).Token);
    }

    [Fact]
    public void A_new_token_replaces_the_old_and_keeps_the_other_fields()
    {
      var path = TempFile();
      var s = McpSettings.Load(path);
      s.Port = 4100; s.AutoStart = true;
      s.EnsureToken(path);
      var old = s.Token;
      s.ReplaceToken(path);
      var back = McpSettings.Load(path);
      Assert.NotEqual(old, back.Token);
      Assert.Equal(4100, back.Port);
      Assert.True(back.AutoStart);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("[]")]
    [InlineData("{\"port\":80,\"token\":\"\"}")]
    [InlineData("{\"port\":\"x\"}")]
    public void A_damaged_file_reads_as_defaults(string content)
    {
      var path = TempFile();
      Directory.CreateDirectory(Path.GetDirectoryName(path));
      File.WriteAllText(path, content);
      var s = McpSettings.Load(path);
      Assert.Equal(3017, s.Port);
      Assert.Equal("", s.Token);
    }

    [Fact]
    public void The_connect_command_is_the_one_line_the_brief_names()
    {
      var s = new McpSettings { Port = 3017, Token = "abc123" };
      Assert.Equal(
        "claude mcp add --scope user --transport http dwight http://127.0.0.1:3017/mcp --header \"Authorization: Bearer abc123\"",
        s.ConnectCommand);
    }

    [Fact]
    public void Each_Rhino_has_its_own_port_file_and_server_name_and_Rhino_8_keeps_its_own()
    {
      Assert.Equal(3017, McpSettings.DefaultPortFor(8));
      Assert.Equal("mcp.json", McpSettings.FileNameFor(8));
      Assert.Equal("dwight", McpSettings.ServerNameFor(8));
      Assert.Equal(3018, McpSettings.DefaultPortFor(7));
      Assert.Equal("mcp-rh7.json", McpSettings.FileNameFor(7));
      Assert.Equal("dwight-rh7", McpSettings.ServerNameFor(7));
      Assert.Equal(3019, McpSettings.DefaultPortFor(9));
      var s = new McpSettings { Port = 3018, Token = "abc123", ServerName = "dwight-rh7" };
      Assert.Equal(
        "claude mcp add --scope user --transport http dwight-rh7 http://127.0.0.1:3018/mcp --header \"Authorization: Bearer abc123\"",
        s.ConnectCommand);
    }
  }
}
