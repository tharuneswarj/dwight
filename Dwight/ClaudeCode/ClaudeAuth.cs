using System.Text.Json.Nodes;

namespace Dwight.ClaudeCode
{
  internal enum ClaudeState { Unknown, Ready, SignedOut, Missing, Broken }

  /// <summary>
  /// Brief FY part 3 (GH-free): what <c>claude auth status</c> says. Measured by Brief FW: exit 0 with a JSON object whose <c>loggedIn</c> is
  /// true when signed in, exit 1 when not. <c>loggedIn</c>, <c>authMethod</c>, <c>email</c> and <c>subscriptionType</c> are read so Settings
  /// can say "Signed in as &lt;account&gt;" (Tharun, 14 Dec); the account is held in memory for that one line only, never saved, logged
  /// or sent. Dwight never sees or handles the sign-in itself (ADR-110).
  /// </summary>
  internal static class ClaudeAuth
  {
    internal sealed class Status
    {
      public ClaudeState State;
      public string Sentence;     // what the switch shows; null when Ready
      public string AuthMethod;   // e.g. "claude.ai"; null when unknown
      public string Account;      // the signed-in email, for Settings' one line only; never saved, logged or sent
      public string Plan;         // subscriptionType, e.g. "max"; null when unknown

      /// <summary>What Settings shows when Ready: "Signed in as a@example.com (Max plan)".</summary>
      public string SignedInLine()
      {
        var who = string.IsNullOrWhiteSpace(Account) ? "Signed in" : "Signed in as " + Account.Trim();
        if (!string.IsNullOrWhiteSpace(Plan)) who += " (" + char.ToUpperInvariant(Plan.Trim()[0]) + Plan.Trim().Substring(1) + " plan)";
        else if (string.Equals(AuthMethod, "console", System.StringComparison.OrdinalIgnoreCase)) who += " (Anthropic Console)";
        return who;
      }
    }

    public const string MissingSentence =
      "Dwight could not find Claude Code on this computer. Install Claude Code, sign in to it, then press Check.";
    public const string SignedOutSentence =
      "Claude Code is installed but not signed in. Press Sign in, finish in the window that opens, then press Check.";
    public const string BrokenStart = "Claude Code did not answer as expected";

    public static Status Missing() => new Status { State = ClaudeState.Missing, Sentence = MissingSentence };

    public static Status Parse(int exitCode, string stdout)
    {
      JsonObject o = null;
      try { o = JsonNode.Parse(stdout ?? "") as JsonObject; } catch { }
      if (o == null)
        return exitCode == 1
          ? new Status { State = ClaudeState.SignedOut, Sentence = SignedOutSentence }
          : new Status { State = ClaudeState.Broken, Sentence = BrokenStart + " (exit " + exitCode + "). Try `claude auth status` in a terminal." };

      var loggedIn = false;
      try { loggedIn = o["loggedIn"]?.GetValue<bool>() == true; } catch { }
      string method = null;
      try { method = o["authMethod"]?.GetValue<string>(); } catch { }
      string account = null, plan = null;
      try { account = o["email"]?.GetValue<string>(); } catch { }
      try { plan = o["subscriptionType"]?.GetValue<string>(); } catch { }
      if (exitCode == 0 && loggedIn) return new Status { State = ClaudeState.Ready, AuthMethod = method, Account = account, Plan = plan };
      return new Status { State = ClaudeState.SignedOut, Sentence = SignedOutSentence, AuthMethod = method };
    }
  }
}
