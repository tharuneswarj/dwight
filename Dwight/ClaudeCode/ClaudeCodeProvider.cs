using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Dwight.Llm;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief FY part 4: the verbs' provider in Claude Code mode (ADR-110). One instance is one request's conversation: the first
  /// <see cref="Send"/> takes a fresh stream-json conversation from <see cref="ClaudeCodePool"/> with the request's system text and schema
  /// as arguments; a later Send on the same instance (the structured repair turn, which echoes the reply and adds one user message) sends
  /// only the new user text into that same conversation, whose history already holds the reply. The answer is
  /// <c>structured_output</c> when a schema was given, else the reply's text, so <see cref="StructuredOutput"/>'s validate and one repair
  /// stand unchanged. No usage is reported and no ledger line is written: the run is on the user's own Claude plan (ADR-110 point 5).
  /// </summary>
  internal sealed class ClaudeCodeProvider : ILlmProvider
  {
    private readonly Func<IReadOnlyList<string>, ClaudeCodeSession> _take;
    private ClaudeCodeSession _session;
    private int _consumed;   // how many of the request's messages the conversation already holds, the reply included

    public ClaudeCodeProvider(string modelId, Func<IReadOnlyList<string>, ClaudeCodeSession> take = null)
    {
      ModelId = modelId ?? "";
      _take = take ?? ClaudeCodePool.Take;
    }

    /// <summary>The model picked in Settings, or empty for Claude Code's own default.</summary>
    public string ModelId { get; }
    /// <summary>Told the model a run without a pick ran on, so the run line can name it.</summary>
    public static Action<string> RanOnDefault;

    /// <summary>Claude Code holds the reply to the schema itself (<c>--json-schema</c>, measured present by Brief FW step 4).</summary>
    public ProviderCapability Capability => ProviderCapability.StrictSchema;

    /// <summary>The structured answer arrives as JSON with no tool to call, so a repair asks for the corrected object as the reply.</summary>
    public bool StructuredArrivesAsText => true;

    // net48 has no default interface members, so these three are stated here with the values the net7 build already took
    // from the interface's defaults: Claude Code runs with no tools, so nothing is forced and nothing thinks while forced, and
    // the driver may shape earlier history freely because this provider sends only the messages its conversation lacks.
    public bool SendsForcedTool => false;
    public bool ThinksWhileForced => false;
    public bool KeepsHistoryAppendOnly => false;

    public LlmResponse Send(LlmRequest request, CancellationToken cancel = default)
    {
      if (request == null) throw new ArgumentNullException(nameof(request));
      cancel.ThrowIfCancellationRequested();
      string text;
      if (_session == null || !_session.Alive)
      {
        var system = request.System ?? "";
        var schema = request.StructuredSchemaJson;
        var args = ClaudeCodeArgs.Conversation(ModelId, system, schema);
        text = FirstMessage(request, system.Length > ClaudeCodeArgs.MaxArgChars ? system : null,
                            schema != null && schema.Length > ClaudeCodeArgs.MaxArgChars ? schema : null);
        _session?.Dispose();
        _session = _take(args);
      }
      else
      {
        text = Later(request.Messages, _consumed);
      }

      var turn = _session.Ask(text, cancel);
      _consumed = (request.Messages?.Count ?? 0) + 1;
      if (ModelId.Length == 0 && !string.IsNullOrEmpty(turn.Model)) RanOnDefault?.Invoke(turn.Model);
      if (turn.IsError) throw new LlmException(ClaudeStream.ErrorSentence(turn));

      var answer = turn.Answer ?? "";
      return new LlmResponse
      {
        StopReason = "end_turn",
        Blocks = new List<LlmBlock> { LlmBlock.TextBlock(answer) },
        StructuredJson = string.IsNullOrEmpty(request.StructuredSchemaJson) ? null : turn.Structured,
        Usage = new LlmUsage(),
      };
    }

    /// <summary>The first message: the request's conversation as text, with any system text or schema too long for an argument ahead of it.</summary>
    internal static string FirstMessage(LlmRequest request, string longSystem, string longSchema)
    {
      var sb = new StringBuilder();
      if (!string.IsNullOrEmpty(longSystem)) sb.Append("<instructions>\n").Append(longSystem).Append("\n</instructions>\n\n");
      var msgs = request.Messages ?? new List<LlmMessage>();
      if (msgs.Count == 1) sb.Append(TextOf(msgs[0]));
      else
        foreach (var m in msgs)
          sb.Append(m.Role == LlmRole.User ? "User:\n" : "Assistant:\n").Append(TextOf(m)).Append("\n\n");
      if (!string.IsNullOrEmpty(longSchema))
        sb.Append("\n\nAnswer with one JSON object, and nothing else, that matches this JSON Schema:\n").Append(longSchema);
      return sb.ToString().TrimEnd();
    }

    /// <summary>A later message: the user text added since the conversation last answered (the echoed reply is already in its history).</summary>
    internal static string Later(List<LlmMessage> messages, int consumed)
    {
      var added = (messages ?? new List<LlmMessage>()).Skip(Math.Max(0, consumed)).Where(m => m.Role == LlmRole.User).Select(TextOf).ToList();
      return string.Join("\n\n", added);
    }

    /// <summary>Brief GR: a message's text, as the chat's transcript carries it.</summary>
    internal static string TextOfMessage(LlmMessage m) => TextOf(m);

    private static string TextOf(LlmMessage m)
    {
      if (m?.Blocks == null) return "";
      var parts = m.Blocks.Where(b => b != null && (b.Kind == "text" || b.Kind == "tool_result") && !string.IsNullOrEmpty(b.Text)).Select(b => b.Text);
      return string.Join("\n", parts);
    }
  }
}
