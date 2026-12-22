using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Dwight.ClaudeCode
{
  /// <summary>One turn of a stream-json conversation, as Dwight reads it.</summary>
  internal sealed class ClaudeTurn
  {
    public bool Done;
    public bool IsError;
    public string Subtype;          // "success", "error_max_turns", ...
    public string Result;           // the result event's text
    public string Structured;       // structured_output as JSON text, when --json-schema was given
    public readonly StringBuilder Text = new StringBuilder();   // the assistant events' text, in order
    public EngineHooks Hooks;       // Brief GT: what the turn reports and asks while it runs
    public Action<string> Write;    // Brief GT: a line back to Claude Code, for the answers it waits for
    public int ToolCalls;
    public string Model;            // Brief GU: the model this turn ran on, from Claude Code's own init event
    /// <summary>The questions Claude Code is waiting on, by its request id.</summary>
    public readonly Dictionary<string, EngineAsk> Asks = new Dictionary<string, EngineAsk>(StringComparer.Ordinal);

    /// <summary>The answer's text: the result event's, else what the assistant events said.</summary>
    public string Answer => !string.IsNullOrEmpty(Result) ? Result : Text.ToString();
  }

  /// <summary>
  /// Brief FY (GH-free): the stream-json lines Dwight writes and reads. Measured by Brief FW: a user message is one line
  /// <c>{"type":"user","message":{"role":"user","content":"..."}}</c>; a turn ends at a <c>result</c> event; the <c>system/*</c> events
  /// (init, status, hooks) come with every message; only the model init names is kept (Brief GU).
  /// </summary>
  internal static class ClaudeStream
  {
    public static string UserLine(string text) =>
      new JsonObject
      {
        ["type"] = "user",
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = text ?? "" },
      }.ToJsonString();

    /// <summary>Brief GT: a user message with its images ahead of its words, as the Messages API takes them. No image: the plain shape.</summary>
    public static string UserLine(EngineMessage m)
    {
      if (m == null || m.Images.Count == 0) return UserLine(m?.Text);
      var content = new JsonArray();
      foreach (var i in m.Images)
        content.Add(new JsonObject
        {
          ["type"] = "image",
          ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = i.MediaType, ["data"] = i.Base64 },
        });
      content.Add(new JsonObject { ["type"] = "text", ["text"] = m.Text ?? "" });
      return new JsonObject { ["type"] = "user", ["message"] = new JsonObject { ["role"] = "user", ["content"] = content } }.ToJsonString();
    }

    /// <summary>Brief GT: end the running turn and keep the conversation. Measured on 2.1.355: a running command is ended, a waiting question
    /// is withdrawn, the turn ends in an error result, and the next message is answered.</summary>
    public static string InterruptLine() =>
      new JsonObject { ["type"] = "control_request", ["request_id"] = "dwight-stop-" + Guid.NewGuid().ToString("N"), ["request"] = new JsonObject { ["subtype"] = "interrupt" } }.ToJsonString();

    /// <summary>Fold one stdout line into the turn. A line that is not JSON, or an event this does not name, changes nothing.</summary>
    public static void Read(string line, ClaudeTurn turn)
    {
      if (turn == null || string.IsNullOrWhiteSpace(line)) return;
      JsonObject o = null;
      try { o = JsonNode.Parse(line) as JsonObject; } catch { return; }
      if (o == null) return;
      var type = Str(o["type"]);
      if (type == "assistant")
      {
        if (o["message"]?["content"] is JsonArray content)
          foreach (var block in content)
          {
            if (!(block is JsonObject b)) continue;
            var kind = Str(b["type"]);
            if (kind == "text") turn.Text.Append(Str(b["text"]));
            else if (kind == "tool_use") { turn.ToolCalls++; turn.Hooks?.Step(StepOf(Str(b["name"]), b["input"] as JsonObject)); }
          }
        return;
      }
      if (type == "system" && Str(o["subtype"]) == "init") { turn.Model = Str(o["model"]) ?? turn.Model; return; }
      if (type == "control_request") { OnControl(o, turn); return; }
      if (type == "control_cancel_request")
      {
        var gone = Str(o["request_id"]);
        if (gone != null && turn.Asks.TryGetValue(gone, out var ask)) { turn.Asks.Remove(gone); ask.Withdraw(); turn.Hooks?.Gone(ask.Id); }
        return;
      }
      if (type != "result") return;
      turn.Done = true;
      turn.Subtype = Str(o["subtype"]);
      try { turn.IsError = o["is_error"]?.GetValue<bool>() == true; } catch { }
      if (turn.Subtype != null && turn.Subtype != "success") turn.IsError = true;
      turn.Result = Str(o["result"]);
      var so = o["structured_output"];
      if (so != null) turn.Structured = so is JsonValue v && v.TryGetValue<string>(out var s) ? s : so.ToJsonString();
    }

    // ---- Brief GT: what Claude Code asks the person ------------------------------------------------------------------

    /// <summary>A tool call sorted for the status line and the turn's summary.</summary>
    internal static EngineStep StepOf(string reported, JsonObject input)
    {
      var name = ClaudeCodeArgs.ToolName(reported) ?? "";
      if (name != reported) return new EngineStep { Kind = EngineStepKind.Dwight, Tool = name };
      EngineStep S(EngineStepKind k, string key) => new EngineStep { Kind = k, Tool = name, Detail = key == null ? null : Str(input?[key]) };
      switch (name)
      {
        case "Bash": case "PowerShell": return S(EngineStepKind.Command, "command");
        case "Read": return S(EngineStepKind.Read, "file_path");
        case "Write": case "Edit": case "MultiEdit": return S(EngineStepKind.Edit, "file_path");
        case "NotebookEdit": return S(EngineStepKind.Edit, "notebook_path");
        case "Glob": case "Grep": return S(EngineStepKind.Search, "pattern");
        case "WebFetch": return S(EngineStepKind.Web, "url");
        case "WebSearch": return S(EngineStepKind.Web, "query");
        case "Skill": return S(EngineStepKind.Skill, "skill");
        case "Task": case "Agent": return S(EngineStepKind.Agent, "description");
      }
      if (name.StartsWith("mcp__", StringComparison.Ordinal)) return new EngineStep { Kind = EngineStepKind.Mcp, Tool = McpServerOf(name) };
      return new EngineStep { Kind = EngineStepKind.Other, Tool = name };
    }

    private static string McpServerOf(string name)
    {
      var rest = name.Substring(5);
      var i = rest.IndexOf("__", StringComparison.Ordinal);
      return i > 0 ? rest.Substring(0, i) : rest;
    }

    private static void OnControl(JsonObject o, ClaudeTurn turn)
    {
      var id = Str(o["request_id"]);
      if (string.IsNullOrEmpty(id) || turn.Write == null) return;
      var req = o["request"] as JsonObject;
      var sub = Str(req?["subtype"]);
      var ask = sub == "can_use_tool" ? PermissionAsk(id, req, turn.Write) : sub == "elicitation" ? ElicitationAsk(id, req, turn.Write) : null;
      if (ask == null)
      {
        turn.Write(new JsonObject { ["type"] = "control_response", ["response"] = new JsonObject { ["subtype"] = "error", ["request_id"] = id, ["error"] = "Dwight does not handle " + (sub ?? "this request") } }.ToJsonString());
        return;
      }
      // With nobody to ask, the answer is no: a question is never left hanging and never passed as a yes.
      if (turn.Hooks?.OnAsk == null) { ask.Answer(new EngineReply()); return; }
      turn.Asks[id] = ask;
      try { turn.Hooks.OnAsk(ask); } catch { ask.Answer(new EngineReply()); }
    }

    private static string Respond(string id, JsonObject response) =>
      new JsonObject { ["type"] = "control_response", ["response"] = new JsonObject { ["subtype"] = "success", ["request_id"] = id, ["response"] = response } }.ToJsonString();

    private static JsonObject DeepCopy(JsonNode n) => n == null ? new JsonObject() : JsonNode.Parse(n.ToJsonString()) as JsonObject ?? new JsonObject();

    private static EngineAsk PermissionAsk(string id, JsonObject req, Action<string> write)
    {
      var tool = Str(req["tool_name"]) ?? "a tool";
      var input = DeepCopy(req["input"]);
      if (tool == "AskUserQuestion") return QuestionAsk(id, input, write);

      var lasting = Lasting(req["permission_suggestions"] as JsonArray, out var label);
      var step = StepOf(tool, input);
      var ask = new EngineAsk(id, EngineAskKind.Permission, r =>
      {
        if (!r.Allows) { write(Respond(id, new JsonObject { ["behavior"] = "deny", ["message"] = "The person said no to this in Dwight. Do not try it another way; carry on without it or ask them." })); return; }
        var ok = new JsonObject { ["behavior"] = "allow", ["updatedInput"] = DeepCopy(input) };
        if (r.Choice == EngineReply.Chat && lasting != null) ok["updatedPermissions"] = JsonNode.Parse(lasting.ToJsonString());
        write(Respond(id, ok));
      })
      {
        Title = "Claude Code wants to " + Wants(step, tool),
        Detail = DetailOf(tool, input),
        Reason = Str(req["decision_reason"]),
        ChatLabel = label,
        ReadsFile = tool == "Read" ? Str(input["file_path"]) : null,
      };
      return ask;
    }

    private static string Wants(EngineStep s, string tool)
    {
      if (tool == "ExitPlanMode") return "start on this plan";
      switch (s.Kind)
      {
        case EngineStepKind.Command: return "run a command";
        case EngineStepKind.Read: return "read a file";
        case EngineStepKind.Edit: return tool == "Write" ? "write a file" : "edit a file";
        case EngineStepKind.Search: return "search your files";
        case EngineStepKind.Web: return tool == "WebSearch" ? "search the web" : "open a web page";
        case EngineStepKind.Mcp: return "use " + s.Tool;
        case EngineStepKind.Skill: return "use a skill";
        default: return "use " + tool;
      }
    }

    /// <summary>The whole of what is asked, so a yes is to something read: the command, the file with what goes in it, the address, else
    /// the tool's input as it is.</summary>
    internal static string DetailOf(string tool, JsonObject input)
    {
      switch (tool)
      {
        case "Bash": case "PowerShell": return Str(input["command"]);
        case "Read": return Str(input["file_path"]);
        case "WebSearch": return Str(input["query"]);
        case "WebFetch": return Str(input["url"]);
        case "ExitPlanMode": return Str(input["plan"]) ?? "";
        case "Write": return Str(input["file_path"]) + "\n\n" + Str(input["content"]);
        case "Edit": return Str(input["file_path"]) + "\n\n- " + Lines(Str(input["old_string"]), "- ") + "\n+ " + Lines(Str(input["new_string"]), "+ ");
        default: return ClaudeCodeArgs.ToolName(tool) + "\n" + input.ToJsonString(Pretty);
      }
    }

    private static readonly System.Text.Json.JsonSerializerOptions Pretty = new System.Text.Json.JsonSerializerOptions
    { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static string Lines(string s, string mark) => (s ?? "").Replace("\r\n", "\n").Replace("\n", "\n" + mark);

    /// <summary>
    /// The lasting answer Claude Code suggests, kept to this conversation: its rules for this very tool call when it has some, else the edit
    /// mode it offers for a file change. Its "always" writes a settings file into the working folder; Dwight's does not write any.
    /// Never both: a yes to one command must not switch on every edit.
    /// </summary>
    internal static JsonArray Lasting(JsonArray suggestions, out string label)
    {
      label = null;
      if (suggestions == null) return null;
      var all = suggestions.OfType<JsonObject>().ToList();
      var rules = all.Where(s => Str(s["type"]) == "addRules" && Str(s["behavior"]) == "allow").ToList();
      var use = rules.Count > 0 ? rules : all.Where(s => Str(s["type"]) == "setMode" && Str(s["mode"]) == "acceptEdits").ToList();
      if (use.Count == 0) return null;
      label = rules.Count > 0 ? "Allow for this chat" : "Allow edits for this chat";
      var kept = new JsonArray();
      foreach (var s in use) { var c = DeepCopy(s); c["destination"] = "session"; kept.Add(c); }
      return kept;
    }

    private static EngineAsk QuestionAsk(string id, JsonObject input, Action<string> write)
    {
      var ask = new EngineAsk(id, EngineAskKind.Question, r =>
      {
        if (!r.Allows) { write(Respond(id, new JsonObject { ["behavior"] = "deny", ["message"] = "The person skipped the question. Use your judgment and say what you assumed." })); return; }
        var updated = DeepCopy(input);
        var answers = new JsonObject();
        foreach (var kv in r.Answers) answers[kv.Key] = string.Join(", ", kv.Value);
        updated["answers"] = answers;
        write(Respond(id, new JsonObject { ["behavior"] = "allow", ["updatedInput"] = updated }));
      }) { Title = "Claude Code asks" };
      foreach (var q in (input["questions"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
      {
        var text = Str(q["question"]) ?? "";
        var eq = new EngineQuestion { Id = text, Header = Str(q["header"]), Text = text, Multi = Bool(q["multiSelect"]) };   // Claude Code keys an answer by the question's words
        foreach (var opt in (q["options"] as JsonArray ?? new JsonArray()).OfType<JsonObject>())
          eq.Options.Add(new EngineOption { Label = Str(opt["label"]), Description = Str(opt["description"]) });
        ask.Questions.Add(eq);
      }
      return ask;
    }

    private static EngineAsk ElicitationAsk(string id, JsonObject req, Action<string> write) =>
      Elicitation(id, "Claude Code", Str(req["mcp_server_name"]), Str(req["message"]), Str(req["url"]), req["requested_schema"] as JsonObject,
                  (r, content) => write(Respond(id, r.Allows ? new JsonObject { ["action"] = "accept", ["content"] = content } : new JsonObject { ["action"] = "decline" })));

    /// <summary>One of the person's own MCP servers asks them something: a link to open, or a form as questions. Both engines carry the same
    /// MCP shape. The content handed to <paramref name="reply"/> has each answer in its field's own type.</summary>
    internal static EngineAsk Elicitation(string id, string engine, string server, string message, string url, JsonObject schema, Action<EngineReply, JsonObject> reply)
    {
      var props = schema?["properties"] as JsonObject;
      var kind = !string.IsNullOrEmpty(url) ? EngineAskKind.Link : props != null && props.Count > 0 ? EngineAskKind.Question : EngineAskKind.Permission;
      var ask = new EngineAsk(id, kind, r => reply(r, Content(props, r)))
      {
        Title = (string.IsNullOrEmpty(server) ? engine : server + ", through " + engine + ",") + " asks",
        Detail = message,
        Url = url,
      };
      if (kind != EngineAskKind.Question) return ask;
      foreach (var p in props)
      {
        var o = p.Value as JsonObject ?? new JsonObject();
        var q = new EngineQuestion { Id = p.Key, Header = Str(o["title"]) ?? p.Key, Text = Str(o["description"]) ?? Str(o["title"]) ?? p.Key, Multi = Str(o["type"]) == "array" };
        foreach (var v in ((o["enum"] ?? o["items"]?["enum"]) as JsonArray ?? new JsonArray())) if (Str(v) != null) q.Options.Add(new EngineOption { Label = Str(v) });
        if (Str(o["type"]) == "boolean") { q.Options.Add(new EngineOption { Label = "Yes" }); q.Options.Add(new EngineOption { Label = "No" }); }
        q.Free = q.Options.Count == 0;
        ask.Questions.Add(q);
      }
      return ask;
    }

    private static JsonObject Content(JsonObject props, EngineReply r)
    {
      var c = new JsonObject();
      if (props == null) return c;
      foreach (var p in props)
      {
        if (!r.Answers.TryGetValue(p.Key, out var v) || v.Count == 0) continue;
        var type = Str((p.Value as JsonObject)?["type"]);
        if (type == "array") { var a = new JsonArray(); foreach (var x in v) a.Add(x); c[p.Key] = a; }
        else if (type == "boolean") c[p.Key] = v[0] == "Yes";
        else if (type == "integer" && long.TryParse(v[0], out var n)) c[p.Key] = n;
        else if (type == "number" && double.TryParse(v[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) c[p.Key] = d;
        else c[p.Key] = v[0];
      }
      return c;
    }

    private static bool Bool(JsonNode n) { try { return n is JsonValue v && v.TryGetValue<bool>(out var b) && b; } catch { return false; } }

    /// <summary>The sentence an error turn shows. A sign-in failure says how to fix it; anything else carries Claude Code's own words.</summary>
    public static string ErrorSentence(ClaudeTurn turn)
    {
      var said = (turn?.Answer ?? "").Trim();
      var lower = said.ToLowerInvariant();
      if (lower.Contains("/login") || lower.Contains("not logged in") || lower.Contains("log in") || lower.Contains("authentication") || lower.Contains("oauth"))
        return ClaudeAuth.SignedOutSentence;
      if (said.Length == 0) return "Claude Code ended the turn without an answer" + (string.IsNullOrEmpty(turn?.Subtype) ? "." : " (" + turn.Subtype + ").");
      if (said.Length > 400) said = said.Substring(0, 400) + "…";
      return "Claude Code said: " + said;
    }

    internal static string Str(JsonNode n)
    {
      try { return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null; } catch { return null; }
    }
  }
}
