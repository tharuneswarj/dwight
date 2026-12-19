using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>What the agent expects of one output (gh_verify). Every field is optional; an omitted one is not checked.</summary>
  internal sealed class VerifyExpect
  {
    public PortRef Port { get; set; }
    public int? Count { get; set; }
    public int? MinCount { get; set; }
    public int? MaxCount { get; set; }
    public int? Branches { get; set; }
    public string Type { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public bool NoNulls { get; set; }
    public bool NoErrors { get; set; } = true;
    public bool NoWarnings { get; set; }
  }

  /// <summary>What one output actually holds after the solve, read by the Grasshopper half.</summary>
  internal sealed class VerifyFound
  {
    public int Count { get; set; }
    public int Branches { get; set; }
    public int Nulls { get; set; }
    /// <summary>Item type name to how many items have it, in first-seen order.</summary>
    public List<KeyValuePair<string, int>> Types { get; } = new List<KeyValuePair<string, int>>();
    /// <summary>The numbers among the items (a Number, an Integer, or text that is a number is NOT counted: only numeric items).</summary>
    public int Numbers { get; set; }
    public double? Min { get; set; }
    public double? Max { get; set; }
    public List<string> Errors { get; } = new List<string>();
    public List<string> Warnings { get; } = new List<string>();

    public void AddType(string type)
    {
      type = string.IsNullOrWhiteSpace(type) ? "Unknown" : type;
      for (var i = 0; i < Types.Count; i++)
        if (string.Equals(Types[i].Key, type, StringComparison.Ordinal)) { Types[i] = new KeyValuePair<string, int>(type, Types[i].Value + 1); return; }
      Types.Add(new KeyValuePair<string, int>(type, 1));
    }

    public void AddNumber(double d)
    {
      if (double.IsNaN(d)) return;
      Numbers++;
      Min = Min.HasValue ? Math.Min(Min.Value, d) : d;
      Max = Max.HasValue ? Math.Max(Max.Value, d) : d;
    }
  }

  /// <summary>
  /// gh_verify's GH-free half (v1.1 step 1): parse the expectations, judge what was found against them, and say each failure in
  /// words the agent can act on. A check passes only when every expectation it states holds; one with no expectations still
  /// checks that the component has no runtime errors, so an empty check is never a vacuous pass.
  /// </summary>
  internal static class VerifyCore
  {
    public const int MaxChecks = DirectToolCatalog.MaxVerifyChecks;

    private static ToolResult Bad(string message) => ToolResult.Fail(ToolErrors.InvalidArgs, message);

    public static bool TryParse(JsonObject args, out List<VerifyExpect> checks, out ToolResult error)
    {
      checks = new List<VerifyExpect>(); error = null;
      if (!(args?["checks"] is JsonArray arr) || arr.Count == 0) { error = Bad("\"checks\" must be a non-empty array of expectations, one per output."); return false; }
      if (arr.Count > MaxChecks) { error = Bad("At most " + MaxChecks + " checks in one call; this one has " + arr.Count + "."); return false; }
      for (var i = 0; i < arr.Count; i++)
      {
        var where = "checks[" + i + "]";
        if (!(arr[i] is JsonObject o)) { error = Bad(where + " must be an object with \"id\" and optional \"port\" and expectations."); return false; }
        if (!DirectArgs.TryPortRef(o, where, false, 0, out var port, out error)) return false;
        var e = new VerifyExpect { Port = port };
        if (!Int(o, "count", where, out var c, out error)) return false; e.Count = c;
        if (!Int(o, "minCount", where, out c, out error)) return false; e.MinCount = c;
        if (!Int(o, "maxCount", where, out c, out error)) return false; e.MaxCount = c;
        if (!Int(o, "branches", where, out c, out error)) return false; e.Branches = c;
        if (!Num(o, "min", where, out var d, out error)) return false; e.Min = d;
        if (!Num(o, "max", where, out d, out error)) return false; e.Max = d;
        if (e.Min.HasValue && e.Max.HasValue && e.Min.Value > e.Max.Value) { error = Bad(where + ": min " + Show(e.Min.Value) + " is above max " + Show(e.Max.Value) + "."); return false; }
        if (o["type"] != null)
        {
          var t = o["type"] is JsonValue tv && tv.TryGetValue<string>(out var ts) ? ts?.Trim() : null;
          if (string.IsNullOrEmpty(t)) { error = Bad(where + ".type must be a type name such as \"Curve\", \"Brep\", \"Point\" or \"Number\"."); return false; }
          e.Type = t;
        }
        if (!Flag(o, "noNulls", where, false, out var f, out error)) return false; e.NoNulls = f;
        if (!Flag(o, "noErrors", where, true, out f, out error)) return false; e.NoErrors = f;
        if (!Flag(o, "noWarnings", where, false, out f, out error)) return false; e.NoWarnings = f;
        checks.Add(e);
      }
      return true;
    }

    /// <summary>The failures, in words; empty when the check passes.</summary>
    public static List<string> Judge(VerifyExpect e, VerifyFound f)
    {
      var fails = new List<string>();
      if (e.Count.HasValue && f.Count != e.Count.Value) fails.Add("expected " + e.Count.Value + " items, found " + f.Count);
      if (e.MinCount.HasValue && f.Count < e.MinCount.Value) fails.Add("expected at least " + e.MinCount.Value + " items, found " + f.Count);
      if (e.MaxCount.HasValue && f.Count > e.MaxCount.Value) fails.Add("expected at most " + e.MaxCount.Value + " items, found " + f.Count);
      if (e.Branches.HasValue && f.Branches != e.Branches.Value) fails.Add("expected " + e.Branches.Value + " branches, found " + f.Branches);
      if (e.Type != null)
      {
        var wrong = f.Types.Where(t => !TypeMatches(e.Type, t.Key)).ToList();
        if (f.Count == 0) fails.Add("expected " + e.Type + " items, found none");
        else if (wrong.Count > 0) fails.Add("expected every item to be " + e.Type + ", found " + string.Join(", ", wrong.Select(t => t.Value + " " + t.Key)));
      }
      if (e.Min.HasValue || e.Max.HasValue)
      {
        if (f.Numbers == 0) fails.Add("expected numbers in a range, found no numbers");
        else
        {
          if (e.Min.HasValue && f.Min.Value < e.Min.Value) fails.Add("expected nothing below " + Show(e.Min.Value) + ", found " + Show(f.Min.Value));
          if (e.Max.HasValue && f.Max.Value > e.Max.Value) fails.Add("expected nothing above " + Show(e.Max.Value) + ", found " + Show(f.Max.Value));
        }
      }
      if (e.NoNulls && f.Nulls > 0) fails.Add("expected no null items, found " + f.Nulls);
      if (e.NoErrors && f.Errors.Count > 0) fails.Add("expected no errors, the component reports: " + string.Join(" | ", f.Errors));
      if (e.NoWarnings && f.Warnings.Count > 0) fails.Add("expected no warnings, the component reports: " + string.Join(" | ", f.Warnings));
      return fails;
    }

    /// <summary>The curve-like item types Grasshopper keeps apart from Curve (each has its own Goo), which a "Curve" check accepts.</summary>
    private static readonly string[] CurveLike = { "Curve", "Line", "Arc", "Circle", "Polyline", "Rectangle" };

    /// <summary>Does a found item type satisfy the expected one? Exact names match, case ignored; "Curve" also takes Line, Arc, Circle,
    /// Polyline and Rectangle items, and "Number" also takes Integer items.</summary>
    public static bool TypeMatches(string expected, string found)
    {
      if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(found)) return false;
      if (string.Equals(expected, found, StringComparison.OrdinalIgnoreCase)) return true;
      if (string.Equals(expected, "Curve", StringComparison.OrdinalIgnoreCase))
        return CurveLike.Any(c => string.Equals(c, found, StringComparison.OrdinalIgnoreCase));
      if (string.Equals(expected, "Number", StringComparison.OrdinalIgnoreCase)) return string.Equals(found, "Integer", StringComparison.OrdinalIgnoreCase);
      return false;
    }

    public static JsonObject FoundJson(VerifyFound f)
    {
      var types = new JsonObject();
      foreach (var t in f.Types) types[t.Key] = t.Value;
      var o = new JsonObject { ["count"] = f.Count, ["branches"] = f.Branches, ["types"] = types };
      if (f.Nulls > 0) o["nulls"] = f.Nulls;
      if (f.Numbers > 0) { o["min"] = f.Min.Value; o["max"] = f.Max.Value; }
      if (f.Errors.Count > 0) o["errors"] = new JsonArray(f.Errors.Select(s => (JsonNode)s).ToArray());
      if (f.Warnings.Count > 0) o["warnings"] = new JsonArray(f.Warnings.Select(s => (JsonNode)s).ToArray());
      return o;
    }

    /// <summary>The whole answer: a verdict line first, so a skim reads the outcome, then each check.</summary>
    public static JsonObject Result(IReadOnlyList<JsonObject> rows)
    {
      var failed = rows.Count(r => r["pass"]?.GetValue<bool>() == false);
      return new JsonObject
      {
        ["verdict"] = rows.Count == 1 ? (failed == 0 ? "The check passes." : "The check fails.")
                    : failed == 0 ? "All " + rows.Count + " checks pass." : failed + " of " + rows.Count + " checks fail.",
        ["passed"] = rows.Count - failed,
        ["failed"] = failed,
        ["checks"] = new JsonArray(rows.Select(r => (JsonNode)r).ToArray()),
      };
    }

    private static string Show(double d) => d.ToString("G6", CultureInfo.InvariantCulture);

    private static bool Int(JsonObject o, string key, string where, out int? value, out ToolResult error)
    {
      value = null; error = null;
      if (o[key] == null) return true;
      if (!DirectArgs.TryInt(o[key], out var v) || v < 0) { error = Bad(where + "." + key + " must be a whole number, 0 or more."); return false; }
      value = v; return true;
    }

    private static bool Num(JsonObject o, string key, string where, out double? value, out ToolResult error)
    {
      value = null; error = null;
      if (o[key] == null) return true;
      if (o[key] is JsonValue v && v.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)) { value = d; return true; }
      error = Bad(where + "." + key + " must be a number."); return false;
    }

    private static bool Flag(JsonObject o, string key, string where, bool fallback, out bool value, out ToolResult error)
    {
      value = fallback; error = null;
      if (o[key] == null) return true;
      if (o[key] is JsonValue v && v.TryGetValue<bool>(out var b)) { value = b; return true; }
      error = Bad(where + "." + key + " must be true or false."); return false;
    }
  }
}
