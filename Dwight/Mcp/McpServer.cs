using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dwight.Agent;
using Dwight.Direct;

namespace Dwight.Mcp
{
  /// <summary>
  /// The door every request passes before anything is read from it (ADR-109), as one pure function so each
  /// refusal is asserted without a socket. Order: Host, Origin, then the token. No CORS header is ever written.
  /// </summary>
  internal static class McpDoor
  {
    /// <summary>0 when the request may pass; otherwise the HTTP status to refuse with (403 or 401).</summary>
    public static int Check(string host, string origin, string authorization, int port, string token, out string reason)
    {
      reason = null;
      var hostOk = host != null &&
        (string.Equals(host, "127.0.0.1:" + port, StringComparison.OrdinalIgnoreCase) ||
         string.Equals(host, "localhost:" + port, StringComparison.OrdinalIgnoreCase));
      if (!hostOk) { reason = "refused: the Host is not this machine's address and port"; return 403; }

      // Any Origin header means a browser page is making the request. A native agent sends none.
      if (origin != null) { reason = "refused: the request carries an Origin header"; return 403; }

      if (!TokenMatches(authorization, token)) { reason = "refused: no valid bearer token"; return 401; }
      return 0;
    }

    /// <summary>"Bearer &lt;token&gt;", compared in constant time. A server with no token refuses everything.</summary>
    public static bool TokenMatches(string authorization, string token)
    {
      const string scheme = "Bearer ";
      if (string.IsNullOrEmpty(token)) return false;
      if (authorization == null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)) return false;
      var offered = Encoding.UTF8.GetBytes(authorization.Substring(scheme.Length).Trim());
      var real = Encoding.UTF8.GetBytes(token);
      return CryptographicOperations.FixedTimeEquals(offered, real);
    }
  }

  /// <summary>
  /// The listener and the request loop (ADR-109): <c>POST /mcp</c> on 127.0.0.1, JSON-RPC 2.0, JSON responses.
  /// It knows nothing of Grasshopper: the tool call is a delegate it is handed (the host marshals to the UI
  /// thread), and "is Dwight busy" is a second one. A refusal is counted and logged WITHOUT the token.
  /// </summary>
  internal sealed class McpServer
  {
    private const int MaxBodyBytes = 1_000_000;

    private readonly int _port;
    private readonly string _token;
    private readonly string _version;
    private readonly Func<string, string, CancellationToken, string> _runTool;
    private readonly Func<bool> _isBusy;
    private readonly Action<string> _log;

    private HttpListener _listener;
    private CancellationTokenSource _cts;
    private int _acting;        // 1 while a mutating or solving call is in flight through this server
    private int _refusals;

    public McpServer(int port, string token, string version,
                     Func<string, string, CancellationToken, string> runTool,
                     Func<bool> isBusy = null, Action<string> log = null)
    {
      _port = port; _token = token; _version = version ?? "";
      _runTool = runTool ?? throw new ArgumentNullException(nameof(runTool));
      _isBusy = isBusy ?? (() => false);
      _log = log ?? (_ => { });
    }

    public int Port => _port;
    public bool IsRunning => _listener != null && _listener.IsListening;

    /// <summary>How many requests the door has refused since the server started.</summary>
    public int RefusalCount => Volatile.Read(ref _refusals);

    /// <summary>Start listening. False and a sentence naming the port when it cannot; never another port.</summary>
    public bool Start(out string error)
    {
      error = null;
      if (IsRunning) return true;
      HttpListener l = null;
      try
      {
        l = new HttpListener();
        l.Prefixes.Add("http://127.0.0.1:" + _port + "/");
        l.Start();
      }
      catch (Exception)
      {
        try { l?.Close(); } catch { }
        error = "Dwight could not start the MCP server: port " + _port +
                " is already in use or not allowed. Close whatever holds it, or change the port in mcp.json, then start again.";
        return false;
      }

      _listener = l;
      _cts = new CancellationTokenSource();
      var token = _cts.Token;
      Task.Run(() => AcceptLoop(l, token));
      _log("MCP server listening on 127.0.0.1:" + _port);
      return true;
    }

    public void Stop()
    {
      try { _cts?.Cancel(); } catch { }
      try { _listener?.Close(); } catch { }
      _listener = null;
      _log("MCP server stopped");
    }

    private async Task AcceptLoop(HttpListener l, CancellationToken ct)
    {
      while (!ct.IsCancellationRequested && l.IsListening)
      {
        HttpListenerContext ctx;
        try { ctx = await l.GetContextAsync().ConfigureAwait(false); }
        catch (Exception) { break; }   // the listener was closed
        _ = Task.Run(() => Handle(ctx, ct));
      }
    }

    private void Handle(HttpListenerContext ctx, CancellationToken ct)
    {
      try
      {
        var req = ctx.Request;
        var host = req.Headers["Host"];
        var origin = req.Headers["Origin"];
        var auth = req.Headers["Authorization"];

        if (req.RemoteEndPoint != null && !IPAddress.IsLoopback(req.RemoteEndPoint.Address))
        {
          Refuse(ctx, 403, "refused: the caller is not on this machine");
          return;
        }

        var status = McpDoor.Check(host, origin, auth, _port, _token, out var reason);
        if (status != 0) { Refuse(ctx, status, reason); return; }

        if (!string.Equals(req.Url.AbsolutePath, "/mcp", StringComparison.Ordinal))
        {
          Send(ctx, 404, null); return;
        }
        if (!string.Equals(req.HttpMethod, "POST", StringComparison.Ordinal))
        {
          ctx.Response.AddHeader("Allow", "POST");
          Send(ctx, 405, null); return;
        }

        var body = ReadBody(req, out var tooBig);
        if (tooBig) { Send(ctx, 413, null); return; }

        var headers = req.Headers;
        _userAgent = headers["User-Agent"];   // PR B: the Activity list names the app; set per request on this worker thread
        var reply = Handle(body, name => headers[name], ct);
        Send(ctx, reply.Status, reply.Body);
      }
      catch (Exception ex)
      {
        // Fail safe: a fault in one request never takes the listener or Rhino down.
        _log("request failed: " + ex.GetType().Name);
        try { Send(ctx, 500, null); } catch { }
      }
    }

    /// <summary>One JSON-RPC body in, one body out; null means "no body" (a notification). No headers: the transport-free path the tests use.</summary>
    internal string Dispatch(string body, CancellationToken ct) => Handle(body, null, ct).Body;

    /// <summary>
    /// Brief GQ: one request in, its HTTP status and body out. A request whose <c>_meta</c> names a protocol version is served in the
    /// 2026-07-28 era (<see cref="McpModern"/>); every other request takes the legacy path exactly as before (200, or 202 for a
    /// notification). <paramref name="header"/> reads one request header, null for a transport with none.
    /// </summary>
    internal McpModern.Reply Handle(string body, Func<string, string> header, CancellationToken ct)
    {
      var bad = McpProtocol.TryParse(body, out var req);
      if (bad != null) return new McpModern.Reply(200, bad);
      if (req.IsNotification) return new McpModern.Reply(202, null);

      var version = McpModern.RequestedVersion(req);
      if (version == null) return new McpModern.Reply(200, Legacy(req, ct));

      var refused = McpModern.Check(req, version, header);
      if (refused != null) return refused;
      return Modern(req, ct);
    }

    private McpModern.Reply Modern(McpProtocol.Request req, CancellationToken ct)
    {
      var skills = SkillLibrary.All();
      var served = skills.Count > 0;
      string reply;
      switch (req.Method)
      {
        case "server/discover": return new McpModern.Reply(200, McpModern.Discover(req, _version, served));
        case "tools/list": reply = McpModern.Stamp(McpProtocol.ToolsListResponse(req), _version, McpModern.ToolsTtlMs, "private"); break;
        case "tools/call": reply = McpModern.Stamp(Call(req, ct), _version); break;
        case "skills/list" when served: reply = McpModern.Stamp(McpSkills.List(req, skills), _version, McpModern.SkillsTtlMs, "public"); break;
        case "skills/get" when served: reply = McpModern.Stamp(McpSkills.Get(req, skills), _version, McpModern.SkillsTtlMs, "public"); break;
        case "resources/read" when served: reply = McpModern.Stamp(McpSkills.Read(req, skills), _version, McpModern.SkillsTtlMs, "public"); break;
        case "resources/list" when served: reply = McpModern.Stamp(McpSkills.ResourcesList(req, skills), _version, McpModern.SkillsTtlMs, "public"); break;
        case "resources/templates/list" when served: reply = McpModern.Stamp(McpSkills.TemplatesList(req), _version, McpModern.SkillsTtlMs, "public"); break;
        default: return McpModern.UnknownMethod(req);
      }
      return new McpModern.Reply(200, reply);
    }

    private string Legacy(McpProtocol.Request req, CancellationToken ct)
    {
      switch (req.Method)
      {
        case "initialize": NoteClient(req); return McpProtocol.InitializeResponse(req, _version);
        case "ping": return McpProtocol.PongResponse(req);
        case "tools/list": return McpProtocol.ToolsListResponse(req);
        case "tools/call": return Call(req, ct);
        default:
          return McpProtocol.Error(req.Id, McpProtocol.MethodNotFound, "No method named \"" + req.Method + "\".");
      }
    }

    /// <summary>The app making the call now, on the thread that runs it: what the Activity list shows (PR B, 17 Dec).</summary>
    [ThreadStatic] internal static string CallingApp;
    [ThreadStatic] private static string _userAgent;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _clientByAgent =
      new System.Collections.Concurrent.ConcurrentDictionary<string, string>();

    /// <summary>The client name a request carries: params.clientInfo (initialize) or a clientInfo inside params._meta (the 2026 era).</summary>
    private static string ClientInfoName(McpProtocol.Request req)
    {
      try
      {
        if (req?.Params?["clientInfo"]?["name"] is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var n)) return n;
        if (req?.Params?["_meta"] is System.Text.Json.Nodes.JsonObject meta)
          foreach (var kv in meta)
            if (kv.Key.EndsWith("clientInfo", StringComparison.OrdinalIgnoreCase) && kv.Value?["name"] is System.Text.Json.Nodes.JsonValue m && m.TryGetValue<string>(out var mn)) return mn;
      }
      catch { }
      return null;
    }

    private void NoteClient(McpProtocol.Request req)
    {
      var n = ClientInfoName(req);
      if (!string.IsNullOrWhiteSpace(n)) _clientByAgent[_userAgent ?? ""] = n;
    }

    private string Call(McpProtocol.Request req, CancellationToken ct)
    {
      var bad = McpProtocol.ParseCall(req, out var name, out var argsJson);
      if (bad != null) return bad;
      NoteClient(req);
      _clientByAgent.TryGetValue(_userAgent ?? "", out var known);
      CallingApp = McpActivity.AppName(ClientInfoName(req) ?? known, _userAgent);

      // ONE OPERATION AT A TIME across the chat, the verbs and this server. Reads run alongside.
      var acts = McpToolSurface.Acts(name);
      var took = false;
      if (acts)
      {
        if (_isBusy() || Interlocked.CompareExchange(ref _acting, 1, 0) != 0)
          return McpProtocol.CallResponse(req, McpProtocol.BusyEnvelope());
        took = true;
      }

      try
      {
        string envelope;
        try { envelope = _runTool(name, argsJson, ct); }
        catch (Exception ex)
        {
          envelope = ToolResult.Fail(ToolErrors.PreconditionRefused,
            "The tool could not complete (" + ex.Message + ").").ToJson();
        }
        return McpProtocol.CallResponse(req, envelope);
      }
      finally
      {
        if (took) Interlocked.Exchange(ref _acting, 0);
      }
    }

    private static string ReadBody(HttpListenerRequest req, out bool tooBig)
    {
      tooBig = false;
      if (req.ContentLength64 > MaxBodyBytes) { tooBig = true; return null; }
      using (var ms = new MemoryStream())
      {
        var buf = new byte[8192];
        int n;
        while ((n = req.InputStream.Read(buf, 0, buf.Length)) > 0)
        {
          ms.Write(buf, 0, n);
          if (ms.Length > MaxBodyBytes) { tooBig = true; return null; }
        }
        return Encoding.UTF8.GetString(ms.ToArray());
      }
    }

    private void Refuse(HttpListenerContext ctx, int status, string reason)
    {
      Interlocked.Increment(ref _refusals);
      // The reason names the rule, never the offered token or the header values.
      _log("request " + status + " " + reason);
      Send(ctx, status, null);
    }

    private static void Send(HttpListenerContext ctx, int status, string body)
    {
      var res = ctx.Response;
      try
      {
        res.StatusCode = status;
        if (body != null)
        {
          var bytes = Encoding.UTF8.GetBytes(body);
          res.ContentType = "application/json; charset=utf-8";
          res.ContentLength64 = bytes.Length;
          res.OutputStream.Write(bytes, 0, bytes.Length);
        }
        else res.ContentLength64 = 0;
      }
      finally { try { res.Close(); } catch { } }
    }
  }
}
