using System;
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
    public Action<string> OnTool;   // Brief GR: each tool the conversation calls, by Claude Code's name, as it is called
    public int ToolCalls;

    /// <summary>The answer's text: the result event's, else what the assistant events said.</summary>
    public string Answer => !string.IsNullOrEmpty(Result) ? Result : Text.ToString();
  }

  /// <summary>
  /// Brief FY (GH-free): the stream-json lines Dwight writes and reads. Measured by Brief FW: a user message is one line
  /// <c>{"type":"user","message":{"role":"user","content":"..."}}</c>; a turn ends at a <c>result</c> event; the <c>system/*</c> events
  /// (init, status, hooks) come with every message and are ignored here.
  /// </summary>
  internal static class ClaudeStream
  {
    public static string UserLine(string text) =>
      new JsonObject
      {
        ["type"] = "user",
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = text ?? "" },
      }.ToJsonString();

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
            else if (kind == "tool_use") { turn.ToolCalls++; try { turn.OnTool?.Invoke(Str(b["name"])); } catch { } }
          }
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

    private static string Str(JsonNode n)
    {
      try { return n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null; } catch { return null; }
    }
  }
}
