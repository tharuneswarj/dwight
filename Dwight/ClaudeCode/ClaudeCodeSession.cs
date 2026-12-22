using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Dwight.Llm;

namespace Dwight.ClaudeCode
{
  /// <summary>A running Claude Code process, as the session sees it. The real one is <see cref="ClaudeProcess"/>; tests pass a fake.</summary>
  internal interface IClaudeProcess : IDisposable
  {
    void WriteLine(string line);
    /// <summary>The next stdout line, blocking; null at end of output.</summary>
    string ReadLine();
    void CloseInput();
    /// <summary>End the process and everything it started (Stop, ADR-110).</summary>
    void Kill();
    bool HasExited { get; }
    /// <summary>The last of what the process wrote to stderr, for an error sentence.</summary>
    string ErrorTail { get; }
  }

  /// <summary>
  /// One stream-json conversation with Claude Code: a process, a reader that drains its stdout from the start (so a full pipe never stalls
  /// it), and <see cref="Ask"/>, which sends one user message and waits for that turn's result. A cancel kills the process.
  /// </summary>
  internal sealed class ClaudeCodeSession : IDisposable
  {
    private readonly IClaudeProcess _process;
    private readonly BlockingCollection<string> _lines = new BlockingCollection<string>();
    private readonly object _gate = new object();
    private int _asked;

    public string Key { get; }
    public DateTime StartedUtc { get; } = DateTime.UtcNow;
    public DateTime LastUsedUtc { get; private set; } = DateTime.UtcNow;
    public bool Used => _asked > 0;
    public bool Alive => !_process.HasExited && !_lines.IsAddingCompleted;

    public ClaudeCodeSession(string key, IClaudeProcess process)
    {
      Key = key;
      _process = process ?? throw new ArgumentNullException(nameof(process));
      var reader = new Thread(Pump) { IsBackground = true, Name = "Dwight Claude Code reader" };
      reader.Start();
    }

    private void Pump()
    {
      try
      {
        string line;
        while ((line = _process.ReadLine()) != null) _lines.Add(line);
      }
      catch { }
      finally { try { _lines.CompleteAdding(); } catch { } }
    }

    /// <summary>Send one message and wait for its result. Throws <see cref="OperationCanceledException"/> when <paramref name="cancel"/>
    /// fires (the process is killed first), or <see cref="LlmException"/> when the process ends before a result.</summary>
    public ClaudeTurn Ask(string text, CancellationToken cancel) => Ask(new EngineMessage { Text = text }, cancel, null, false);

    /// <summary>How long a chat turn that was stopped has to end by itself before its process is killed.</summary>
    public static TimeSpan StopGrace = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Brief GR, GT: as above, with the message's images, reporting through <paramref name="hooks"/> while the turn runs. With
    /// <paramref name="keepOnStop"/> a cancel interrupts the turn and keeps the conversation, and the process is killed only when it has
    /// not ended the turn in <see cref="StopGrace"/>.
    /// </summary>
    public ClaudeTurn Ask(EngineMessage message, CancellationToken cancel, EngineHooks hooks, bool keepOnStop)
    {
      lock (_gate)
      {
        cancel.ThrowIfCancellationRequested();
        _asked++;
        LastUsedUtc = DateTime.UtcNow;
        while (_lines.TryTake(out _)) { }   // what arrived after the last turn ended belongs to no turn
        using (keepOnStop ? default(CancellationTokenRegistration) : cancel.Register(() => { try { _process.Kill(); } catch { } }))
        {
          try { Write(ClaudeStream.UserLine(message)); }
          catch (Exception) when (cancel.IsCancellationRequested) { throw new OperationCanceledException(cancel); }
          catch (Exception ex) { throw new LlmException("Dwight could not talk to Claude Code: " + ex.Message + Tail()); }

          var turn = new ClaudeTurn { Hooks = hooks, Write = line => { try { Write(line); } catch { } } };
          try
          {
            while (!turn.Done)
            {
              string line;
              try
              {
                if (!_lines.TryTake(out line, Timeout.Infinite, cancel)) break;   // false: the output ended
              }
              catch (OperationCanceledException) { if (keepOnStop) Interrupt(turn); throw; }
              catch (InvalidOperationException) { break; }
              ClaudeStream.Read(line, turn);
            }
          }
          finally { Withdraw(turn); }
          cancel.ThrowIfCancellationRequested();
          LastUsedUtc = DateTime.UtcNow;
          if (!turn.Done) throw new LlmException("Claude Code stopped before it answered." + Tail());
          return turn;
        }
      }
    }

    /// <summary>The questions still waiting when a turn ends need no answer any more.</summary>
    private static void Withdraw(ClaudeTurn turn)
    {
      foreach (var a in turn.Asks.Values) if (!a.Done) { a.Withdraw(); turn.Hooks?.Gone(a.Id); }
    }

