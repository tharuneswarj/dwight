using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Dwight.ClaudeCode;
using Dwight.Config;
using Dwight.Llm;

namespace Dwight.Codex
{
  /// <summary>
  /// Brief GS: Run on: Codex. Every tool runs on the user's own installed and signed-in Codex, through one warm <c>codex app-server</c>:
  /// Explain, Reorganise, Simplify and Diagnose through <see cref="CodexProvider"/>, Build through <see cref="CodexChat"/> with Dwight's tools
  /// over the private chat endpoint. Dwight never signs anyone in: Sign in opens Codex's own <c>codex login</c> in its own window.
  /// </summary>
  internal static class CodexMode
  {
    public static bool On
    {
      get { try { return ClaudeCodeMode.Normalise(DwightSettings.Current.Engine) == ClaudeCodeMode.CodexEngine; } catch { return false; } }
    }

    public static string WorkDir =>
      Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dwight", "codex");

    public static string Exe() => CodexLocator.Locate(Environment.GetEnvironmentVariable("PATH"),
      Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), File.Exists);

    internal sealed class Status
    {
      public ClaudeState State = ClaudeState.Unknown;
      public string Sentence;
      public List<CodexProtocol.Model> Models = new List<CodexProtocol.Model>();
    }

    private static readonly object Gate = new object();
    private static Status _status;
    private static DateTime _checkedUtc;
    private static bool _wired;

    public static Status Last { get { lock (Gate) return _status ?? new Status(); } }

    public static void EnsureWired()
    {
      lock (Gate)
      {
        if (_wired) return;
        _wired = true;
      }
      CodexHub.Version = typeof(CodexMode).Assembly.GetName().Version?.ToString(3) ?? "1.1";
      CodexHub.Start = () =>
      {
        var exe = Exe();
        if (string.IsNullOrEmpty(exe)) throw new LlmException(CodexProtocol.MissingSentence);
        return ClaudeProcess.Starter(() => exe, WorkDir)(new[] { "app-server" });
      };
      try { Rhino.RhinoApp.Closing += (s, e) => CodexHub.Shutdown(); } catch { }
    }

    /// <summary>Start (or reuse) the app-server and ask it who is signed in and which models there are. Call off the UI thread.</summary>
    public static Status Check()
    {
      EnsureWired();
      var st = new Status();
      if (string.IsNullOrEmpty(Exe())) { st.State = ClaudeState.Missing; st.Sentence = CodexProtocol.MissingSentence; }
      else
      {
        try
        {
          var host = CodexHub.Get();
          var signed = CodexProtocol.Account(host.Account(), out var line);
          st.State = signed == CodexProtocol.AccountState.SignedIn ? ClaudeState.Ready : ClaudeState.SignedOut;
          st.Sentence = line;
          try { st.Models = CodexProtocol.Models(host.ModelList()); } catch { }
        }
        catch (Exception ex) { st.State = ClaudeState.Broken; st.Sentence = "Codex did not start: " + ex.Message; }
      }
      lock (Gate) { _status = st; _checkedUtc = DateTime.UtcNow; }
      return st;
    }

    public static Task<Status> CheckAsync() => Task.Run(Check);

    public static bool LooksReady(out string sentence)
    {
      Status st; DateTime at;
      lock (Gate) { st = _status; at = _checkedUtc; }
      if (st == null || DateTime.UtcNow - at > TimeSpan.FromMinutes(5)) _ = CheckAsync();
      if (st != null && st.State != ClaudeState.Ready && st.State != ClaudeState.Unknown) { sentence = st.Sentence; return false; }
      if (st == null && string.IsNullOrEmpty(Exe())) { sentence = CodexProtocol.MissingSentence; return false; }
      sentence = null;
      return true;
    }

    public static event Action<Status> SignedIn;

    /// <summary>Open Codex's own <c>codex login</c> in its own console window, then check every 4 seconds for up to 5 minutes. The warm
    /// process is restarted before each check, so it reads the new sign-in.</summary>
    public static bool OpenSignIn()
    {
      var exe = Exe();
      if (string.IsNullOrEmpty(exe)) return false;
      try
      {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = false };
        ClaudeProcess.SetArgs(psi, new[] { "login" });
        try { Directory.CreateDirectory(WorkDir); psi.WorkingDirectory = WorkDir; } catch { }
        Process.Start(psi);
      }
      catch { return false; }
      _ = Task.Run(async () =>
      {
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(5);
        while (DateTime.UtcNow < until)
        {
          await Task.Delay(4000).ConfigureAwait(false);
          Status st;
          try { CodexHub.Shutdown(); st = Check(); } catch { continue; }
          if (st.State == ClaudeState.Ready) { try { SignedIn?.Invoke(st); } catch { } return; }
        }
      });
      return true;
    }

    /// <summary>The model picked in Settings, or empty for Codex's default.</summary>
    public static string Setting { get { try { return (DwightSettings.Current.CodexModel ?? "").Trim(); } catch { return ""; } } }

    /// <summary>The model for a run: the one picked, else the default of Codex's model list.</summary>
    public static string Model(string chosen, System.Threading.CancellationToken cancel = default)
    {
      if (!string.IsNullOrWhiteSpace(chosen)) return chosen.Trim();
      try { return CodexProtocol.PickModel(null, CodexHub.Get(cancel).ModelList(cancel)); } catch { return null; }
    }

    public static ILlmProvider Provider()
    {
      EnsureWired();
      return new CodexProvider(Setting, WorkDir, c => CodexHub.Get(c));
    }

    /// <summary>The Codex model a run uses, by name: "GPT-6.3-Astra". Null before the first check has listed the models and none is chosen.</summary>
    public static string ModelName() => ModelName(Setting);

    public static string ModelName(string id) => CodexProtocol.DisplayName(id, Last.Models);

    /// <summary>Brief GU: Codex's own list, as the chat's model menu shows it.</summary>
    public static IReadOnlyList<EngineModel> Models => Last.Models.Select(m => new EngineModel { Id = m.Id, Name = m.Name }).ToList();

    /// <summary>The run line's model part: "Codex · GPT-6.3-Astra".</summary>
    public static string RunMeta()
    {
      var name = ModelName();
      return "Codex" + (name == null ? "" : " · " + name);
    }

    public const string CostText = Dwight.Session.SpendLedgerCore.ChatGptPlanCostText;
  }
}
