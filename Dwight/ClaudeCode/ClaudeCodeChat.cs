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
      public readonly object Turn = new object();   // one turn at a time: after a Stop the old turn may take a moment to end
    }

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, Entry> Threads = new Dictionary<string, Entry>(StringComparer.Ordinal);

    /// <summary>How a conversation is started; <see cref="ClaudeCodePool.Start"/> in the plugin, a fake in tests.</summary>
    public static Func<IReadOnlyList<string>, IClaudeProcess> Start => ClaudeCodePool.Start;

    /// <summary>Brief GT: how a chat is started, in the working folder it is given; <see cref="Start"/> when the plugin has not set one.</summary>
    public static Func<IReadOnlyList<string>, string, IClaudeProcess> StartIn;

    /// <summary>The words a turn's facts are introduced with, so the model reads them as Dwight's, not the person's.</summary>
    public const string FactsHeading = "Dwight's facts at this turn (stated by the plugin, not typed by the person):";
    public const string PersonHeading = "The person says:";

    /// <summary>
    /// The message one turn sends. A conversation that already holds the thread sends only what the person added since; a new one gets
    /// the earlier exchange first, so a restarted Rhino or a changed model picks up where the chat was. The turn's facts lead either way.
    /// Brief GT: the images of the messages it carries go with it, which until 1.1.0 they did not.
    /// </summary>
    public static EngineMessage Compose(List<LlmMessage> history, int consumed, bool fresh, string facts)
    {
      history = history ?? new List<LlmMessage>();
      var m = new EngineMessage();
      var sb = new StringBuilder();
      if (!string.IsNullOrWhiteSpace(facts)) sb.Append(FactsHeading).Append("\n").Append(facts.Trim()).Append("\n\n");
      if (fresh && history.Count > 1)
      {
        sb.Append("The conversation so far, for context:\n\n");
        for (var i = 0; i < history.Count - 1; i++)
        {
          sb.Append(history[i].Role == LlmRole.User ? "Person:\n" : "You (Dwight):\n");
          TakeImages(history[i], m, sb);
          sb.Append(ClaudeCodeProvider.TextOfMessage(history[i])).Append("\n\n");
        }
        sb.Append(PersonHeading).Append("\n");
        TakeImages(history[history.Count - 1], m, sb);
        sb.Append(ClaudeCodeProvider.TextOfMessage(history[history.Count - 1]));
      }
      else
      {
        var from = fresh ? 0 : consumed;
        sb.Append(PersonHeading).Append("\n");
        for (var i = Math.Max(0, from); i < history.Count; i++)
          if (history[i].Role == LlmRole.User) TakeImages(history[i], m, sb);
        sb.Append(ClaudeCodeProvider.Later(history, from));
      }
      m.Text = sb.ToString().TrimEnd();
      return m;
    }

    /// <summary>A message's images onto the turn, each named in its own place, because they all go ahead of the text.</summary>
    private static void TakeImages(LlmMessage from, EngineMessage to, StringBuilder text)
    {
      if (from?.Blocks == null) return;
      foreach (var b in from.Blocks)
        if (b != null && b.Kind == LlmBlock.ImageKind && !string.IsNullOrEmpty(b.Base64))
        {
          to.Images.Add(b);
          text.Append("(Attached image ").Append(to.Images.Count).Append(")\n");
        }
    }

    /// <summary>The text of <see cref="Compose"/>.</summary>
    public static string Message(List<LlmMessage> history, int consumed, bool fresh, string facts) => Compose(history, consumed, fresh, facts).Text;

    /// <summary>
    /// Brief GT: a slash command ("/my-skill", "/plugin:command args") is Claude Code's own only when the message starts with it, so it goes
    /// as the person typed it, with nothing ahead. Null when the newest message is not one.
    /// </summary>
    public static string SlashCommand(List<LlmMessage> history)
    {
      var last = history != null && history.Count > 0 ? history[history.Count - 1] : null;
      if (last == null || last.Role != LlmRole.User) return null;
      var text = ClaudeCodeProvider.TextOfMessage(last).Trim();
      return System.Text.RegularExpressions.Regex.IsMatch(text, @"^/[A-Za-z][\w-]*(:[\w-]+)*(\s|$)") ? text : null;
    }

    /// <summary>
    /// Run one turn of a thread's conversation and return Claude Code's reply, reporting each tool and each question through
    /// <paramref name="hooks"/>. Throws <see cref="OperationCanceledException"/> on a Stop, which keeps the conversation when Claude Code
    /// ends the turn in time, and <see cref="LlmException"/> when Claude Code fails.
    /// </summary>
    public static ClaudeTurn Ask(string threadKey, string model, string system, string mcpConfigJson, List<LlmMessage> history, string facts,
                                 EngineHooks hooks, CancellationToken cancel, string folder = null, bool folderTrusted = false)
    {
      var args = ClaudeCodeArgs.Chat(model, system, mcpConfigJson, folderTrusted);
      var key = ClaudeCodePool.KeyOf(ClaudeCodeArgs.Chat(model, null, mcpConfigJson, folderTrusted)) + "\u0001" + (folder ?? "");
      Entry running;
      lock (Gate) Threads.TryGetValue(threadKey ?? "", out running);
      lock (running?.Turn ?? new object())
      {
        cancel.ThrowIfCancellationRequested();
        Entry e;
        bool fresh;
        lock (Gate)
        {
          Threads.TryGetValue(threadKey ?? "", out e);
          fresh = e == null || e.Session == null || !e.Session.Alive || e.Key != key;
          if (fresh)
          {
            try { e?.Session?.Dispose(); } catch { }
            var start = StartIn ?? (Start == null ? null : (Func<IReadOnlyList<string>, string, IClaudeProcess>)((a, _) => Start(a)));
            if (start == null) throw new LlmException(ClaudeAuth.MissingSentence);
            e = new Entry { Session = new ClaudeCodeSession(ClaudeCodePool.KeyOf(args), start(args, folder)), Key = key };
            Threads[threadKey ?? ""] = e;
          }
        }
        var message = Compose(history, e.Consumed, fresh, facts);
        var slash = message.Images.Count == 0 ? SlashCommand(history) : null;
        if (fresh && system != null && system.Length > ClaudeCodeArgs.MaxArgChars)
          message.Text = "<instructions>\n" + system + "\n</instructions>\n\n" + message.Text;   // too long for an argument: it rides the first message
        // A new conversation still needs what it is told first, so there the rest follows the command.
        if (slash != null) message.Text = fresh ? slash + "\n\n(Context from Dwight, not part of the command:)\n\n" + message.Text : slash;
        // What is sent is held by the conversation from here, also when the turn is stopped before its reply.
        e.Consumed = history?.Count ?? 0;
        var turn = e.Session.Ask(message, cancel, hooks, keepOnStop: true);
        e.Consumed = (history?.Count ?? 0) + 1;
        if (string.IsNullOrEmpty(model) && !string.IsNullOrEmpty(turn.Model)) ClaudeCodeProvider.RanOnDefault?.Invoke(turn.Model);
        if (turn.IsError) throw new LlmException(ClaudeStream.ErrorSentence(turn));
        return turn;
      }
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
