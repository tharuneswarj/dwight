using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Memory
{
  /// <summary>Where one dw_memory call reads and writes: Dwight's folder, the chat's project (or none), the active file (or none).</summary>
  internal sealed class MemoryContext
  {
    public string BaseDir { get; set; }
    public string ProjectId { get; set; }
    public string ProjectName { get; set; }
    /// <summary>The project's memory is turned off: /project/project.md is refused, read and write.</summary>
    public bool ProjectMemoryOff { get; set; }
    public string DocumentKey { get; set; }
    public string McpToken { get; set; }
  }

  /// <summary>One write, kept for the chat so the UI (Brief GP) can show it and undo it.</summary>
  internal sealed class MemoryWrite
  {
    /// <summary>Brief GP: this write's number in the Rhino session, so the chip under a turn can undo exactly it.</summary>
    public int Id { get; set; }
    /// <summary>Brief GP: the file on disk it changed.</summary>
    public string File { get; set; }
    public bool Undone { get; set; }
    public string Path { get; set; }
    public string Before { get; set; }
    public string After { get; set; }
    public DateTime Utc { get; set; }
  }

  /// <summary>
  /// THE MEMORY STORE (phase 15, Brief GO): dw_memory's six commands - view, create, str_replace, insert, delete, rename - in the shape
  /// of Anthropic's memory tool, over Dwight's four virtual files. Plain UTF-8 Markdown, written atomically. Every write passes the
  /// guard and the size cap, and leaves a <see cref="MemoryWrite"/>. GH-free; the clock is passed in.
  /// </summary>
  internal static class MemoryStore
  {
    public const string Off = "Memory is off. It is part of Projects (preview), which the person turns on in Settings.";
    private const int MaxWrites = 100;
    private static readonly object Gate = new object();
    private static readonly List<MemoryWrite> _writes = new List<MemoryWrite>();

    /// <summary>The writes made in this Rhino session, oldest first.</summary>
    public static IReadOnlyList<MemoryWrite> Writes() { lock (Gate) return _writes.ToList(); }

    private static int _lastId;

    /// <summary>Brief GP: the number of the last write so far. A turn reads it before it starts and asks for <see cref="Since"/> after.</summary>
    public static int Mark() { lock (Gate) return _lastId; }

    /// <summary>The writes made after a mark, oldest first.</summary>
    public static List<MemoryWrite> Since(int mark) { lock (Gate) return _writes.Where(w => w.Id > mark).ToList(); }

    public const string UndoChanged = "Not undone: the file has changed since that save. Open it to edit it.";
    public const string UndoGone = "Not undone: that save is no longer held. Open the file to edit it.";

    /// <summary>
    /// Brief GP's Undo: put back the text the write found, only while the file still holds what the write left, so an Undo never throws
    /// away a later change. Atomic, like every write. Returns null when done, else the reason.
    /// </summary>
    public static string Undo(int id)
    {
      lock (Gate)
      {
        var w = _writes.FirstOrDefault(x => x.Id == id);
        if (w == null || w.File == null) return UndoGone;
        if (w.Undone) return null;
        if (ReadOrEmpty(w.File) != (w.After ?? "")) return UndoChanged;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(w.File));
        var tmp = w.File + ".tmp";
        File.WriteAllText(tmp, w.Before ?? "", new UTF8Encoding(false));
        FileCompat.MoveOverwrite(tmp, w.File);
        w.Undone = true;
        return null;
      }
    }

    public static ToolResult Run(JsonObject args, MemoryContext ctx, Func<DateTime> clock)
    {
      var command = (Str(args, "command") ?? "").Trim().ToLowerInvariant();
      switch (command)
      {
        case "view": return View(args, ctx);
        case "create": return Create(args, ctx, clock);
        case "str_replace": return Replace(args, ctx, clock);
        case "insert": return Insert(args, ctx, clock);
        case "delete": return Delete(args, ctx, clock);
        case "rename": return Rename(args, ctx, clock);
        default: return Bad("Give a command: view, create, str_replace, insert, delete or rename.");
      }
    }

    // ---- the commands -----------------------------------------------------------------------------------------

    private static ToolResult View(JsonObject args, MemoryContext ctx)
    {
      var path = Str(args, "path");
      var k = MemoryPaths.Parse(path);
      if (k == MemoryPathKind.None) return BadPath(path);
      if (!MemoryPaths.IsFile(k))
      {
        var lines = new StringBuilder("Memory files in " + MemoryPaths.Canonical(k) + ":\n");
        foreach (var f in FilesUnder(k))
        {
          var where = Where(ctx, f, out var why);
          var size = where != null && File.Exists(where) ? new FileInfo(where).Length : 0;
          lines.Append("- ").Append(MemoryPaths.Canonical(f)).Append(" (").Append(where == null ? why : size + " bytes").Append(")\n");
        }
        if (ctx.ProjectName != null && (k == MemoryPathKind.ProjectFolder || k == MemoryPathKind.Root)) lines.Append("The project is \"").Append(ctx.ProjectName).Append("\".\n");
        return Text(lines.ToString().TrimEnd('\n'));
      }
      var file = Where(ctx, k, out var whyNot);
      if (file == null) return Bad(whyNot);
      var content = ReadOrEmpty(file);
      var all = Split(content);
      int from = 1, to = all.Count;
      if (args?["view_range"] is JsonArray range && range.Count == 2)
      {
        from = Math.Max(1, Int(range[0]) ?? 1);
        var end = Int(range[1]) ?? -1;
        to = end < 0 ? all.Count : Math.Min(all.Count, end);
      }
      if (content.Length == 0) return Text(MemoryPaths.Canonical(k) + " is empty.");
      var sb = new StringBuilder("Here's the content of " + MemoryPaths.Canonical(k) + " with line numbers:\n");
      for (var i = from; i <= to; i++) sb.Append(i.ToString().PadLeft(6)).Append('\t').Append(all[i - 1]).Append('\n');
      return Text(sb.ToString().TrimEnd('\n'));
    }

    private static ToolResult Create(JsonObject args, MemoryContext ctx, Func<DateTime> clock)
    {
      var path = Str(args, "path");
      var text = Str(args, "file_text") ?? "";
      return Write(ctx, path, clock, before => text, "File created successfully at: ");
    }

    private static ToolResult Replace(JsonObject args, MemoryContext ctx, Func<DateTime> clock)
    {
      var path = Str(args, "path");
      var oldStr = Str(args, "old_str");
      var newStr = Str(args, "new_str") ?? "";
      if (string.IsNullOrEmpty(oldStr)) return Bad("Give old_str, the exact text to replace.");
      string refusal = null;
      var r = Write(ctx, path, clock, before =>
      {
        var count = Occurrences(before, oldStr);
        if (count == 0) { refusal = "No replacement was performed, old_str `" + Clip(oldStr) + "` did not appear verbatim in " + Canon(path) + "."; return null; }
        if (count > 1) { refusal = "No replacement was performed. Multiple occurrences of old_str `" + Clip(oldStr) + "`. Make it unique."; return null; }
        return before.Replace(oldStr, newStr);
      }, "The memory file has been edited: ");
      return refusal != null ? Bad(refusal) : r;
    }

    private static ToolResult Insert(JsonObject args, MemoryContext ctx, Func<DateTime> clock)
    {
      var path = Str(args, "path");
      var line = Int(args?["insert_line"]);
      var text = Str(args, "insert_text") ?? Str(args, "new_str") ?? "";
      if (line == null) return Bad("Give insert_line: 0 for the top, or the line number to insert after.");
      string refusal = null;
      var r = Write(ctx, path, clock, before =>
      {
        var lines = before.Length == 0 ? new List<string>() : Split(before);
        if (line < 0 || line > lines.Count) { refusal = "Invalid insert_line " + line + ". It must be between 0 and " + lines.Count + "."; return null; }
        lines.InsertRange(line.Value, Split(text.TrimEnd('\n')));
        return string.Join("\n", lines) + "\n";
      }, "The memory file has been edited: ");
      return refusal != null ? Bad(refusal) : r;
    }

    /// <summary>Empties the file. A project is never removed by a model.</summary>
    private static ToolResult Delete(JsonObject args, MemoryContext ctx, Func<DateTime> clock) =>
      Write(ctx, Str(args, "path"), clock, before => "", "Emptied: ");

    /// <summary>The four files cannot be renamed; this moves the content of one into another that is empty, and empties the first.</summary>
    private static ToolResult Rename(JsonObject args, MemoryContext ctx, Func<DateTime> clock)
    {
      var from = Str(args, "old_path");
      var to = Str(args, "new_path");
      var kf = MemoryPaths.Parse(from);
      var kt = MemoryPaths.Parse(to);
      if (!MemoryPaths.IsFile(kf)) return BadPath(from);
      if (!MemoryPaths.IsFile(kt)) return BadPath(to);
      if (kf == kt) return Bad("old_path and new_path are the same file.");
      var src = Where(ctx, kf, out var why1); if (src == null) return Bad(why1);
      var dst = Where(ctx, kt, out var why2); if (dst == null) return Bad(why2);
      if (ReadOrEmpty(dst).Length > 0) return Bad(MemoryPaths.Canonical(kt) + " already holds text. The four memory files keep their names; move lines with str_replace and insert instead.");
      var content = ReadOrEmpty(src);
      var moved = Write(ctx, to, clock, before => content, "Moved to: ");
      if (!moved.Ok) return moved;
      Write(ctx, from, clock, before => "", "Emptied: ");
      return Text("Moved the content of " + MemoryPaths.Canonical(kf) + " to " + MemoryPaths.Canonical(kt) + ".");
    }

    // ---- the one write path -----------------------------------------------------------------------------------

    private static ToolResult Write(MemoryContext ctx, string path, Func<DateTime> clock, Func<string, string> change, string doneWords)
    {
      var k = MemoryPaths.Parse(path);
      if (!MemoryPaths.IsFile(k)) return BadPath(path);
      var file = Where(ctx, k, out var why);
      if (file == null) return Bad(why);
      lock (Gate)
      {
        var before = ReadOrEmpty(file);
        var after = change(before);
        if (after == null) return Bad("No change.");   // the caller holds the real refusal
        var found = MemoryGuard.Check(after == before ? null : Added(before, after), ctx.McpToken);
        if (found != null) return Bad(MemoryGuard.Refusal(found));
        var cap = MemoryPaths.CapOf(k);
        var size = k == MemoryPathKind.Resume ? after.Length : Encoding.UTF8.GetByteCount(after);
        if (size > cap)
          return Bad("Not saved: " + MemoryPaths.Canonical(k) + " would be " + size + (k == MemoryPathKind.Resume ? " characters" : " bytes") +
                     ", over its cap of " + cap + ". Shorten it: keep what a later chat needs, drop what is done.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, after, new UTF8Encoding(false));
        FileCompat.MoveOverwrite(tmp, file);
        _writes.Add(new MemoryWrite { Id = ++_lastId, File = file, Path = MemoryPaths.Canonical(k), Before = before, After = after, Utc = clock() });
        if (_writes.Count > MaxWrites) _writes.RemoveAt(0);
      }
      return Text(doneWords + MemoryPaths.Canonical(k));
    }

    /// <summary>Only what a write adds is checked, so a secret that predates the guard does not block every later edit.</summary>
    internal static string Added(string before, string after)
    {
      if (string.IsNullOrEmpty(before)) return after;
      var had = new HashSet<string>(Split(before));
      return string.Join("\n", Split(after).Where(l => !had.Contains(l)));
    }

    /// <summary>What dw_memory says when the project's memory is off.</summary>
    public static string ProjectMemoryOffWords(string projectName) =>
      "The person turned memory off for the project \"" + (projectName ?? "") + "\", so /project/project.md is not read or written. Write to /user or /file instead, or nowhere.";

    /// <summary>The physical file, or null with the reason (no project, no open file).</summary>
    internal static string Where(MemoryContext ctx, MemoryPathKind k, out string whyNot)
    {
      whyNot = null;
      if (k == MemoryPathKind.Project && ctx.ProjectMemoryOff && !string.IsNullOrEmpty(ctx.ProjectId))
      { whyNot = ProjectMemoryOffWords(ctx.ProjectName); return null; }
      if (k == MemoryPathKind.Project && string.IsNullOrEmpty(ctx.ProjectId)) { whyNot = "This chat is in no project, so there is no /project/project.md. Write to /user or /file instead."; return null; }
      if (k == MemoryPathKind.Resume && string.IsNullOrEmpty(ctx.DocumentKey)) { whyNot = "No Grasshopper file is open, so there is no /file/resume.md."; return null; }
      var p = MemoryPaths.Physical(ctx.BaseDir, k, ctx.ProjectId, ctx.DocumentKey);
      if (p == null) whyNot = "That memory file is not available here.";
      return p;
    }

    private static IEnumerable<MemoryPathKind> FilesUnder(MemoryPathKind folder)
    {
      if (folder == MemoryPathKind.UserFolder || folder == MemoryPathKind.Root) { yield return MemoryPathKind.User; yield return MemoryPathKind.Workflow; }
      if (folder == MemoryPathKind.ProjectFolder || folder == MemoryPathKind.Root) yield return MemoryPathKind.Project;
      if (folder == MemoryPathKind.FileFolder || folder == MemoryPathKind.Root) yield return MemoryPathKind.Resume;
    }

    internal static string ReadOrEmpty(string file)
    {
      try { return file != null && File.Exists(file) ? File.ReadAllText(file, Encoding.UTF8) : ""; } catch { return ""; }
    }

    // ---- small things -----------------------------------------------------------------------------------------

    private static List<string> Split(string s) => (s ?? "").Replace("\r\n", "\n").TrimEnd('\n').Split('\n').ToList();
    private static int Occurrences(string s, string sub) { int n = 0, i = 0; while ((i = s.IndexOf(sub, i, StringComparison.Ordinal)) >= 0) { n++; i += sub.Length; } return n; }
    private static string Clip(string s) => s.Length <= 60 ? s : s.Substring(0, 60) + "...";
    private static string Canon(string p) => MemoryPaths.Canonical(MemoryPaths.Parse(p)) ?? p;
    private static ToolResult Text(string s) => ToolResult.Success(new JsonObject { ["text"] = s });
    private static ToolResult Bad(string s) => ToolResult.Fail(ToolErrors.InvalidArgs, s);
    private static ToolResult BadPath(string p) => Bad("There is no memory path \"" + p + "\". " + MemoryPaths.Allowed);
    private static string Str(JsonObject a, string k) { try { return (a?[k] as JsonValue)?.GetValue<string>(); } catch { return null; } }
    private static int? Int(JsonNode n) { try { return (n as JsonValue)?.GetValue<int>(); } catch { try { return (int?)(n as JsonValue)?.GetValue<double>(); } catch { return null; } } }
  }
}