    /// <summary>End the running turn and read it to its result, so the next message starts clean. Kills the process when it does not end.</summary>
    private void Interrupt(ClaudeTurn turn)
    {
      Withdraw(turn);
      turn.Hooks = null;   // a question that arrives now is answered no, and nothing more is reported
      try
      {
        Write(ClaudeStream.InterruptLine());
        var until = DateTime.UtcNow + StopGrace;
        while (!turn.Done)
        {
          var left = until - DateTime.UtcNow;
          if (left <= TimeSpan.Zero || !_lines.TryTake(out var line, left)) break;
          ClaudeStream.Read(line, turn);
        }
      }
      catch { }
      if (!turn.Done) { try { _process.Kill(); } catch { } }
    }

    /// <summary>One line to the process. An answer to a question comes from another thread than the turn's.</summary>
    private void Write(string line) { lock (_process) _process.WriteLine(line); }

    private string Tail()
    {
      var t = (_process.ErrorTail ?? "").Trim();
      return t.Length == 0 ? "" : " It said: " + (t.Length > 300 ? t.Substring(t.Length - 300) : t);
    }

    /// <summary>Close the conversation: Claude Code reads the end of its input and exits.</summary>
    public void Close()
    {
      try { _process.CloseInput(); } catch { }
    }

    public void Dispose()
    {
      Close();
      try { if (!_process.HasExited) _process.Kill(); } catch { }
      try { _process.Dispose(); } catch { }
    }
  }

  /// <summary>
  /// Where conversations come from. A verb takes a fresh conversation per request (its context is the request alone); after each take a
  /// spare with the same arguments is started in the background, so the next request with the same arguments skips the start-up. Brief
  /// FW measured the start-up at 7 to 11 s of a 10 to 15 s cold run; whether a started-and-waiting process answers its first message as
  /// fast as a second message is the gate's to measure (Brief FY), and nothing here claims it. A spare unused for
  /// <see cref="SpareIdle"/> is closed; a used conversation is closed after <see cref="UsedIdle"/>, and at most <see cref="MaxSpares"/>
  /// spares wait at once.
  /// </summary>
  internal static class ClaudeCodePool
  {
    public static readonly TimeSpan SpareIdle = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan UsedIdle = TimeSpan.FromSeconds(90);
    public const int MaxSpares = 3;

    /// <summary>Starts a process for an argument list. Set by the plugin (<see cref="ClaudeProcess.Starter"/>); tests set a fake.</summary>
    public static Func<IReadOnlyList<string>, IClaudeProcess> Start;
    /// <summary>Whether a spare is started after a take. The plugin turns it on; tests leave it as they need.</summary>
    public static bool KeepSpares = true;

    private static readonly object Gate = new object();
    private static readonly List<ClaudeCodeSession> Spares = new List<ClaudeCodeSession>();
    private static readonly List<ClaudeCodeSession> InUse = new List<ClaudeCodeSession>();
    private static Timer _sweep;

    public static string KeyOf(IReadOnlyList<string> args) => string.Join("\u0001", args ?? Array.Empty<string>());

    public static ClaudeCodeSession Take(IReadOnlyList<string> args)
    {
      var start = Start ?? throw new LlmException("Claude Code mode is not set up in this build.");
      var key = KeyOf(args);
      ClaudeCodeSession s = null;
      lock (Gate)
      {
        EnsureSweep();
        var i = Spares.FindIndex(x => x.Key == key && x.Alive);
        if (i >= 0) { s = Spares[i]; Spares.RemoveAt(i); }
      }
      if (s == null) s = new ClaudeCodeSession(key, start(args));
      lock (Gate) InUse.Add(s);
      if (KeepSpares) ThreadPool.QueueUserWorkItem(_ => StartSpare(key, args, start));
      return s;
    }

    private static void StartSpare(string key, IReadOnlyList<string> args, Func<IReadOnlyList<string>, IClaudeProcess> start)
    {
      try
      {
        lock (Gate) if (Spares.Any(x => x.Key == key && x.Alive)) return;
        var spare = new ClaudeCodeSession(key, start(args));
        ClaudeCodeSession evicted = null;
        lock (Gate)
        {
          Spares.Add(spare);
          if (Spares.Count > MaxSpares) { evicted = Spares[0]; Spares.RemoveAt(0); }
        }
        evicted?.Dispose();
      }
      catch { }
    }

    /// <summary>Close every conversation and spare (Rhino closing, or the switch flipped back to the API key).</summary>
    public static void Shutdown()
    {
      List<ClaudeCodeSession> all;
      lock (Gate) { all = Spares.Concat(InUse).ToList(); Spares.Clear(); InUse.Clear(); }
      foreach (var s in all) { try { s.Dispose(); } catch { } }
      try { ClaudeCodeChat.Shutdown(); } catch { }   // Brief GR: the Build chat's conversations end with the verbs'
    }

