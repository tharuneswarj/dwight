using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dwight.ClaudeCode
{
  /// <summary>One model the person's own Claude Code or Codex offers.</summary>
  internal sealed class EngineModel
  {
    /// <summary>What the app is asked for: "opus", "claude-opus-5", "gpt-6.3-astra".</summary>
    public string Id;
    public string Name;
    /// <summary>The app's own sentence about it, or null.</summary>
    public string Note;
    /// <summary>The app keeps it behind its "more models", so it is listed after the others.</summary>
    public bool Older;
  }

  /// <summary>
  /// Brief GU (GH-free): on Run on: Claude Code and Codex the models are the ones that app offers, asked of the app itself, never Dwight's
  /// catalogue (Tharun, 22 December 2026: Opus 5.6 came out and Dwight could not show it). A model released tomorrow appears here once the
  /// person's app has it, with no new Dwight. Dwight's own row, "Claude Code's default", asks for no model, so the app uses its own choice.
  /// </summary>
  internal static class EngineModels
  {
    /// <summary>The header's id for an engine's model row; "engine:" alone is the app's default.</summary>
    public const string Prefix = "engine:";
    public const int MaxId = 100;

    // ---- Claude Code's list ------------------------------------------------------------------------------------------

    private const string ListId = "dwight-models";

    /// <summary>The question. Measured on 2.1.346 and 2.1.355: answered in about 2 seconds, before any message, so nothing is run on the plan.</summary>
    public static string ClaudeQuestion() =>
      new JsonObject { ["type"] = "control_request", ["request_id"] = ListId, ["request"] = new JsonObject { ["subtype"] = "initialize" } }.ToJsonString();

    /// <summary>The models in one stdout line, or null when the line is not the answer. An answer with no list (an older Claude Code) is empty.</summary>
    public static List<EngineModel> ReadClaude(string line)
    {
      JsonObject o = null;
      try { o = JsonNode.Parse(line ?? "") as JsonObject; } catch { return null; }
      if (Str(o?["type"]) != "control_response" || !(o["response"] is JsonObject r) || Str(r["request_id"]) != ListId) return null;
      var list = new List<EngineModel>();
      if (!((r["response"] as JsonObject)?["models"] is JsonArray models)) return list;
      foreach (var n in models)
      {
        if (!(n is JsonObject m)) continue;
        var id = Str(m["value"]);
        if (string.IsNullOrEmpty(id) || id.Length > MaxId || id == "default" || list.Any(x => x.Id == id)) continue;
        var older = false;
        try { older = m["overflow"]?.GetValue<bool>() == true; } catch { }
        list.Add(new EngineModel { Id = id, Name = ClaudeName(Str(m["displayName"]), Str(m["resolvedModel"]) ?? id), Note = Str(m["description"]), Older = older });
      }
      return list;
    }

    /// <summary>"Opus 5.6". 2.1.355 can answer "Opus" alone, so a name with no version takes the one in the model's id.</summary>
    public static string ClaudeName(string displayName, string resolvedId)
    {
      if (!string.IsNullOrWhiteSpace(displayName) && displayName.Any(char.IsDigit)) return displayName.Trim();
      var m = Regex.Match(resolvedId ?? "", @"^claude-([a-z]+)-(\d{1,2})(?:-(\d{1,2}))?(?:-\d{8})?(\[1m\])?$");
      if (m.Success)
        return char.ToUpperInvariant(m.Groups[1].Value[0]) + m.Groups[1].Value.Substring(1) + " " + m.Groups[2].Value
             + (m.Groups[3].Success ? "." + m.Groups[3].Value : "") + (m.Groups[4].Success ? " (1M context)" : "");
      return !string.IsNullOrWhiteSpace(displayName) ? displayName.Trim() : resolvedId;
    }

    // ---- which one a chat uses -----------------------------------------------------------------------------------------

    /// <summary>A chat's own pick as its record keeps it: "claudecode:opus". The engine is in it, so a chat moved to the other app starts on
    /// that app's setting; "claudecode:" is the app's default, picked on purpose.</summary>
    public static string Stored(string engine, string id) => engine + ":" + (id ?? "");

    /// <summary>The model id to ask for, "" for the app's default: the chat's own pick on this engine, else the one in Settings.</summary>
    public static string Pick(string engine, string stored, string setting)
    {
      if (!string.IsNullOrEmpty(stored) && stored.StartsWith(engine + ":", StringComparison.Ordinal)) return stored.Substring(engine.Length + 1).Trim();
      return (setting ?? "").Trim();
    }

    /// <summary>May the header ask for this id? The default always, else only a model the app listed.</summary>
    public static bool IsOffered(string id, IReadOnlyList<EngineModel> models) =>
      string.IsNullOrEmpty(id) || (models != null && models.Any(m => string.Equals(m.Id, id, StringComparison.Ordinal)));

    /// <summary>The name of a picked model, or null for the default.</summary>
    public static string NameOf(string id, IReadOnlyList<EngineModel> models) =>
      string.IsNullOrEmpty(id) ? null : models?.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal))?.Name ?? ClaudeName(null, id);

    public static string DefaultLabel(string engine) => engine + "'s default";

    private static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
  }
}
