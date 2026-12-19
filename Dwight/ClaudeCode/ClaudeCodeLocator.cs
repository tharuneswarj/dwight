using System;
using System.Text.RegularExpressions;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief FY part 1 (GH-free): finds the user's own installed <c>claude</c>. Measured by Brief FW on Tharun's machine (12 December 2026):
  /// npm installs three shims in <c>%APPDATA%\npm</c> (<c>claude.ps1</c>, <c>claude.cmd</c>, <c>claude</c>) and no <c>claude.exe</c> on PATH; the
  /// <c>.cmd</c> calls a real native executable at <see cref="NpmExeRelative"/> beside it, and a <c>.ps1</c> started through cmd.exe hangs.
  /// So the locator returns an executable only, resolved behind a <c>.cmd</c> shim, and never a <c>.ps1</c>.
  /// </summary>
  internal static class ClaudeCodeLocator
  {
    public const string NpmExeRelative = @"node_modules\@anthropic-ai\claude-code\bin\claude.exe";

    internal sealed class Found
    {
      public string Path;   // the claude.exe to start, never a shim
      public string Via;    // "path", "shim" or "fallback", for the record
    }

    /// <summary>The first claude.exe on <paramref name="pathEnv"/> (a directly listed exe, or the one behind a claude.cmd shim), then
    /// <c>%USERPROFILE%\.local\bin\claude.exe</c> (the native installer), then the npm folder in <c>%APPDATA%</c>. Null when none is there.
    /// The file system is passed in, so the order is held by tests without a Windows machine.</summary>
    public static Found Locate(string pathEnv, string userProfile, string appData, Func<string, bool> exists, Func<string, string> read)
    {
      if (exists == null) return null;
      foreach (var raw in (pathEnv ?? "").Split(';'))
      {
        var dir = (raw ?? "").Trim().Trim('"');
        if (dir.Length == 0) continue;
        var exe = Join(dir, "claude.exe");
        if (Safe(exists, exe)) return new Found { Path = exe, Via = "path" };
        var behind = BehindShim(dir, exists, read);
        if (behind != null) return new Found { Path = behind, Via = "shim" };
      }
      if (!string.IsNullOrEmpty(userProfile))
      {
        var native = Join(Join(Join(userProfile, ".local"), "bin"), "claude.exe");
        if (Safe(exists, native)) return new Found { Path = native, Via = "fallback" };
      }
      if (!string.IsNullOrEmpty(appData))
      {
        var behind = BehindShim(Join(appData, "npm"), exists, read);
        if (behind != null) return new Found { Path = behind, Via = "fallback" };
      }
      return null;
    }

    /// <summary>The executable a <c>claude.cmd</c> in <paramref name="dir"/> starts: the npm layout beside it, else the path the shim names
    /// after <c>%dp0%</c> (or <c>%~dp0</c>). Null when there is no shim or it names no executable that exists.</summary>
    internal static string BehindShim(string dir, Func<string, bool> exists, Func<string, string> read)
    {
      var cmd = Join(dir, "claude.cmd");
      if (!Safe(exists, cmd)) return null;
      var beside = Join(dir, NpmExeRelative);
      if (Safe(exists, beside)) return beside;
      string text = null;
      try { text = read?.Invoke(cmd); } catch { }
      if (string.IsNullOrEmpty(text)) return null;
      var m = Regex.Match(text, @"%~?dp0%?\\([^""\r\n]*?claude\.exe)", RegexOptions.IgnoreCase);
      if (!m.Success) return null;
      var named = Join(dir, m.Groups[1].Value);
      return Safe(exists, named) ? named : null;
    }

    private static string Join(string a, string b) => a.TrimEnd('\\', '/') + "\\" + b.TrimStart('\\', '/');

    private static bool Safe(Func<string, bool> exists, string path)
    {
      try { return exists(path); } catch { return false; }
    }
  }
}
