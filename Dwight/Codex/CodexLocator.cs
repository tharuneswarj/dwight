using System;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS (GH-free): finds the user's own installed Codex. A standalone install puts <c>codex.exe</c> on PATH; npm installs a
  /// <c>codex.cmd</c> shim that runs <c>bin\codex.js</c> under node, which starts the native <c>codex.exe</c> from the platform package
  /// (codex-cli 0.178.0: <c>@openai/codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe</c>, nested under <c>@openai\codex</c> or beside
  /// it). Dwight starts that native executable, never the shim, as it does for Claude Code.
  /// </summary>
  internal static class CodexLocator
  {
    internal static readonly string[] BehindNpm =
    {
      @"node_modules\@openai\codex\node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe",
      @"node_modules\@openai\codex-win32-x64\vendor\x86_64-pc-windows-msvc\bin\codex.exe",
      @"node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\bin\codex.exe",
      @"node_modules\@openai\codex\vendor\x86_64-pc-windows-msvc\codex\codex.exe",
      @"node_modules\@openai\codex\node_modules\@openai\codex-win32-arm64\vendor\aarch64-pc-windows-msvc\bin\codex.exe",
      @"node_modules\@openai\codex-win32-arm64\vendor\aarch64-pc-windows-msvc\bin\codex.exe",
    };

    /// <summary>The first <c>codex.exe</c> on PATH, or behind a <c>codex.cmd</c> on PATH, then behind <c>%APPDATA%\npm\codex.cmd</c>. Null when
    /// none is there. The file system is passed in, so the order is held by tests without a Windows machine.</summary>
    public static string Locate(string pathEnv, string appData, Func<string, bool> exists)
    {
      if (exists == null) return null;
      foreach (var raw in (pathEnv ?? "").Split(';'))
      {
        var dir = (raw ?? "").Trim().Trim('"');
        if (dir.Length == 0) continue;
        var exe = Join(dir, "codex.exe");
        if (Safe(exists, exe)) return exe;
        var behind = BehindShim(dir, exists);
        if (behind != null) return behind;
      }
      return string.IsNullOrEmpty(appData) ? null : BehindShim(Join(appData, "npm"), exists);
    }

    internal static string BehindShim(string dir, Func<string, bool> exists)
    {
      if (!Safe(exists, Join(dir, "codex.cmd"))) return null;
      foreach (var rel in BehindNpm)
      {
        var p = Join(dir, rel);
        if (Safe(exists, p)) return p;
      }
      return null;
    }

    private static string Join(string a, string b) => a.TrimEnd('\\', '/') + "\\" + b.TrimStart('\\', '/');

    private static bool Safe(Func<string, bool> exists, string path)
    {
      try { return exists(path); } catch { return false; }
    }
  }
}
