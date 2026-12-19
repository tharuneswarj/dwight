using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Dwight.Config;
using Dwight.Llm;
using Dwight.Models;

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

    /// <summary>Wire the pool to the real process once, and close every conversation when Rhino closes.</summary>
    public static void EnsureWired()
    {
      lock (Gate)
      {
        if (_wired) return;
        _wired = true;
      }
      ClaudeCodePool.Start = ClaudeProcess.Starter(Exe, WorkDir, RunEnvironment);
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

    /// <summary>The model Claude Code is asked for: the catalogue's Claude model for a Claude id, else the Anthropic model of the same tier,
    /// else Claude Code's own "sonnet".</summary>
    public static ModelInfo ModelFor(ModelInfo resolved)
    {
      if (resolved != null && resolved.Provider == DwightConfig.ProviderAnthropic) return resolved;
      var anthropic = DwightConfig.ModelsForProvider(DwightConfig.ProviderAnthropic);
      return anthropic.FirstOrDefault(m => resolved != null && m.Tier == resolved.Tier) ?? anthropic.FirstOrDefault(m => m.Tier == "Mid") ?? resolved;
    }

    public static ILlmProvider Provider(ModelInfo resolved)
    {
      EnsureWired();
      return new ClaudeCodeProvider(ModelFor(resolved)?.Id ?? ClaudeCodeArgs.DefaultModel);
    }

    /// <summary>The run line's model part: "Claude Code · Sonnet 4.6".</summary>
    public static string RunMeta(ModelInfo resolved) => "Claude Code · " + (ModelFor(resolved)?.DisplayName ?? "Sonnet");

    public const string CostText = Dwight.Session.SpendLedgerCore.ClaudePlanCostText;
  }
}
