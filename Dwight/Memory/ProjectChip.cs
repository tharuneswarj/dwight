using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Dwight.Memory
{
  /// <summary>What the chip and the first-chat card need to know about a chat. Read by the host; decided here.</summary>
  internal sealed class ProjectChipInput
  {
    public IReadOnlyList<ProjectRecord> Projects { get; set; }
    /// <summary>The chat's file's DocumentID, or null for a chat with no file.</summary>
    public string DocumentKey { get; set; }
    public string FilePath { get; set; }
    /// <summary>The chat's own choice: null when it has made none (the file's project stands), "" for no project, else a project id.</summary>
    public string ThreadProjectId { get; set; }
    public bool Incognito { get; set; }
    /// <summary>The person said "No project" for this file on the first-chat card.</summary>
    public bool FileMarkedNoProject { get; set; }
    /// <summary>The chat has had a turn. The card is for a first chat only.</summary>
    public bool HasTurns { get; set; }
    /// <summary>A project chat with no file: it stays in its project, so the chip offers no move.</summary>
    public bool ProjectChat { get; set; }
  }

  /// <summary>
  /// THE PROJECT CHIP AND THE FIRST-CHAT CARD (phase 15, Brief GP): which project a chat is in, the chip's words and menu, and whether the
  /// card shows. Pure and GH-free; the host reads the store and the thread, the shell places what this returns.
  /// </summary>
  internal static class ProjectChip
  {
    public const string NoProject = "No project";
    public const string WithoutMemory = "Without memory";
    public const int RecentCount = 5;

    /// <summary>The project a chat is in: its own choice if it made one and the project still exists, else the file's (the only one, else the
    /// last used), else none.</summary>
    public static ProjectRecord Effective(ProjectChipInput i)
    {
      var all = i.Projects ?? new List<ProjectRecord>();
      if (i.ThreadProjectId != null)
        return i.ThreadProjectId.Length == 0 ? null : all.FirstOrDefault(p => p.Id == i.ThreadProjectId);
      if (string.IsNullOrEmpty(i.DocumentKey)) return null;
      var holding = all.Where(p => p.Files.Contains(i.DocumentKey)).ToList();
      if (holding.Count <= 1) return holding.FirstOrDefault();
      return holding.OrderByDescending(p => p.LastUsed.TryGetValue(i.DocumentKey, out var t) ? t : "")
                    .ThenBy(p => p.CreatedUtc, StringComparer.Ordinal).First();
    }

    /// <summary>The first-chat card shows for a chat's file that is in no project and was never marked "No project", before the chat's first
    /// turn and only while the chat has made no choice of its own. Never in a chat without memory.</summary>
    public static bool CardShows(ProjectChipInput i) =>
      !i.Incognito && !i.HasTurns && i.ThreadProjectId == null && !string.IsNullOrEmpty(i.DocumentKey) && !i.FileMarkedNoProject &&
      !(i.Projects ?? new List<ProjectRecord>()).Any(p => p.Files.Contains(i.DocumentKey));

    public static JsonObject Json(ProjectChipInput i)
    {
      var all = i.Projects ?? new List<ProjectRecord>();
      var current = i.Incognito ? null : Effective(i);
      var o = new JsonObject
      {
        ["text"] = i.Incognito ? WithoutMemory : current?.Name ?? NoProject,
        ["title"] = i.Incognito ? "This chat reads and saves no memory." :
                    current == null ? "This chat is in no project, so it reads only your own and your workflow memory." :
                    "This chat reads and saves the memory of the project \"" + current.Name + "\".",
        ["incognito"] = i.Incognito,
      };
      if (i.ProjectChat && current != null) o["title"] = "A chat in the project \"" + current.Name + "\" with no file. It reads and saves that project's memory.";
      var choices = new JsonArray();
      if (!i.Incognito && !i.ProjectChat)
      {
        var mine = string.IsNullOrEmpty(i.DocumentKey) ? new List<ProjectRecord>() : all.Where(p => p.Files.Contains(i.DocumentKey)).ToList();
        foreach (var p in mine) choices.Add(Choice("p:" + p.Id, p.Name, "This file's projects", current?.Id == p.Id));
        var recent = all.Where(p => !mine.Contains(p))
                        .OrderByDescending(p => p.LastUsed.Values.DefaultIfEmpty(p.CreatedUtc ?? "").Max(), StringComparer.Ordinal)
                        .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                        .Take(RecentCount);
        foreach (var p in recent) choices.Add(Choice("p:" + p.Id, p.Name, "Recent projects", current?.Id == p.Id));
        choices.Add(Choice("none", NoProject, "", current == null));
        choices.Add(Choice("new", "New project", "", false));
      }
      choices.Add(Choice("incognito", "New chat without memory", "", false));
      choices.Add(Choice("manage", "Manage projects", "", false));
      o["choices"] = choices;

      if (CardShows(i))
      {
        var suggest = ProjectStore.Suggest(all, i.FilePath);
        var card = new JsonObject { ["newName"] = ProjectStore.NameFromFolder(i.FilePath) };
        if (suggest != null) { card["suggestId"] = suggest.Id; card["suggestName"] = suggest.Name; }
        o["card"] = card;
      }
      return o;
    }

    private static JsonObject Choice(string id, string label, string group, bool on)
    {
      var c = new JsonObject { ["id"] = id, ["label"] = label, ["on"] = on };
      if (!string.IsNullOrEmpty(group)) c["group"] = group;
      return c;
    }

    /// <summary>The words a memory chip says under a turn, by the file it wrote.</summary>
    public static string ChipWords(string canonicalPath)
    {
      var k = MemoryPaths.Parse(canonicalPath);
      switch (k)
      {
        case MemoryPathKind.Project: return "Saved to project memory";
        case MemoryPathKind.User: return "Saved to your memory";
        case MemoryPathKind.Workflow: return "Saved to workflow memory";
        case MemoryPathKind.Resume: return "Saved a note on this file";
        default: return "Saved to memory";
      }
    }
  }
}
