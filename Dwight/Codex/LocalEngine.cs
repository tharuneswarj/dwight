using Dwight.ClaudeCode;
using Dwight.Llm;
using Dwight.Models;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS: the seam the verbs read. On Run on: Claude Code or Codex nothing is billed to the user's key, the run line names the engine,
  /// and readiness is the engine's own; on API key this is off and everything is as it was.
  /// </summary>
  internal static class LocalEngine
  {
    public static bool On => ClaudeCodeMode.On || CodexMode.On;
    public static string Name => CodexMode.On ? "Codex" : "Claude Code";
    public static ILlmProvider Provider(ModelInfo resolved) => CodexMode.On ? CodexMode.Provider() : ClaudeCodeMode.Provider(resolved);
    public static string RunMeta(ModelInfo resolved) => CodexMode.On ? CodexMode.RunMeta() : ClaudeCodeMode.RunMeta(resolved);
    public static string CostText => CodexMode.On ? CodexMode.CostText : ClaudeCodeMode.CostText;
    public static bool LooksReady(out string sentence) => CodexMode.On ? CodexMode.LooksReady(out sentence) : ClaudeCodeMode.LooksReady(out sentence);
  }
}
