using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Simplify;

namespace Dwight.Direct
{
  /// <summary>One end of a wire, or one input: an existing object by id, or a component added in the same call by its index, and a port.</summary>
  internal sealed class PortRef
  {
    public int? Id { get; set; }
    public int? New { get; set; }
    /// <summary>The port by name or nickname, or null when <see cref="Index"/> names it or the object is a standalone parameter.</summary>
    public string PortName { get; set; }
    public int? PortIndex { get; set; }
    public bool HasPort => PortName != null || PortIndex.HasValue;

    public string Describe() =>
      (Id.HasValue ? "component " + Id.Value : "new component " + New.Value) +
      (PortName != null ? "." + PortName : PortIndex.HasValue ? " port " + PortIndex.Value : "");
  }

  internal sealed class WireSpec
  {
    public PortRef From { get; set; }
    public PortRef To { get; set; }
  }

  /// <summary>Stored data for a parameter or an input: one or more items, each a double, a long, a string or a bool.</summary>
  internal sealed class DirectValue
  {
    public List<object> Items { get; } = new List<object>();
    public string Describe() => Items.Count == 1 ? Show(Items[0]) : "[" + string.Join(", ", Items.Select(Show)) + "]";
    private static string Show(object o) =>
      o is string s ? "\"" + s + "\"" : o is bool b ? (b ? "true" : "false") : Convert.ToString(o, CultureInfo.InvariantCulture);
  }

  internal sealed class NewComponentSpec
  {
    public string Type { get; set; }
    public string Nickname { get; set; }
    public float? X { get; set; }
    public float? Y { get; set; }
    /// <summary>A slider's or a panel's state, validated by the same parser set_value and build use (no silent snapping).</summary>
    public BuildState State { get; set; }
    public DirectValue Value { get; set; }
  }

  internal sealed class InputSetting
  {
    public int Id { get; set; }
    public PortRef Port { get; set; }
    public BuildState State { get; set; }
    public bool? Toggle { get; set; }
    public DirectValue Value { get; set; }
  }

  internal sealed class MoveSpec
  {
    public int Id { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
  }

  internal sealed class ScriptSpec
  {
    public ScriptLanguage Language { get; set; }
    public string Source { get; set; }
    public List<(string Name, ScriptAccess Access)> Inputs { get; } = new List<(string, ScriptAccess)>();
    public List<string> Outputs { get; } = new List<string>();
    public string Nickname { get; set; }
    public float? X { get; set; }
    public float? Y { get; set; }
  }

  /// <summary>
  /// GH-free parsing of every direct tool's arguments (Brief FX). A refusal is an <c>invalid_args</c> result naming the
  /// field and the item, so the agent can repair it in one step. Nothing here touches Grasshopper.
  /// </summary>
  internal static class DirectArgs
  {
    private static ToolResult Bad(string message) => ToolResult.Fail(ToolErrors.InvalidArgs, message);

    // ---- small readers --------------------------------------------------------------------------------------------

    public static bool TryInt(JsonNode n, out int value)
    {
      value = 0;
      if (!(n is JsonValue v)) return false;
      if (v.TryGetValue<int>(out value)) return true;
      if (v.TryGetValue<long>(out var l) && l >= int.MinValue && l <= int.MaxValue) { value = (int)l; return true; }
      if (v.TryGetValue<double>(out var d) && Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < int.MaxValue) { value = (int)Math.Round(d); return true; }
      return false;
    }

    public static bool TryFloat(JsonNode n, out float value)
    {
      value = 0;
      if (!(n is JsonValue v) || !v.TryGetValue<double>(out var d) || double.IsNaN(d) || double.IsInfinity(d)) return false;
      value = (float)d;
      return true;
    }

    private static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool TryArray(JsonObject args, string field, bool required, out JsonArray array, out ToolResult error)
    {
      array = null; error = null;
      var node = args?[field];
      if (node == null)
      {
        if (required) { error = Bad("\"" + field + "\" is required."); return false; }
        return true;
      }
      if (!(node is JsonArray a)) { error = Bad("\"" + field + "\" must be an array."); return false; }
      if (a.Count > DirectToolCatalog.MaxItemsPerCall)
      { error = Bad("\"" + field + "\" holds " + a.Count + " items; one call takes at most " + DirectToolCatalog.MaxItemsPerCall + ". Split it into several calls."); return false; }
      array = a;
      return true;
    }

