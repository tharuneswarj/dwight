using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dwight.Mcp
{
  /// <summary>
  /// The MCP server's own small file, <c>%APPDATA%\Dwight\mcp.json</c> (ADR-109): the port, the bearer token and
  /// whether to start with Grasshopper. The token is not an API key and never leaves the machine; it is kept
  /// across runs so the one-line connect command a person pasted into their agent keeps working. Never logged,
  /// never shown in a history row. GH-free, so the file's behaviour is tested headless.
  /// </summary>
  internal sealed class McpSettings
  {
    public const int DefaultPort = 3017;

    /// <summary>
    /// RHINO 7 PORT, PHASE 2: Rhino 7 and Rhino 8 can run together, each with its own MCP server, so each needs its own port,
    /// token file and server name - one agent can then be connected to both. Rhino 8 keeps exactly what it had (3017,
    /// <c>mcp.json</c>, "dwight"); any other Rhino N gets 3017 + (N - 8) for N above 8 and 3018 for Rhino 7, the file
    /// <c>mcp-rhN.json</c> and the name "dwight-rhN". Decided by <see cref="Dwight.Llm.RhinoHost.Major"/>.
    /// </summary>
    public static int DefaultPortFor(int major) => major == 8 ? DefaultPort : major == 7 ? 3018 : DefaultPort + Math.Max(1, major - 8) + 1;

    public static string FileNameFor(int major) => major == 8 ? "mcp.json" : "mcp-rh" + major + ".json";

    public static string ServerNameFor(int major) => major == 8 ? "dwight" : "dwight-rh" + major;

    public int Port { get; set; } = DefaultPortFor(Dwight.Llm.RhinoHost.Major);

    /// <summary>The name the connect command gives the server in the agent's config.</summary>
    public string ServerName { get; set; } = ServerNameFor(Dwight.Llm.RhinoHost.Major);
    public string Token { get; set; } = "";
    public bool AutoStart { get; set; }

    public static string DefaultPath =>
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dwight", FileNameFor(Dwight.Llm.RhinoHost.Major));

    /// <summary>32 random bytes as 64 lowercase hex characters.</summary>
    public static string NewTokenValue() => Hex.ToHexString(RandomCompat.GetBytes(32)).ToLowerInvariant();

    /// <summary>Read the file, or defaults when it is missing or unreadable. Never throws, never writes.</summary>
    public static McpSettings Load(string path)
    {
      var s = new McpSettings();
      try
      {
        if (!File.Exists(path)) return s;
        var o = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
        if (o == null) return s;
        if (o["port"] is JsonValue pv && pv.TryGetValue<int>(out var port) && port >= 1024 && port <= 65535) s.Port = port;
        if (o["token"] is JsonValue tv && tv.TryGetValue<string>(out var token) && !string.IsNullOrWhiteSpace(token)) s.Token = token;
        if (o["autoStart"] is JsonValue av && av.TryGetValue<bool>(out var auto)) s.AutoStart = auto;
      }
      catch { /* a malformed file reads as defaults; the next EnsureToken writes a clean one */ }
      return s;
    }

    /// <summary>Write the file whole, through a temp file so a crash cannot leave half of it.</summary>
    public void Save(string path)
    {
      var dir = Path.GetDirectoryName(path);
      if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
      var json = new JsonObject { ["port"] = Port, ["token"] = Token, ["autoStart"] = AutoStart }
        .ToJsonString(new JsonSerializerOptions { WriteIndented = true });
      var tmp = path + ".tmp";
      File.WriteAllText(tmp, json);
      if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
    }

    /// <summary>Make a token the first time the server starts; leave an existing one alone. Returns true when it wrote.</summary>
    public bool EnsureToken(string path)
    {
      if (!string.IsNullOrWhiteSpace(Token)) return false;
      Token = NewTokenValue();
      Save(path);
      return true;
    }

    /// <summary>"New token" in the menu: replace it and save.</summary>
    public void ReplaceToken(string path)
    {
      Token = NewTokenValue();
      Save(path);
    }

    public string Url => "http://127.0.0.1:" + Port + "/mcp";

    /// <summary>17 Dec: the line for Claude Code through dwight-mcp.exe (stdio, every open Rhino, no token, survives a port move).</summary>
    public static string StdioConnectCommand(string launcherExe) =>
      "claude mcp add --scope user dwight -- \"" + launcherExe + "\"";

    /// <summary>The one line a person pastes into Claude Code. <c>--scope user</c> so it works from every folder, not only the one it was pasted in.</summary>
    public string ConnectCommand =>
      "claude mcp add --scope user --transport http " + ServerName + " " + Url + " --header \"Authorization: Bearer " + Token + "\"";
  }
}
