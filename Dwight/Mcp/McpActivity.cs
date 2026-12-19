using System;
using System.Collections.Generic;
using System.Text.Json.Nodes;

namespace Dwight.Mcp
{
  /// <summary>
  /// The live MCP Activity list (streamline redesign, PR B, 17 Dec 2026): one row per tool call an outside app makes through
  /// Dwight's server, as it happens - when, which app, what it did in plain words, and how it ended. Kept in memory for this
  /// Rhino session only (the file's own history keeps the changes). GH-free: the dock reads <see cref="ViewJson"/>, the server
  /// adds and finishes rows, the tests drive it directly.
  /// </summary>
  internal static class McpActivity
  {
    internal const int Max = 200;

    internal sealed class Row
    {
      public int Id;
      public DateTime At;
      public string App;
      public string Tool;
      public bool Changes;
      public string State = "running";   // running | ok | refused
      public string Summary = "";
      public List<Guid> Touched = new List<Guid>();
    }

    private static readonly object _lock = new object();
    private static readonly List<Row> _rows = new List<Row>();
    private static int _next;

    /// <summary>Raised after any row is added or finished, on the caller's thread.</summary>
    public static event Action Changed;

    public static int Start(string app, string tool, bool changes, DateTime now)
    {
      int id;
      lock (_lock)
      {
        id = ++_next;
        _rows.Add(new Row { Id = id, At = now, App = string.IsNullOrWhiteSpace(app) ? "An agent" : app, Tool = tool ?? "", Changes = changes });
        if (_rows.Count > Max) _rows.RemoveRange(0, _rows.Count - Max);
      }
      Raise();
      return id;
    }

    public static void Finish(int id, bool ok, string summary, IEnumerable<Guid> touched = null)
    {
      lock (_lock)
      {
        var r = _rows.Find(x => x.Id == id);
        if (r == null) return;
        r.State = ok ? "ok" : "refused";
        r.Summary = summary ?? "";
        if (touched != null) r.Touched = new List<Guid>(touched);
      }
      Raise();
    }

    public static List<Guid> Touched(int id)
    {
      lock (_lock) { var r = _rows.Find(x => x.Id == id); return r == null ? new List<Guid>() : new List<Guid>(r.Touched); }
    }

    /// <summary>Changes that went through this session (what the dock's badge counts).</summary>
    public static int ChangeCount
    {
      get { lock (_lock) { var n = 0; foreach (var r in _rows) if (r.Changes && r.State == "ok") n++; return n; } }
    }

    /// <summary>The app whose change is running now, or null.</summary>
    public static string Working
    {
      get { lock (_lock) { for (var i = _rows.Count - 1; i >= 0; i--) if (_rows[i].Changes && _rows[i].State == "running") return _rows[i].App; return null; } }
    }

    /// <summary>Tell the readers to look again (MCP mode switched on or off).</summary>
    public static void Touch() => Raise();

    public static void Clear() { lock (_lock) _rows.Clear(); Raise(); }

    /// <summary>The dock's view: newest first. Every word is placed as text by the page.</summary>
    public static string ViewJson(bool modeOn, bool readsToo)
    {
      var arr = new JsonArray();
      lock (_lock)
      {
        for (var i = _rows.Count - 1; i >= 0; i--)
        {
          var r = _rows[i];
          if (!readsToo && !r.Changes) continue;
          arr.Add(new JsonObject
          {
            ["id"] = r.Id,
            ["time"] = r.At.ToString("HH:mm:ss"),
            ["app"] = r.App,
            ["what"] = Words(r.Tool),
            ["tool"] = r.Tool,
            ["summary"] = r.Summary,
            ["state"] = r.State,
            ["changes"] = r.Changes,
            ["select"] = r.Touched.Count > 0,
          });
        }
      }
      return new JsonObject
      {
        ["on"] = modeOn,
        ["heading"] = "MCP activity",
        ["empty"] = modeOn ? "Nothing yet. When Claude Desktop, Claude Code or Codex works on this canvas, each step shows here as it happens."
                           : "MCP mode is off. Turn it on in Settings > MCP to let an outside app work on the canvas.",
        ["readsLabel"] = "Show reads",
        ["reads"] = readsToo,
        ["count"] = ChangeCountUnlocked(),
        ["rows"] = arr,
      }.ToJsonString();
    }

    private static int ChangeCountUnlocked() { var n = 0; foreach (var r in _rows) if (r.Changes && r.State == "ok") n++; return n; }

