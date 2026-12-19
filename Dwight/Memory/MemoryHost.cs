using System;
using System.IO;
using Dwight.Agent;
using Dwight.Config;

namespace Dwight.Memory
{
  /// <summary>
  /// The Rhino side of memory (phase 15, Brief GO): whether it is on, where it lives, and the context of a call (the active file and
  /// the project its chat joins). Everything that decides is in the GH-free cores; this reads Grasshopper and the settings only.
  /// </summary>
  internal static class MemoryHost
  {
    /// <summary>The gate's test hook: Rhino started with this variable set to 1 has memory on without anyone writing settings.json.</summary>
    public const string PreviewVariable = "DWIGHT_PROJECTS_PREVIEW";

    public static string BaseDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dwight");

    public static bool On
    {
      get
      {
        try { if (Environment.GetEnvironmentVariable(PreviewVariable) == "1") return true; } catch { }
        try { return DwightSettings.Current.ProjectsPreview; } catch { return false; }
      }
    }

    /// <summary>The active Grasshopper file's DocumentID, or null with no file open.</summary>
    public static string ActiveDocumentKey()
    {
      try
      {
        var doc = Grasshopper.Instances.ActiveCanvas?.Document;
        return doc == null ? null : doc.DocumentID.ToString("D");
      }
      catch { return null; }
    }

    public static MemoryContext Context(string projectName = null) => Context(projectName, ChatMemory.Current);

    /// <summary>A named project wins; else a Dwight chat's own project (Brief GP); else the file's.</summary>
    public static MemoryContext Context(string projectName, ChatMemoryScope chat)
    {
      var key = ActiveDocumentKey();
      var project = !string.IsNullOrWhiteSpace(projectName) ? ProjectStore.FindByName(BaseDir, projectName)
                  : chat != null ? (chat.ProjectId == null ? null : ProjectStore.Read(BaseDir, chat.ProjectId))
                  : ProjectStore.ChooseFor(BaseDir, key);
      string token = null;
      try { token = Dwight.Mcp.McpSettings.Load(Dwight.Mcp.McpSettings.DefaultPath)?.Token; } catch { }
      return new MemoryContext { BaseDir = BaseDir, DocumentKey = key, ProjectId = project?.Id, ProjectName = project?.Name,
                                 ProjectMemoryOff = project?.MemoryOff == true, McpToken = token };
    }

    /// <summary>dw_memory. Off, it says so and touches nothing. A named project that does not exist is refused with the names that do.</summary>
    public static ToolResult Run(System.Text.Json.Nodes.JsonObject args)
    {
      if (!On) return ToolResult.Fail(ToolErrors.PreconditionRefused, MemoryStore.Off);
      if (ChatMemory.Current?.Incognito == true) return ToolResult.Fail(ToolErrors.PreconditionRefused, ChatMemory.IncognitoRefusal);
      string projectName = null;
      try { projectName = (args?["project"] as System.Text.Json.Nodes.JsonValue)?.GetValue<string>(); } catch { }
      if (!string.IsNullOrWhiteSpace(projectName) && ProjectStore.FindByName(BaseDir, projectName) == null)
        return ToolResult.Fail(ToolErrors.InvalidArgs, "No project named \"" + projectName + "\". The projects are: " +
          string.Join(", ", ProjectStore.List(BaseDir).ConvertAll(p => p.Name)) + ".");
      return MemoryStore.Run(args, Context(projectName), () => DateTime.UtcNow);
    }

    /// <summary>The preamble for the active file, or "" when memory is off or holds nothing. Never throws.</summary>
    public static string Preamble() => Preamble(ChatMemory.Current);

    /// <summary>Brief GP: the preamble a Dwight chat's turn starts with, from the chat's own scope. A chat without memory gets none.</summary>
    public static string Preamble(ChatMemoryScope chat)
    {
      try
      {
        if (!On || chat?.Incognito == true) return "";
        var c = Context(null, chat);
        string Read(MemoryPathKind k) => MemoryStore.ReadOrEmpty(MemoryStore.Where(c, k, out _));
        var body = MemoryPreamble.Build(Read(MemoryPathKind.Workflow), Read(MemoryPathKind.User),
          c.ProjectId == null || c.ProjectMemoryOff ? null : Read(MemoryPathKind.Project), c.ProjectMemoryOff ? null : c.ProjectName,
          c.DocumentKey == null ? null : Read(MemoryPathKind.Resume));
        return MemoryPreamble.Rules + (body.Length == 0 ? "" : "\n\n" + body);
      }
      catch { return ""; }
    }

    /// <summary>A verb's slice: the first lines of user.md only.</summary>
    public static string ForVerb()
    {
      try { return On ? MemoryPreamble.ForVerb(MemoryStore.ReadOrEmpty(Path.Combine(BaseDir, "user", "user.md"))) : ""; } catch { return ""; }
    }
  }
}
