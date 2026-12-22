using System.Collections.Generic;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief FY part 2 (GH-free): every argument list Dwight starts Claude Code with, as a list and never a command string (started with
  /// <c>ProcessStartInfo.ArgumentList</c>). ADR-110: never <c>--bare</c>, which does not use the subscription sign-in. A verb runs as one
  /// stream-json conversation with no tools, no MCP servers, no slash commands and no saved session; Brief FW measured a cold one-shot
  /// <c>-p</c> at 10 to 15 s and a second message in a running process at under 1 s to first text, so a conversation, not a one-shot.
  /// </summary>
  internal static class ClaudeCodeArgs
  {
    /// <summary>Longest system text or schema carried as an argument. Windows caps a command line at 32,767 characters; anything longer
    /// rides the first message instead (<see cref="ClaudeCodeProvider"/>).</summary>
    public const int MaxArgChars = 12_000;

    public static List<string> Conversation(string model, string system, string schemaJson)
    {
      var a = new List<string>
      {
        "-p",
        "--input-format", "stream-json",
        "--output-format", "stream-json",
        "--verbose",
        "--tools", "",
        "--strict-mcp-config",
        "--disable-slash-commands",
        "--no-session-persistence",
        // Brief GM: only the person's own user settings (sign-in, proxy, env), never a project's or a local one. Dwight's work folder
        // has none, so this is belt and braces; CLAUDE.md and auto memory are kept out by Environment below.
        "--setting-sources", "user",
      };
      AddModel(a, model);
      if (!string.IsNullOrEmpty(system) && system.Length <= MaxArgChars) { a.Add("--append-system-prompt"); a.Add(system); }
      if (!string.IsNullOrEmpty(schemaJson) && schemaJson.Length <= MaxArgChars) { a.Add("--json-schema"); a.Add(schemaJson); }
      return a;
    }

    /// <summary>
    /// Brief GR, opened by Brief GT (Tharun's ruling of 18 December 2026: Run on: Claude Code is the whole of Claude Code): one conversation
    /// per chat thread with everything the person's own Claude Code has, their tools, web, MCP servers, plugins, skills and permission
    /// rules, plus Dwight's private chat endpoint, whose tools run without asking. What their rules would ask about comes to Dwight as a
    /// question (<c>--permission-prompt-tool stdio</c>) and is shown in the chat. Never <c>--dangerously-skip-permissions</c>.
    /// The person's own Connect entry and plugin for Dwight are left out of this one conversation, or every Dwight tool would be there twice
    /// and the second set would find the canvas locked by the first; the config's "dwight" replaces an entry of that name, and
    /// <see cref="NoDwightPlugin"/> switches the plugin off (both measured on 2.1.355).
    /// </summary>
    /// <param name="folderTrusted">The person trusted this folder in Claude Code, so its own settings load too (<see cref="EngineFolder"/>).</param>
    public static List<string> Chat(string model, string system, string mcpConfigJson, bool folderTrusted = false)
    {
      var a = new List<string>
      {
        "-p",
        "--input-format", "stream-json",
        "--output-format", "stream-json",
        "--verbose",
        "--mcp-config", mcpConfigJson ?? "{}",
        "--allowedTools", ChatTools,
        "--permission-prompt-tool", "stdio",
        "--settings", NoDwightPlugin,
        "--no-session-persistence",
      };
      AddModel(a, model);
      if (!folderTrusted) { a.Add("--setting-sources"); a.Add("user"); }
      if (!string.IsNullOrEmpty(system) && system.Length <= MaxArgChars) { a.Add("--append-system-prompt"); a.Add(system); }
      return a;
    }

    /// <summary>Settings for the chat's conversation only: the plugin Connect Claude Code installs is off in it.</summary>
    public const string NoDwightPlugin = "{\"enabledPlugins\":{\"dwight@skills-dir\":false}}";

    /// <summary>The chat's environment: the person's own CLAUDE.md and memory load, as in their own window. Background commands are off,
    /// because nothing would report them once the turn has ended. Windows does not look for a program in the working folder first, which
    /// holds the person's files and not programs they chose.</summary>
    public static Dictionary<string, string> ChatEnvironment() => new Dictionary<string, string>
    {
      ["CLAUDE_CODE_DISABLE_BACKGROUND_TASKS"] = "1",
      ["NoDefaultCurrentDirectoryInExePath"] = "1",
    };

    /// <summary>The one MCP server name the chat's Claude Code knows, and the tool pattern it may call without asking.</summary>
    public const string ChatServer = "dwight";
    public const string ChatTools = "mcp__dwight__*";

    /// <summary>The inline MCP config for <see cref="Chat"/>: Dwight's private endpoint over HTTP with its bearer token.</summary>
    public static string ChatMcpConfig(string url, string token) =>
      new System.Text.Json.Nodes.JsonObject
      {
        ["mcpServers"] = new System.Text.Json.Nodes.JsonObject
        {
          [ChatServer] = new System.Text.Json.Nodes.JsonObject
          {
            ["type"] = "http",
            ["url"] = url ?? "",
            ["headers"] = new System.Text.Json.Nodes.JsonObject { ["Authorization"] = "Bearer " + (token ?? "") },
          },
        },
      }.ToJsonString();

    /// <summary>A tool name as Claude Code reports it (<c>mcp__dwight__gh_connect</c>), as Dwight names it (<c>gh_connect</c>).</summary>
    public static string ToolName(string reported)
    {
      const string prefix = "mcp__" + ChatServer + "__";
      return reported != null && reported.StartsWith(prefix, System.StringComparison.Ordinal) ? reported.Substring(prefix.Length) : reported;
    }

    /// <summary>Brief GM (phase 15): Dwight is the one owner of memory in its own runs. Every conversation it starts carries these, so
    /// Claude Code's auto memory neither loads nor writes (it would pile every Grasshopper file into one folder under
    /// <c>~/.claude/projects/</c>), and no <c>CLAUDE.md</c> (the person's coding instructions) leaks into Grasshopper work.
    /// <paramref name="useOwnClaudeMd"/> is the person's opt-in (Settings, Advanced): their <c>CLAUDE.md</c> files load again; auto
    /// memory stays off either way.</summary>
    public static Dictionary<string, string> Environment(bool useOwnClaudeMd)
    {
      var e = new Dictionary<string, string> { [DisableAutoMemory] = "1" };
      if (!useOwnClaudeMd) e[DisableClaudeMds] = "1";
      return e;
    }

    public const string DisableAutoMemory = "CLAUDE_CODE_DISABLE_AUTO_MEMORY";
    public const string DisableClaudeMds = "CLAUDE_CODE_DISABLE_CLAUDE_MDS";

    public static List<string> AuthStatus() => new List<string> { "auth", "status" };

    public static List<string> SignIn() => new List<string> { "auth", "login" };

    /// <summary>17 Dec: Claude Code reaches Dwight through dwight-mcp.exe over stdio, one entry for every open Rhino, so a port move or
    /// a new token never breaks it (the relay reads mcp.json each call). No token is in the entry.</summary>
    public static List<string> McpAdd(string name, string launcherExe) =>
      new List<string> { "mcp", "add", "--scope", "user", name, "--", launcherExe };

    public static List<string> McpRemove(string name) => new List<string> { "mcp", "remove", "--scope", "user", name };

    /// <summary>Brief GU: no model picked asks for none, so Claude Code uses the person's own choice there, or its default.</summary>
    private static void AddModel(List<string> a, string model)
    {
      if (string.IsNullOrWhiteSpace(model)) return;
      a.Add("--model"); a.Add(model.Trim());
    }

    /// <summary>Brief GU: Claude Code started only to be asked which models it offers (<see cref="EngineModels.ClaudeQuestion"/>). It gets no
    /// message, so no turn runs, and none of the person's MCP servers or hooks start for it.</summary>
    public static List<string> ModelList() => new List<string>
    {
      "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
      "--tools", "", "--strict-mcp-config", "--no-session-persistence", "--setting-sources", "user", "--settings", "{\"disableAllHooks\":true}",
    };

    /// <summary>One argument quoted for a Windows command line as <c>CommandLineToArgvW</c> splits it (the rule the spike's
    /// <c>Quote-Arg</c> used, measured to carry a JSON schema intact). Used where <c>ProcessStartInfo.ArgumentList</c> does not exist
    /// (.NET Framework 4.8, the Rhino 7 build).</summary>
    public static string Quote(string arg)
    {
      if (arg == null) arg = "";
      if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '\v', '"' }) < 0) return arg;
      var sb = new System.Text.StringBuilder("\"");
      for (var i = 0; i < arg.Length; i++)
      {
        var slashes = 0;
        while (i < arg.Length && arg[i] == '\\') { slashes++; i++; }
        if (i == arg.Length) { sb.Append('\\', slashes * 2); break; }
        if (arg[i] == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
        else { sb.Append('\\', slashes); sb.Append(arg[i]); }
      }
      return sb.Append('"').ToString();
    }

    /// <summary>A whole argument list as one Windows command line.</summary>
    public static string CommandLine(IEnumerable<string> args)
    {
      var parts = new List<string>();
      foreach (var a in args ?? new List<string>()) parts.Add(Quote(a));
      return string.Join(" ", parts);
    }
  }
}