    private static bool TryPosition(JsonObject o, string where, out float? x, out float? y, out ToolResult error)
    {
      x = null; y = null; error = null;
      var hasX = o["x"] != null; var hasY = o["y"] != null;
      if (!hasX && !hasY) return true;
      if (hasX != hasY) { error = Bad("Give both \"x\" and \"y\", or neither" + where + "."); return false; }
      if (!TryFloat(o["x"], out var fx) || !TryFloat(o["y"], out var fy)) { error = Bad("\"x\" and \"y\" must be numbers" + where + "."); return false; }
      x = fx; y = fy;
      return true;
    }

    // ---- ids ------------------------------------------------------------------------------------------------------

    public static bool TryIds(JsonObject args, string field, bool required, out List<int> ids, out ToolResult error)
    {
      ids = new List<int>();
      if (!TryArray(args, field, required, out var a, out error)) return false;
      if (a == null) return true;
      if (required && a.Count == 0) { error = Bad("\"" + field + "\" must name at least one id."); return false; }
      for (var i = 0; i < a.Count; i++)
      {
        if (!TryInt(a[i], out var id)) { error = Bad("\"" + field + "\"[" + i + "] must be a whole-number id."); return false; }
        if (!ids.Contains(id)) ids.Add(id);
      }
      return true;
    }

    // ---- ports and wires ------------------------------------------------------------------------------------------

    public static bool TryPortRef(JsonNode node, string where, bool allowNew, int newCount, out PortRef port, out ToolResult error)
    {
      port = null; error = null;
      if (!(node is JsonObject o)) { error = Bad(where + " must be an object with \"id\"" + (allowNew ? " or \"new\"" : "") + " and \"port\"."); return false; }
      var r = new PortRef();
      if (o["id"] != null)
      {
        if (!TryInt(o["id"], out var id)) { error = Bad(where + ".id must be a whole-number id."); return false; }
        r.Id = id;
      }
      if (o["new"] != null)
      {
        if (!allowNew) { error = Bad(where + ".new names a component added in the same call, which only gh_add_components has. Use \"id\"."); return false; }
        if (!TryInt(o["new"], out var ni) || ni < 0 || ni >= newCount)
        { error = Bad(where + ".new must be the index of a component in this call's \"components\" (0 to " + (newCount - 1) + ")."); return false; }
        r.New = ni;
      }
      if (r.Id.HasValue == r.New.HasValue) { error = Bad(where + " needs exactly one of \"id\"" + (allowNew ? " or \"new\"" : "") + "."); return false; }

      var p = o["port"];
      if (p != null)
      {
        if (TryInt(p, out var idx)) r.PortIndex = idx;
        else
        {
          var s = Str(p);
          if (string.IsNullOrWhiteSpace(s)) { error = Bad(where + ".port must be a port's name, nickname or index."); return false; }
          s = s.Trim();
          if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var asIndex)) r.PortIndex = asIndex;
          else r.PortName = s;
        }
        if (r.PortIndex.HasValue && r.PortIndex.Value < 0) { error = Bad(where + ".port index must be 0 or more."); return false; }
      }
      port = r;
      return true;
    }

    public static bool TryWires(JsonObject args, string field, bool required, bool allowNew, int newCount, out List<WireSpec> wires, out ToolResult error)
    {
      wires = new List<WireSpec>();
      if (!TryArray(args, field, required, out var a, out error)) return false;
      if (a == null) return true;
      for (var i = 0; i < a.Count; i++)
      {
        var where = field + "[" + i + "]";
        if (!(a[i] is JsonObject w)) { error = Bad(where + " must be an object with \"from\" and \"to\"."); return false; }
        if (!TryPortRef(w["from"], where + ".from", allowNew, newCount, out var from, out error)) return false;
        if (!TryPortRef(w["to"], where + ".to", allowNew, newCount, out var to, out error)) return false;
        wires.Add(new WireSpec { From = from, To = to });
      }
      return true;
    }

    public static bool TryInputs(JsonObject args, string field, out List<PortRef> inputs, out ToolResult error)
    {
      inputs = new List<PortRef>();
      if (!TryArray(args, field, false, out var a, out error)) return false;
      if (a == null) return true;
      for (var i = 0; i < a.Count; i++)
      {
        if (!TryPortRef(a[i], field + "[" + i + "]", false, 0, out var p, out error)) return false;
        inputs.Add(p);
      }
      return true;
    }

