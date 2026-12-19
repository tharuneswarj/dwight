using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Dwight.Mcp
{
  /// <summary>
  /// THE DESKTOP LAUNCHER'S CORE: <c>dwight-mcp.exe</c> is the small program Claude Desktop (and any client that starts its servers
  /// itself) runs from its config file. It speaks MCP over stdio, one JSON-RPC message per line, and relays each message to the
  /// server inside Grasshopper (<c>POST http://127.0.0.1:&lt;port&gt;/mcp</c>), reading the port and token from Dwight's own
  /// <c>mcp.json</c>, so the person never pastes a token. This file is the logic, with the HTTP call and the clock handed in, and no
  /// dependency beyond the base library: it is compiled into the launcher (net48, no extra DLLs) and into the tests.
  /// </summary>
  internal sealed class McpLauncherCore
  {
    /// <summary>One HTTP reply: status (0 when the server could not be reached) and body.</summary>
    internal struct HttpReply
    {
      public int Status;
      public string Body;
      public HttpReply(int status, string body) { Status = status; Body = body; }
    }

    public const int ServerDown = -32000;
    public const string ToolsListChanged = "{\"jsonrpc\":\"2.0\",\"method\":\"notifications/tools/list_changed\"}";

    private readonly Func<string, IDictionary<string, string>, HttpReply> _post;
    private readonly object _gate = new object();
    private bool _initialized;   // the client has sent initialize (answered here or by Dwight)
    private string _client;      // the client's own name from initialize (claude-code, codex-mcp-client, claude-ai), sent on as User-Agent
    private bool _lastUp = true; // what the last request or poll found

    /// <param name="post">Send one body with these extra headers to Dwight's server (the launcher adds the token); Status 0 = unreachable.</param>
    public McpLauncherCore(Func<string, IDictionary<string, string>, HttpReply> post) { _post = post; }

    /// <summary>The sentence a client shows when Grasshopper is not running.</summary>
    public const string DownWords =
      "Dwight's MCP server is not running. Open Rhino with Grasshopper, and turn on MCP mode in Dwight > Settings > MCP if the server does not start by itself.";

    public const string TokenWords =
      "Dwight's server refused the token. In Dwight > Settings > MCP, Connect Claude Desktop again, then restart Claude Desktop.";

    /// <summary>
    /// One line from the client in; the lines to write back out (zero or one). A request that reaches no server gets an error the
    /// person can act on, except <c>initialize</c>, which is answered here so the client keeps the connection: its tool list is then
    /// empty, and <see cref="Poll"/> tells the client when Grasshopper comes up so it asks again.
    /// </summary>
    public List<string> Handle(string line)
    {
      var outLines = new List<string>();
      if (string.IsNullOrWhiteSpace(line)) return outLines;

      object root;
      try { root = MiniJson.Parse(line); }
      catch (FormatException) { outLines.Add(Error("null", -32700, "The message is not valid JSON.")); return outLines; }

      var obj = root as Dictionary<string, object>;
      var isRequest = obj != null && obj.ContainsKey("id");
      var idJson = isRequest ? MiniJson.Write(obj["id"]) : "null";
      var method = obj != null && obj.TryGetValue("method", out var m) ? m as string : null;

      var headers = Headers(obj, method);
      lock (_gate)
      {
        if (method == "initialize") _client = ClientName(obj) ?? _client;
        // 17 Dec: every app now reaches Dwight through this relay, so the server can't tell them apart by connection. Each request
        // carries the name the app gave at initialize, for the Activity list and the edit lock (PR 382).
        headers["User-Agent"] = HeaderValue(string.IsNullOrEmpty(_client) ? "dwight-mcp" : _client + " via dwight-mcp");
      }
      var reply = _post(line, headers);
      lock (_gate)
      {
        if (method == "initialize") _initialized = true;
        if (reply.Status == 0) _lastUp = false;
      }

      if (reply.Status == 0)
      {
        if (!isRequest) return outLines;
        if (method == "initialize")
        {
          outLines.Add(LocalInitialize(idJson, obj));
          return outLines;
        }
        if (method == "tools/list") { outLines.Add("{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"result\":{\"tools\":[]}}"); return outLines; }
        if (method == "ping") { outLines.Add("{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"result\":{}}"); return outLines; }
        outLines.Add(Error(idJson, ServerDown, DownWords));
        return outLines;
      }

      if (reply.Status == 401 || reply.Status == 403)
      {
        if (isRequest) outLines.Add(Error(idJson, ServerDown, TokenWords));
        return outLines;
      }

      var body = (reply.Body ?? "").Trim();
      if (body.Length == 0)
      {
        if (isRequest) outLines.Add(Error(idJson, ServerDown, "Dwight's server answered with HTTP " + reply.Status + " and no body."));
        return outLines;
      }
      // One message per line on stdio: Dwight's bodies are compact JSON, so a newline can only be inside a string, where JSON
      // escapes it; strip stray ones defensively.
      outLines.Add(body.Replace("\r", "").Replace("\n", ""));
      return outLines;
    }

    /// <summary>
    /// Called on a timer. Once the client has initialized, each time Dwight's server comes back after being unreachable (Grasshopper
    /// opened late, or closed and opened again) it returns the <c>tools/list_changed</c> notification, so the client fetches the
    /// tools again. Otherwise null.
    /// </summary>
    public string Poll(Func<bool> serverUp, Func<string> fingerprint = null)
    {
      lock (_gate) { if (!_initialized) return null; }
      var up = serverUp();
      var fp = fingerprint?.Invoke();
      lock (_gate)
      {
        var cameBack = up && !_lastUp;
        var setChanged = fp != null && _lastFingerprint != null && fp != _lastFingerprint;
        _lastUp = up;
        if (fp != null) _lastFingerprint = fp;
        return cameBack || (up && setChanged) ? ToolsListChanged : null;
      }
    }

    private string _lastFingerprint;

    private static string LocalInitialize(string idJson, Dictionary<string, object> req)
    {
      var version = "2025-06-18";
      if (req.TryGetValue("params", out var p) && p is Dictionary<string, object> prm && prm.TryGetValue("protocolVersion", out var v) && v is string s &&
          (s == "2025-06-18" || s == "2025-03-26" || s == "2024-11-05"))
        version = s;
      return "{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"result\":{\"protocolVersion\":" + MiniJson.Write(version) +
             ",\"capabilities\":{\"tools\":{\"listChanged\":true}},\"serverInfo\":{\"name\":\"dwight\",\"version\":\"launcher\"}," +
             "\"instructions\":" + MiniJson.Write(DownWords + " Dwight's tools appear once it is running.") + "}}";
    }

    /// <summary>params.clientInfo.name of an initialize request, or null.</summary>
    internal static string ClientName(Dictionary<string, object> obj)
    {
      var prm = obj != null && obj.TryGetValue("params", out var p) ? p as Dictionary<string, object> : null;
      var ci = prm != null && prm.TryGetValue("clientInfo", out var c) ? c as Dictionary<string, object> : null;
      return ci != null && ci.TryGetValue("name", out var n) && n is string name && name.Trim().Length > 0 ? name.Trim() : null;
    }

    /// <summary>The headers a 2026-07-28 request mirrors from its body (Streamable HTTP, Request Metadata); none for a legacy one.</summary>
    internal static Dictionary<string, string> Headers(Dictionary<string, object> obj, string method)
    {
      var h = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
      if (obj == null || method == null) return h;
      var prm = obj.TryGetValue("params", out var p) ? p as Dictionary<string, object> : null;
      var meta = prm != null && prm.TryGetValue("_meta", out var mt) ? mt as Dictionary<string, object> : null;
      if (meta == null || !meta.TryGetValue(McpModernNames.MetaVersion, out var ver) || !(ver is string version)) return h;
      h["MCP-Protocol-Version"] = version;
      h["Mcp-Method"] = method;
      var key = method == "resources/read" ? "uri" : (method == "tools/call" || method == "prompts/get") ? "name" : null;
      if (key != null && prm.TryGetValue(key, out var n) && n is string name) h["Mcp-Name"] = HeaderValue(name);
      return h;
    }

    /// <summary>A header value as is when it is plain visible ASCII, else in the Base64 sentinel form.</summary>
    internal static string HeaderValue(string value)
    {
      var plain = value.Length > 0 && value.Trim() == value && !(value.StartsWith("=?base64?", StringComparison.Ordinal) && value.EndsWith("?=", StringComparison.Ordinal));
      foreach (var c in value) if (c < 0x20 || c > 0x7E) { plain = false; break; }
      return plain ? value : "=?base64?" + Convert.ToBase64String(new UTF8Encoding(false).GetBytes(value)) + "?=";
    }

    internal static string Error(string idJson, int code, string message) =>
      "{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"error\":{\"code\":" + code.ToString(CultureInfo.InvariantCulture) + ",\"message\":" + MiniJson.Write(message) + "}}";

    // ---- the settings file ------------------------------------------------------------------------------------------

    /// <summary>The settings file name and default port for Rhino <paramref name="major"/>, the same rule as <c>McpSettings</c>.</summary>
    public static string FileNameFor(int major) => major == 8 ? "mcp.json" : "mcp-rh" + major + ".json";

    public static int DefaultPortFor(int major) => major == 8 ? 3017 : major == 7 ? 3018 : 3017 + Math.Max(1, major - 8) + 1;

    /// <summary>Read port and token from the settings text; the port falls back to the default, the token to null.</summary>
    public static void ReadSettings(string text, int major, out int port, out string token)
    {
      port = DefaultPortFor(major);
      token = null;
      try
      {
        if (MiniJson.Parse(text ?? "") is Dictionary<string, object> o)
        {
          if (o.TryGetValue("port", out var pv) && pv is MiniJson.Number pn &&
              int.TryParse(pn.Raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pi) && pi >= 1024 && pi <= 65535) port = pi;
          if (o.TryGetValue("token", out var tv) && tv is string ts && ts.Trim().Length > 0) token = ts.Trim();
        }
      }
      catch (FormatException) { }
    }
  }

  /// <summary>
  /// ONE ENTRY FOR EVERY OPEN RHINO (Tharun, 14 Dec). With no <c>--rhino</c> argument the launcher relays to whichever Rhinos have
  /// Dwight's server running (7 on 3018, 8 on 3017, 9 and later on their own files). The tool list is the union, each tool taking
  /// an optional <c>rhino</c> argument listing the open Rhinos that have it; a call naming one goes there with the argument taken
  /// out, a call naming none goes to the only open Rhino, and with several open it is refused with the list, so the model names
  /// its target. Everything else (initialize, resources, skills, ping) goes to the preferred open Rhino: 8, then the newest, then 7.
  /// </summary>
  internal sealed class McpRhinoRouter
  {
    public const string RhinoArg = "rhino";
    private readonly Func<int, string, IDictionary<string, string>, McpLauncherCore.HttpReply> _postTo;
    private readonly Func<IList<int>> _live;

    /// <param name="postTo">Send one body to Rhino <c>major</c>'s server; Status 0 = unreachable.</param>
    /// <param name="live">The Rhino majors whose server answers now.</param>
    public McpRhinoRouter(Func<int, string, IDictionary<string, string>, McpLauncherCore.HttpReply> postTo, Func<IList<int>> live)
    { _postTo = postTo; _live = live; }

    public static int Preferred(IList<int> live)
    {
      if (live == null || live.Count == 0) return 0;
      if (live.Contains(8)) return 8;
      var best = 0;
      foreach (var m in live) if (m > best) best = m;
      return best;
    }

    public static string Fingerprint(IList<int> live) => live == null ? "" : string.Join(",", Sorted(live));

    private static List<int> Sorted(IList<int> live) { var l = new List<int>(live ?? new int[0]); l.Sort(); return l; }

    private static string Names(IList<int> live)
    {
      var l = Sorted(live);
      return l.Count == 0 ? "none" : string.Join(", ", l);
    }

    /// <summary>The post function McpLauncherCore takes: one client message in, one HTTP-shaped reply out.</summary>
    public McpLauncherCore.HttpReply Post(string body, IDictionary<string, string> headers)
    {
      var live = _live() ?? new int[0];
      if (live.Count == 0) return new McpLauncherCore.HttpReply(0, null);
      Dictionary<string, object> obj = null;
      try { obj = MiniJson.Parse(body) as Dictionary<string, object>; } catch (FormatException) { }
      var method = obj != null && obj.TryGetValue("method", out var m) ? m as string : null;
      var pref = Preferred(live);
      if (method == "tools/list") return ToolsList(body, headers, live);
      if (method == "tools/call") return ToolsCall(obj, headers, live);
      var r = _postTo(pref, body, headers);
      if (method == "initialize" && r.Status == 200) r = AddToInstructions(r, live);
      return r;
    }

    private McpLauncherCore.HttpReply ToolsList(string body, IDictionary<string, string> headers, IList<int> live)
    {
      var order = new List<int>();
      var pref = Preferred(live);
      order.Add(pref);
      foreach (var mj in Sorted(live)) if (mj != pref) order.Add(mj);

      Dictionary<string, object> firstReply = null;
      var tools = new List<object>();
      var byName = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
      var where = new Dictionary<string, List<int>>(StringComparer.Ordinal);
      McpLauncherCore.HttpReply firstRaw = default(McpLauncherCore.HttpReply);
      var any = false;
      foreach (var mj in order)
      {
        var r = _postTo(mj, body, headers);
        if (!any) { firstRaw = r; }
        if (r.Status != 200 || string.IsNullOrEmpty(r.Body)) continue;
        Dictionary<string, object> reply;
        try { reply = MiniJson.Parse(r.Body) as Dictionary<string, object>; } catch (FormatException) { continue; }
        var result = reply != null && reply.TryGetValue("result", out var res) ? res as Dictionary<string, object> : null;
        var list = result != null && result.TryGetValue("tools", out var t) ? t as List<object> : null;
        if (list == null) continue;
        if (firstReply == null) firstReply = reply;
        any = true;
        foreach (var o in list)
        {
          if (!(o is Dictionary<string, object> tool) || !(tool.TryGetValue("name", out var n) && n is string name)) continue;
          if (!byName.ContainsKey(name)) { byName[name] = tool; where[name] = new List<int>(); tools.Add(tool); }
          where[name].Add(mj);
        }
      }
      if (!any) return firstRaw;
      foreach (var kv in byName) AddRhinoArg(kv.Value, where[kv.Key], live.Count > 1);
      ((Dictionary<string, object>)firstReply["result"])["tools"] = tools;
      return new McpLauncherCore.HttpReply(200, MiniJson.Write(firstReply));
    }

    private static void AddRhinoArg(Dictionary<string, object> tool, List<int> has, bool required)
    {
      if (!(tool.TryGetValue("inputSchema", out var sc) && sc is Dictionary<string, object> schema))
        tool["inputSchema"] = schema = new Dictionary<string, object>(StringComparer.Ordinal) { ["type"] = "object" };
      if (!(schema.TryGetValue("properties", out var pr) && pr is Dictionary<string, object> props))
        schema["properties"] = props = new Dictionary<string, object>(StringComparer.Ordinal);
      var en = new List<object>();
      foreach (var mj in Sorted(has)) en.Add(mj);
      props[RhinoArg] = new Dictionary<string, object>(StringComparer.Ordinal)
      {
        ["type"] = "integer",
        ["enum"] = en,
        ["description"] = "Which open Rhino to run in (open now with this tool: " + Names(has) + "). " +
                          (required ? "Required: more than one Rhino is open." : "Optional while only one is open."),
      };
    }

    private McpLauncherCore.HttpReply ToolsCall(Dictionary<string, object> obj, IDictionary<string, string> headers, IList<int> live)
    {
      var idJson = obj.TryGetValue("id", out var id) ? MiniJson.Write(id) : "null";
      var prm = obj.TryGetValue("params", out var p) ? p as Dictionary<string, object> : null;
      var args = prm != null && prm.TryGetValue("arguments", out var a) ? a as Dictionary<string, object> : null;
      int target = 0;
      if (args != null && args.TryGetValue(RhinoArg, out var rv))
      {
        args.Remove(RhinoArg);
        var raw = rv is MiniJson.Number n ? n.Raw : rv as string;
        if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out target) || !live.Contains(target))
          return ToolError(idJson, "Rhino " + (raw ?? "?") + " does not have Dwight's server running. Open Rhinos: " + Names(live) + ".");
      }
      else if (live.Count == 1) target = live[0];
      else return ToolError(idJson, "More than one Rhino is open (" + Names(live) + "). Call again with \"rhino\": " +
                                    string.Join(" or ", Sorted(live)) + " to say which one.");
      return _postTo(target, MiniJson.Write(obj), headers);
    }

    private static McpLauncherCore.HttpReply ToolError(string idJson, string text) =>
      new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":" + idJson + ",\"result\":{\"content\":[{\"type\":\"text\",\"text\":" +
                                         MiniJson.Write(text) + "}],\"isError\":true}}");

    private static McpLauncherCore.HttpReply AddToInstructions(McpLauncherCore.HttpReply r, IList<int> live)
    {
      try
      {
        if (!(MiniJson.Parse(r.Body) is Dictionary<string, object> reply) || !(reply.TryGetValue("result", out var res) && res is Dictionary<string, object> result))
          return r;
        var line = "Open Rhinos: " + Names(live) + ". Every tool takes \"rhino\" to say which one; it is required while more than one is open.";
        result["instructions"] = (result.TryGetValue("instructions", out var ins) && ins is string s && s.Length > 0 ? s + "\n\n" : "") + line;
        return new McpLauncherCore.HttpReply(200, MiniJson.Write(reply));
      }
      catch (FormatException) { return r; }
    }
  }

  /// <summary>The <c>_meta</c> key the launcher reads; kept here so the launcher does not compile <see cref="McpModern"/>.</summary>
  internal static class McpModernNames
  {
    public const string MetaVersion = "io.modelcontextprotocol/protocolVersion";
  }

  /// <summary>
  /// A small, strict JSON reader and writer for the launcher, which ships with no dependency. Objects read as
  /// <c>Dictionary&lt;string, object&gt;</c>, arrays as <c>List&lt;object&gt;</c>, numbers as <see cref="Number"/> (the raw text, so an id
  /// goes back exactly as it came), plus string, bool and null.
  /// </summary>
  internal static class MiniJson
  {
    internal sealed class Number
    {
      public string Raw;
      public override string ToString() => Raw;
    }

    public static object Parse(string text)
    {
      var i = 0;
      var v = Value(text, ref i, 0);
      Skip(text, ref i);
      if (i != text.Length) throw new FormatException("Trailing text.");
      return v;
    }

    private static void Skip(string s, ref int i)
    {
      while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) i++;
    }

    private static object Value(string s, ref int i, int depth)
    {
      if (depth > 64) throw new FormatException("Too deep.");
      Skip(s, ref i);
      if (i >= s.Length) throw new FormatException("Unexpected end.");
      var c = s[i];
      if (c == '{')
      {
        i++;
        var o = new Dictionary<string, object>(StringComparer.Ordinal);
        Skip(s, ref i);
        if (i < s.Length && s[i] == '}') { i++; return o; }
        while (true)
        {
          Skip(s, ref i);
          if (i >= s.Length || s[i] != '"') throw new FormatException("Expected a key.");
          var k = Str(s, ref i);
          Skip(s, ref i);
          if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':'.");
          i++;
          o[k] = Value(s, ref i, depth + 1);
          Skip(s, ref i);
          if (i < s.Length && s[i] == ',') { i++; continue; }
          if (i < s.Length && s[i] == '}') { i++; return o; }
          throw new FormatException("Expected ',' or '}'.");
        }
      }
      if (c == '[')
      {
        i++;
        var a = new List<object>();
        Skip(s, ref i);
        if (i < s.Length && s[i] == ']') { i++; return a; }
        while (true)
        {
          a.Add(Value(s, ref i, depth + 1));
          Skip(s, ref i);
          if (i < s.Length && s[i] == ',') { i++; continue; }
          if (i < s.Length && s[i] == ']') { i++; return a; }
          throw new FormatException("Expected ',' or ']'.");
        }
      }
      if (c == '"') return Str(s, ref i);
      if (Word(s, ref i, "true")) return true;
      if (Word(s, ref i, "false")) return false;
      if (Word(s, ref i, "null")) return null;
      var start = i;
      if (i < s.Length && s[i] == '-') i++;
      var digits = i;
      while (i < s.Length && ((s[i] >= '0' && s[i] <= '9') || s[i] == '.' || s[i] == 'e' || s[i] == 'E' || s[i] == '+' || s[i] == '-')) i++;
      if (i == digits) throw new FormatException("Unexpected character.");
      var raw = s.Substring(start, i - start);
      if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) throw new FormatException("Bad number.");
      return new Number { Raw = raw };
    }

    private static bool Word(string s, ref int i, string w)
    {
      if (string.CompareOrdinal(s, i, w, 0, w.Length) != 0) return false;
      i += w.Length;
      return true;
    }

    private static string Str(string s, ref int i)
    {
      i++;   // the opening quote
      var sb = new StringBuilder();
      while (i < s.Length)
      {
        var c = s[i++];
        if (c == '"') return sb.ToString();
        if (c < 0x20) throw new FormatException("Control character in a string.");
        if (c != '\\') { sb.Append(c); continue; }
        if (i >= s.Length) break;
        var e = s[i++];
        switch (e)
        {
          case '"': sb.Append('"'); break;
          case '\\': sb.Append('\\'); break;
          case '/': sb.Append('/'); break;
          case 'b': sb.Append('\b'); break;
          case 'f': sb.Append('\f'); break;
          case 'n': sb.Append('\n'); break;
          case 'r': sb.Append('\r'); break;
          case 't': sb.Append('\t'); break;
          case 'u':
            if (i + 4 > s.Length || !int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
              throw new FormatException("Bad \\u escape.");
            sb.Append((char)code);
            i += 4;
            break;
          default: throw new FormatException("Bad escape.");
        }
      }
      throw new FormatException("Unterminated string.");
    }

    /// <summary>Write a string, number, bool or null back as JSON (enough for ids and messages).</summary>
    public static string Write(object v)
    {
      if (v == null) return "null";
      if (v is bool b) return b ? "true" : "false";
      if (v is Number n) return n.Raw;
      if (v is string s)
      {
        var sb = new StringBuilder("\"");
        foreach (var c in s)
        {
          switch (c)
          {
            case '"': sb.Append("\\\""); break;
            case '\\': sb.Append("\\\\"); break;
            case '\n': sb.Append("\\n"); break;
            case '\r': sb.Append("\\r"); break;
            case '\t': sb.Append("\\t"); break;
            default:
              if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
              else sb.Append(c);
              break;
          }
        }
        return sb.Append('"').ToString();
      }
      if (v is Dictionary<string, object> d)
      {
        var sb = new StringBuilder("{");
        var first = true;
        foreach (var kv in d) { if (!first) sb.Append(','); first = false; sb.Append(Write(kv.Key)).Append(':').Append(Write(kv.Value)); }
        return sb.Append('}').ToString();
      }
      if (v is List<object> l)
      {
        var sb = new StringBuilder("[");
        for (var i = 0; i < l.Count; i++) { if (i > 0) sb.Append(','); sb.Append(Write(l[i])); }
        return sb.Append(']').ToString();
      }
      if (v is int iv) return iv.ToString(CultureInfo.InvariantCulture);
      return "null";
    }
  }
}