    /// <summary>A tool name in plain words: "gh_add_components" reads "Added components". Unknown names keep their own name.</summary>
    internal static string Words(string tool)
    {
      switch (tool ?? "")
      {
        case "gh_add_components": return "Added components";
        case "gh_add_script": return "Added a script";
        case "gh_edit_script": return "Edited a script";
        case "gh_connect": return "Connected wires";
        case "gh_disconnect": return "Removed wires";
        case "gh_delete": return "Deleted components";
        case "gh_move": return "Moved components";
        case "gh_arrange": return "Arranged components";
        case "gh_group": return "Grouped components";
        case "gh_replace": return "Replaced components";
        case "gh_set_inputs": return "Set inputs";
        case "gh_set_properties": return "Changed properties";
        case "gh_solve": return "Solved the definition";
        case "gh_sweep": return "Swept a value";
        case "gh_test": return "Tested the definition";
        case "gh_run_csharp": return "Ran C#";
        case "rh_run_csharp": return "Ran C# in Rhino";
        case "gh_run_python": return "Ran Python";
        case "gh_read_document": return "Read the canvas";
        case "gh_documents": return "Listed documents";
        case "gh_find_components": return "Looked up components";
        case "gh_data": return "Read data";
        case "gh_trace": return "Traced the data";
        case "gh_verify": return "Checked the definition";
        case "gh_show": return "Showed components";
        case "rh_bake": return "Baked to Rhino";
        case "rh_unbake": return "Removed baked objects";
        case "rh_command": return "Ran a Rhino command";
        case "rh_read": return "Read the Rhino model";
        case "rh_capture": return "Captured the viewport";
        case "rh_reference": return "Referenced Rhino objects";
        case "dw_checkpoint": return "Saved a checkpoint";
        case "dw_rollback": return "Rolled back";
        case "dw_compare": return "Compared versions";
        case "dw_diagnose": return "Diagnosed";
        case "dw_geometry": return "Read geometry";
        case "dw_guide": return "Read the guide";
        case "dw_memory": return "Read memory";
        default: return tool ?? "";
      }
    }

    /// <summary>The app's name from what its requests carry: the client name it gave at initialize, else its User-Agent.</summary>
    internal static string AppName(string clientInfoName, string userAgent)
    {
      // Through the stdio relay every request carries "<clientInfo name> via dwight-mcp" (PR 380): the app is the part before it.
      var ua = userAgent ?? "";
      var via = ua.IndexOf(" via dwight-mcp", StringComparison.OrdinalIgnoreCase);
      if (via >= 0) ua = ua.Substring(0, via);
      else if (ua.StartsWith("dwight-mcp", StringComparison.OrdinalIgnoreCase)) ua = "";
      var name = !string.IsNullOrWhiteSpace(clientInfoName) ? clientInfoName.Trim() : ua.Trim();
      var s = name.ToLowerInvariant();
      if (s.Contains("claude-code") || s.Contains("claude code") || s.Contains("claude-cli")) return "Claude Code";
      if (s.Contains("codex")) return "Codex";
      if (s.Contains("claude-ai") || s.Contains("claude desktop") || s.Contains("claude-desktop")) return "Claude Desktop";
      if (name.Length > 0) { var slash = name.IndexOf('/'); return slash > 0 ? name.Substring(0, slash) : name; }
      return "An agent";
    }

    private static readonly HashSet<string> IdKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
      { "id", "ids", "component", "components", "added", "created", "placed", "target", "targets", "source", "sources", "from", "to", "moved", "changed", "replaced", "new_id", "new_ids" };

    /// <summary>The short-int component ids a call names, in its arguments or its result: what a click on its row selects.
    /// Only numbers under id-like keys are taken, so a slider value or a count is never read as an id.</summary>
    internal static List<int> CollectIds(params string[] jsons)
    {
      var found = new List<int>();
      foreach (var j in jsons)
      {
        try { Walk(JsonNode.Parse(j ?? ""), false, found); } catch { }
      }
      return found;
    }

    private static void Walk(JsonNode n, bool idKey, List<int> found)
    {
      switch (n)
      {
        case JsonObject o: foreach (var kv in o) Walk(kv.Value, IdKeys.Contains(kv.Key), found); break;
        case JsonArray a: foreach (var x in a) Walk(x, idKey, found); break;
        case JsonValue v when idKey && v.TryGetValue<int>(out var i) && i > 0 && !found.Contains(i): found.Add(i); break;
      }
    }

    private static void Raise() { try { Changed?.Invoke(); } catch { } }
  }
}
