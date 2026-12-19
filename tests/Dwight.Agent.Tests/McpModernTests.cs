using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Dwight.Direct;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>
  /// Brief GQ: the 2026-07-28 era beside the legacy one, and Dwight's skills over the Skills extension (SEP-2640). Every row is
  /// a claim about what a stranger's client sees, asserted without Grasshopper. The token is a made-up test value.
  /// </summary>
  public class McpModernTests : IDisposable
  {
    private static readonly string Token = "test-" + new string('8', 40);
    private const string Ok = "{\"ok\":true,\"result\":{\"ran\":true}}";
    private readonly List<McpServer> _servers = new List<McpServer>();
    private readonly HttpClient _http = new HttpClient();

    public void Dispose()
    {
      foreach (var s in _servers) s.Stop();
      _http.Dispose();
    }

    private static McpServer Server() => new McpServer(1, Token, "9.9.9", (n, a, c) => Ok);

    private static string Meta(string version = McpModern.Version, bool skills = false) =>
      "\"_meta\":{\"" + McpModern.MetaVersion + "\":\"" + version + "\",\"io.modelcontextprotocol/clientInfo\":{\"name\":\"t\",\"version\":\"1\"},\"" +
      McpModern.MetaClientCapabilities + "\":" + (skills ? "{\"extensions\":{\"" + McpModern.SkillsExtension + "\":{}}}" : "{}") + "}";

    private static string Req(string method, string extraParams = null, string version = McpModern.Version, bool skills = false) =>
      "{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"" + method + "\",\"params\":{" + (extraParams == null ? "" : extraParams + ",") + Meta(version, skills) + "}}";

    /// <summary>Headers a conforming client sends for <paramref name="method"/>, with overrides.</summary>
    private static Func<string, string> Headers(string method, string name = null, string version = McpModern.Version,
      Dictionary<string, string> change = null)
    {
      var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
      {
        [McpModern.HeaderVersion] = version,
        [McpModern.HeaderMethod] = method,
      };
      if (name != null) h[McpModern.HeaderName] = name;
      if (change != null) foreach (var kv in change) { if (kv.Value == null) h.Remove(kv.Key); else h[kv.Key] = kv.Value; }
      return k => h.TryGetValue(k, out var v) ? v : null;
    }

    private static (int status, JsonObject body) Run(string body, Func<string, string> headers)
    {
      var r = Server().Handle(body, headers, CancellationToken.None);
      return (r.Status, r.Body == null ? null : (JsonObject)JsonNode.Parse(r.Body));
    }

    private static string Sha(string text)
    {
      using (var sha = SHA256.Create())
        return "sha256:" + string.Concat(sha.ComputeHash(new UTF8Encoding(false).GetBytes(text)).Select(b => b.ToString("x2")));
    }

    // ---- the legacy era is unchanged ------------------------------------------------------------------------------

    [Fact]
    public void A_legacy_initialize_is_answered_as_before_with_the_catalogue()
    {
      var (status, o) = Run("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}", null);
      Assert.Equal(200, status);
      Assert.Equal("2025-06-18", (string)o["result"]["protocolVersion"]);
      Assert.Null(o["result"]["resultType"]);
      Assert.Null(o["result"]["capabilities"]["resources"]);
      Assert.Contains(SkillLibrary.CatalogueHead, (string)o["result"]["instructions"]);
    }

    [Fact]
    public void Legacy_tools_list_and_ping_carry_no_modern_fields()
    {
      var (s1, list) = Run("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}", null);
      Assert.Equal(200, s1);
      Assert.Null(list["result"]["resultType"]);
      Assert.Null(list["result"]["ttlMs"]);
      var (s2, pong) = Run("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"ping\"}", null);
      Assert.Equal(200, s2);
      Assert.NotNull(pong["result"]);
    }

    [Fact]
    public void A_legacy_client_cannot_reach_the_skills_methods()
    {
      var (status, o) = Run("{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"skills/list\"}", null);
      Assert.Equal(200, status);
      Assert.Equal(McpProtocol.MethodNotFound, (int)o["error"]["code"]);
    }

    // ---- server/discover ------------------------------------------------------------------------------------------

    [Fact]
    public void Discover_lists_every_version_and_declares_resources_and_the_skills_extension()
    {
      var (status, o) = Run(Req("server/discover"), Headers("server/discover"));
      Assert.Equal(200, status);
      var r = o["result"];
      Assert.Equal("complete", (string)r["resultType"]);
      var versions = r["supportedVersions"].AsArray().Select(v => (string)v).ToArray();
      Assert.Equal(McpModern.Version, versions[0]);
      Assert.Contains("2025-06-18", versions);
      Assert.NotNull(r["capabilities"]["tools"]);
      Assert.NotNull(r["capabilities"]["resources"]);
      Assert.NotNull(r["capabilities"]["extensions"][McpModern.SkillsExtension]);
      Assert.Equal("dwight", (string)r["_meta"][McpModern.MetaServerInfo]["name"]);
      Assert.Equal("9.9.9", (string)r["_meta"][McpModern.MetaServerInfo]["version"]);
      Assert.Equal(0, (int)r["ttlMs"]);
      Assert.Equal("private", (string)r["cacheScope"]);
    }

    [Fact]
    public void A_client_that_lists_skills_itself_gets_instructions_without_the_catalogue()
    {
      var (_, with) = Run(Req("server/discover"), Headers("server/discover"));
      var (_, without) = Run(Req("server/discover", skills: true), Headers("server/discover"));
      Assert.Contains(SkillLibrary.CatalogueHead, (string)with["result"]["instructions"]);
      var bare = (string)without["result"]["instructions"];
      Assert.DoesNotContain(SkillLibrary.CatalogueHead, bare);
      Assert.Contains(AgentGuidelines.Text.Substring(0, 40), bare);
      Assert.Contains(SkillLibrary.NativeHead, bare);
    }

    // ---- validation -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("MCP-Protocol-Version", null)]
    [InlineData("MCP-Protocol-Version", "2025-06-18")]
    [InlineData("Mcp-Method", null)]
    [InlineData("Mcp-Method", "tools/list")]
    public void A_missing_or_mismatched_header_is_400_HeaderMismatch(string header, string value)
    {
      var (status, o) = Run(Req("server/discover"), Headers("server/discover", change: new Dictionary<string, string> { [header] = value }));
      Assert.Equal(400, status);
      Assert.Equal(McpModern.HeaderMismatch, (int)o["error"]["code"]);
      Assert.Equal(5, (int)o["id"]);
    }

    [Fact]
    public void Header_names_are_read_case_insensitively()
    {
      var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
      { ["mcp-protocol-version"] = McpModern.Version, ["MCP-METHOD"] = "server/discover" };
      var (status, _) = Run(Req("server/discover"), k => h.TryGetValue(k, out var v) ? v : null);
      Assert.Equal(200, status);
    }

    [Fact]
    public void Tools_call_needs_an_Mcp_Name_equal_to_the_tool_and_takes_the_base64_form()
    {
      var body = Req("tools/call", "\"name\":\"gh_read_document\",\"arguments\":{}");
      Assert.Equal(400, Run(body, Headers("tools/call")).status);
      Assert.Equal(400, Run(body, Headers("tools/call", "gh_solve")).status);
      Assert.Equal(400, Run(body, Headers("tools/call", "=?base64?not base64!?=")).status);
      var (plain, o) = Run(body, Headers("tools/call", "gh_read_document"));
      Assert.Equal(200, plain);
      Assert.Equal("complete", (string)o["result"]["resultType"]);
      Assert.False((bool)o["result"]["isError"]);
      var b64 = "=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("gh_read_document")) + "?=";
      Assert.Equal(200, Run(body, Headers("tools/call", b64)).status);
    }

    [Fact]
    public void An_unsupported_version_is_400_with_the_supported_list()
    {
      var (status, o) = Run(Req("server/discover", version: "1900-01-01"), Headers("server/discover", version: "1900-01-01"));
      Assert.Equal(400, status);
      Assert.Equal(McpModern.UnsupportedProtocolVersion, (int)o["error"]["code"]);
      var supported = o["error"]["data"]["supported"].AsArray().Select(v => (string)v).ToArray();
      Assert.Equal(McpModern.AllVersions(), supported);
      Assert.Equal("1900-01-01", (string)o["error"]["data"]["requested"]);
    }

    [Theory]
    [InlineData("ping")]
    [InlineData("logging/setLevel")]
    [InlineData("initialize")]
    [InlineData("prompts/list")]
    public void A_modern_request_for_a_method_not_served_is_404_MethodNotFound(string method)
    {
      var (status, o) = Run(Req(method), Headers(method));
      Assert.Equal(404, status);
      Assert.Equal(McpProtocol.MethodNotFound, (int)o["error"]["code"]);
    }

    [Fact]
    public void A_notification_is_202_with_no_body_in_either_era()
    {
      Assert.Equal(202, Server().Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}", null, CancellationToken.None).Status);
      var r = Server().Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/x\",\"params\":{" + Meta() + "}}", Headers("notifications/x"), CancellationToken.None);
      Assert.Equal(202, r.Status);
      Assert.Null(r.Body);
    }

    [Fact]
    public void Modern_tools_list_is_the_legacy_list_with_cache_hints()
    {
      var (_, legacy) = Run("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}", null);
      var (status, modern) = Run(Req("tools/list"), Headers("tools/list"));
      Assert.Equal(200, status);
      Assert.Equal(legacy["result"]["tools"].AsArray().Count, modern["result"]["tools"].AsArray().Count);
      Assert.Equal("complete", (string)modern["result"]["resultType"]);
      Assert.Equal(McpModern.ToolsTtlMs, (int)modern["result"]["ttlMs"]);
      Assert.Equal("private", (string)modern["result"]["cacheScope"]);
    }

    // ---- skills ---------------------------------------------------------------------------------------------------

    [Fact]
    public void Skills_list_has_every_skill_with_a_manifest_that_matches_the_bytes_served()
    {
      var (status, o) = Run(Req("skills/list"), Headers("skills/list"));
      Assert.Equal(200, status);
      var r = o["result"];
      Assert.Equal("complete", (string)r["resultType"]);
      Assert.Equal("public", (string)r["cacheScope"]);
      Assert.True((int)r["ttlMs"] > 0);
      var skills = r["skills"].AsArray();
      Assert.Equal(SkillLibrary.All().Count, skills.Count);
      Assert.True(skills.Count >= 12);

      foreach (var entry in skills)
      {
        var uri = (string)entry["uri"];
        var name = (string)entry["frontmatter"]["name"];
        Assert.Equal("skill://" + name + "/SKILL.md", uri);
        Assert.False(string.IsNullOrWhiteSpace((string)entry["frontmatter"]["description"]));
        var manifest = entry["resources"].AsArray();
        Assert.Contains(manifest, m => (string)m["uri"] == uri);

        foreach (var file in manifest)
        {
          var fileUri = (string)file["uri"];
          var (rs, read) = Run(Req("resources/read", "\"uri\":\"" + fileUri + "\""), Headers("resources/read", fileUri));
          Assert.Equal(200, rs);
          var content = read["result"]["contents"][0];
          Assert.Equal(fileUri, (string)content["uri"]);
          Assert.Equal("text/markdown", (string)content["mimeType"]);
          var text = (string)content["text"];
          Assert.Equal((string)file["digest"], Sha(text));
          Assert.Equal((int)file["size"], new UTF8Encoding(false).GetByteCount(text));
          if (fileUri == uri)
          {
            // The host compares the SKILL.md frontmatter with the entry's, field by field.
            SkillLibrary.Parse(text, out var n, out var d, out _);
            Assert.Equal(name, n);
            Assert.Equal((string)entry["frontmatter"]["description"], d);
          }
        }
      }
    }

    [Fact]
    public void Skills_get_returns_one_entry_and_an_unknown_uri_is_InvalidParams()
    {
      var first = SkillLibrary.All()[0];
      var uri = "skill://" + first.Name + "/SKILL.md";
      var (status, o) = Run(Req("skills/get", "\"uri\":\"" + uri + "\""), Headers("skills/get"));
      Assert.Equal(200, status);
      Assert.Equal(uri, (string)o["result"]["skill"]["uri"]);
      Assert.Equal("complete", (string)o["result"]["resultType"]);

      foreach (var bad in new[] { "skill://no-such-skill/SKILL.md", "skill://" + first.Name + "/other.md", "file:///etc/passwd" })
      {
        var (bs, b) = Run(Req("skills/get", "\"uri\":\"" + bad + "\""), Headers("skills/get"));
        Assert.Equal(200, bs);
        Assert.Equal(McpProtocol.InvalidParams, (int)b["error"]["code"]);
      }
    }

    [Fact]
    public void Resources_read_of_an_unknown_uri_is_InvalidParams()
    {
      const string uri = "skill://../SKILL.md";
      var (_, o) = Run(Req("resources/read", "\"uri\":\"" + uri + "\""), Headers("resources/read", uri));
      Assert.Equal(McpProtocol.InvalidParams, (int)o["error"]["code"]);
    }

    [Fact]
    public void Resources_list_names_every_skill_file()
    {
      var (_, o) = Run(Req("resources/list"), Headers("resources/list"));
      var uris = o["result"]["resources"].AsArray().Select(x => (string)x["uri"]).ToList();
      foreach (var s in SkillLibrary.All()) Assert.Contains("skill://" + s.Name + "/SKILL.md", uris);
      Assert.Equal("complete", (string)o["result"]["resultType"]);
    }

    [Fact]
    public void Frontmatter_keeps_every_field_in_order()
    {
      var f = SkillLibrary.FrontmatterOf("---\nname: a-b\ndescription: \"Say: hi\"\nlicense: Apache-2.0\n  nested: x\n---\nbody");
      Assert.Equal(new[] { "name", "description", "license" }, f.Select(k => k.Key).ToArray());
      Assert.Equal("Say: hi", f[1].Value);
    }

    // ---- over HTTP ------------------------------------------------------------------------------------------------

    private static int FreePort()
    {
      var l = new TcpListener(IPAddress.Loopback, 0);
      l.Start();
      var port = ((IPEndPoint)l.LocalEndpoint).Port;
      l.Stop();
      return port;
    }

    private async Task<HttpResponseMessage> Post(int port, string body, string method, string versionHeader = McpModern.Version)
    {
      var req = new HttpRequestMessage(HttpMethod.Post, "http://127.0.0.1:" + port + "/mcp")
      {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
      };
      req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + Token);
      req.Headers.TryAddWithoutValidation("Accept", "application/json, text/event-stream");
      if (versionHeader != null) req.Headers.TryAddWithoutValidation(McpModern.HeaderVersion, versionHeader);
      req.Headers.TryAddWithoutValidation(McpModern.HeaderMethod, method);
      return await _http.SendAsync(req);
    }

    [Fact]
    public async Task Over_http_discover_is_200_and_a_missing_header_is_400()
    {
      var port = FreePort();
      var server = new McpServer(port, Token, "9.9.9", (n, a, c) => Ok);
      _servers.Add(server);
      Assert.True(server.Start(out var err), err);

      var ok = await Post(port, Req("server/discover"), "server/discover");
      Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
      Assert.Equal("complete", (string)JsonNode.Parse(await ok.Content.ReadAsStringAsync())["result"]["resultType"]);

      var bad = await Post(port, Req("server/discover"), "server/discover", versionHeader: null);
      Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
      Assert.Equal(McpModern.HeaderMismatch, (int)JsonNode.Parse(await bad.Content.ReadAsStringAsync())["error"]["code"]);

      var unknown = await Post(port, Req("ping"), "ping");
      Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
    }
  }
}