    // ---- values ---------------------------------------------------------------------------------------------------

    public static bool TryValue(JsonNode node, string where, out DirectValue value, out ToolResult error)
    {
      value = null; error = null;
      if (node == null) return true;
      var v = new DirectValue();
      var items = node is JsonArray arr ? arr.ToList() : new List<JsonNode> { node };
      if (items.Count == 0) { error = Bad(where + " is an empty array; give at least one item."); return false; }
      foreach (var item in items)
      {
        if (!(item is JsonValue jv)) { error = Bad(where + " holds something that is not a number, text or true/false."); return false; }
        if (jv.TryGetValue<bool>(out var b)) v.Items.Add(b);
        else if (jv.TryGetValue<string>(out var s)) v.Items.Add(s);
        else if (jv.TryGetValue<long>(out var l)) v.Items.Add(l);
        else if (jv.TryGetValue<double>(out var d) && !double.IsNaN(d) && !double.IsInfinity(d)) v.Items.Add(d);
        else { error = Bad(where + " holds a value that is not a number, text or true/false."); return false; }
      }
      value = v;
      return true;
    }

    /// <summary>A port written the way gh_find_components lists it, "Points (P)": the name and the nickname in brackets.</summary>
    public static bool TryPortLabel(string label, out string name, out string nick)
    {
      name = nick = null;
      var m = System.Text.RegularExpressions.Regex.Match(label ?? "", @"^\s*(.+?)\s*\(([^()]+)\)\s*$");
      if (!m.Success) return false;
      name = m.Groups[1].Value.Trim(); nick = m.Groups[2].Value.Trim();
      return name.Length > 0 && nick.Length > 0;
    }

    /// <summary>Grasshopper's own default decimal places for a float slider.</summary>
    public const int FloatDefaultDecimals = 3;

    /// <summary>A slider or panel state through the one parser set_value and build share, so a value off its rounding's grid is
    /// refused with its neighbours instead of snapping in silence.</summary>
    private static bool TryState(JsonObject o, string where, out BuildState state, out ToolResult error)
    {
      state = null; error = null;
      if (o["slider"] != null)
      {
        // v1.1 finish: "decimals" is the direct tools' own key (the shared parser does not know it), so it is taken off first.
        var slider = o["slider"].DeepClone();
        int? decimals = null;
        if (slider is JsonObject so && so["decimals"] != null)
        {
          try { decimals = so["decimals"].GetValue<int>(); } catch { error = Bad(where + ": \"decimals\" must be a whole number from 0 to " + BuildStateParser.MaxDecimalPlaces + "."); return false; }
          so.Remove("decimals");
        }
        if (!BuildStateParser.TryParse(slider, "Number Slider", where, out state, out error)) return false;
        if (state.Rounding == SliderRounding.Float)
        {
          // Measured in the step 4 gate (13 Dec): a slider switched to float with whole numbers kept 0 decimal places and still snapped to
          // whole numbers. A float slider now gets at least Grasshopper's own default of 3, or the places the agent asks for.
          var need = state.DecimalPlaces;
          var want = decimals ?? Math.Max(need, FloatDefaultDecimals);
          if (want < need || want > BuildStateParser.MaxDecimalPlaces)
          { error = Bad(where + ": \"decimals\" must be from " + need + " (what the numbers need) to " + BuildStateParser.MaxDecimalPlaces + "."); return false; }
          state.DecimalPlaces = want;
        }
        return true;
      }
      if (o["text"] != null)
        return BuildStateParser.TryParse(new JsonObject { ["text"] = o["text"]?.DeepClone() }, "Panel", where, out state, out error);
      return true;
    }

    // ---- the tools' own argument shapes ---------------------------------------------------------------------------

