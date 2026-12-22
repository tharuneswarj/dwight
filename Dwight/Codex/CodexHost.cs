using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Dwight.ClaudeCode;
using Dwight.Llm;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS (GH-free): one warm <c>codex app-server</c> process and the JSON-RPC over its stdio. Requests wait for their answer by id;
  /// requests from Codex (approvals) are answered at once by <see cref="CodexProtocol.Answer"/>, or on a chat's turn by the person; notifications go to the turn running on
  /// their thread. Many threads share the process: each verb's request is a thread of its own, each Build chat thread is one.
  /// </summary>
  internal sealed class CodexHost : IDisposable
  {
    private readonly IClaudeProcess _p;
    private readonly object _gate = new object();
    private readonly Dictionary<long, TaskCompletionSource<JsonElement>> _pending = new Dictionary<long, TaskCompletionSource<JsonElement>>();
    private readonly Dictionary<string, CodexTurn> _turns = new Dictionary<string, CodexTurn>(StringComparer.Ordinal);
    private long _next;
    private volatile bool _ended;
    private List<string> _userServers;
    private JsonElement? _models;

    public const int CallTimeoutMs = 60_000;

    public CodexHost(IClaudeProcess process)
    {
      _p = process ?? throw new ArgumentNullException(nameof(process));
      var reader = new Thread(ReadLoop) { IsBackground = true, Name = "Dwight Codex reader" };
      reader.Start();
    }

    public bool Alive => !_ended && !_p.HasExited;

    /// <summary>The handshake: <c>initialize</c>, then the <c>initialized</c> notification.</summary>
    public void Initialize(string version, CancellationToken cancel = default)
    {
      Call("initialize", CodexProtocol.InitializeParams(version), cancel);
      Write(new JsonObject { ["method"] = "initialized" });
    }

    public JsonElement Call(string method, JsonNode prms, CancellationToken cancel = default, int timeoutMs = CallTimeoutMs)
    {
      var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
      long id;
      lock (_gate)
      {
        if (_ended) throw new LlmException(StoppedSentence);
        id = ++_next;
        _pending[id] = tcs;
      }
      Write(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = prms ?? new JsonObject() });
      try
      {
        if (!tcs.Task.Wait(timeoutMs, cancel)) throw new LlmException("Codex did not answer " + method + " in " + (timeoutMs / 1000) + " seconds.");
      }
      catch (AggregateException ae) { throw ae.InnerException ?? ae; }
      finally { lock (_gate) _pending.Remove(id); }
      return tcs.Task.Result;
    }

    /// <summary>The user's own MCP server names, read once per process.</summary>
    public List<string> UserServers(CancellationToken cancel = default)
    {
      if (_userServers != null) return _userServers;
      try { _userServers = CodexProtocol.UserServers(Call("config/read", new JsonObject(), cancel)); }
      catch (OperationCanceledException) { throw; }
      catch { _userServers = new List<string>(); }
      return _userServers;
    }

    public JsonElement ModelList(CancellationToken cancel = default)
    {
      if (_models.HasValue) return _models.Value;
      var r = Call("model/list", new JsonObject(), cancel);
      _models = r;
      return r;
    }

    public JsonElement Account(CancellationToken cancel = default) => Call("account/read", new JsonObject(), cancel);

    /// <summary>Start a verb's thread and return its id.</summary>
    public string StartThread(string model, string cwd, string developer, CancellationToken cancel = default) =>
      Started(Call("thread/start", CodexProtocol.ThreadStartParams(model, cwd, developer, UserServers(cancel)), cancel));

    /// <summary>Brief GT: start a Build chat's thread, with the person's own Codex and Dwight's chat endpoint.</summary>
    public string StartChatThread(string model, string cwd, string developer, string mcpUrl, string mcpToken, CancellationToken cancel = default) =>
      Started(Call("thread/start", CodexProtocol.ChatThreadStartParams(model, cwd, developer, mcpUrl, mcpToken, UserServers(cancel)), cancel));

    private static string Started(JsonElement r)
    {
      var id = r.TryGetProperty("thread", out var t) ? CodexProtocol.Str(t, "id") : null;
      if (string.IsNullOrEmpty(id)) throw new LlmException("Codex did not start a conversation.");
      return id;
    }

    /// <summary>Run one turn on a thread and wait for it to end. A Stop interrupts it and throws <see cref="OperationCanceledException"/>.</summary>
    public CodexTurn Ask(string threadId, string text, CancellationToken cancel) => Ask(threadId, new EngineMessage { Text = text }, null, cancel);

    /// <summary>Brief GT: as above with the message's images, reporting through <paramref name="hooks"/>, which also hears what Codex asks.</summary>
    public CodexTurn Ask(string threadId, EngineMessage message, EngineHooks hooks, CancellationToken cancel)
    {
      var turn = new CodexTurn { ThreadId = threadId, Hooks = hooks };
      lock (_gate)
      {
        if (_ended) throw new LlmException(StoppedSentence);
        _turns[threadId] = turn;
      }
      try
      {
        var r = Call("turn/start", CodexProtocol.TurnStartParams(threadId, message), cancel);
        if (turn.TurnId == null && r.TryGetProperty("turn", out var t)) turn.TurnId = CodexProtocol.Str(t, "id");
        try { turn.Finished.Wait(cancel); }
        catch (OperationCanceledException)
        {
          if (turn.TurnId != null)
            try { Call("turn/interrupt", CodexProtocol.TurnInterruptParams(threadId, turn.TurnId), CancellationToken.None, 10_000); } catch { }
          throw;
        }
        return turn;
      }
      finally
      {
        lock (_gate) { if (_turns.TryGetValue(threadId, out var cur) && ReferenceEquals(cur, turn)) _turns.Remove(threadId); }
        foreach (var a in turn.Asks.Values) if (!a.Done) { a.Withdraw(); hooks?.Gone(a.Id); }
      }
    }

    public const string StoppedSentence = "Codex stopped. Dwight starts it again with the next request.";

    private void Write(JsonObject o)
    {
      var line = o.ToJsonString();
      lock (_p) _p.WriteLine(line);
    }

    private void ReadLoop()
    {
      try
      {
        string line;
        while ((line = _p.ReadLine()) != null)
        {
          if (line.Length == 0 || line[0] != '{') continue;
          try { Dispatch(line); } catch { }
        }
      }
      catch { }
      End();
    }

    internal void Dispatch(string line)
    {
      using (var doc = JsonDocument.Parse(line))
      {
        var root = doc.RootElement;
        var hasId = root.TryGetProperty("id", out var idEl);
        var method = CodexProtocol.Str(root, "method");
        var prms = root.TryGetProperty("params", out var p) ? p.Clone() : default;
        if (method == null && hasId)
        {
          if (idEl.ValueKind != JsonValueKind.Number || !idEl.TryGetInt64(out var id)) return;
          TaskCompletionSource<JsonElement> tcs;
          lock (_gate) _pending.TryGetValue(id, out tcs);
          if (tcs == null) return;
          if (root.TryGetProperty("error", out var err))
            tcs.TrySetException(new LlmException("Codex: " + (CodexProtocol.Str(err, "message") ?? "error")));
          else tcs.TrySetResult(root.TryGetProperty("result", out var res) ? res.Clone() : default);
          return;
        }
        if (method != null && hasId)
        {
          var raw = idEl.GetRawText();
          void Reply(JsonNode answer)
          {
            var reply = new JsonObject { ["id"] = JsonNode.Parse(raw) };
            if (answer != null) reply["result"] = answer;
            else reply["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Dwight does not handle " + method };
            try { Write(reply); } catch { }
          }
          // Brief GT: on a chat's turn the person answers; anywhere else, and for Dwight's own endpoint, the standing answer does.
          CodexTurn asking = null;
          var on = CodexProtocol.Str(prms, "threadId") ?? CodexProtocol.Str(prms, "conversationId");
          if (on != null) lock (_gate) _turns.TryGetValue(on, out asking);
          var ask = asking?.Hooks?.OnAsk == null ? null : CodexProtocol.AskFor("cx-" + raw.Trim('"'), method, prms, asking.Files, Reply);
          if (ask == null) { Reply(CodexProtocol.Answer(method, prms)); return; }
          asking.Asks[raw] = ask;
          try { asking.Hooks.OnAsk(ask); } catch { ask.Answer(new EngineReply()); }
          return;
        }
        if (method != null)
        {
          var threadId = prms.ValueKind == JsonValueKind.Object ? CodexProtocol.Str(prms, "threadId") : null;
          if (threadId == null) return;
          CodexTurn turn;
          lock (_gate) _turns.TryGetValue(threadId, out turn);
          turn?.Feed(method, prms);
        }
      }
    }

    private void End()
    {
      List<TaskCompletionSource<JsonElement>> pending;
      List<CodexTurn> turns;
      lock (_gate)
      {
        if (_ended) return;
        _ended = true;
        pending = new List<TaskCompletionSource<JsonElement>>(_pending.Values);
        turns = new List<CodexTurn>(_turns.Values);
      }
      foreach (var t in pending) t.TrySetException(new LlmException(StoppedSentence));
      foreach (var t in turns) t.Fail(StoppedSentence);
    }

    public void Dispose()
    {
      try { _p.CloseInput(); } catch { }
      try { _p.Kill(); } catch { }
      try { _p.Dispose(); } catch { }
      End();
    }
  }

  /// <summary>
  /// Brief GS (GH-free): the one shared Codex process. <see cref="Start"/> is wired to the real process by <c>CodexMode</c>, a fake in tests.
  /// A dead process is started again on the next request.
  /// </summary>
  internal static class CodexHub
  {
    private static readonly object Gate = new object();
    private static CodexHost _host;

    public static Func<IClaudeProcess> Start;
    public static string Version = "1.1";

    public static CodexHost Get(CancellationToken cancel = default)
    {
      lock (Gate)
      {
        if (_host != null && _host.Alive) return _host;
        try { _host?.Dispose(); } catch { }
        _host = null;
        var start = Start ?? throw new LlmException(CodexProtocol.MissingSentence);
        var h = new CodexHost(start());
        try { h.Initialize(Version, cancel); }
        catch { try { h.Dispose(); } catch { } throw; }
        _host = h;
        return h;
      }
    }

    public static bool Running { get { lock (Gate) return _host != null && _host.Alive; } }

    public static void Shutdown()
    {
      lock (Gate)
      {
        try { _host?.Dispose(); } catch { }
        _host = null;
      }
      CodexChat.Forget();
    }
  }
}
