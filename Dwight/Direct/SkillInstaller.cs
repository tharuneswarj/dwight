using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dwight.Direct
{
  /// <summary>
  /// BRIEF GQ: "Install Dwight skills". Writes the skill library to disk for agents that read skills from folders, which is also
  /// how a person gets them in <c>claude -p</c> and in clients that don't speak the MCP Skills extension yet.
  /// <list type="bullet">
  /// <item>Claude Code: a plugin folder (<c>.claude-plugin/plugin.json</c>, <c>skills/&lt;name&gt;/SKILL.md</c>, and a <c>.mcp.json</c>
  /// with Dwight's server) at <c>~/.claude/skills/dwight</c>, where Claude Code loads it in place as a skills-directory plugin.
  /// Its skills show as <c>/dwight:&lt;skill&gt;</c>.</item>
  /// <item>Codex and other Agent Skills readers: each skill as <c>~/.agents/skills/dwight-&lt;name&gt;/SKILL.md</c>.</item>
  /// </list>
  /// Never touches a folder Dwight did not write: every folder it writes carries a marker file, and a folder that exists without
  /// one is refused. GH-free; the paths are parameters so the tests write to a temp folder.
  /// </summary>
  internal static class SkillInstaller
  {
    public const string Marker = ".dwight-installed";
    public const string PluginName = "dwight";

    public static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    public static string ClaudePluginFolder(string home = null) => Path.Combine(home ?? Home, ".claude", "skills", PluginName);
    public static string AgentsSkillsFolder(string home = null) => Path.Combine(home ?? Home, ".agents", "skills");

    internal sealed class Result
    {
      public bool Ok;
      public string Message;
      public List<string> Written = new List<string>();
    }

    /// <summary>The server connection the plugin carries: the same as the connect command, by url and bearer header.</summary>
    internal sealed class Server
    {
      public string Name;
      public string Url;
      public string Token;
      public string Command;   // 17 Dec: when set, the plugin starts dwight-mcp.exe over stdio instead of http with a token
    }

    private static readonly JsonSerializerOptions Indented = new JsonSerializerOptions { WriteIndented = true };

    /// <summary>A folder Dwight may write: missing, empty, or carrying Dwight's marker.</summary>
    public static bool Ours(string folder) =>
      !Directory.Exists(folder) || File.Exists(Path.Combine(folder, Marker)) || !Directory.EnumerateFileSystemEntries(folder).Any();

    /// <summary>Is the Claude Code plugin installed (Dwight's marker present)?</summary>
    public static bool ClaudeInstalled(string home = null) => File.Exists(Path.Combine(ClaudePluginFolder(home), Marker));

    /// <summary>Write the Claude Code plugin folder whole, replacing an earlier install of Dwight's. <paramref name="server"/> null leaves
    /// out the <c>.mcp.json</c>.</summary>
    public static Result InstallClaude(IReadOnlyList<Skill> skills, Server server, string version, string home = null)
    {
      var folder = ClaudePluginFolder(home);
      var r = new Result();
      if (!Ours(folder))
        return Fail(r, "Dwight did not write " + folder + ", so it left it alone. Move it aside and install again.");
      try
      {
        var tmp = folder + ".tmp-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        Directory.CreateDirectory(tmp);
        Write(tmp, ".claude-plugin/plugin.json", new JsonObject
        {
          ["name"] = PluginName,
          ["description"] = "Dwight's skills for Grasshopper and Rhino, and its MCP server.",
          ["version"] = string.IsNullOrWhiteSpace(version) ? "1.0.0" : version,
          ["author"] = new JsonObject { ["name"] = "Dwight" },
        }.ToJsonString(Indented), r);
        foreach (var s in skills)
        {
          Write(tmp, "skills/" + s.Name + "/SKILL.md", s.Raw, r);
          foreach (var f in s.Files) Write(tmp, "skills/" + s.Name + "/" + f.Key, f.Value, r);
        }
        if (server != null)
          Write(tmp, ".mcp.json", new JsonObject
          {
            ["mcpServers"] = new JsonObject
            {
              [server.Name] = string.IsNullOrEmpty(server.Command)
                ? new JsonObject
                {
                  ["type"] = "http",
                  ["url"] = server.Url,
                  ["headers"] = new JsonObject { ["Authorization"] = "Bearer " + server.Token },
                }
                : new JsonObject { ["command"] = server.Command, ["args"] = new JsonArray() },
            },
          }.ToJsonString(Indented), r);
        Write(tmp, Marker, "Written by Dwight. Connect Claude Code again from Dwight > Settings > MCP to update it.\n", r);

        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        Directory.Move(tmp, folder);
        r.Written = r.Written.Select(p => p.Replace(tmp, folder)).ToList();
        r.Ok = true;
        r.Message = "Dwight's " + skills.Count + " skills are installed for Claude Code at " + folder +
                    ". Start a new Claude Code session (or run /reload-plugins); they show as /dwight:<skill>.";
        return r;
      }
      catch (Exception ex) { return Fail(r, "Dwight could not write " + folder + ": " + ex.Message); }
    }

    /// <summary>Copy each skill to <c>~/.agents/skills/dwight-&lt;name&gt;</c>, with the frontmatter name changed to match its folder.
    /// A folder there that Dwight did not write is skipped and named.</summary>
    public static Result InstallAgents(IReadOnlyList<Skill> skills, string home = null)
    {
      var root = AgentsSkillsFolder(home);
      var r = new Result();
      var skipped = new List<string>();
      try
      {
        Directory.CreateDirectory(root);
        foreach (var s in skills)
        {
          var name = AgentsName(s.Name);
          var folder = Path.Combine(root, name);
          if (!Ours(folder)) { skipped.Add(name); continue; }
          if (Directory.Exists(folder)) Directory.Delete(folder, true);
          Write(folder, "SKILL.md", Renamed(s.Raw, s.Name, name), r);
          foreach (var f in s.Files) Write(folder, f.Key, f.Value, r);
          Write(folder, Marker, "Written by Dwight.\n", r);
        }
      }
      catch (Exception ex) { return Fail(r, "Dwight could not write " + root + ": " + ex.Message); }
      r.Ok = skipped.Count == 0;
      r.Message = "Dwight's skills are installed for Codex and other agents at " + root + " as dwight-<skill>." +
                  (skipped.Count == 0 ? "" : " Left alone, because Dwight did not write them: " + string.Join(", ", skipped) + ".");
      return r;
    }

    /// <summary>Tharun, 18 Dec (Disconnect): take out the Claude Code plugin folder, only when Dwight's marker says Dwight wrote it.</summary>
    public static Result UninstallClaude(string home = null)
    {
      var folder = ClaudePluginFolder(home);
      var r = new Result();
      if (!Directory.Exists(folder)) { r.Ok = true; r.Message = "Claude Code was not connected."; return r; }
      if (!File.Exists(Path.Combine(folder, Marker))) return Fail(r, "Dwight did not write " + folder + ", so it left it alone.");
      try { Directory.Delete(folder, true); }
      catch (Exception ex) { return Fail(r, "Dwight could not remove " + folder + ": " + ex.Message); }
      r.Ok = true;
      r.Message = "Claude Code is disconnected from Dwight: its Dwight plugin is removed. Start a new Claude Code session (or run /reload-plugins).";
      return r;
    }

    /// <summary>Take out the <c>dwight-*</c> skills under <c>~/.agents/skills</c> that carry Dwight's marker; others stay.</summary>
    public static int UninstallAgents(string home = null)
    {
      var root = AgentsSkillsFolder(home);
      var n = 0;
      try
      {
        if (!Directory.Exists(root)) return 0;
        foreach (var d in Directory.GetDirectories(root, PluginName + "-*"))
          if (File.Exists(Path.Combine(d, Marker))) { try { Directory.Delete(d, true); n++; } catch { } }
      }
      catch { }
      return n;
    }

    /// <summary>The folder name under <c>~/.agents/skills</c>: <c>dwight-&lt;name&gt;</c>, without doubling a name that already starts so.</summary>
    internal static string AgentsName(string skill) =>
      skill.StartsWith(PluginName + "-", StringComparison.Ordinal) ? skill : PluginName + "-" + skill;

    /// <summary>The SKILL.md with its frontmatter <c>name:</c> line changed (Agent Skills asks the name to match the folder).</summary>
    internal static string Renamed(string raw, string from, string to)
    {
      var lines = (raw ?? "").Split('\n');
      for (var i = 1; i < lines.Length && lines[i].TrimEnd('\r').Trim() != "---"; i++)
        if (lines[i].StartsWith("name:", StringComparison.Ordinal))
        {
          var cr = lines[i].EndsWith("\r", StringComparison.Ordinal) ? "\r" : "";
          lines[i] = "name: " + to + cr;
          break;
        }
      return string.Join("\n", lines);
    }

    private static void Write(string root, string relative, string text, Result r)
    {
      var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
      Directory.CreateDirectory(Path.GetDirectoryName(path));
      File.WriteAllText(path, text ?? "", new UTF8Encoding(false));
      r.Written.Add(path);
    }

    private static Result Fail(Result r, string message) { r.Ok = false; r.Message = message; return r; }
  }
}
