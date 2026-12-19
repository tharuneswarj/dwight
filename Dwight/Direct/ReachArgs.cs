using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Direct
{
  internal sealed class ReadOptions
  {
    public bool Selection { get; set; }
    public bool Concise { get; set; }
  }

  internal sealed class DataRequest
  {
    public PortRef Port { get; set; }
    public bool Input { get; set; }
    public string Branch { get; set; }
    public int Start { get; set; }
    public int Limit { get; set; } = ReachArgs.DefaultDataLimit;
  }

  internal sealed class TraceRequest
  {
    public int Id { get; set; }
    public bool Upstream { get; set; } = true;
    public int Depth { get; set; } = ReachArgs.DefaultTraceDepth;
  }

  internal enum DataMapping { None, Flatten, Graft }

  /// <summary>One gh_set_properties entry: everything optional but at least one; a port narrows the port-only fields to that port.</summary>
  internal sealed class PropertySetting
  {
    public int Id { get; set; }
    public PortRef Port { get; set; }
    /// <summary>"input", "output", or null: which side <see cref="Port"/> names. Null looks on both and refuses a name both sides have.</summary>
    public string Side { get; set; }
    public string Nickname { get; set; }
    public DataMapping? Mapping { get; set; }
    public bool? Simplify { get; set; }
    public bool? Reverse { get; set; }
    public bool? Enabled { get; set; }
    public bool? Preview { get; set; }
    public bool PortOnly => Mapping.HasValue || Simplify.HasValue || Reverse.HasValue;
  }

  internal sealed class ReplaceRequest
  {
    public int Id { get; set; }
    public string Type { get; set; }
    public bool KeepNickname { get; set; } = true;
  }

  /// <summary>
  /// v1.1 step 2 (Brief GA): the GH-free argument parsing of the canvas-reach tools, refusing with <c>invalid_args</c> naming the
  /// field, as <see cref="DirectArgs"/> does for the first thirteen.
  /// </summary>
  internal static class ReachArgs
  {
    public const int DefaultDataLimit = DirectToolCatalog.DefaultDataLimit;
    public const int MaxDataLimit = DirectToolCatalog.MaxDataLimit;
    public const int DefaultTraceDepth = DirectToolCatalog.DefaultTraceDepth;
    public const int MaxTraceDepth = DirectToolCatalog.MaxTraceDepth;

    private static ToolResult Bad(string message) => ToolResult.Fail(ToolErrors.InvalidArgs, message);

    public static bool TryRead(JsonObject args, out ReadOptions options, out ToolResult error)
    {
      options = new ReadOptions(); error = null;
      if (!Flag(args, "selection", "", out var sel, out error)) return false;
      options.Selection = sel ?? false;
      var detail = Str(args?["detail"]);
      if (args?["detail"] != null)
      {
        if (string.Equals(detail, "concise", StringComparison.OrdinalIgnoreCase)) options.Concise = true;
        else if (!string.Equals(detail, "full", StringComparison.OrdinalIgnoreCase)) { error = Bad("\"detail\" is \"full\" (default) or \"concise\"."); return false; }
      }
      return true;
    }

    public static bool TryData(JsonObject args, out DataRequest request, out ToolResult error)
    {
      request = null; error = null;
      if (args == null) { error = Bad("Give \"id\" and, for a component, \"port\"."); return false; }
      if (!DirectArgs.TryPortRef(args, "this call", false, 0, out var port, out error)) return false;
      var r = new DataRequest { Port = port };
      var side = Str(args["side"]);
      if (args["side"] != null)
      {
        if (string.Equals(side, "input", StringComparison.OrdinalIgnoreCase)) r.Input = true;
        else if (!string.Equals(side, "output", StringComparison.OrdinalIgnoreCase)) { error = Bad("\"side\" is \"output\" (default) or \"input\"."); return false; }
      }
      if (args["branch"] != null)
      {
        var b = Str(args["branch"])?.Trim();
        if (string.IsNullOrEmpty(b) || !IsPath(b)) { error = Bad("\"branch\" is a path such as \"{0}\" or \"{0;1}\"."); return false; }
        r.Branch = b;
      }
      if (!Int(args, "start", "", 0, int.MaxValue, out var start, out error)) return false;
      if (start.HasValue) r.Start = start.Value;
      if (!Int(args, "limit", "", 1, MaxDataLimit, out var limit, out error)) return false;
      if (limit.HasValue) r.Limit = limit.Value;
      request = r;
      return true;
    }

    public static bool TryTrace(JsonObject args, out TraceRequest request, out ToolResult error)
    {
      request = null; error = null;
      if (!DirectArgs.TryInt(args?["id"], out var id)) { error = Bad("\"id\" must be a whole-number id."); return false; }
      var r = new TraceRequest { Id = id };
      var dir = Str(args["direction"]);
      if (args["direction"] != null)
      {
        if (string.Equals(dir, "downstream", StringComparison.OrdinalIgnoreCase)) r.Upstream = false;
        else if (!string.Equals(dir, "upstream", StringComparison.OrdinalIgnoreCase)) { error = Bad("\"direction\" is \"upstream\" (default) or \"downstream\"."); return false; }
      }
      if (!Int(args, "depth", "", 1, MaxTraceDepth, out var depth, out error)) return false;
      if (depth.HasValue) r.Depth = depth.Value;
      request = r;
      return true;
    }

    public static bool TryProperties(JsonObject args, out List<PropertySetting> settings, out ToolResult error)
    {
      settings = new List<PropertySetting>(); error = null;
      if (!(args?["settings"] is JsonArray a) || a.Count == 0) { error = Bad("\"settings\" must be a non-empty array."); return false; }
      if (a.Count > DirectToolCatalog.MaxItemsPerCall) { error = Bad("At most " + DirectToolCatalog.MaxItemsPerCall + " settings in one call."); return false; }
      for (var i = 0; i < a.Count; i++)
      {
        var where = "settings[" + i + "]";
        if (!(a[i] is JsonObject o)) { error = Bad(where + " must be an object with an \"id\"."); return false; }
        if (!DirectArgs.TryInt(o["id"], out var id)) { error = Bad(where + ".id must be a whole-number id."); return false; }
        var s = new PropertySetting { Id = id };
        if (o["port"] != null)
        {
          if (!DirectArgs.TryPortRef(new JsonObject { ["id"] = id, ["port"] = o["port"].DeepClone() }, where, false, 0, out var p, out error)) return false;
          s.Port = p;
        }
        if (o["side"] != null)
        {
          var sd = Str(o["side"]);
          if (string.Equals(sd, "input", StringComparison.OrdinalIgnoreCase)) s.Side = "input";
          else if (string.Equals(sd, "output", StringComparison.OrdinalIgnoreCase)) s.Side = "output";
          else { error = Bad(where + ".side is \"input\" or \"output\"."); return false; }
          if (s.Port == null) { error = Bad(where + ".side says which side \"port\" is on; give \"port\" too."); return false; }
        }
        if (o["nickname"] != null)
        {
          var n = Str(o["nickname"]);
          if (n == null) { error = Bad(where + ".nickname must be text."); return false; }
          s.Nickname = n.Trim();
        }
        if (o["mapping"] != null)
        {
          var m = Str(o["mapping"]);
          if (string.Equals(m, "none", StringComparison.OrdinalIgnoreCase)) s.Mapping = DataMapping.None;
          else if (string.Equals(m, "flatten", StringComparison.OrdinalIgnoreCase)) s.Mapping = DataMapping.Flatten;
          else if (string.Equals(m, "graft", StringComparison.OrdinalIgnoreCase)) s.Mapping = DataMapping.Graft;
          else { error = Bad(where + ".mapping is \"none\", \"flatten\" or \"graft\"."); return false; }
        }
        if (!Flag(o, "simplify", where + ".", out var b, out error)) return false; s.Simplify = b;
        if (!Flag(o, "reverse", where + ".", out b, out error)) return false; s.Reverse = b;
        if (!Flag(o, "enabled", where + ".", out b, out error)) return false; s.Enabled = b;
        if (!Flag(o, "preview", where + ".", out b, out error)) return false; s.Preview = b;
        if (s.Nickname == null && !s.Mapping.HasValue && !s.Simplify.HasValue && !s.Reverse.HasValue && !s.Enabled.HasValue && !s.Preview.HasValue)
        { error = Bad(where + " changes nothing: give at least one of nickname, mapping, simplify, reverse, enabled or preview."); return false; }
        if (s.Port != null && (s.Enabled.HasValue || s.Preview.HasValue))
        { error = Bad(where + ": \"enabled\" and \"preview\" belong to the whole component; drop \"port\" for them."); return false; }
        settings.Add(s);
      }
      return true;
    }

    public static bool TryReplace(JsonObject args, out ReplaceRequest request, out ToolResult error)
    {
      request = null; error = null;
      if (!DirectArgs.TryInt(args?["id"], out var id)) { error = Bad("\"id\" must be a whole-number id."); return false; }
      var type = Str(args["type"])?.Trim();
      if (string.IsNullOrEmpty(type)) { error = Bad("\"type\" must name the installed component to put in its place."); return false; }
      if (!Flag(args, "keepNickname", "", out var keep, out error)) return false;
      request = new ReplaceRequest { Id = id, Type = type, KeepNickname = keep ?? true };
      return true;
    }

    /// <summary>Which new port takes an old port's wires: the same name, else the same nickname, else the same index when the
    /// counts match. -1 when none fits, so the caller reports the wire as dropped rather than guessing.</summary>
    public static int MatchPort(IReadOnlyList<(string Name, string Nick)> fresh, string name, string nick, int index, int oldCount)
    {
      for (var i = 0; i < fresh.Count; i++) if (string.Equals(fresh[i].Name, name, StringComparison.OrdinalIgnoreCase)) return i;
      for (var i = 0; i < fresh.Count; i++) if (!string.IsNullOrEmpty(nick) && string.Equals(fresh[i].Nick, nick, StringComparison.OrdinalIgnoreCase)) return i;
      return fresh.Count == oldCount && index < fresh.Count ? index : -1;
    }

    /// <summary>"{0}", "{0;1;2}": the text form of a Grasshopper path.</summary>
    public static bool IsPath(string s)
    {
      if (s == null || s.Length < 3 || s[0] != '{' || s[s.Length - 1] != '}') return false;
      var parts = s.Substring(1, s.Length - 2).Split(';');
      return parts.All(p => p.Trim().Length > 0 && p.Trim().All(char.IsDigit));
    }

    private static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool Flag(JsonObject o, string key, string where, out bool? value, out ToolResult error)
    {
      value = null; error = null;
      if (o?[key] == null) return true;
      if (o[key] is JsonValue v && v.TryGetValue<bool>(out var b)) { value = b; return true; }
      error = Bad(where + key + " must be true or false."); return false;
    }

    private static bool Int(JsonObject o, string key, string where, int min, int max, out int? value, out ToolResult error)
    {
      value = null; error = null;
      if (o?[key] == null) return true;
      if (!DirectArgs.TryInt(o[key], out var v) || v < min || v > max)
      { error = Bad(where + key + " must be a whole number from " + min + (max == int.MaxValue ? " up" : " to " + max) + "."); return false; }
      value = v; return true;
    }
  }
}
