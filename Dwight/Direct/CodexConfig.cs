using System;
using System.IO;
using System.Text;

namespace Dwight.Direct
{
  /// <summary>
  /// Connect Codex: one <c>[mcp_servers.&lt;name&gt;]</c> table in Codex's own <c>config.toml</c> (<c>$CODEX_HOME</c>, else
  /// <c>~/.codex</c>), pointing at Dwight's server by url with the bearer header, the same connection the Claude Code plugin
  /// carries. Codex reads <c>url</c> and <c>http_headers</c> for a streamable HTTP server (codex-rs/config/src/mcp_types.rs).
  /// Dwight writes its table between two marker lines and only ever replaces what is between them; a table of the same name
  /// that Dwight did not write is left alone and named. No TOML library: the file is kept as text, line for line. GH-free.
  /// </summary>
  internal static class CodexConfig
  {
    internal const string Begin = "# >>> dwight (written by Dwight's Connect Codex; it replaces this block)";
    internal const string End = "# <<< dwight";

    public static string Folder(string home = null, string codexHome = null)
    {
      var env = codexHome ?? Environment.GetEnvironmentVariable("CODEX_HOME");
      return !string.IsNullOrWhiteSpace(env) ? env : Path.Combine(home ?? SkillInstaller.Home, ".codex");
    }

    public static string FilePath(string home = null, string codexHome = null) => Path.Combine(Folder(home, codexHome), "config.toml");

    /// <summary>Dwight's block for one server. With <paramref name="command"/> (17 Dec, dwight-mcp.exe) Codex starts the stdio
    /// relay, which finds every open Rhino and its port by itself, so the block holds no url and no token.</summary>
    public static string Block(string serverName, string url, string token, string command = null) =>
      Begin + "\n" +
      "[mcp_servers." + serverName + "]\n" +
      (command != null
        ? "command = \"" + Esc(command) + "\"\n"
        : "url = \"" + Esc(url) + "\"\n" +
          "http_headers = { Authorization = \"Bearer " + Esc(token) + "\" }\n") +
      End + "\n";

    /// <summary>The file with Dwight's block written or replaced; null with <paramref name="why"/> when a table of that name is
    /// not Dwight's.</summary>
    public static string Merge(string existing, string serverName, string url, string token, out string why, string command = null)
    {
      why = null;
      var text = (existing ?? "").Replace("\r\n", "\n");
      var stripped = Strip(text, out _);
      // An entry of that name from before Connect existed (a "codex mcp add", or one written by hand) is taken over when it
      // points at Dwight: Dwight's server address or its launcher. Any other entry of that name is someone else's and stays.
      var table = TableText(stripped, serverName);
      if (table != null)
      {
        if (!PointsAtDwight(table))
        {
          why = "Codex's config already has an [mcp_servers." + serverName + "] entry that points somewhere other than Dwight, so Dwight left it alone. Rename or remove it, then Connect again.";
          return null;
        }
        stripped = RemoveTable(stripped, serverName);
      }
      var sb = new StringBuilder(stripped.TrimEnd('\n'));
      if (sb.Length > 0) sb.Append("\n\n");
      sb.Append(Block(serverName, url, token, command));
      return sb.ToString();
    }

    /// <summary>Is Dwight's block in this text?</summary>
    public static bool Connected(string existing) => (existing ?? "").Contains(Begin);

    /// <summary>The text without Dwight's block (every copy of it).</summary>
    internal static string Strip(string text, out bool found)
    {
      found = false;
      var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
      var sb = new StringBuilder();
      var inside = false;
      for (var i = 0; i < lines.Length; i++)
      {
        var l = lines[i];
        if (!inside && l.Trim() == Begin) { inside = true; found = true; continue; }
        if (inside) { if (l.Trim() == End) inside = false; continue; }
        sb.Append(l);
        if (i < lines.Length - 1) sb.Append('\n');
      }
      return sb.ToString();
    }

    private static bool IsHeader(string raw, string serverName)
    {
      var l = raw.Trim().Replace(" ", "");
      return l == "[mcp_servers." + serverName + "]" || l == "[mcp_servers.\"" + serverName + "\"]" ||
             l.StartsWith("[mcp_servers." + serverName + ".", StringComparison.Ordinal) ||
             l.StartsWith("[mcp_servers.\"" + serverName + "\".", StringComparison.Ordinal);
    }

