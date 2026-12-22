using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Dwight.ClaudeCode;
using Dwight.Llm;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS: the seam the verbs read. On Run on: Claude Code or Codex nothing is billed to the user's key, the run line names the engine,
  /// and readiness is the engine's own; on API key this is off and everything is as it was.
  /// Brief GU: the model is the engine's own too: one it offers, picked in Settings or for one chat, or its default. The catalogue and the
  /// profile are the API key's.
  /// </summary>
  internal static class LocalEngine
  {
    public static bool On => ClaudeCodeMode.On || CodexMode.On;
    public static string Name => CodexMode.On ? "Codex" : "Claude Code";
    public static ILlmProvider Provider() => CodexMode.On ? CodexMode.Provider() : ClaudeCodeMode.Provider();
    public static string RunMeta() => CodexMode.On ? CodexMode.RunMeta() : ClaudeCodeMode.RunMeta();
    public static string CostText => CodexMode.On ? CodexMode.CostText : ClaudeCodeMode.CostText;
    public static bool LooksReady(out string sentence) => CodexMode.On ? CodexMode.LooksReady(out sentence) : ClaudeCodeMode.LooksReady(out sentence);

    /// <summary>The engine's word in a chat's stored pick (<see cref="EngineModels.Stored"/>).</summary>
    public static string Id => CodexMode.On ? ClaudeCodeMode.CodexEngine : ClaudeCodeMode.ClaudeCodeEngine;
    public static string Setting => CodexMode.On ? CodexMode.Setting : ClaudeCodeMode.Setting;
    public static IReadOnlyList<EngineModel> Models => CodexMode.On ? CodexMode.Models : ClaudeCodeMode.Models;
    public static string ModelName(string id) => CodexMode.On ? CodexMode.ModelName(id) : ClaudeCodeMode.ModelName(id);

    /// <summary>Raised when what a chat's foot line shows may have changed: the app listed its models, or Settings changed Run on or a model.</summary>
    public static event Action Changed;
    public static void RaiseChanged() { try { Changed?.Invoke(); } catch { } }

    private static DateTime _askedUtc;

    /// <summary>For a chat with no list yet: ask the app for its models in the background, at most once a minute.</summary>
    public static void AskModelsOnce()
    {
      if (!On || Models.Count > 0 || DateTime.UtcNow - _askedUtc < TimeSpan.FromMinutes(1)) return;
      _askedUtc = DateTime.UtcNow;
      if (CodexMode.On) CodexMode.CheckAsync().ContinueWith(_ => RaiseChanged(), TaskScheduler.Default);
      else { ClaudeCodeMode.EnsureWired(); ClaudeCodeMode.AskModels(); }
    }

    /// <summary>The model id a chat asks for, empty for the engine's default.</summary>
    public static string ChatModel(string stored) => EngineModels.Pick(Id, stored, Setting);
  }
}
