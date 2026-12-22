using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Dwight.Config;
using Dwight.Llm;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief FY part 5: the switch (ADR-110). <see cref="DwightSettings.Engine"/> is "apikey" (the default) or "claudecode". In Claude Code
  /// mode Explain, Reorganise, Simplify and Diagnose run on the user's own installed and signed-in Claude Code; Build keeps the API key
  /// until its own brief. Dwight never offers or handles a sign-in: Sign in opens Claude Code's own <c>auth login</c> in its own window.
  /// </summary>
  internal static class ClaudeCodeMode
  {
    public const string ApiKey = "apikey";
    public const string ClaudeCodeEngine = "claudecode";

    public const string CodexEngine = "codex";   // Brief GS: Run on: Codex

    public static string Normalise(string v) => v == ClaudeCodeEngine ? ClaudeCodeEngine : v == CodexEngine ? CodexEngine : ApiKey;

    public static bool On
    {
      get { try { return Normalise(DwightSettings.Current.Engine) == ClaudeCodeEngine; } catch { return false; } }
    }

    /// <summary>Where Claude Code runs for Dwight: a folder Dwight owns, so no project's files or settings are in its way.</summary>
    public static string WorkDir =>
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dwight", "claude-code");

    private static readonly object Gate = new object();
    private static ClaudeAuth.Status _status;
    private static DateTime _checkedUtc;
    private static bool _wired;

    /// <summary>The last check's result, or Unknown before the first. Never blocks.</summary>
    public static ClaudeAuth.Status Last { get { lock (Gate) return _status ?? new ClaudeAuth.Status { State = ClaudeState.Unknown }; } }

    public static string Exe()
    {
      var found = ClaudeCodeLocator.Locate(
        Environment.GetEnvironmentVariable("PATH"),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        File.Exists,
        p => File.ReadAllText(p));
      return found?.Path;
    }

    /// <summary>Brief GM: the environment every conversation starts with, read when it starts so a change in Settings applies to the next one.</summary>
    public static System.Collections.Generic.IDictionary<string, string> RunEnvironment()
    {
      bool own;
      try { own = DwightSettings.Current.ClaudeCodeUseMyClaudeMd; } catch { own = false; }
      return ClaudeCodeArgs.Environment(own);
    }

    /// <summary>Brief GT: did the person trust this folder in their own Claude Code? Read from its own record, never written.</summary>
    public static bool FolderTrusted(string folder)
    {
      try
      {
        var dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var path = string.IsNullOrEmpty(dir) ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json") : Path.Combine(dir, ".claude.json");
        return File.Exists(path) && EngineFolder.Trusted(folder, File.ReadAllText(path));
      }
      catch { return false; }
    }

    /// <summary>Wire the pool to the real process once, and close every conversation when Rhino closes.</summary>
    public static void EnsureWired()
    {
      lock (Gate)
      {
        if (_wired) return;
        _wired = true;
      }
      ClaudeCodePool.Start = ClaudeProcess.Starter(Exe, WorkDir, RunEnvironment);
      ClaudeCodeChat.StartIn = (args, folder) => ClaudeProcess.Starter(Exe, string.IsNullOrEmpty(folder) ? WorkDir : folder, ClaudeCodeArgs.ChatEnvironment)(args);
      ClaudeCodeProvider.RanOnDefault = id => { lock (Gate) _defaultRan = id; };
      try { Rhino.RhinoApp.Closing += (s, e) => ClaudeCodePool.Shutdown(); } catch { }
    }

    /// <summary>Run <c>claude auth status</c> (about a second, measured by Brief FW) and keep the result. Call off the UI thread.</summary>
    public static ClaudeAuth.Status Check()
    {
      ClaudeAuth.Status st;
      var exe = Exe();
      if (string.IsNullOrEmpty(exe)) st = ClaudeAuth.Missing();
      else
      {
        try
        {
          var psi = new ProcessStartInfo(exe)
          {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            StandardOutputEncoding = new UTF8Encoding(false),
          };
          ClaudeProcess.SetArgs(psi, ClaudeCodeArgs.AuthStatus());
          try { Directory.CreateDirectory(WorkDir); psi.WorkingDirectory = WorkDir; } catch { }
          using (var p = Process.Start(psi))
          {
            p.StandardInput.Close();
            var outTask = p.StandardOutput.ReadToEndAsync();
            var errTask = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(20_000)) { try { ClaudeProcess.KillTree(p); } catch { } st = new ClaudeAuth.Status { State = ClaudeState.Broken, Sentence = ClaudeAuth.BrokenStart + ": `claude auth status` did not finish in 20 seconds." }; }
            else st = ClaudeAuth.Parse(p.ExitCode, outTask.Result);
          }
        }
        catch (Exception ex) { st = new ClaudeAuth.Status { State = ClaudeState.Broken, Sentence = ClaudeAuth.BrokenStart + ": " + ex.Message }; }
      }
      lock (Gate) { _status = st; _checkedUtc = DateTime.UtcNow; }
      return st;
    }

    public static Task<ClaudeAuth.Status> CheckAsync() => Task.Run(Check);

    // ---- Brief GU: the models Claude Code offers ---------------------------------------------------------------------

    private static List<EngineModel> _models = new List<EngineModel>();
    private static bool _asking;
    private static string _defaultRan;   // the model Claude Code last ran on when none was picked

    /// <summary>The models Claude Code listed last; empty before the first answer.</summary>
    public static IReadOnlyList<EngineModel> Models { get { lock (Gate) return _models; } }

    /// <summary>Raised (off the UI thread) when Claude Code has answered with a list.</summary>
    public static event Action ModelsListed;

    /// <summary>
    /// Ask the installed Claude Code which models it offers, in the background: each time Settings checks it, so an updated Claude Code's new
    /// models appear, and once for a chat that has no list yet. A list that does not come leaves the last one in place.
    /// </summary>
    public static void AskModels()
    {
      lock (Gate) { if (_asking) return; _asking = true; }
      Task.Run(() =>
      {
        List<EngineModel> found = null;
        try
        {
          using (var p = ClaudeProcess.Starter(Exe, WorkDir, RunEnvironment)(ClaudeCodeArgs.ModelList()))
          using (new System.Threading.Timer(_ => { try { p.Kill(); } catch { } }, null, 30_000, System.Threading.Timeout.Infinite))
          {
            p.WriteLine(EngineModels.ClaudeQuestion());
            string line;
            while (found == null && (line = p.ReadLine()) != null) found = EngineModels.ReadClaude(line);
            p.CloseInput();
            p.Kill();
          }
        }
        catch { }
        lock (Gate) { _asking = false; if (found != null && found.Count > 0) _models = found; }
        if (found != null && found.Count > 0) { try { ModelsListed?.Invoke(); } catch { } Dwight.Codex.LocalEngine.RaiseChanged(); }
      });
    }

    /// <summary>The model picked in Settings, or empty for Claude Code's own default.</summary>
    public static string Setting { get { try { return (DwightSettings.Current.ClaudeCodeModel ?? "").Trim(); } catch { return ""; } } }

    /// <summary>The name of a picked model; for the default, the model Claude Code last ran on without a pick, or null before it has.</summary>
    public static string ModelName(string id)
    {
      if (!string.IsNullOrEmpty(id)) return EngineModels.NameOf(id, Models);
      string ran;
      lock (Gate) ran = _defaultRan;
      return string.IsNullOrEmpty(ran) ? null : EngineModels.ClaudeName(null, ran);
    }

    /// <summary>For a verb about to run: true when the last check said Ready, or when there was none yet and claude.exe is there (the
    /// call itself then says if it is signed out). A fresh check is started in the background when the last one is older than five minutes.</summary>
    public static bool LooksReady(out string sentence)
    {
      ClaudeAuth.Status st; DateTime at;
      lock (Gate) { st = _status; at = _checkedUtc; }
      if (st == null || DateTime.UtcNow - at > TimeSpan.FromMinutes(5)) _ = CheckAsync();
      if (st != null && st.State != ClaudeState.Ready && st.State != ClaudeState.Unknown) { sentence = st.Sentence; return false; }
      if (st == null && string.IsNullOrEmpty(Exe())) { sentence = ClaudeAuth.MissingSentence; return false; }
      sentence = null;
      return true;
    }

    /// <summary>Raised (off the UI thread) when a check started by the sign-in watch finds Claude Code signed in.</summary>
    public static event Action<ClaudeAuth.Status> SignedIn;

    /// <summary>After Sign in, check every 3 seconds for up to 5 minutes and raise <see cref="SignedIn"/> once Claude Code says it is
    /// signed in, so Settings updates without the user pressing Check (Tharun, 14 Dec: the row stayed "Sign in").</summary>
    private static async Task WatchSignInAsync()
    {
      var until = DateTime.UtcNow + TimeSpan.FromMinutes(5);
      while (DateTime.UtcNow < until)
      {
        await Task.Delay(3000).ConfigureAwait(false);
        ClaudeAuth.Status st;
        try { st = Check(); } catch { continue; }
        if (st.State == ClaudeState.Ready) { try { SignedIn?.Invoke(st); } catch { } return; }
      }
    }

    /// <summary>Open Claude Code's own sign-in in its own console window. Dwight sees none of it.</summary>
    public static bool OpenSignIn()
    {
      var exe = Exe();
      if (string.IsNullOrEmpty(exe)) return false;
      try
      {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = false };
        ClaudeProcess.SetArgs(psi, ClaudeCodeArgs.SignIn());
        try { Directory.CreateDirectory(WorkDir); psi.WorkingDirectory = WorkDir; } catch { }
        Process.Start(psi);
        _ = WatchSignInAsync();
        return true;
      }
      catch { return false; }
    }

    public static ILlmProvider Provider()
    {
      EnsureWired();
      return new ClaudeCodeProvider(Setting);
    }

    /// <summary>The run line's model part: "Claude Code · Opus 5.6".</summary>
    public static string RunMeta()
    {
      var name = ModelName(Setting);
      return "Claude Code" + (name == null ? "" : " · " + name);
    }

    public const string CostText = Dwight.Session.SpendLedgerCore.ClaudePlanCostText;
  }
}