    public static bool TryAddComponents(JsonObject args, out List<NewComponentSpec> components, out List<WireSpec> wires, out ToolResult error)
    {
      components = new List<NewComponentSpec>();
      wires = new List<WireSpec>();
      if (!TryArray(args, "components", true, out var a, out error)) return false;
      if (a.Count == 0) { error = Bad("\"components\" must hold at least one component."); return false; }
      for (var i = 0; i < a.Count; i++)
      {
        var where = "components[" + i + "]";
        if (!(a[i] is JsonObject o)) { error = Bad(where + " must be an object with a \"type\"."); return false; }
        var type = Str(o["type"]);
        if (string.IsNullOrWhiteSpace(type)) { error = Bad(where + ".type must name an installed component."); return false; }
        if (!TryPosition(o, " in " + where, out var x, out var y, out error)) return false;
        var given = new[] { "slider", "text", "value" }.Count(k => o[k] != null);
        if (given > 1) { error = Bad(where + " gives more than one of \"slider\", \"text\" and \"value\"; give one."); return false; }
        if (!TryState(o, where, out var state, out error)) return false;
        if (!TryValue(o["value"], where + ".value", out var value, out error)) return false;
        components.Add(new NewComponentSpec { Type = type.Trim(), Nickname = Str(o["nickname"]), X = x, Y = y, State = state, Value = value });
      }
      return TryWires(args, "wires", false, true, components.Count, out wires, out error);
    }

    public static bool TrySettings(JsonObject args, out List<InputSetting> settings, out ToolResult error)
    {
      settings = new List<InputSetting>();
      if (!TryArray(args, "settings", true, out var a, out error)) return false;
      if (a.Count == 0) { error = Bad("\"settings\" must hold at least one setting."); return false; }
      for (var i = 0; i < a.Count; i++)
      {
        var where = "settings[" + i + "]";
        if (!(a[i] is JsonObject o)) { error = Bad(where + " must be an object with an \"id\"."); return false; }
        if (!TryInt(o["id"], out var id)) { error = Bad(where + ".id must be a whole-number id."); return false; }
        var s = new InputSetting { Id = id };
        if (o["port"] != null)
        {
          if (!TryPortRef(new JsonObject { ["id"] = id, ["port"] = o["port"].DeepClone() }, where, false, 0, out var p, out error)) return false;
          s.Port = p;
        }
        var given = new[] { "slider", "text", "toggle", "value" }.Count(k => o[k] != null);
        if (given != 1) { error = Bad(where + " must give exactly one of \"slider\", \"text\", \"toggle\" or \"value\"."); return false; }
        if (s.Port != null && o["value"] == null) { error = Bad(where + " names a port, so it takes \"value\" (the input's stored data)."); return false; }
        if (!TryState(o, where, out var state, out error)) return false;
        s.State = state;
        if (o["toggle"] != null)
        {
          if (!(o["toggle"] is JsonValue tv) || !tv.TryGetValue<bool>(out var t)) { error = Bad(where + ".toggle must be true or false."); return false; }
          s.Toggle = t;
        }
        if (!TryValue(o["value"], where + ".value", out var value, out error)) return false;
        s.Value = value;
        settings.Add(s);
      }
      return true;
    }

    public static bool TryMoves(JsonObject args, out List<MoveSpec> moves, out ToolResult error)
    {
      moves = new List<MoveSpec>();
      if (!TryArray(args, "moves", true, out var a, out error)) return false;
      for (var i = 0; i < a.Count; i++)
      {
        var where = "moves[" + i + "]";
        if (!(a[i] is JsonObject o) || !TryInt(o["id"], out var id)) { error = Bad(where + " needs a whole-number \"id\"."); return false; }
        if (!TryFloat(o["x"], out var x) || !TryFloat(o["y"], out var y)) { error = Bad(where + " needs numbers \"x\" and \"y\"."); return false; }
        moves.Add(new MoveSpec { Id = id, X = x, Y = y });
      }
      return true;
    }

