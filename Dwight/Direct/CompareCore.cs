using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 4 (Brief GE), the GH-free half of checkpoints and Compare: what a definition and its outputs looked like at one moment,
  /// as signatures, and the difference between two such moments. Never geometry, never values beyond a number range: a signature is
  /// a count, a type list, a range and a hash, so a Compare answers "what changed" without carrying the data.
  /// </summary>
  internal static class CompareCore
  {
    /// <summary>One canvas object at a moment: its label, a hash of how it is set up (position left out) and where it sits.</summary>
    public sealed class ObjectSig
    {
      public Guid Id;
      public string Label;
      public string Hash;
      public float X, Y;
    }

    /// <summary>One output at a moment: what it held, as a count, a shape, the item types, a number range and a hash of the items.</summary>
    public sealed class OutputSig
    {
      public string Key;
      public string Label;
      public int Count;
      public int Branches;
      public string Types;
      public double? Min, Max;
      public string Hash;
      public int Errors;
    }

    public sealed class Moment
    {
      public string Name;
      public DateTime Time;
      public List<ObjectSig> Objects = new List<ObjectSig>();
      public List<OutputSig> Outputs = new List<OutputSig>();
    }

    /// <summary>How far a canvas object must move to count as moved, in canvas units.</summary>
    public const float MoveTolerance = 1f;

    /// <summary>The most names one list in a Compare carries; past it the list says how many more.</summary>
    public const int MaxListed = 100;

    private static readonly Regex AttributesChunk = new Regex(@"<chunk name=""Attributes""[^>]*>[\s\S]*?</chunk>", RegexOptions.Compiled);

    /// <summary>A serialized object's text without its Attributes chunk (where it sits on the canvas), so moving an object is not a
    /// change to how it is set up. Moves are reported separately from the pivot.</summary>
    public static string WithoutAttributes(string xml) => xml == null ? "" : AttributesChunk.Replace(xml, "");

    /// <summary>FNV-1a, 64 bit, as hex: stable across runs and machines, unlike string.GetHashCode.</summary>
    public static string Hash(IEnumerable<string> parts)
    {
      unchecked
      {
        ulong h = 14695981039346656037UL;
        foreach (var p in parts ?? Enumerable.Empty<string>())
        {
          foreach (var ch in p ?? "") { h ^= ch; h *= 1099511628211UL; }
          h ^= 0x1F; h *= 1099511628211UL;   // a separator, so ["ab","c"] and ["a","bc"] differ
        }
        return h.ToString("x16");
      }
    }

    public static string Hash(string text) => Hash(new[] { text });

    /// <summary>The definition's difference between two moments.</summary>
    public static JsonObject DiffObjects(Moment a, Moment b)
    {
      var before = a.Objects.ToDictionary(o => o.Id);
      var after = b.Objects.ToDictionary(o => o.Id);
      var added = b.Objects.Where(o => !before.ContainsKey(o.Id)).Select(o => o.Label).ToList();
      var removed = a.Objects.Where(o => !after.ContainsKey(o.Id)).Select(o => o.Label).ToList();
      var changed = new List<string>();
      var moved = new List<string>();
      foreach (var o in b.Objects)
      {
        if (!before.TryGetValue(o.Id, out var was)) continue;
        if (was.Hash != o.Hash) changed.Add(o.Label);
        else if (Math.Abs(was.X - o.X) > MoveTolerance || Math.Abs(was.Y - o.Y) > MoveTolerance) moved.Add(o.Label);
      }
      return new JsonObject
      {
        ["added"] = List(added),
        ["removed"] = List(removed),
        ["changed"] = List(changed),
        ["movedOnly"] = List(moved),
        ["unchanged"] = b.Objects.Count - added.Count - changed.Count - moved.Count,
      };
    }

    /// <summary>The outputs' difference: each output whose data changed, with what it held before and after; outputs that appeared
    /// or went away; and how many held the same.</summary>
    public static JsonObject DiffOutputs(Moment a, Moment b)
    {
      var before = a.Outputs.GroupBy(o => o.Key).ToDictionary(g => g.Key, g => g.First());
      var after = b.Outputs.GroupBy(o => o.Key).ToDictionary(g => g.Key, g => g.First());
      var changed = new JsonArray();
      var same = 0;
      foreach (var o in b.Outputs)
      {
        if (!before.TryGetValue(o.Key, out var was)) continue;
        if (was.Hash == o.Hash && was.Errors == o.Errors) { same++; continue; }
        if (changed.Count >= MaxListed) continue;
        changed.Add(new JsonObject { ["output"] = o.Label, ["before"] = Describe(was), ["after"] = Describe(o) });
      }
      var changedCount = b.Outputs.Count(o => before.TryGetValue(o.Key, out var w) && (w.Hash != o.Hash || w.Errors != o.Errors));
      var result = new JsonObject
      {
        ["changed"] = changed,
        ["new"] = List(b.Outputs.Where(o => !before.ContainsKey(o.Key)).Select(o => o.Label).ToList()),
        ["gone"] = List(a.Outputs.Where(o => !after.ContainsKey(o.Key)).Select(o => o.Label).ToList()),
        ["same"] = same,
      };
      if (changedCount > MaxListed) result["changedNotListed"] = changedCount - MaxListed;
      return result;
    }

    /// <summary>"24 items in 1 branch, Curve, 0 to 10, 1 error".</summary>
    public static string Describe(OutputSig s)
    {
      var text = s.Count + " item" + (s.Count == 1 ? "" : "s") + " in " + s.Branches + " branch" + (s.Branches == 1 ? "" : "es");
      if (!string.IsNullOrEmpty(s.Types)) text += ", " + s.Types;
      if (s.Min.HasValue && s.Max.HasValue) text += ", " + Num(s.Min.Value) + " to " + Num(s.Max.Value);
      if (s.Errors > 0) text += ", " + s.Errors + " error" + (s.Errors == 1 ? "" : "s");
      return text;
    }

    private static string Num(double v) => Math.Round(v, 6).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static JsonArray List(List<string> names)
    {
      var arr = new JsonArray(names.Take(MaxListed).Select(n => (JsonNode)n).ToArray());
      if (names.Count > MaxListed) arr.Add("... and " + (names.Count - MaxListed) + " more");
      return arr;
    }

    /// <summary>The values a sweep visits: <paramref name="steps"/> evenly spaced from <paramref name="from"/> to <paramref name="to"/>,
    /// both ends included.</summary>
    public static List<double> SweepValues(double from, double to, int steps)
    {
      var list = new List<double>();
      if (steps < 2) { list.Add(from); return list; }
      for (var i = 0; i < steps; i++) list.Add(from + (to - from) * i / (steps - 1));
      return list;
    }
  }
}
