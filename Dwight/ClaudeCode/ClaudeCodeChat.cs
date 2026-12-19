using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using Dwight.Llm;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief GR (GH-free): the Build chat's conversations on the user's own Claude Code, one per chat thread. Claude Code runs the loop and
  /// calls Dwight's direct tools through the private chat endpoint; this holds each thread's process, decides what each message carries,
  /// and starts a fresh conversation (with the transcript first) when the old one has ended or its model or endpoint changed.
  /// </summary>
  internal static class ClaudeCodeChat
  {
    private sealed class Entry
    {
      public ClaudeCodeSession Session;
      public string Key;        // the argument list it was started with, minus the system text, which only a new start can change
      public int Consumed;      // how many of the thread's messages the conversation already holds, its own replies included
    }

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, Entry> Threads = new Dictionary<string, Entry>(StringComparer.Ordinal);

    /// <summary>How a conversation is started; <see cref="ClaudeCodePool.Start"/> in the plugin, a fake in tests.</summary>
    public static Func<IReadOnlyList<string>, IClaudeProcess> Start => ClaudeCodePool.Start;

    /// <summary>The words a turn's facts are introduced with, so the model reads them as Dwight's, not the person's.</summary>
    public const string FactsHeading = "Dwight's facts at this turn (stated by the plugin, not typed by the person):";
    public const string PersonHeading = "The person says:";

    /// <summary>
    /// The message one turn sends. A conversation that already holds the thread sends only what the person added since; a new one gets
    /// the earlier exchange first, so a restarted Rhino or a changed model picks up where the chat was. The turn's facts lead either way.
    /// </summary>
    public static string Message(List<LlmMessage> history, int consumed, bool fresh, string facts)
    {
      history = history ?? new List<LlmMessage>();
      var sb = new StringBuilder();
      if (!string.IsNullOrWhiteSpace(facts)) sb.Append(FactsHeading).Append("\n").Append(facts.Trim()).Append("\n\n");
      if (fresh && history.Count > 1)
      {
        sb.Append("The conversation so far, for context:\n\n");
        for (var i = 0; i < history.Count - 1; i++)
          sb.Append(history[i].Role == LlmRole.User ? "Person:\n" : "You (Dwight):\n").Append(ClaudeCodeProvider.TextOfMessage(history[i])).Append("\n\n");
        sb.Append(PersonHeading).Append("\n").Append(ClaudeCodeProvider.TextOfMessage(history[history.Count - 1]));
      }
      else
      {
        var added = ClaudeCodeProvider.Later(history, fresh ? 0 : consumed);
        sb.Append(PersonHeading).Append("\n").Append(added);
      }
      return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// Run one turn of a thread's conversation and return Claude Code's reply. <paramref name="onTool"/> hears each tool as it is called,
    /// by Dwight's name. Throws <see cref="OperationCanceledException"/> on a Stop and <see cref="LlmException"/> when Claude Code fails.
    /// </summary>
    public static ClaudeTurn Ask(string threadKey, string model, string system, string mcpConfigJson, List<LlmMessage> history, string facts,
                                 Action<string> onTool, CancellationToken cancel)
    {
      var args = ClaudeCodeArgs.Chat(model, system, mcpConfigJson);
      var key = ClaudeCodeArgs.Chat(model, null, mcpConfigJson);
      Entry e;
      bool fresh;
      lock (Gate)
      {
        Threads.TryGetValue(threadKey ?? "", out e);
        fresh = e == null || e.Session == null || !e.Session.Alive || e.Key != ClaudeCodePool.KeyOf(key);
        if (fresh)
        {
          try { e?.Session?.Dispose(); } catch { }
          var start = Start ?? throw new LlmException(ClaudeAuth.MissingSentence);
          e = new Entry { Session = new ClaudeCodeSession(ClaudeCodePool.KeyOf(args), start(args)), Key = ClaudeCodePool.KeyOf(key) };
          Threads[threadKey ?? ""] = e;
        }
      }
      var text = Message(history, e.Consumed, fresh, facts);
      if (fresh && system != null && system.Length > ClaudeCodeArgs.MaxArgChars)
        text = "<instructions>\n" + system + "\n</instructions>\n\n" + text;   // too long for an argument: it rides the first message
      var turn = e.Session.Ask(text, cancel, name => { try { onTool?.Invoke(ClaudeCodeArgs.ToolName(name)); } catch { } });
      e.Consumed = (history?.Count ?? 0) + 1;
      if (turn.IsError) throw new LlmException(ClaudeStream.ErrorSentence(turn));
      return turn;
    }

    /// <summary>End one thread's conversation (the chat was cleared or closed).</summary>
    public static void End(string threadKey)
    {
      lock (Gate)
      {
        if (Threads.TryGetValue(threadKey ?? "", out var e)) { try { e.Session?.Dispose(); } catch { } Threads.Remove(threadKey ?? ""); }
      }
    }

    /// <summary>End every conversation (Rhino closes, or Run on goes back to API key).</summary>
    public static void Shutdown()
    {
      lock (Gate)
      {
        foreach (var e in Threads.Values) { try { e.Session?.Dispose(); } catch { } }
        Threads.Clear();
      }
    }

    public static int Count { get { lock (Gate) return Threads.Count; } }
  }
}
