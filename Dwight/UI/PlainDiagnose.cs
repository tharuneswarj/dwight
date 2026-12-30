using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Dwight.UI
{
  /// <summary>Diagnose's result as plain text, for a Rhino with no WebView2, from the same JSON the full panel draws. The cause and the fix arrive as the panel's
  /// HTML, which the plain window printed with its tags showing until 30 December. GH-free and Eto-free.</summary>
  internal static class PlainDiagnose
  {
    internal const string Unreadable = "Dwight could not read this result. Your canvas is untouched. Run Diagnose again.";

    internal static string AsText(string faultsJson)
    {
      try
      {
        var root = JsonNode.Parse(faultsJson) as JsonObject;
        if (root == null) return Unreadable;
        var sb = new StringBuilder();
        var lead = Text(root, "lead");
        if (lead.Length > 0) sb.Append(lead).Append("\n\n");
        foreach (var c in Items(root["chains"]))
        {
          Fault(sb, c["root"] as JsonObject, true);
          foreach (var m in Items(c["members"])) Fault(sb, m, false);
          sb.Append('\n');
        }
        var stray = Items(root["stray"]).ToList();
        if (stray.Count > 0) sb.Append("Not wired in (may be intentional):\n");
        foreach (var s in stray) sb.Append("  - ").Append(Or(Text(s, "title"), "component")).Append('\n');
        return sb.ToString().TrimEnd();
      }
      catch { return Unreadable; }
    }

    /// <summary>The panel's HTML as words: a paragraph, a list row and a line break end a line, every other tag goes, and what was escaped is itself again.</summary>
    internal static string Words(string html)
    {
      var text = Regex.Replace(html ?? "", "</(p|li|pre|h[1-6])>|<br ?/?>", "\n");
      text = WebUtility.HtmlDecode(Regex.Replace(text, "</?[a-zA-Z][^>]*>", ""));
      return string.Join("\n", text.Replace("\r", "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0));
    }

    private static void Fault(StringBuilder sb, JsonObject f, bool isRoot)
    {
      if (f == null) return;
      var indent = isRoot ? "   " : "     ";
      sb.Append(isRoot ? "\u2022 " : "   - ").Append(Or(Text(f, "title"), "Component")).Append(isRoot ? " (root cause)" : "").Append('\n');
      var cause = Words(Text(f, "cause")); var fix = Words(Text(f, "fix"));
      if (cause.Length > 0) sb.Append(indent).Append(cause.Replace("\n", "\n" + indent)).Append('\n');
      if (fix.Length > 0) sb.Append(indent).Append("Fix: ").Append(fix.Replace("\n", "\n" + indent)).Append('\n');
    }

    private static string Or(string s, string other) => s.Length == 0 ? other : s;
    private static IEnumerable<JsonObject> Items(JsonNode node) => (node as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    private static string Text(JsonObject node, string key) => node[key]?.ToString() ?? "";
  }
}
