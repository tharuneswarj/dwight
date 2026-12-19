using System;
using System.IO;

namespace Dwight.Memory
{
  /// <summary>What a virtual memory path names.</summary>
  internal enum MemoryPathKind { None, UserFolder, User, Workflow, ProjectFolder, Project, FileFolder, Resume, Root }

  /// <summary>
  /// THE VIRTUAL PATHS of dw_memory (phase 15, Brief GO). Only these exist: <c>/user/user.md</c>, <c>/user/workflow.md</c>,
  /// <c>/project/project.md</c>, <c>/file/resume.md</c>, their three folders, and <c>/</c>. Nothing a model writes can name a place on
  /// the disk: the physical path is built here from Dwight's own folder and ids, never from the text. GH-free.
  /// </summary>
  internal static class MemoryPaths
  {
    public const string UserFile = "/user/user.md", WorkflowFile = "/user/workflow.md", ProjectFile = "/project/project.md", ResumeFile = "/file/resume.md";

    /// <summary>The one sentence every refusal of a path carries.</summary>
    public const string Allowed = "The memory paths are /user/user.md, /user/workflow.md, /project/project.md and /file/resume.md (and the folders /user, /project, /file).";

    /// <summary>Parse a path a model gave. Anything that is not exactly one of the names (after trimming a trailing slash) is None:
    /// no "..", no encoded characters, no backslashes, no other extension, no case games beyond lower-casing.</summary>
    public static MemoryPathKind Parse(string path)
    {
      if (string.IsNullOrWhiteSpace(path)) return MemoryPathKind.None;
      var p = path.Trim();
      if (p.IndexOf('%') >= 0 || p.IndexOf('\\') >= 0 || p.IndexOf(':') >= 0 || p.IndexOf("..", StringComparison.Ordinal) >= 0 || p.IndexOf('\0') >= 0)
        return MemoryPathKind.None;
      if (p.Length > 1 && p.EndsWith("/", StringComparison.Ordinal)) p = p.Substring(0, p.Length - 1);
      switch (p.ToLowerInvariant())
      {
        case "/": return MemoryPathKind.Root;
        case "/user": return MemoryPathKind.UserFolder;
        case UserFile: return MemoryPathKind.User;
        case WorkflowFile: return MemoryPathKind.Workflow;
        case "/project": return MemoryPathKind.ProjectFolder;
        case ProjectFile: return MemoryPathKind.Project;
        case "/file": return MemoryPathKind.FileFolder;
        case ResumeFile: return MemoryPathKind.Resume;
        default: return MemoryPathKind.None;
      }
    }

    public static bool IsFile(MemoryPathKind k) => k == MemoryPathKind.User || k == MemoryPathKind.Workflow || k == MemoryPathKind.Project || k == MemoryPathKind.Resume;

    public static string Canonical(MemoryPathKind k)
    {
      switch (k)
      {
        case MemoryPathKind.User: return UserFile;
        case MemoryPathKind.Workflow: return WorkflowFile;
        case MemoryPathKind.Project: return ProjectFile;
        case MemoryPathKind.Resume: return ResumeFile;
        case MemoryPathKind.UserFolder: return "/user";
        case MemoryPathKind.ProjectFolder: return "/project";
        case MemoryPathKind.FileFolder: return "/file";
        case MemoryPathKind.Root: return "/";
        default: return null;
      }
    }

    /// <summary>The size a file may grow to: 25 KB, and 1,500 characters for the resume note.</summary>
    public static int CapOf(MemoryPathKind k) => k == MemoryPathKind.Resume ? MaxResumeChars : MaxFileBytes;

    public const int MaxFileBytes = 25 * 1024, MaxResumeChars = 1500;

    /// <summary>Where a file lives under Dwight's folder. projectId and documentKey come from Dwight's own records (a GUID and a
    /// DocumentID), and are checked to be plain ids so no text can steer the path. Null when the path has no file here (no project,
    /// no document).</summary>
    public static string Physical(string baseDir, MemoryPathKind k, string projectId, string documentKey)
    {
      switch (k)
      {
        case MemoryPathKind.User: return Path.Combine(baseDir, "user", "user.md");
        case MemoryPathKind.Workflow: return Path.Combine(baseDir, "user", "workflow.md");
        case MemoryPathKind.Project: return IsPlainId(projectId) ? Path.Combine(baseDir, "projects", projectId, "project.md") : null;
        case MemoryPathKind.Resume: return IsPlainId(documentKey) ? Path.Combine(baseDir, "resume", documentKey + ".md") : null;
        default: return null;
      }
    }

    /// <summary>A GUID-like id: letters, digits and hyphens only, 1 to 64 characters.</summary>
    public static bool IsPlainId(string id)
    {
      if (string.IsNullOrEmpty(id) || id.Length > 64) return false;
      foreach (var c in id) if (!(char.IsLetterOrDigit(c) && c < 128) && c != '-') return false;
      return true;
    }
  }
}
