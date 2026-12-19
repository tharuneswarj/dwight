using System;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Dwight.Mcp
{
  /// <summary>
  /// BRIEF GQ: the 2026-07-28 era of MCP, beside the legacy one (measured in the MCP skills spike of 13 Dec 2026).
  /// A request whose <c>params._meta</c> names a protocol version is MODERN: no handshake, no session, the version and
  /// the method mirrored in HTTP headers and checked, results stamped <c>resultType: "complete"</c> with cache hints.
  /// Anything else is LEGACY and takes the old path unchanged. Pure functions, no socket and no Grasshopper type.
  /// </summary>
  internal static class McpModern
  {
    public const string Version = "2026-07-28";

    public const string MetaVersion = "io.modelcontextprotocol/protocolVersion";
    public const string MetaClientCapabilities = "io.modelcontextprotocol/clientCapabilities";
    public const string MetaServerInfo = "io.modelcontextprotocol/serverInfo";
    public const string SkillsExtension = "io.modelcontextprotocol/skills";

    public const int HeaderMismatch = -32020;
    public const int MissingRequiredClientCapability = -32021;
    public const int UnsupportedProtocolVersion = -32022;

    public const string HeaderVersion = "MCP-Protocol-Version";
    public const string HeaderMethod = "Mcp-Method";
    public const string HeaderName = "Mcp-Name";

    /// <summary>Every version this server speaks, newest first: the modern one, then the legacy ones.</summary>
    public static string[] AllVersions() => new[] { Version }.Concat(McpProtocol.SupportedVersions).ToArray();

    /// <summary>One reply: the HTTP status and the JSON-RPC body (null: no body).</summary>
    internal sealed class Reply
    {
      public int Status;
      public string Body;
      public Reply(int status, string body) { Status = status; Body = body; }
    }

    // ---- reading a request ------------------------------------------------------------------------------------------

    private static JsonObject Meta(McpProtocol.Request req) => req?.Params?["_meta"] as JsonObject;

    /// <summary>The version a modern request declares in its <c>_meta</c>; null for a legacy request. A declared value that is
    /// not a string reads as "" (modern, and unsupported).</summary>
    public static string RequestedVersion(McpProtocol.Request req)
    {
      var meta = Meta(req);
      if (meta == null || !meta.ContainsKey(MetaVersion)) return null;
      return meta[MetaVersion] is JsonValue v && v.TryGetValue<string>(out var s) ? s ?? "" : "";
    }

    /// <summary>Did the client declare the Skills extension in this request's capabilities?</summary>
    public static bool ClientHasSkills(McpProtocol.Request req) =>
      (Meta(req)?[MetaClientCapabilities] as JsonObject)?["extensions"] is JsonObject ext && ext.ContainsKey(SkillsExtension);

    /// <summary>The body value <c>Mcp-Name</c> mirrors, for the methods that carry one; null for the rest.</summary>
    private static string NameSource(McpProtocol.Request req, out bool required)
    {
      required = req.Method == "tools/call" || req.Method == "resources/read" || req.Method == "prompts/get";
      if (!required) return null;
      var key = req.Method == "resources/read" ? "uri" : "name";
      return req.Params?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    }

    /// <summary>A header value in the Base64 sentinel form <c>=?base64?...?=</c> decoded; any other value as it is. Null when the
    /// sentinel's payload is not valid Base64 or UTF-8.</summary>
    public static string DecodeHeader(string value)
    {
      if (value == null) return null;
      const string head = "=?base64?", tail = "?=";
      if (!(value.StartsWith(head, StringComparison.Ordinal) && value.EndsWith(tail, StringComparison.Ordinal) && value.Length >= head.Length + tail.Length))
        return value;
      try
      {
        var bytes = Convert.FromBase64String(value.Substring(head.Length, value.Length - head.Length - tail.Length));
        return new UTF8Encoding(false, true).GetString(bytes);
      }
      catch (Exception) { return null; }
    }

    /// <summary>
    /// The checks a modern request passes before it is served (Streamable HTTP, Server Validation): the version, method and
    /// name headers present and equal to the body, then the version one this server speaks. Null when it passes, else the
    /// 400 reply. <paramref name="header"/> reads one request header by name (case-insensitive), null when absent; a null
    /// reader means a transport with no headers (the checks that need them are skipped).
    /// </summary>
    public static Reply Check(McpProtocol.Request req, string version, Func<string, string> header)
    {
      if (header != null)
      {
        var hv = header(HeaderVersion);
        if (hv == null) return Mismatch(req, "The " + HeaderVersion + " header is missing.");
        if (!string.Equals(hv.Trim(), version, StringComparison.Ordinal))
          return Mismatch(req, "The " + HeaderVersion + " header '" + hv.Trim() + "' does not match the body's '" + version + "'.");

        var hm = header(HeaderMethod);
        if (hm == null) return Mismatch(req, "The " + HeaderMethod + " header is missing.");
        if (!string.Equals(hm.Trim(), req.Method, StringComparison.Ordinal))
          return Mismatch(req, "The " + HeaderMethod + " header '" + hm.Trim() + "' does not match the body's '" + req.Method + "'.");

        var source = NameSource(req, out var nameRequired);
        if (nameRequired && source != null)
        {
          var hn = header(HeaderName);
          if (hn == null) return Mismatch(req, "The " + HeaderName + " header is missing.");
          var decoded = DecodeHeader(hn.Trim());
          if (decoded == null) return Mismatch(req, "The " + HeaderName + " header is not valid Base64.");
          if (!string.Equals(decoded, source, StringComparison.Ordinal))
            return Mismatch(req, "The " + HeaderName + " header does not match the body's value.");
        }
      }

      if (!string.Equals(version, Version, StringComparison.Ordinal))
      {
        var data = new JsonObject
        {
          ["supported"] = new JsonArray(AllVersions().Select(v => (JsonNode)v).ToArray()),
          ["requested"] = version ?? "",
        };
        return new Reply(400, McpProtocol.Error(req.Id, UnsupportedProtocolVersion, "Unsupported protocol version", data));
      }
      return null;
    }

    private static Reply Mismatch(McpProtocol.Request req, string message) =>
      new Reply(400, McpProtocol.Error(req.Id, HeaderMismatch, "Header mismatch: " + message));

    /// <summary>A modern request for a method this server does not serve: 404 with -32601 (ping and logging/setLevel are gone in 2026-07-28).</summary>
    public static Reply UnknownMethod(McpProtocol.Request req) =>
      new Reply(404, McpProtocol.Error(req.Id, McpProtocol.MethodNotFound, "No method named \"" + req.Method + "\"."));

    // ---- results ----------------------------------------------------------------------------------------------------

    public const int ToolsTtlMs = 300_000;
    public const int SkillsTtlMs = 3_600_000;

    /// <summary>
    /// Stamp a finished legacy-shaped reply for a modern client: <c>resultType: "complete"</c>, the server's identity in
    /// <c>_meta</c>, and the cache hints when <paramref name="ttlMs"/> is given. An error reply passes through unchanged.
    /// </summary>
    public static string Stamp(string reply, string serverVersion, int? ttlMs = null, string cacheScope = "private")
    {
      JsonObject o;
      try { o = JsonNode.Parse(reply ?? "") as JsonObject; } catch { return reply; }
      if (!(o?["result"] is JsonObject result)) return reply;
      result["resultType"] = "complete";
      var meta = result["_meta"] as JsonObject;
      if (meta == null) result["_meta"] = meta = new JsonObject();
      meta[MetaServerInfo] = ServerInfo(serverVersion);
      if (ttlMs.HasValue)
      {
        result["ttlMs"] = Math.Max(0, ttlMs.Value);
        result["cacheScope"] = cacheScope == "public" ? "public" : "private";
      }
      return o.ToJsonString();
    }

    public static JsonObject ServerInfo(string serverVersion) =>
      new JsonObject { ["name"] = McpProtocol.ServerName, ["version"] = serverVersion ?? "" };

    /// <summary>
    /// <c>server/discover</c>: every version, the capabilities (tools; resources and the Skills extension when skills are served),
    /// and the instructions. A client that declared the Skills extension lists the skills itself, so its instructions leave the
    /// catalogue out. Private and never cached: the instructions carry the active file's memory.
    /// </summary>
    public static string Discover(McpProtocol.Request req, string serverVersion, bool skillsServed)
    {
      var caps = new JsonObject { ["tools"] = new JsonObject() };
      if (skillsServed)
      {
        caps["resources"] = new JsonObject();
        caps["extensions"] = new JsonObject { [SkillsExtension] = new JsonObject() };
      }
      var result = new JsonObject
      {
        ["supportedVersions"] = new JsonArray(AllVersions().Select(v => (JsonNode)v).ToArray()),
        ["capabilities"] = caps,
        ["instructions"] = McpProtocol.InstructionsText(withCatalogue: !(skillsServed && ClientHasSkills(req))),
      };
      var reply = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = req.Id?.DeepClone(), ["result"] = result }.ToJsonString();
      return Stamp(reply, serverVersion, 0, "private");
    }
  }
}
