using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 5: runs a folded direct call (<see cref="FoldCore"/>) as the catalogue calls it stands for, one after another, through
  /// the agent's own dispatcher, and answers once with the merged envelope. Both doors call it before the direct applier: the MCP host
  /// and the chat's direct turn. Called on the UI thread, as <c>AgentTools.InvokeAsync</c> is.
  /// </summary>
  internal static class FoldedTools
  {
    /// <summary>True when the call is a fold and has been started; <paramref name="done"/> then answers exactly once.</summary>
    public static bool TryInvoke(string name, string argsJson, AgentScope scope, Action<string> done)
    {
      if (!DirectToolCatalog.Knows(name)) return false;
      JsonObject args = null;
      try { args = string.IsNullOrWhiteSpace(argsJson) ? new JsonObject() : JsonNode.Parse(argsJson) as JsonObject; } catch { }
      if (args == null && !FoldCore.AlwaysFolds(name)) return false;   // let the direct applier refuse the bad arguments in its own words

      var answered = false;
      Action<string> once = json => { if (answered) return; answered = true; try { done?.Invoke(json); } catch { } };
      try
      {
        if (args == null) { once(ToolResult.Fail(ToolErrors.InvalidArgs, "The arguments are not a JSON object.").ToJson()); return true; }
        var steps = FoldCore.Plan(name, args, out var refusal);
        if (refusal != null) { once(refusal.ToJson()); return true; }
        if (steps == null) return false;
        Run(steps, 0, new List<string>(), scope, once);
      }
      catch (Exception ex)
      {
        once(ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool could not complete (" + ex.Message + ").").ToJson());
      }
      return true;
    }

    private static void Run(IReadOnlyList<FoldStep> steps, int i, List<string> envelopes, AgentScope scope, Action<string> done)
    {
      if (i >= steps.Count) { done(FoldCore.Merge(steps, envelopes)); return; }
      AgentTools.InvokeAsync(steps[i].Tool, steps[i].Args.ToJsonString(), scope, json =>
      {
        envelopes.Add(json);
        // The main read failing is the answer; a later step is only reported beside it.
        if (i == 0 && steps.Count > 1 && !McpOk(json)) { done(json); return; }
        Run(steps, i + 1, envelopes, scope, done);
      });
    }

    private static bool McpOk(string envelope)
    {
      try { return JsonNode.Parse(envelope ?? "")?["ok"]?.GetValue<bool>() == true; }
      catch { return false; }
    }
  }
}