    private static bool IsAnyHeader(string raw) { var l = raw.Trim(); return l.StartsWith("[", StringComparison.Ordinal); }

    /// <summary>The lines of the named table and its sub-tables, or null when there is none.</summary>
    internal static string TableText(string text, string serverName)
    {
      var sb = new StringBuilder(); var inside = false; var any = false;
      foreach (var raw in text.Split('\n'))
      {
        if (IsAnyHeader(raw)) inside = IsHeader(raw, serverName);
        if (inside) { sb.Append(raw).Append('\n'); any = true; }
      }
      return any ? sb.ToString() : null;
    }

    internal static string RemoveTable(string text, string serverName)
    {
      var sb = new StringBuilder(); var inside = false;
      foreach (var raw in text.Split('\n'))
      {
        if (IsAnyHeader(raw)) inside = IsHeader(raw, serverName);
        if (!inside) sb.Append(raw).Append('\n');
      }
      return sb.ToString().TrimEnd('\n') + "\n";
    }

    /// <summary>Does this table reach Dwight: its server on this machine (127.0.0.1 or localhost, path /mcp) or its launcher?</summary>
    internal static bool PointsAtDwight(string table)
    {
      var t = (table ?? "").ToLowerInvariant();
      return t.Contains("dwight-mcp") ||
             ((t.Contains("127.0.0.1:") || t.Contains("localhost:")) && t.Contains("/mcp"));
    }

    private static string Esc(string s) => (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"");

    /// <summary>Write the block into the file (creating the folder and file when missing).</summary>
    public static bool Write(string serverName, string url, string token, out string message, string home = null, string codexHome = null, string command = null)
    {
      var path = FilePath(home, codexHome);
      try
      {
        var existing = File.Exists(path) ? File.ReadAllText(path) : "";
        var merged = Merge(existing, serverName, url, token, out var why, command);
        if (merged == null) { message = why; return false; }
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if (existing.Length > 0 && !Connected(existing))
          try { File.Copy(path, path + ".dwight-backup", true); } catch { }   // the first time Dwight touches the file, a copy stays beside it
        File.WriteAllText(path, merged);
        message = "Codex is connected to Dwight (" + path + "). Start a new Codex session to see Dwight's tools.";
        return true;
      }
      catch (Exception ex) { message = "Dwight could not write " + path + ": " + ex.Message; return false; }
    }

    /// <summary>Tharun, 18 Dec (Disconnect): the text without Dwight's block, and without an older entry of that name that reaches Dwight.
    /// Any other entry of that name is someone else's and stays.</summary>
    public static string Unmerge(string existing, string serverName)
    {
      var stripped = Strip((existing ?? "").Replace("\r\n", "\n"), out _);
      var table = TableText(stripped, serverName);
      if (table != null && PointsAtDwight(table)) stripped = RemoveTable(stripped, serverName);
      return stripped.TrimEnd('\n') + (stripped.Trim().Length > 0 ? "\n" : "");
    }

    /// <summary>Take Dwight out of Codex's config.toml. A copy of the file stays beside it.</summary>
    public static bool Remove(string serverName, out string message, string home = null, string codexHome = null)
    {
      var path = FilePath(home, codexHome);
      try
      {
        if (!File.Exists(path)) { message = "Codex was not connected."; return true; }
        var existing = File.ReadAllText(path);
        var after = Unmerge(existing, serverName);
        if (after == existing.Replace("\r\n", "\n")) { message = "Codex was not connected."; return true; }
        try { File.Copy(path, path + ".dwight-backup", true); } catch { }
        File.WriteAllText(path, after);
        message = "Codex is disconnected from Dwight (" + path + "; a copy is beside it). Start a new Codex session.";
        return true;
      }
      catch (Exception ex) { message = "Dwight could not write " + path + ": " + ex.Message; return false; }
    }

    /// <summary>Connected: Dwight's block is there, or an older entry of that name that reaches Dwight.</summary>
    public static bool IsConnected(string home = null, string codexHome = null, string serverName = "dwight")
    {
      try
      {
        var p = FilePath(home, codexHome);
        if (!File.Exists(p)) return false;
        var text = File.ReadAllText(p).Replace("\r\n", "\n");
        if (Connected(text)) return true;
        var table = TableText(text, serverName);
        return table != null && PointsAtDwight(table);
      }
      catch { return false; }
    }
  }
}
