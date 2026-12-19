using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Mcp
{
  /// <summary>
  /// The MCP wire, as pure functions (ADR-109). It parses a JSON-RPC 2.0 request, builds every response, maps a
  /// <see cref="ToolDescriptor"/> to an MCP tool and a Dwight wire envelope to an MCP tool result. It holds no
  /// socket and no Grasshopper type, so every claim about what a stranger's client sees is asserted headless.
  ///
  /// A Dwight refusal is a TOOL RESULT with <c>isError</c>, never a JSON-RPC error. JSON-RPC errors are for a
  /// malformed request (-32700, -32600), an unknown method (-32601) and bad params (-32602).
  /// </summary>
  internal static class McpProtocol
  {
    public const string ServerName = "dwight";

    /// <summary>The protocol versions this server will answer with, newest first. The first is the fallback.</summary>
    public static readonly string[] SupportedVersions = { "2025-06-18", "2025-03-26", "2024-11-05" };

    public const int ParseError = -32700;
    public const int InvalidRequest = -32600;
    public const int MethodNotFound = -32601;
    public const int InvalidParams = -32602;

    /// <summary>Answer the client's requested version when it is one we speak, else the newest we do.</summary>
    public static string NegotiateVersion(string requested) =>
      SupportedVersions.Contains(requested ?? "") ? requested : SupportedVersions[0];

    internal sealed class Request
    {
      /// <summary>True when the request carried no id: a notification, which gets no body.</summary>
      public bool IsNotification;
      public JsonNode Id;
      public string Method;
      public JsonObject Params;
    }

    /// <summary>
    /// Parse a request body. Returns null and a <paramref name="request"/> on success; otherwise the finished
    /// JSON-RPC error body to send. A JSON array (a batch) is refused: the 2025-06-18 revision removed batching.
    /// </summary>
    public static string TryParse(string body, out Request request)
    {
      request = null;
      JsonNode root;
      try { root = JsonNode.Parse(body ?? "", documentOptions: new JsonDocumentOptions { MaxDepth = 64 }); }
      catch (Exception) { return Error(null, ParseError, "The request body is not valid JSON."); }

      if (!(root is JsonObject obj))
        return Error(null, InvalidRequest, "The request must be one JSON-RPC 2.0 object.");

      JsonNode id = null;
      var hasId = obj.ContainsKey("id");
      if (hasId)
      {
        id = obj["id"];
        // An id is a string or a number; null and structures are not ids.
        if (id == null || !(id is JsonValue))
          return Error(null, InvalidRequest, "The request id must be a string or a number.");
        id = id.DeepClone();
      }

      if (!(obj["jsonrpc"] is JsonValue jv) || !jv.TryGetValue<string>(out var ver) || ver != "2.0")
        return Error(id, InvalidRequest, "The request must carry \"jsonrpc\": \"2.0\".");

      string method = null;
      if (obj["method"] is JsonValue mv) mv.TryGetValue<string>(out method);
      if (string.IsNullOrEmpty(method))
        return Error(id, InvalidRequest, "The request has no method.");

      JsonObject prm = null;
      if (obj.ContainsKey("params") && obj["params"] != null)
      {
        if (!(obj["params"] is JsonObject p))
          return Error(id, InvalidParams, "The params must be an object.");
        prm = (JsonObject)p.DeepClone();
      }

      request = new Request { IsNotification = !hasId, Id = id, Method = method, Params = prm };
      return null;
    }

    // ---- responses --------------------------------------------------------------------------------

    private static string Envelope(JsonNode id, string key, JsonNode value)
    {
      var o = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id?.DeepClone() };
      o[key] = value;
      return o.ToJsonString();
    }

    public static string Error(JsonNode id, int code, string message, JsonNode data = null)
    {
      var err = new JsonObject { ["code"] = code, ["message"] = message ?? "" };
      if (data != null) err["data"] = data;
      return Envelope(id, "error", err);
    }

    public static string InitializeResponse(Request req, string serverVersion)
    {
      string requested = null;
      if (req.Params?["protocolVersion"] is JsonValue pv) pv.TryGetValue<string>(out requested);
      return Envelope(req.Id, "result", new JsonObject
      {
        ["protocolVersion"] = NegotiateVersion(requested),
        ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() },
        ["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = serverVersion ?? "" },
        // v1.1 step 1: the working rules the API-mode chat's direct turn is given, word for word, fitted to the running Rhino,
        // so an outside agent checks its own work the same way (MCP's initialize result carries them as "instructions").
        ["instructions"] = InstructionsText(withCatalogue: true),   // Brief GN: rules, then the skill catalogue; Brief GO: then memory
      });
    }

    /// <summary>The server's instructions: the rules, the skill catalogue (Brief GN; left out for a client that lists the skills itself
    /// over the Skills extension, Brief GQ), then the active file's memory (Brief GO), fitted to the running Rhino.</summary>
    public static string InstructionsText(bool withCatalogue) =>
      Dwight.Llm.RhinoHost.Fit((withCatalogue ? Dwight.Direct.AgentGuidelines.Instructions
                                     : Dwight.Direct.AgentGuidelines.Text + "\n\n" + Dwight.Direct.SkillLibrary.NativeHead) + MemoryText());

    /// <summary>Brief GO: the memory preamble for the active file, set by the host (empty when memory is off). GH-free here.</summary>
    public static Func<string> Memory = () => "";

    private static string MemoryText()
    {
      try { var m = Memory?.Invoke(); return string.IsNullOrEmpty(m) ? "" : "\n\n" + m; } catch { return ""; }
    }

    public static string PongResponse(Request req) => Envelope(req.Id, "result", new JsonObject());

    /// <summary>One catalogue descriptor as an MCP tool: its own name, description and schema, plus the hints.</summary>
    public static JsonObject ToMcpTool(ToolDescriptor d) => new JsonObject
    {
      ["name"] = d.Name,
      // Rhino 7 port: an outside agent never sees Dwight's system prompt, so the running Rhino (and on Rhino 7 the C# 5 rule)
      // reaches it here. Identity on Rhino 8.
      ["description"] = Dwight.Llm.RhinoHost.Fit(d.Description),
      ["inputSchema"] = Dwight.Llm.RhinoHost.Major == 8 ? d.InputSchema.DeepClone()
                        : JsonNode.Parse(Dwight.Llm.RhinoHost.FitWords(d.InputSchema.ToJsonString())),
      ["annotations"] = new JsonObject
      {
        ["readOnlyHint"] = !d.Mutates && !d.Solves,
        ["destructiveHint"] = d.Mutates,
        ["idempotentHint"] = false,
        ["openWorldHint"] = false,
      },
    };

    /// <summary>tools/list: <see cref="McpToolSurface.All"/> - the direct `gh_` tools, then the catalogue's (ADR-111).
    /// request_mutation, run_script and web_search are in neither, so they are never listed (ADR-075, ADR-100).</summary>
    public static string ToolsListResponse(Request req)
    {
      var tools = new JsonArray();
      foreach (var d in McpToolSurface.All()) tools.Add(ToMcpTool(d));
      return Envelope(req.Id, "result", new JsonObject { ["tools"] = tools });
    }

    /// <summary>Read a tools/call. Returns null and the name and arguments, or the finished -32602 body.</summary>
    public static string ParseCall(Request req, out string name, out string argsJson)
    {
      name = null; argsJson = "{}";
      if (!(req.Params?["name"] is JsonValue nv) || !nv.TryGetValue<string>(out name) || string.IsNullOrWhiteSpace(name))
        return Error(req.Id, InvalidParams, "tools/call needs a tool name.");

      if (!McpToolSurface.Knows(name))
        return Error(req.Id, InvalidParams, "No tool named \"" + name + "\".",
          new JsonObject { ["available"] = new JsonArray(McpToolSurface.All().Select(t => (JsonNode)t.Name).ToArray()) });

      var args = req.Params["arguments"];
      if (args == null) argsJson = "{}";
      else if (args is JsonObject ao) argsJson = ao.ToJsonString();
      else return Error(req.Id, InvalidParams, "The arguments must be an object.");
      return null;
    }

    /// <summary>
    /// Map a Dwight wire envelope to an MCP tool result: the envelope as compact text in <c>content</c>, the
    /// same envelope as <c>structuredContent</c>, and <c>isError</c> exactly when the envelope's <c>ok</c> is
    /// not true. An envelope that cannot be read is an error result, never a transport error.
    /// </summary>
    public static string CallResponse(Request req, string envelopeJson)
    {
      JsonObject env = null;
      try { env = JsonNode.Parse(envelopeJson ?? "") as JsonObject; } catch { }
      var isError = true;
      if (env == null)
      {
        env = new JsonObject
        {
          ["ok"] = false,
          ["error"] = new JsonObject { ["code"] = "precondition_refused", ["message"] = "The tool returned nothing Dwight could read." },
        };
      }
      else
      {
        isError = !(env["ok"] is JsonValue ov && ov.TryGetValue<bool>(out var ok) && ok);
      }

      var text = env.ToJsonString();
      return Envelope(req.Id, "result", new JsonObject
      {
        ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }),
        ["structuredContent"] = env.DeepClone(),
        ["isError"] = isError,
      });
    }

    /// <summary>Is the envelope a success? Used by the host to decide whether a history row is earned.</summary>
    public static bool EnvelopeOk(string envelopeJson)
    {
      try { return JsonNode.Parse(envelopeJson ?? "")?["ok"]?.GetValue<bool>() ?? false; }
      catch { return false; }
    }

    /// <summary>The refusal an outside caller gets when a mutating or solving call arrives while another runs.</summary>
    public static string BusyEnvelope() =>
      ToolResult.Fail(ToolErrors.Busy, "Dwight is busy with another operation; try again when it finishes.").ToJson();

    /// <summary>The refusal when the UI thread did not finish the call inside the bound.</summary>
    public static string TimeoutEnvelope(int seconds) =>
      ToolResult.Fail(ToolErrors.PreconditionRefused,
        "Dwight did not finish this call in " + seconds + " seconds; the canvas may still be solving.").ToJson();

    /// <summary>The longest a history row's line runs.</summary>
    public const int HistoryLineMax = 140;

    /// <summary>One line for the file's history row, read from what the three mutating tools really return:
    /// set_value's before and after (<c>s1: 2 (0 to 10, integer) -> 6 (0 to 10, integer)</c>), build_region's
    /// placed, wired and newErrors, propose_scaffold's regions. Else the result's own summary or the verdict's
    /// note, else "applied". Plain text, bounded.</summary>
    public static string HistorySummary(string envelopeJson)
    {
      string line = null;
      try
      {
        var result = JsonNode.Parse(envelopeJson ?? "")?["result"];
        line = SetValueLine(result) ?? BuildRegionLine(result) ?? ScaffoldLine(result);
        if (line == null)
          foreach (var node in new[] { result?["summary"], result?["verdict"]?["summary"], result?["verdict"]?["note"], result?["note"] })
            if (node is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s)) { line = s.Trim(); break; }
      }
      catch { }
      if (string.IsNullOrWhiteSpace(line)) return "applied";
      line = line.Replace('\r', ' ').Replace('\n', ' ');
      return line.Length <= HistoryLineMax ? line : line.Substring(0, HistoryLineMax - 3) + "...";
    }

    private static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    private static int? Int(JsonNode n) => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : (int?)null;

    private static string Count(int n, string noun) => n + " " + noun + (n == 1 ? "" : "s");

    private static string SetValueLine(JsonNode r)
    {
      var before = Str(r?["before"]);
      var after = Str(r?["after"]);
      if (before == null || after == null) return null;
      var label = Str(r["target"]?["nick"]) ?? Str(r["target"]?["type"]);
      return (label == null ? "" : label + ": ") + before + " -> " + after;
    }

    private static string BuildRegionLine(JsonNode r)
    {
      if (!(r?["placed"] is JsonArray placed)) return null;
      var line = "placed " + Count(placed.Count, "component") + ", " + Count(Int(r["wired"]) ?? 0, "wire");
      var region = Str(r["region"]);
      if (region != null) line += " in " + region;
      var newErrors = Int(r["newErrors"]);
      if (newErrors.HasValue) line += "; " + (newErrors.Value == 0 ? "no new errors" : Count(newErrors.Value, "new error"));
      return line;
    }

    private static string ScaffoldLine(JsonNode r)
    {
      if (!(r?["regions"] is JsonArray regions)) return null;
      var line = "map laid down: " + Count(regions.Count, "region");
      if (r["unplaceable"] is JsonArray un && un.Count > 0) line += "; " + un.Count + " not placed";
      return line;
    }
  }
}
