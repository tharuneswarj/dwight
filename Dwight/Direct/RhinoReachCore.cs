using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 3 part A (Brief GC), the GH-free half of Rhino reach: which commands a script names, which of them ask the person
  /// first, and the short ids Rhino objects are named by. No RhinoCommon here, so the rules are tested without Rhino.
  /// </summary>
  internal static class RhinoReachCore
  {
    /// <summary>The commands that ask first by default (Tharun's ruling, 12 Dec 2026 16:33 UTC: any command by default, a few ask
    /// first, "starting with deletes of Rhino objects, purge, save and export"). Open, Close and Exit are here because they drop the
    /// work in front of the person. New is NOT: "_New" is an option of Layer and others, and the PR 359 gate (row 7) found
    /// "-_Layer _New Walls _Enter" refused as if it were the New command; New itself asks Rhino's own save question when there is
    /// unsaved work, which rh_command's watchdog reports. The person changes the list in settings ("CommandsAskFirst").</summary>
    public static readonly string[] DefaultAskFirst =
    {
      "Delete", "Purge", "Save", "SaveAs", "SaveSmall", "IncrementalSave", "Export", "ExportWithOrigin", "ExportSelected",
      "Open", "Close", "Exit",
    };

    public static string DefaultAskFirstSetting => string.Join(", ", DefaultAskFirst);

    /// <summary>The list as the setting holds it: names separated by commas, spaces or semicolons. Null or blank is the default
    /// list; "none" is an empty one.</summary>
    public static IReadOnlyList<string> ParseList(string setting)
    {
      if (setting == null || setting.Trim().Length == 0) return DefaultAskFirst;
      if (string.Equals(setting.Trim(), "none", StringComparison.OrdinalIgnoreCase)) return new string[0];
      return setting.Split(new[] { ',', ';', ' ', '\t', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(CommandName).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly Regex Token = new Regex(@"""[^""]*""|\S+", RegexOptions.Compiled);

    /// <summary>A token without its scripting prefixes: "-_Delete" and "_-Delete" and "!_Delete" are all "Delete".</summary>
    public static string CommandName(string token)
    {
      var t = (token ?? "").Trim();
      while (t.Length > 0 && (t[0] == '-' || t[0] == '_' || t[0] == '!' || t[0] == '\'')) t = t.Substring(1);
      return t;
    }

    /// <summary>
    /// The commands a script names: the first token of each line, and every token written as a command (with a leading "_", "-" or
    /// "!") after it. An option value written plainly ("_Enter", "Yes", "10") is also read when it is prefixed, which errs towards
    /// asking. Quoted text is never a command.
    /// </summary>
    public static IReadOnlyList<string> CommandWords(string script)
    {
      var words = new List<string>();
      foreach (var line in (script ?? "").Replace("\r\n", "\n").Split('\n'))
      {
        var first = true;
        foreach (Match m in Token.Matches(line))
        {
          var tok = m.Value;
          if (tok.StartsWith("\"", StringComparison.Ordinal)) { first = false; continue; }
          var prefixed = tok[0] == '_' || tok[0] == '-' || tok[0] == '!';
          if (first || prefixed)
          {
            var name = CommandName(tok);
            if (name.Length > 0) words.Add(name);
          }
          first = false;
        }
      }
      return words;
    }

    /// <summary>The ask-first commands a script names, in the order it names them, each once.</summary>
    public static IReadOnlyList<string> AskFirstIn(string script, IEnumerable<string> askFirst)
    {
      var set = new HashSet<string>(askFirst ?? DefaultAskFirst, StringComparer.OrdinalIgnoreCase);
      return CommandWords(script).Where(set.Contains).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The sentence a refused ask-first call returns.</summary>
    public static string AskFirstRefusal(IReadOnlyList<string> named) =>
      "This command needs the person's yes first: " + string.Join(", ", named) + " is on the list of commands that ask first. " +
      "Ask the person in the conversation, and only if they say yes, call rh_command again with the same command and personApproved: true.";

    /// <summary>The object types rh_read filters by, as the agent names them.</summary>
    public static readonly string[] Kinds = { "point", "curve", "surface", "brep", "extrusion", "mesh", "subd", "text", "annotation", "block", "pointcloud", "hatch", "light", "other" };

    public static bool IsKind(string kind) => kind != null && Kinds.Contains(kind.Trim().ToLowerInvariant());
  }

  /// <summary>
  /// Short ids for Rhino objects ("r1", "r2", ...), the Rhino twin of the canvas's short ids (ADR-058: a guid never enters a payload).
  /// One space per Rhino document, for the session; an id once given keeps its object. Thread-safe.
  /// </summary>
  internal sealed class RhinoIdMap
  {
    private readonly object _lock = new object();
    private readonly Dictionary<Guid, int> _byGuid = new Dictionary<Guid, int>();
    private readonly Dictionary<int, Guid> _byId = new Dictionary<int, Guid>();
    private int _next = 1;

    private static readonly Dictionary<uint, RhinoIdMap> Maps = new Dictionary<uint, RhinoIdMap>();

    public static RhinoIdMap For(uint docSerial)
    {
      lock (Maps)
      {
        if (!Maps.TryGetValue(docSerial, out var m)) Maps[docSerial] = m = new RhinoIdMap();
        return m;
      }
    }

    public string IdOf(Guid g)
    {
      lock (_lock)
      {
        if (!_byGuid.TryGetValue(g, out var n)) { n = _next++; _byGuid[g] = n; _byId[n] = g; }
        return "r" + n;
      }
    }

    public bool TryGuid(string id, out Guid g)
    {
      g = Guid.Empty;
      var t = (id ?? "").Trim();
      if (t.Length < 2 || (t[0] != 'r' && t[0] != 'R') || !int.TryParse(t.Substring(1), out var n)) return false;
      lock (_lock) return _byId.TryGetValue(n, out g);
    }
  }
}
