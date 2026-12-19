using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace Dwight.Mcp
{
  /// <summary>
  /// 17 Dec (Tharun): the MCP server would not start because its port was busy. On Windows the usual cause is not another program
  /// but a range Windows reserves for Hyper-V, WSL or Docker (<c>netsh interface ipv4 show excludedportrange protocol=tcp</c>); the
  /// ranges move at each restart, so a fixed port can be fine one day and refused the next. When the saved port cannot be used,
  /// the server tries the next few, then one Windows hands out as free, and saves the one that worked, so the Desktop relay
  /// (which reads mcp.json) follows by itself. GH-free; the bind check is handed in for tests.
  /// </summary>
  internal static class McpPorts
  {
    /// <summary>The ports to try, in order: the saved one, then the next 20 (skipping the other Rhinos' defaults).</summary>
    public static List<int> Candidates(int saved, IEnumerable<int> avoid = null)
    {
      var skip = new HashSet<int>(avoid ?? new int[0]);
      var l = new List<int> { saved };
      for (var p = saved + 1; l.Count < 21 && p <= 65535; p++) if (!skip.Contains(p)) l.Add(p);
      return l;
    }

    /// <summary>A port Windows says is free right now (from its dynamic range, which never overlaps its own reservations).</summary>
    public static int AnyFree()
    {
      var t = new TcpListener(IPAddress.Loopback, 0);
      try { t.Start(); return ((IPEndPoint)t.LocalEndpoint).Port; }
      finally { try { t.Stop(); } catch { } }
    }

    /// <summary>The (start, end) ranges in netsh's excludedportrange table.</summary>
    public static List<KeyValuePair<int, int>> ParseExcluded(string netshOutput)
    {
      var l = new List<KeyValuePair<int, int>>();
      foreach (Match m in Regex.Matches(netshOutput ?? "", @"^\s*(\d{2,5})\s+(\d{2,5})\b", RegexOptions.Multiline))
        if (int.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var a) &&
            int.TryParse(m.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var b) && a <= b)
          l.Add(new KeyValuePair<int, int>(a, b));
      return l;
    }

    /// <summary>Why <paramref name="port"/> could not be used, in words: Windows' reservation when the table names it, else "in use".</summary>
    public static string Why(int port, string netshOutput)
    {
      foreach (var r in ParseExcluded(netshOutput))
        if (port >= r.Key && port <= r.Value)
          return "port " + port + " is reserved by Windows (range " + r.Key + "-" + r.Value + ", usually Hyper-V, WSL or Docker; it can move after a restart)";
      return "port " + port + " is in use by another program";
    }

    /// <summary>Read netsh's table; empty when it cannot run (not Windows, or blocked).</summary>
    public static string ReadExcluded()
    {
      try
      {
        var psi = new System.Diagnostics.ProcessStartInfo("netsh", "interface ipv4 show excludedportrange protocol=tcp")
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        using (var p = System.Diagnostics.Process.Start(psi))
        {
          var o = p.StandardOutput.ReadToEnd();
          p.WaitForExit(5000);
          return o;
        }
      }
      catch { return ""; }
    }
  }
}
