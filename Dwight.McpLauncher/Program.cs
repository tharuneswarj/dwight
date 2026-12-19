using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Dwight.Mcp;

namespace Dwight.McpLauncher
{
  /// <summary>
  /// dwight-mcp.exe [--rhino 8]: relays MCP over stdio to Dwight's server in Grasshopper. With no --rhino it relays to every open
  /// Rhino (<see cref="McpRhinoRouter"/>), one entry for all of them, each tool call naming its target. stdout carries only JSON-RPC lines;
  /// anything for a person goes to stderr. Each request runs on its own task, so a quick call is not held behind a long one.
  /// </summary>
  internal static class Program
  {
    private static readonly object Out = new object();
    private static int _major = 0;   // 0: every open Rhino
    private static readonly int[] Majors = { 7, 8, 9, 10, 11 };
    private static volatile List<int> _live = new List<int>();

    private static int Main(string[] args)
    {
      for (var i = 0; i + 1 < args.Length; i++)
        if (args[i] == "--rhino" && int.TryParse(args[i + 1], out var m) && m >= 7 && m <= 20) _major = m;

      ServicePointManager.Expect100Continue = false;
      var utf8 = new UTF8Encoding(false);
      var stdin = new StreamReader(Console.OpenStandardInput(), utf8);
      var stdout = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
      McpLauncherCore core;
      Func<string> fingerprint = null;
      Func<bool> up;
      if (_major == 0)
      {
        Console.Error.WriteLine("dwight-mcp: relaying to every open Rhino with Dwight's MCP server.");
        RefreshLive();
        var router = new McpRhinoRouter((mj, b, h) => PostTo(mj, b, h), () => { if (_live.Count == 0) RefreshLive(); return _live; });
        core = new McpLauncherCore(router.Post);
        up = () => { RefreshLive(); return _live.Count > 0; };
        fingerprint = () => McpRhinoRouter.Fingerprint(_live);
      }
      else
      {
        Console.Error.WriteLine("dwight-mcp: relaying to Dwight's MCP server for Rhino " + _major + " (" + SettingsPath(_major) + ").");
        core = new McpLauncherCore((b, h) => PostTo(_major, b, h));
        up = () => ServerUp(_major);
      }
      var pending = new List<Task>();
      using (var poll = new Timer(_ =>
      {
        try { var n = core.Poll(up, fingerprint); if (n != null) Write(stdout, n); } catch { }
      }, null, 5000, 5000))
      {
        string line;
        while ((line = stdin.ReadLine()) != null)
        {
          var msg = line;
          pending.Add(Task.Run(() =>
          {
            try { foreach (var o in core.Handle(msg)) Write(stdout, o); }
            catch (Exception ex) { Console.Error.WriteLine("dwight-mcp: " + ex.GetType().Name + ": " + ex.Message); }
          }));
          pending.RemoveAll(t => t.IsCompleted);
        }
        try { Task.WaitAll(pending.ToArray(), TimeSpan.FromSeconds(5)); } catch { }
      }
      return 0;
    }

    private static void Write(StreamWriter w, string line)
    {
      lock (Out) w.WriteLine(line);
    }

    private static string SettingsPath(int major) =>
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dwight", McpLauncherCore.FileNameFor(major));

    private static void Settings(int major, out int port, out string token)
    {
      string text = null;
      try { if (File.Exists(SettingsPath(major))) text = File.ReadAllText(SettingsPath(major)); } catch { }
      McpLauncherCore.ReadSettings(text, major, out port, out token);
    }

    private static bool ServerUp(int major)
    {
      Settings(major, out var port, out var token);
      if (token == null) return false;
      var r = Send("{\"jsonrpc\":\"2.0\",\"id\":\"probe\",\"method\":\"ping\"}", new Dictionary<string, string>(), port, token, 2000);
      return r.Status == 200;
    }

    /// <summary>Which Rhinos answer now: only those with a settings file are probed.</summary>
    private static void RefreshLive()
    {
      var l = new List<int>();
      foreach (var mj in Majors)
        if (File.Exists(SettingsPath(mj)) && ServerUp(mj)) l.Add(mj);
      _live = l;
    }

    private static McpLauncherCore.HttpReply PostTo(int major, string body, IDictionary<string, string> headers)
    {
      Settings(major, out var port, out var token);
      if (token == null) return new McpLauncherCore.HttpReply(0, null);   // never started: no token yet, so nothing to reach
      return Send(body, headers, port, token, 15 * 60 * 1000);
    }

    private static McpLauncherCore.HttpReply Send(string body, IDictionary<string, string> headers, int port, string token, int timeoutMs)
    {
      try
      {
        var req = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/mcp");
        req.Method = "POST";
        req.ContentType = "application/json";
        req.Accept = "application/json, text/event-stream";
        req.Timeout = timeoutMs;
        req.ReadWriteTimeout = timeoutMs;
        req.Proxy = null;   // loopback only; never through a system proxy
        req.Headers["Authorization"] = "Bearer " + token;
        foreach (var h in headers)
        {
          if (string.Equals(h.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) req.UserAgent = h.Value;   // a restricted header
          else req.Headers[h.Key] = h.Value;
        }
        var bytes = new UTF8Encoding(false).GetBytes(body);
        req.ContentLength = bytes.Length;
        using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
        using (var resp = (HttpWebResponse)req.GetResponse()) return Read(resp);
      }
      catch (WebException ex) when (ex.Response is HttpWebResponse r)
      {
        using (r) return Read(r);
      }
      catch (Exception)
      {
        return new McpLauncherCore.HttpReply(0, null);
      }
    }

    private static McpLauncherCore.HttpReply Read(HttpWebResponse r)
    {
      using (var s = r.GetResponseStream())
      using (var rd = new StreamReader(s, new UTF8Encoding(false)))
        return new McpLauncherCore.HttpReply((int)r.StatusCode, rd.ReadToEnd());
    }
  }
}
