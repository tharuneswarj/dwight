using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Dwight.Memory
{
  /// <summary>
  /// THE MEMORY PREAMBLE (phase 15, Brief GO): what a chat starts with, in both modes and over MCP. One function builds it, so every
  /// door says the same: workflow, user, project, the file's resume note, in that order, each headed, at most 200 lines or 25 KB in
  /// all. Over the cap, the oldest lines of the longest file go first, and a line says so. GH-free.
  /// </summary>
  internal static class MemoryPreamble
  {
    public const int MaxLines = 200, MaxBytes = 25 * 1024, VerbUserLines = 20;

    /// <summary>The memory rules (Tharun's rulings of 13 December). Sent whenever memory is on, even before anything is saved.</summary>
    public const string Rules =
"Memory: Dwight keeps memory for this person in four files you read and write with dw_memory: /user/user.md (who they are and how " +
"they like to work), /user/workflow.md (the rules of where they work: a studio's or team's standards), /project/project.md (this " +
"project's decisions and facts) and /file/resume.md (where this file was left). Save freely what a later chat should know, without " +
"asking. Put a stated rule where it belongs: a team or studio rule in workflow.md, a personal preference in user.md, a fact of this " +
"project in project.md. Never save secrets (keys, tokens, passwords, licence keys). Before saving personal data about anyone, or " +
"company-confidential details (client names, fees, unreleased work), ask the person and save only what they agree to. Before you " +
"end a long task, update /file/resume.md and the project's \"Where we left off\".";

    public const string Intro =
      "Your memory (Dwight's, kept on this computer; update it with dw_memory when you learn something a later chat should know):";

    /// <summary>The preamble, or "" when every file is empty.</summary>
    public static string Build(string workflow, string user, string project, string projectName, string resume)
    {
      var parts = new List<(string Head, List<string> Lines)>
      {
        ("## /user/workflow.md - the rules of where the person works", Lines(workflow)),
        ("## /user/user.md - the person", Lines(user)),
        ("## /project/project.md - project \"" + (projectName ?? "") + "\"", Lines(project)),
        ("## /file/resume.md - where this file was left", Lines(resume)),
      };
      if (projectName == null) parts[2] = (parts[2].Head, new List<string>());
      parts = parts.Where(p => p.Lines.Count > 0).ToList();
      if (parts.Count == 0) return "";

      var cut = 0;
      while (Size(parts, out var lines, out var bytes) && (lines > MaxLines || bytes > MaxBytes))
      {
        // The longest file loses its oldest line (the top), so the newest notes survive.
        var longest = parts.OrderByDescending(p => p.Lines.Count).ThenBy(p => parts.IndexOf(p)).First();
        if (longest.Lines.Count == 0) break;
        longest.Lines.RemoveAt(0);
        cut++;
      }

      var sb = new StringBuilder(Intro);
      if (cut > 0) sb.Append("\n(").Append(cut).Append(" older line").Append(cut == 1 ? "" : "s").Append(" left out to fit; read the whole file with dw_memory view.)");
      foreach (var p in parts.Where(p => p.Lines.Count > 0))
      {
        sb.Append("\n\n").Append(p.Head);
        foreach (var l in p.Lines) sb.Append('\n').Append(l);
      }
      return sb.ToString();
    }

    /// <summary>A verb's slice: only the first 20 lines of user.md, so Explain and the rest know who they talk to and nothing more.</summary>
    public static string ForVerb(string user)
    {
      var lines = Lines(user).Take(VerbUserLines).ToList();
      return lines.Count == 0 ? "" : "What the person has told Dwight about themselves:\n" + string.Join("\n", lines);
    }

    private static bool Size(List<(string Head, List<string> Lines)> parts, out int lines, out int bytes)
    {
      lines = 2 + parts.Sum(p => p.Lines.Count + 2);   // the intro and the cut line, then a blank line and a heading per file
      bytes = Encoding.UTF8.GetByteCount(Intro) + parts.Sum(p => Encoding.UTF8.GetByteCount(p.Head) + p.Lines.Sum(l => Encoding.UTF8.GetByteCount(l) + 1) + 2);
      return true;
    }

    private static List<string> Lines(string s) =>
      string.IsNullOrWhiteSpace(s) ? new List<string>() : s.Replace("\r\n", "\n").Trim('\n').Split('\n').ToList();
  }
}
