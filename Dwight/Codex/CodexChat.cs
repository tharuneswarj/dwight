using System;
using System.Collections.Generic;
using System.Threading;
using Dwight.ClaudeCode;
using Dwight.Llm;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS (GH-free): the Build chat on Run on: Codex, one Codex thread per chat thread on the shared app-server. Codex runs the loop and
  /// calls Dwight's direct tools through the private chat endpoint (<see cref="CodexProtocol.ChatServer"/>). A thread is started again,
  /// with the transcript first, when the process restarted or the model, endpoint or system text changed. The message shape is Claude
  /// Code's (<see cref="ClaudeCodeChat.Compose"/>), so both engines see a turn the same way.
  /// </summary>
  internal static class CodexChat
  {
    private sealed class Entry
    {
      public CodexHost Host;
      public string ThreadId;
      public string Key;
      public int Consumed;
    }

    private static readonly object Gate = new object();
    private static readonly Dictionary<string, Entry> Threads = new Dictionary<string, Entry>(StringComparer.Ordinal);

    public static CodexTurn Ask(string threadKey, string model, string cwd, string system, string mcpUrl, string mcpToken,
                                List<LlmMessage> history, string facts, EngineHooks hooks, CancellationToken cancel,
                                Func<CancellationToken, CodexHost> host = null)
    {
      var h = (host ?? (c => CodexHub.Get(c)))(cancel);
      var key = (model ?? "") + "|" + (mcpUrl ?? "") + "|" + (mcpToken ?? "").GetHashCode() + "|" + (system ?? "").GetHashCode() + "|" + (cwd ?? "");
      Entry e;
      lock (Gate) Threads.TryGetValue(threadKey ?? "", out e);
      var fresh = e == null || !ReferenceEquals(e.Host, h) || !h.Alive || e.Key != key;
      if (fresh)
      {
        e = new Entry { Host = h, Key = key, ThreadId = h.StartChatThread(model, cwd, system, mcpUrl, mcpToken, cancel) };
        lock (Gate) Threads[threadKey ?? ""] = e;
      }
      var message = ClaudeCodeChat.Compose(history, e.Consumed, fresh, facts);
      e.Consumed = history?.Count ?? 0;   // held by the thread from here, also when the turn is stopped before its reply
      var turn = h.Ask(e.ThreadId, message, hooks, cancel);
      e.Consumed = (history?.Count ?? 0) + 1;
      if (turn.IsError) throw new LlmException(CodexProtocol.ErrorSentence(turn.Error));
      return turn;
    }

    /// <summary>Forget one chat thread's Codex thread (the chat was cleared). The ephemeral thread ends with the process.</summary>
    public static void End(string threadKey) { lock (Gate) Threads.Remove(threadKey ?? ""); }

    /// <summary>Forget every thread (the process was shut down).</summary>
    public static void Forget() { lock (Gate) Threads.Clear(); }

    public static int Count { get { lock (Gate) return Threads.Count; } }
  }
}
