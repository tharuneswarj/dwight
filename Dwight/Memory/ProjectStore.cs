using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dwight.Memory
{
  /// <summary>One project's record: <c>projects\{id}\project.json</c>.</summary>
  internal sealed class ProjectRecord
  {
    [JsonPropertyName("id")] public string Id { get; set; }
    [JsonPropertyName("name")] public string Name { get; set; }
    [JsonPropertyName("createdUtc")] public string CreatedUtc { get; set; }
    /// <summary>The DocumentIDs of the .gh files tied to it. A file may be in several projects (a loose tie).</summary>
    [JsonPropertyName("files")] public List<string> Files { get; set; } = new List<string>();
    /// <summary>When each file was last used in this project, DocumentID to UTC (ISO 8601).</summary>
    [JsonPropertyName("lastUsed")] public Dictionary<string, string> LastUsed { get; set; } = new Dictionary<string, string>();
    /// <summary>Brief GP: where each file was last seen, DocumentID to full path, so a new file can be matched to a project by its folder.
    /// A hint only: the DocumentID is the tie, and a moved file keeps its projects.</summary>
    [JsonPropertyName("paths")] public Dictionary<string, string> Paths { get; set; } = new Dictionary<string, string>();
    /// <summary>Phase 15 follow-up: the person turned this project's memory off. Its project.md is then neither read into a chat nor
    /// written by dw_memory; the project still groups its files and chats, and the person's own notes still apply.</summary>
    [JsonPropertyName("memoryOff")] public bool MemoryOff { get; set; }
  }

  /// <summary>
  /// THE PROJECTS (phase 15, Brief GO): named containers in Dwight's own data, never a folder on the person's disk. A project has its
  /// own memory (<c>project.md</c>) and the files tied to it. GH-free: the folder and the clock are passed in.
  /// </summary>
  internal static class ProjectStore
  {
    public const int MaxNameLength = 80;
    private static readonly JsonSerializerOptions Json = new JsonSerializerOptions { WriteIndented = true };

    public static string ProjectsDir(string baseDir) => Path.Combine(baseDir, "projects");

    public static List<ProjectRecord> List(string baseDir)
    {
      var list = new List<ProjectRecord>();
      var dir = ProjectsDir(baseDir);
      if (!Directory.Exists(dir)) return list;
      foreach (var d in Directory.GetDirectories(dir))
      {
        var p = Read(baseDir, Path.GetFileName(d));
        if (p != null) list.Add(p);
      }
      return list.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static ProjectRecord Read(string baseDir, string id)
    {
      if (!MemoryPaths.IsPlainId(id)) return null;
      try
      {
        var file = Path.Combine(ProjectsDir(baseDir), id, "project.json");
        if (!File.Exists(file)) return null;
        var p = JsonSerializer.Deserialize<ProjectRecord>(File.ReadAllText(file, Encoding.UTF8));
        if (p == null) return null;
        p.Id = id;   // the folder is the truth
        p.Files = p.Files ?? new List<string>();
        p.LastUsed = p.LastUsed ?? new Dictionary<string, string>();
        p.Paths = p.Paths ?? new Dictionary<string, string>();
        return p;
      }
      catch { return null; }
    }

    public static ProjectRecord FindByName(string baseDir, string name) =>
      string.IsNullOrWhiteSpace(name) ? null : List(baseDir).FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>A new project with a fresh id. The name is the person's; one already in use is refused (null), so names stay a way to find one.</summary>
    public static ProjectRecord Create(string baseDir, string name, DateTime utc, Func<string> newId = null)
    {
      var clean = Clean(name);
      if (clean == null || FindByName(baseDir, clean) != null) return null;
      var p = new ProjectRecord { Id = (newId ?? (() => Guid.NewGuid().ToString("D")))(), Name = clean, CreatedUtc = Stamp(utc) };
      Save(baseDir, p);
      return p;
    }

    public static bool Rename(string baseDir, string id, string name)
    {
      var p = Read(baseDir, id);
      var clean = Clean(name);
      if (p == null || clean == null) return false;
      var other = FindByName(baseDir, clean);
      if (other != null && other.Id != id) return false;
      p.Name = clean;
      Save(baseDir, p);
      return true;
    }

    /// <summary>Turn a project's memory off or back on. False when there is no such project.</summary>
    public static bool SetMemoryOff(string baseDir, string id, bool off)
    {
      var p = Read(baseDir, id);
      if (p == null) return false;
      p.MemoryOff = off;
      Save(baseDir, p);
      return true;
    }

    /// <summary>Tie a file to a project (it may already be in others) and mark it used now.</summary>
    public static bool AddFile(string baseDir, string id, string documentId, DateTime utc, string filePath = null)
    {
      var p = Read(baseDir, id);
      if (p == null || !MemoryPaths.IsPlainId(documentId)) return false;
      if (!p.Files.Contains(documentId)) p.Files.Add(documentId);
      p.LastUsed[documentId] = Stamp(utc);
      if (!string.IsNullOrWhiteSpace(filePath)) p.Paths[documentId] = filePath;
      Save(baseDir, p);
      return true;
    }

    public static bool RemoveFile(string baseDir, string id, string documentId)
    {
      var p = Read(baseDir, id);
      if (p == null || !p.Files.Remove(documentId)) return false;
      p.LastUsed.Remove(documentId);
      p.Paths.Remove(documentId);
      Save(baseDir, p);
      return true;
    }

    /// <summary>
    /// Which project a chat on this file joins (the ruling of 13 December): the only project the file is in; else the one it was last
    /// used in; else none (Brief GP asks the person). Ties on time go to the project made first, so the answer never wobbles.
    /// </summary>
    public static ProjectRecord ChooseFor(string baseDir, string documentId)
    {
      if (string.IsNullOrEmpty(documentId)) return null;
      var holding = List(baseDir).Where(p => p.Files.Contains(documentId)).ToList();
      if (holding.Count <= 1) return holding.FirstOrDefault();
      return holding
        .OrderByDescending(p => p.LastUsed.TryGetValue(documentId, out var t) ? t : "")
        .ThenBy(p => p.CreatedUtc, StringComparer.Ordinal)
        .First();
    }

    /// <summary>
    /// Brief GP's first-chat card: the project to suggest for a file in no project. A project holding another file from the same folder
    /// (the one used most recently there), else the project used most recently of all, else none. Pure: the caller passes the list.
    /// </summary>
    public static ProjectRecord Suggest(IEnumerable<ProjectRecord> projects, string filePath)
    {
      var list = (projects ?? Enumerable.Empty<ProjectRecord>()).ToList();
      if (list.Count == 0) return null;
      var folder = FolderOf(filePath);
      if (folder != null)
      {
        var sameFolder = list
          .Select(p => (p, last: p.Paths.Where(kv => string.Equals(FolderOf(kv.Value), folder, StringComparison.OrdinalIgnoreCase))
                                       .Select(kv => p.LastUsed.TryGetValue(kv.Key, out var t) ? t : "")
                                       .DefaultIfEmpty(null).Max()))
          .Where(x => x.last != null)
          .OrderByDescending(x => x.last, StringComparer.Ordinal).ThenBy(x => x.p.CreatedUtc, StringComparer.Ordinal)
          .Select(x => x.p).FirstOrDefault();
        if (sameFolder != null) return sameFolder;
      }
      return list.OrderByDescending(p => LastUseOf(p), StringComparer.Ordinal).ThenBy(p => p.CreatedUtc, StringComparer.Ordinal).First();
    }

    /// <summary>A name not yet in use: the one asked for, else it with " 2", " 3" and on.</summary>
    public static string UniqueName(string baseDir, string name)
    {
      var clean = Clean(name) ?? "New project";
      if (FindByName(baseDir, clean) == null) return clean;
      for (var n = 2; n < 1000; n++)
      {
        var tryName = clean + " " + n;
        if (tryName.Length <= MaxNameLength && FindByName(baseDir, tryName) == null) return tryName;
      }
      return null;
    }

    // ---- files the person said "No project" for (Brief GP's first-chat card) -----------------------------------------

    private static string DeclinedFile(string baseDir) => Path.Combine(ProjectsDir(baseDir), "no-project.json");

    public static bool IsMarkedNoProject(string baseDir, string documentId) =>
      !string.IsNullOrEmpty(documentId) && ReadDeclined(baseDir).Contains(documentId);

    public static void MarkNoProject(string baseDir, string documentId)
    {
      if (!MemoryPaths.IsPlainId(documentId)) return;
      var set = ReadDeclined(baseDir);
      if (!set.Add(documentId)) return;
      Directory.CreateDirectory(ProjectsDir(baseDir));
      var file = DeclinedFile(baseDir);
      var tmp = file + ".tmp";
      File.WriteAllText(tmp, JsonSerializer.Serialize(set.OrderBy(x => x, StringComparer.Ordinal).ToList(), Json), new UTF8Encoding(false));
      FileCompat.MoveOverwrite(tmp, file);
    }

    private static HashSet<string> ReadDeclined(string baseDir)
    {
      try
      {
        var file = DeclinedFile(baseDir);
        if (!File.Exists(file)) return new HashSet<string>();
        return new HashSet<string>(JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file, Encoding.UTF8)) ?? new List<string>());
      }
      catch { return new HashSet<string>(); }
    }

    /// <summary>The name a new project from this file is offered under: its folder's name, else "New project".</summary>
    public static string NameFromFolder(string filePath)
    {
      var folder = FolderOf(filePath);
      var trimmed = folder?.TrimEnd('\\');
      var name = trimmed == null ? null : trimmed.Substring(trimmed.LastIndexOf('\\') + 1);   // by hand, so it reads Windows paths on any OS
      return string.IsNullOrWhiteSpace(name) || name.EndsWith(":", StringComparison.Ordinal) ? "New project" : name;
    }

    private static string LastUseOf(ProjectRecord p) => p.LastUsed.Values.DefaultIfEmpty(p.CreatedUtc ?? "").Max();

    private static string FolderOf(string filePath)
    {
      if (string.IsNullOrWhiteSpace(filePath)) return null;
      var norm = filePath.Replace('/', '\\');
      var i = norm.LastIndexOf('\\');
      return i <= 0 ? null : norm.Substring(0, i);
    }

    public static string Stamp(DateTime utc) => utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture);

    private static string Clean(string name)
    {
      if (string.IsNullOrWhiteSpace(name)) return null;
      var n = new string(name.Trim().Where(c => !char.IsControl(c)).ToArray());
      return n.Length == 0 || n.Length > MaxNameLength ? null : n;
    }

    private static void Save(string baseDir, ProjectRecord p)
    {
      var dir = Path.Combine(ProjectsDir(baseDir), p.Id);
      Directory.CreateDirectory(dir);
      var file = Path.Combine(dir, "project.json");
      var tmp = file + ".tmp";
      File.WriteAllText(tmp, JsonSerializer.Serialize(p, Json), new UTF8Encoding(false));
      FileCompat.MoveOverwrite(tmp, file);
    }
  }
}