    /// <summary>Close what has waited too long. Public for tests, which pass the time.</summary>
    public static void Sweep(DateTime nowUtc)
    {
      var done = new List<ClaudeCodeSession>();
      lock (Gate)
      {
        foreach (var s in Spares.ToList())
          if (!s.Alive || nowUtc - s.StartedUtc > SpareIdle) { Spares.Remove(s); done.Add(s); }
        foreach (var s in InUse.ToList())
          if (!s.Alive || nowUtc - s.LastUsedUtc > UsedIdle) { InUse.Remove(s); done.Add(s); }
      }
      foreach (var s in done) { try { s.Dispose(); } catch { } }
    }

    public static int SpareCount { get { lock (Gate) return Spares.Count; } }
    public static int InUseCount { get { lock (Gate) return InUse.Count; } }

    private static void EnsureSweep()
    {
      if (_sweep != null) return;
      _sweep = new Timer(_ => { try { Sweep(DateTime.UtcNow); } catch { } }, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
    }
  }

  /// <summary>The real process: claude.exe started directly with an argument list, in a working folder Dwight owns, with no window.</summary>
  internal sealed class ClaudeProcess : IClaudeProcess
  {
    private readonly Process _p;
    private readonly StringBuilder _err = new StringBuilder();

    private ClaudeProcess(Process p)
    {
      _p = p;
      _p.ErrorDataReceived += (_, e) =>
      {
        if (e.Data == null) return;
        lock (_err) { _err.AppendLine(e.Data); if (_err.Length > 4000) _err.Remove(0, _err.Length - 4000); }
      };
      _p.BeginErrorReadLine();
    }

    /// <summary>A starter for <see cref="ClaudeCodePool.Start"/>: the executable the locator found and the working folder.</summary>
    public static Func<IReadOnlyList<string>, IClaudeProcess> Starter(Func<string> exe, string workDir, Func<IDictionary<string, string>> env = null) => args =>
    {
      var path = exe?.Invoke();
      if (string.IsNullOrEmpty(path)) throw new LlmException(ClaudeAuth.MissingSentence);
      try { Directory.CreateDirectory(workDir); } catch { }
      var psi = new ProcessStartInfo(path)
      {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        StandardOutputEncoding = new UTF8Encoding(false),
        StandardErrorEncoding = new UTF8Encoding(false),
        WorkingDirectory = Directory.Exists(workDir) ? workDir : Path.GetTempPath(),
      };
      SetArgs(psi, args);
      SetEnvironment(psi, env?.Invoke());
      Process p;
      try { p = Process.Start(psi); }
      catch (Exception ex) { throw new LlmException("Dwight could not start Claude Code: " + ex.Message); }
      if (p == null) throw new LlmException("Dwight could not start Claude Code.");
      return new ClaudeProcess(p);
    };

    public void WriteLine(string line)
    {
      // UTF-8 without a byte order mark, one JSON object per line, flushed so Claude Code reads it now.
      var bytes = new UTF8Encoding(false).GetBytes(line + "\n");
      _p.StandardInput.BaseStream.Write(bytes, 0, bytes.Length);
      _p.StandardInput.BaseStream.Flush();
    }

    public string ReadLine() => _p.StandardOutput.ReadLine();
    public void CloseInput() { try { _p.StandardInput.Close(); } catch { } }
    public void Kill() { try { if (!_p.HasExited) KillTree(_p); } catch { } }

    /// <summary>The argument list onto the start info: ArgumentList where it exists, else one quoted command line (net48, Rhino 7).</summary>
    internal static void SetArgs(ProcessStartInfo psi, IEnumerable<string> args)
    {
#if NETFRAMEWORK
      psi.Arguments = ClaudeCodeArgs.CommandLine(args);
#else
      foreach (var a in args) psi.ArgumentList.Add(a);
#endif
    }

    /// <summary>Brief GM: the variables onto the start info, over whatever Rhino's own environment carries. EnvironmentVariables exists on
    /// both targets (net48 and net7.0-windows).</summary>
    internal static void SetEnvironment(ProcessStartInfo psi, IDictionary<string, string> env)
    {
      if (env == null) return;
      foreach (var kv in env) psi.EnvironmentVariables[kv.Key] = kv.Value;
    }

    /// <summary>End a process and everything it started. net48 has no Kill(entireProcessTree), so Windows' taskkill /T does it there.</summary>
    internal static void KillTree(Process p)
    {
#if NETFRAMEWORK
      try
      {
        var psi = new ProcessStartInfo("taskkill", "/PID " + p.Id + " /T /F") { UseShellExecute = false, CreateNoWindow = true };
        using (var k = Process.Start(psi)) k?.WaitForExit(5000);
      }
      catch { }
      try { if (!p.HasExited) p.Kill(); } catch { }
#else
      p.Kill(entireProcessTree: true);
#endif
    }
    public bool HasExited { get { try { return _p.HasExited; } catch { return true; } } }
    public string ErrorTail { get { lock (_err) return _err.ToString(); } }
    public void Dispose() { try { _p.Dispose(); } catch { } }
  }
}
