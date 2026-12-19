using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Dwight.Memory
{
  /// <summary>One memory file as Settings lists it.</summary>
  internal sealed class MemoryEntry
  {
    /// <summary>"user", "workflow" or "project:{id}": what Settings sends back to open or clear it.</summary>
    public string Key { get; set; }
    public string Label { get; set; }
    public string Sentence { get; set; }
    public long Bytes { get; set; }
    public DateTime? ChangedUtc { get; set; }
    /// <summary>Tharun, 18 Dec: what the file knows, line by line, for Settings' Memory page to show in place.</summary>
    public List<string> Lines { get; set; } = new List<string>();
  }

  /// <summary>
  /// Settings, Memory (phase 15, Brief GP): the files a person can see, open and clear - workflow, user and each project - with their
  /// size and last change. GH-free; the panel only places what this returns.
  /// </summary>
  internal static class MemoryOverview
  {
    public static List<MemoryEntry> List(string baseDir)
    {
      var list = new List<MemoryEntry>
      {
        Entry("workflow", "Workflow", "The rules of where you work", Path.Combine(baseDir, "user", "workflow.md")),
        Entry("user", "You", "Who you are and how you like to work", Path.Combine(baseDir, "user", "user.md")),
      };
      foreach (var p in ProjectStore.List(baseDir))
        list.Add(Entry("project:" + p.Id, p.Name, Files(p.Files.Count), MemoryPaths.Physical(baseDir, MemoryPathKind.Project, p.Id, null)));
      return list;
    }

    /// <summary>The file behind a key, or null for a key that names nothing (never a path the page made up).</summary>
    public static string FileFor(string baseDir, string key)
    {
      if (key == "user") return Path.Combine(baseDir, "user", "user.md");
      if (key == "workflow") return Path.Combine(baseDir, "user", "workflow.md");
      if (key != null && key.StartsWith("project:", StringComparison.Ordinal))
      {
        var id = key.Substring(8);
        return ProjectStore.Read(baseDir, id) == null ? null : MemoryPaths.Physical(baseDir, MemoryPathKind.Project, id, null);
      }
      return null;
    }

    /// <summary>The person clears a file: it is emptied (the file stays, as dw_memory's delete leaves it).</summary>
    public static bool Clear(string baseDir, string key)
    {
      var file = FileFor(baseDir, key);
      if (file == null) return false;
      Directory.CreateDirectory(Path.GetDirectoryName(file));
      var tmp = file + ".tmp";
      File.WriteAllText(tmp, "", new UTF8Encoding(false));
      FileCompat.MoveOverwrite(tmp, file);
      return true;
    }

    /// <summary>The text of a file, "" when it holds none, null for a key that names nothing.</summary>
    public static string Read(string baseDir, string key)
    {
      var file = FileFor(baseDir, key);
      return file == null ? null : MemoryStore.ReadOrEmpty(file);
    }

    /// <summary>
    /// Brief GP's Edit in place: the person's text replaces the file, atomically. The person may write what they like about themselves,
    /// but a secret is refused here as it is from the model (memory goes to the model with every chat), and so is text over the cap.
    /// Returns null when saved, else the reason.
    /// </summary>
    public static string Save(string baseDir, string key, string text, string mcpToken = null)
    {
      var file = FileFor(baseDir, key);
      if (file == null) return "That memory file no longer exists.";
      text = (text ?? "").Replace("\r\n", "\n");
      var found = MemoryGuard.Check(MemoryStore.Added(MemoryStore.ReadOrEmpty(file), text), mcpToken);
      if (found != null) return MemoryGuard.Refusal(found);
      var size = Encoding.UTF8.GetByteCount(text);
      if (size > MemoryPaths.MaxFileBytes) return "Not saved: " + SizeWords(size) + " is over the cap of " + SizeWords(MemoryPaths.MaxFileBytes) + ".";
      Directory.CreateDirectory(Path.GetDirectoryName(file));
      var tmp = file + ".tmp";
      File.WriteAllText(tmp, text, new UTF8Encoding(false));
      FileCompat.MoveOverwrite(tmp, file);
      return null;
    }

    /// <summary>
    /// Brief GP's project page: the project's name and its files, each by the name it was last seen under (or "A file not seen on this
    /// computer" when no path is known) and when it was last used. Null for a project that does not exist.
    /// </summary>
    public static JsonObject ProjectJson(string baseDir, string id)
    {
      var p = ProjectStore.Read(baseDir, id);
      if (p == null) return null;
      var files = new JsonArray();
      foreach (var doc in p.Files.OrderByDescending(d => p.LastUsed.TryGetValue(d, out var t) ? t : "", StringComparer.Ordinal))
      {
        p.Paths.TryGetValue(doc, out var path);
        p.LastUsed.TryGetValue(doc, out var used);
        files.Add(new JsonObject
        {
          ["doc"] = doc,
          ["name"] = string.IsNullOrWhiteSpace(path) ? "A file not seen on this computer" : FileName(path),
          ["path"] = path ?? "",
          ["last"] = string.IsNullOrEmpty(used) ? "" : "last opened " + used.Substring(0, Math.Min(10, used.Length)),
        });
      }
      return new JsonObject
      {
        ["id"] = p.Id, ["name"] = p.Name, ["files"] = files,
        ["empty"] = p.Files.Count == 0 ? "No files yet. A chat on a file joins it from the chip under the text box." : "",
        ["memoryOn"] = !p.MemoryOff,
        ["memoryHint"] = p.MemoryOff
          ? "Off: Dwight neither reads nor writes this project's notes. Your own notes still apply."
          : "On: chats in this project read its notes, and Dwight keeps them up to date.",
      };
    }

    private static string FileName(string path)
    {
      var norm = path.Replace('/', '\\');
      var i = norm.LastIndexOf('\\');
      return i < 0 ? norm : norm.Substring(i + 1);
    }

    public static JsonArray Json(IEnumerable<MemoryEntry> entries)
    {
      var arr = new JsonArray();
      foreach (var e in entries)
        arr.Add(new JsonObject
        {
          ["key"] = e.Key, ["label"] = e.Label, ["sentence"] = e.Sentence,
          ["size"] = SizeWords(e.Bytes),
          ["changed"] = e.ChangedUtc == null ? "" : e.ChangedUtc.Value.ToString("d MMM yyyy", System.Globalization.CultureInfo.InvariantCulture),
          ["empty"] = e.Bytes == 0,
          ["lines"] = new JsonArray(e.Lines.Select(l => (JsonNode)JsonValue.Create(l)).ToArray()),
        });
      return arr;
    }

    public static string SizeWords(long bytes) =>
      bytes == 0 ? "Empty" : bytes < 1024 ? bytes + " bytes" : (bytes / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " KB";

    private static string Files(int n) => n == 0 ? "No files yet" : n == 1 ? "1 file" : n + " files";

    public const int MaxShownLines = 60, MaxShownChars = 240;

    /// <summary>
    /// Tharun, 18 Dec: a memory file as the lines it knows, for the Memory page. The front matter, blank lines and Markdown's own marks (a
    /// heading's hashes, a list's dash or number) are left out, so a line reads as a sentence; a very long line is cut with an ellipsis.
    /// </summary>
    public static List<string> Lines(string text)
    {
      var list = new List<string>();
      var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
      var i = 0;
      if (lines.Length > 0 && lines[0].Trim() == "---")
      {
        var end = Array.FindIndex(lines, 1, l => l.Trim() == "---");
        if (end > 0) i = end + 1;
      }
      for (; i < lines.Length && list.Count < MaxShownLines; i++)
      {
        var l = lines[i].Trim();
        l = System.Text.RegularExpressions.Regex.Replace(l, @"^(#{1,6}\s+|[-*+]\s+(\[[ xX]\]\s+)?|\d+[.)]\s+|>\s*)", "").Trim();
        if (l.Length == 0) continue;
        if (l.Length > MaxShownChars) l = l.Substring(0, MaxShownChars - 1).TrimEnd() + "\u2026";
        list.Add(l);
      }
      return list;
    }

    private static MemoryEntry Entry(string key, string label, string sentence, string file)
    {
      var e = new MemoryEntry { Key = key, Label = label, Sentence = sentence };
      try
      {
        if (file != null && File.Exists(file)) { var fi = new FileInfo(file); e.Bytes = fi.Length; e.ChangedUtc = fi.LastWriteTimeUtc; e.Lines = Lines(MemoryStore.ReadOrEmpty(file)); }
      }
      catch { }
      return e;
    }
  }
}
