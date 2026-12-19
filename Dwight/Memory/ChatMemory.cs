using System;

namespace Dwight.Memory
{
  /// <summary>The memory a chat runs with (Brief GP): its project (null for none) and whether it is a chat without memory.</summary>
  internal sealed class ChatMemoryScope
  {
    public string ProjectId { get; set; }
    public string ProjectName { get; set; }
    public bool Incognito { get; set; }
  }

  /// <summary>
  /// THE CHAT'S MEMORY SCOPE (phase 15, Brief GP). A Dwight chat turn runs inside one scope, entered when the turn starts and left when it
  /// ends, so dw_memory reads and writes the chat's own project (or none, or nothing at all in a chat without memory) rather than the
  /// file's last-used project. Dwight runs one chat turn at a time, so one scope is held. An outside agent's dw_memory call made while a
  /// Dwight turn runs reads the same scope; outside a turn it gets the file's project, as GO built it. GH-free.
  /// </summary>
  internal static class ChatMemory
  {
    public const string IncognitoRefusal =
      "This chat is without memory: the person opened it with \"New chat without memory\", so nothing is read or saved. Answer from the chat itself.";

    private static readonly object Gate = new object();
    private static ChatMemoryScope _current;

    /// <summary>The scope of the turn running now, or null outside a turn.</summary>
    public static ChatMemoryScope Current { get { lock (Gate) return _current; } }

    public static IDisposable Enter(ChatMemoryScope scope)
    {
      lock (Gate) _current = scope;
      return new Exit(scope);
    }

    private sealed class Exit : IDisposable
    {
      private readonly ChatMemoryScope _mine;
      public Exit(ChatMemoryScope mine) { _mine = mine; }
      public void Dispose() { lock (Gate) if (ReferenceEquals(_current, _mine)) _current = null; }
    }
  }
}