    /// <summary>"#RRGGBB" or "#AARRGGBB" as ARGB, or null when absent. A group's default alpha is Grasshopper's own, so a
    /// six-digit colour gets 150, the translucency a new group has.</summary>
    public static bool TryColour(JsonObject args, out int? argb, out ToolResult error)
    {
      argb = null; error = null;
      var s = Str(args?["colour"]);
      if (s == null) return true;
      s = s.Trim().TrimStart('#');
      if ((s.Length != 6 && s.Length != 8) || !uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var raw))
      { error = Bad("\"colour\" must be #RRGGBB or #AARRGGBB."); return false; }
      if (s.Length == 6) raw |= 150u << 24;
      argb = unchecked((int)raw);
      return true;
    }

    public static bool TryScript(JsonObject args, out ScriptSpec spec, out ToolResult error)
    {
      spec = null; error = null;
      var lang = Str(args?["language"])?.Trim().ToLowerInvariant();
      var s = new ScriptSpec();
      if (lang == "csharp" || lang == "c#") s.Language = ScriptLanguage.CSharp;
      else if (lang == "python" || lang == "python3") s.Language = ScriptLanguage.Python3;
      else { error = Bad("\"language\" must be \"csharp\" or \"python\"."); return false; }
      s.Source = Str(args["source"]);
      if (string.IsNullOrWhiteSpace(s.Source)) { error = Bad("\"source\" must hold the script's source."); return false; }

      if (!TryArray(args, "inputs", false, out var ins, out error)) return false;
      if (ins != null)
        for (var i = 0; i < ins.Count; i++)
        {
          var where = "inputs[" + i + "]";
          var o = ins[i] as JsonObject;
          var name = Str(o?["name"]);
          if (!IsIdentifier(name)) { error = Bad(where + ".name must be a variable name (letters, digits, underscores, not starting with a digit)."); return false; }
          var access = ScriptAccess.Item;
          var acc = Str(o["access"])?.Trim().ToLowerInvariant();
          if (acc == "list") access = ScriptAccess.List;
          else if (acc == "tree") access = ScriptAccess.Tree;
          else if (acc != null && acc != "item") { error = Bad(where + ".access must be item, list or tree."); return false; }
          if (s.Inputs.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))) { error = Bad(where + ".name repeats \"" + name + "\"."); return false; }
          s.Inputs.Add((name, access));
        }

      if (!TryArray(args, "outputs", false, out var outs, out error)) return false;
      if (outs != null)
        for (var i = 0; i < outs.Count; i++)
        {
          var name = Str(outs[i]);
          if (!IsIdentifier(name)) { error = Bad("outputs[" + i + "] must be a variable name."); return false; }
          if (string.Equals(name, "out", StringComparison.OrdinalIgnoreCase)) { error = Bad("outputs[" + i + "]: \"out\" is the component's own print stream; choose another name."); return false; }
          if (s.Outputs.Any(p => string.Equals(p, name, StringComparison.OrdinalIgnoreCase)) || s.Inputs.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
          { error = Bad("outputs[" + i + "] repeats the name \"" + name + "\"."); return false; }
          s.Outputs.Add(name);
        }

      if (!TryPosition(args, "", out var x, out var y, out error)) return false;
      s.X = x; s.Y = y;
      s.Nickname = Str(args["nickname"]);
      spec = s;
      return true;
    }

    public static bool IsIdentifier(string s)
    {
      if (string.IsNullOrEmpty(s) || s.Length > 64) return false;
      if (!(char.IsLetter(s[0]) || s[0] == '_')) return false;
      return s.All(c => char.IsLetterOrDigit(c) || c == '_');
    }

    /// <summary>Find what to search for: the query's words, lower-cased. Scoring is in <see cref="Score"/>.</summary>
    public static bool TryFind(JsonObject args, out string[] words, out int limit, out ToolResult error)
    {
      words = null; limit = 15; error = null;
      var q = Str(args?["query"]);
      if (string.IsNullOrWhiteSpace(q)) { error = Bad("\"query\" must hold a word or two to look for."); return false; }
      words = q.ToLowerInvariant().Split(new[] { ' ', '\t', ',', '>' }, StringSplitOptions.RemoveEmptyEntries);
      if (args["limit"] != null)
      {
        if (!TryInt(args["limit"], out limit) || limit < 1) { error = Bad("\"limit\" must be a whole number, 1 or more."); return false; }
        limit = Math.Min(limit, DirectToolCatalog.MaxFindResults);
      }
      return true;
    }

    /// <summary>
    /// How well one installed component matches the words: every word must appear somewhere, or the score is 0. A word in
    /// the name counts most, a whole-name match most of all; category and description count less. Ties break on the
    /// shorter name, so "Loft" ranks above "Loft Options".
    /// </summary>
    public static int Score(string[] words, string name, string category, string subcategory, string description)
    {
      if (words == null || words.Length == 0) return 0;
      var n = (name ?? "").ToLowerInvariant();
      var c = ((category ?? "") + " " + (subcategory ?? "")).ToLowerInvariant();
      var d = (description ?? "").ToLowerInvariant();
      var score = 0;
      foreach (var w in words)
      {
        if (n.Contains(w)) score += 10;
        else if (c.Contains(w)) score += 4;
        else if (d.Contains(w)) score += 2;
        else return 0;
      }
      if (n == string.Join(" ", words)) score += 25;
      else if (n.StartsWith(words[0])) score += 5;
      return score;
    }
  }
}
