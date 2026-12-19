using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Dwight.ClaudeCode;
using Dwight.Llm;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief FY (ADR-110): Claude Code mode's GH-free parts - the locator, the arguments, the sign-in parse, the stream, the
  /// conversation and the provider - held without a Windows machine or a Claude Code, with a fake process.</summary>
  public class ClaudeCodeTests
  {
    // ---- the locator -----------------------------------------------------------------------------------------------

    private static Func<string, bool> Has(params string[] files) => p => files.Contains(p, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void A_claude_exe_on_path_wins()
    {
      var f = ClaudeCodeLocator.Locate(@"C:\a;C:\b", @"C:\Home\t", @"C:\Home\t\AppData\Roaming", Has(@"C:\b\claude.exe"), _ => null);
      Assert.Equal(@"C:\b\claude.exe", f.Path);
      Assert.Equal("path", f.Via);
    }

    [Fact]
    public void An_npm_cmd_shim_resolves_to_the_exe_beside_it_and_never_the_ps1()
    {
      var npm = @"C:\Home\t\AppData\Roaming\npm";
      var exe = npm + @"\node_modules\@anthropic-ai\claude-code\bin\claude.exe";
      var f = ClaudeCodeLocator.Locate(npm, "", "", Has(npm + @"\claude.ps1", npm + @"\claude.cmd", npm + @"\claude", exe), _ => null);
      Assert.Equal(exe, f.Path);
      Assert.Equal("shim", f.Via);
      Assert.EndsWith(".exe", f.Path);
    }

    [Fact]
    public void A_shim_naming_another_exe_is_read()
    {
      var dir = @"C:\tools";
      var named = dir + @"\vendor\claude.exe";
      var shim = "@ECHO off\r\n\"%dp0%\\vendor\\claude.exe\"   %*\r\n";
      var f = ClaudeCodeLocator.Locate(dir, "", "", Has(dir + @"\claude.cmd", named), _ => shim);
      Assert.Equal(named, f.Path);
    }

    [Fact]
    public void Only_a_ps1_is_not_found_and_the_fallbacks_are_tried_in_order()
    {
      Assert.Null(ClaudeCodeLocator.Locate(@"C:\npm", "", "", Has(@"C:\npm\claude.ps1"), _ => null));
      var native = @"C:\Home\t\.local\bin\claude.exe";
      var npmExe = @"C:\Home\t\AppData\Roaming\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe";
      var both = Has(native, @"C:\Home\t\AppData\Roaming\npm\claude.cmd", npmExe);
      Assert.Equal(native, ClaudeCodeLocator.Locate("", @"C:\Home\t", @"C:\Home\t\AppData\Roaming", both, _ => null).Path);
      var npmOnly = Has(@"C:\Home\t\AppData\Roaming\npm\claude.cmd", npmExe);
      Assert.Equal(npmExe, ClaudeCodeLocator.Locate(null, @"C:\Home\t", @"C:\Home\t\AppData\Roaming", npmOnly, _ => null).Path);
    }

    // ---- the arguments ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_conversation_has_no_tools_no_mcp_no_saved_session_and_never_bare()
    {
      var a = ClaudeCodeArgs.Conversation("claude-haiku-4-5", "SYS", "{\"type\":\"object\"}");
      Assert.Equal(new[]
      {
        "-p", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
        "--tools", "", "--strict-mcp-config", "--disable-slash-commands", "--no-session-persistence",
        "--setting-sources", "user", "--model", "claude-haiku-4-5", "--append-system-prompt", "SYS", "--json-schema", "{\"type\":\"object\"}",
      }, a);
      Assert.DoesNotContain("--bare", a);
      Assert.DoesNotContain("--bare", ClaudeCodeArgs.AuthStatus());
      Assert.DoesNotContain("--bare", ClaudeCodeArgs.SignIn());
    }

    [Fact]
    public void A_conversation_keeps_claude_codes_own_memory_and_claude_md_out_unless_the_person_opts_in()
    {
      var off = ClaudeCodeArgs.Environment(false);
      Assert.Equal("1", off[ClaudeCodeArgs.DisableAutoMemory]);
      Assert.Equal("1", off[ClaudeCodeArgs.DisableClaudeMds]);
      Assert.Equal("CLAUDE_CODE_DISABLE_AUTO_MEMORY", ClaudeCodeArgs.DisableAutoMemory);
      Assert.Equal("CLAUDE_CODE_DISABLE_CLAUDE_MDS", ClaudeCodeArgs.DisableClaudeMds);

      var own = ClaudeCodeArgs.Environment(true);
      Assert.Equal("1", own[ClaudeCodeArgs.DisableAutoMemory]);
      Assert.False(own.ContainsKey(ClaudeCodeArgs.DisableClaudeMds));

      var a = ClaudeCodeArgs.Conversation(null, null, null);
      var i = a.IndexOf("--setting-sources");
      Assert.True(i >= 0);
      Assert.Equal("user", a[i + 1]);
    }

    [Fact]
    public void Text_too_long_for_an_argument_is_left_out_of_the_arguments()
    {
      var big = new string('x', ClaudeCodeArgs.MaxArgChars + 1);
      var a = ClaudeCodeArgs.Conversation(null, big, big);
      Assert.DoesNotContain("--append-system-prompt", a);
      Assert.DoesNotContain("--json-schema", a);
      Assert.Contains(ClaudeCodeArgs.DefaultModel, a);
    }

    [Fact]
    public void A_command_line_quotes_as_windows_splits_it_for_the_rhino_7_build()
    {
      Assert.Equal("plain", ClaudeCodeArgs.Quote("plain"));
      Assert.Equal("\"\"", ClaudeCodeArgs.Quote(""));
      Assert.Equal("\"a b\"", ClaudeCodeArgs.Quote("a b"));
      Assert.Equal("\"x\\\"y\"", ClaudeCodeArgs.Quote("x\"y"));
      Assert.Equal("\"a b\\\\\"", ClaudeCodeArgs.Quote("a b\\"));
      Assert.Equal("\"{\\\"type\\\":\\\"object\\\"}\"", ClaudeCodeArgs.Quote("{\"type\":\"object\"}"));
      Assert.Equal("-p --tools \"\" --model sonnet", ClaudeCodeArgs.CommandLine(new[] { "-p", "--tools", "", "--model", "sonnet" }));
    }

    // ---- the sign-in check -----------------------------------------------------------------------------------------

    [Fact]
    public void Auth_status_reads_signed_in_signed_out_and_broken()
    {
      var ready = ClaudeAuth.Parse(0, "{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"email\":\"someone@example.com\"}");
      Assert.Equal(ClaudeState.Ready, ready.State);
      Assert.Equal("claude.ai", ready.AuthMethod);
      Assert.Null(ready.Sentence);
      Assert.Equal(ClaudeState.SignedOut, ClaudeAuth.Parse(1, "{\"loggedIn\":false}").State);
      Assert.Equal(ClaudeState.SignedOut, ClaudeAuth.Parse(1, "not json").State);
      Assert.Equal(ClaudeState.SignedOut, ClaudeAuth.Parse(0, "{\"loggedIn\":false}").State);
      var broken = ClaudeAuth.Parse(0, "something else");
      Assert.Equal(ClaudeState.Broken, broken.State);
      Assert.StartsWith(ClaudeAuth.BrokenStart, broken.Sentence);
      Assert.Equal(ClaudeState.Missing, ClaudeAuth.Missing().State);
      Assert.DoesNotContain("example.com", ready.Sentence ?? "");
      Assert.Equal("someone@example.com", ready.Account);
      Assert.Equal("Signed in as someone@example.com", ready.SignedInLine());
      var max = ClaudeAuth.Parse(0, "{\"loggedIn\":true,\"authMethod\":\"claude.ai\",\"email\":\"a@example.com\",\"subscriptionType\":\"max\"}");
      Assert.Equal("Signed in as a@example.com (Max plan)", max.SignedInLine());
      Assert.Equal("Signed in", ClaudeAuth.Parse(0, "{\"loggedIn\":true}").SignedInLine());
    }

    // ---- the stream ------------------------------------------------------------------------------------------------

    [Fact]
    public void A_user_line_is_the_measured_shape()
    {
      var o = (JsonObject)JsonNode.Parse(ClaudeStream.UserLine("hi \"there\""));
      Assert.Equal("user", (string)o["type"]);
      Assert.Equal("user", (string)o["message"]["role"]);
      Assert.Equal("hi \"there\"", (string)o["message"]["content"]);
    }

    [Fact]
    public void A_turn_ends_at_result_and_reads_structured_output()
    {
      var t = new ClaudeTurn();
      ClaudeStream.Read("{\"type\":\"system\",\"subtype\":\"init\"}", t);
      ClaudeStream.Read("not json", t);
      ClaudeStream.Read("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Hel\"},{\"type\":\"text\",\"text\":\"lo\"}]}}", t);
      Assert.False(t.Done);
      Assert.Equal("Hello", t.Answer);
      ClaudeStream.Read("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":false,\"result\":\"done\",\"structured_output\":{\"a\":1}}", t);
      Assert.True(t.Done);
      Assert.False(t.IsError);
      Assert.Equal("done", t.Answer);
      Assert.Equal("{\"a\":1}", t.Structured);
    }

    [Fact]
    public void An_error_result_says_how_to_fix_a_sign_in_and_otherwise_quotes_claude_code()
    {
      var t = new ClaudeTurn();
      ClaudeStream.Read("{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"Invalid API key · Please run /login\"}", t);
      Assert.True(t.IsError);
      Assert.Equal(ClaudeAuth.SignedOutSentence, ClaudeStream.ErrorSentence(t));
      var other = new ClaudeTurn();
      ClaudeStream.Read("{\"type\":\"result\",\"subtype\":\"error_max_turns\",\"is_error\":false}", other);
      Assert.True(other.IsError);
      Assert.Contains("error_max_turns", ClaudeStream.ErrorSentence(other));
    }

    // ---- the conversation and the provider -------------------------------------------------------------------------

    /// <summary>A fake Claude Code: answers each user line with the lines its script gives, until killed or its input closes.</summary>
    private sealed class FakeClaude : IClaudeProcess
    {
      private readonly BlockingCollection<string> _out = new BlockingCollection<string>();
      private readonly Func<string, IEnumerable<string>> _answer;
      public readonly List<string> Sent = new List<string>();
      public bool Killed, InputClosed;
      public FakeClaude(Func<string, IEnumerable<string>> answer) { _answer = answer; }
      public void WriteLine(string line)
      {
        Sent.Add(line);
        var text = (string)JsonNode.Parse(line)["message"]["content"];
        foreach (var l in _answer(text) ?? Enumerable.Empty<string>()) _out.Add(l);
      }
      public string ReadLine() { try { return _out.Take(); } catch (InvalidOperationException) { return null; } }
      public void CloseInput() { InputClosed = true; _out.CompleteAdding(); }
      public void Kill() { Killed = true; try { _out.CompleteAdding(); } catch { } }
      public bool HasExited => _out.IsAddingCompleted;
      public string ErrorTail => "";
      public void Dispose() { }
    }

    private static string Result(string text, string structured = null) =>
      new JsonObject { ["type"] = "result", ["subtype"] = "success", ["is_error"] = false, ["result"] = text,
                       ["structured_output"] = structured == null ? null : JsonNode.Parse(structured) }.ToJsonString();

    [Fact]
    public void The_provider_sends_one_message_and_returns_the_structured_answer()
    {
      FakeClaude fake = null;
      IReadOnlyList<string> args = null;
      var p = new ClaudeCodeProvider("claude-sonnet-4-6", a => { args = a; fake = new FakeClaude(_ => new[] { Result("x", "{\"ok\":true}") }); return new ClaudeCodeSession("k", fake); });
      var r = p.Send(new LlmRequest { System = "SYS", Messages = { LlmMessage.User("explain this") }, StructuredName = "t", StructuredSchemaJson = "{\"type\":\"object\"}" });
      Assert.Equal("{\"ok\":true}", r.StructuredJson);
      Assert.Equal(0, r.Usage.InputTokens + r.Usage.OutputTokens);
      Assert.Contains("--json-schema", args);
      Assert.Contains("claude-sonnet-4-6", args);
      Assert.Single(fake.Sent);
      Assert.Equal("explain this", (string)JsonNode.Parse(fake.Sent[0])["message"]["content"]);
      Assert.True(p.StructuredArrivesAsText);
    }

    [Fact]
    public void A_repair_turn_goes_into_the_same_conversation_as_only_the_new_text()
    {
      var takes = 0;
      FakeClaude fake = null;
      var answers = new Queue<string>(new[] { Result("{\"wrong\":1}"), Result("{\"right\":1}") });
      var p = new ClaudeCodeProvider("m", a => { takes++; fake = new FakeClaude(_ => new[] { answers.Dequeue() }); return new ClaudeCodeSession("k", fake); });
      var res = StructuredOutput.Get(p, "SYS", "first", "tool", "desc", "{\"type\":\"object\"}",
        json => json.Contains("right") ? (true, null) : (false, "needs right"), 1000);
      Assert.True(res.Ok);
      Assert.Equal("{\"right\":1}", res.Json);
      Assert.Equal(1, takes);
      Assert.Equal(2, fake.Sent.Count);
      var second = (string)JsonNode.Parse(fake.Sent[1])["message"]["content"];
      Assert.Contains("needs right", second);
      Assert.DoesNotContain("first", second);
    }

    [Fact]
    public void An_error_turn_is_an_llm_exception_with_the_sentence()
    {
      var p = new ClaudeCodeProvider("m", a => new ClaudeCodeSession("k", new FakeClaude(_ => new[]
        { "{\"type\":\"result\",\"subtype\":\"success\",\"is_error\":true,\"result\":\"Not logged in · Please run /login\"}" })));
      var ex = Assert.Throws<LlmException>(() => p.Send(new LlmRequest { Messages = { LlmMessage.User("hi") } }));
      Assert.Equal(ClaudeAuth.SignedOutSentence, ex.Message);
    }

    [Fact]
    public void A_process_that_ends_before_a_result_is_an_llm_exception()
    {
      FakeClaude fake = null;
      var p = new ClaudeCodeProvider("m", a => new ClaudeCodeSession("k", fake = new FakeClaude(_ => { fake.CloseInput(); return null; })));
      Assert.Throws<LlmException>(() => p.Send(new LlmRequest { Messages = { LlmMessage.User("hi") } }));
    }

    [Fact]
    public void Stop_kills_the_process_and_is_a_cancel_not_an_error()
    {
      var fake = new FakeClaude(_ => null);   // never answers
      var p = new ClaudeCodeProvider("m", a => new ClaudeCodeSession("k", fake));
      using (var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(200)))
        Assert.ThrowsAny<OperationCanceledException>(() => p.Send(new LlmRequest { Messages = { LlmMessage.User("hi") } }, cts.Token));
      Assert.True(fake.Killed);
    }

    [Fact]
    public void Long_system_text_rides_the_first_message()
    {
      var big = new string('s', ClaudeCodeArgs.MaxArgChars + 5);
      FakeClaude fake = null;
      IReadOnlyList<string> args = null;
      var p = new ClaudeCodeProvider("m", a => { args = a; return new ClaudeCodeSession("k", fake = new FakeClaude(_ => new[] { Result("ok") })); });
      p.Send(new LlmRequest { System = big, Messages = { LlmMessage.User("q") } });
      Assert.DoesNotContain("--append-system-prompt", args);
      var first = (string)JsonNode.Parse(fake.Sent[0])["message"]["content"];
      Assert.StartsWith("<instructions>", first);
      Assert.EndsWith("q", first);
    }

    [Fact]
    public void The_pool_hands_out_a_spare_with_the_same_arguments_and_sweeps_old_ones()
    {
      var started = 0;
      ClaudeCodePool.Shutdown();
      ClaudeCodePool.Start = a => { Interlocked.Increment(ref started); return new FakeClaude(_ => new[] { Result("ok") }); };
      ClaudeCodePool.KeepSpares = true;
      try
      {
        var args = new List<string> { "-p", "x" };
        var first = ClaudeCodePool.Take(args);
        SpinWait.SpinUntil(() => ClaudeCodePool.SpareCount == 1, 2000);
        Assert.Equal(1, ClaudeCodePool.SpareCount);
        var second = ClaudeCodePool.Take(args);
        Assert.NotSame(first, second);
        Assert.False(second.Used);
        SpinWait.SpinUntil(() => ClaudeCodePool.SpareCount == 1, 2000);   // the take starts the next spare in the background; let it land before the sweep
        ClaudeCodePool.Sweep(DateTime.UtcNow + ClaudeCodePool.SpareIdle + TimeSpan.FromMinutes(1));
        Assert.Equal(0, ClaudeCodePool.SpareCount);
        Assert.Equal(0, ClaudeCodePool.InUseCount);
      }
      finally { ClaudeCodePool.Shutdown(); ClaudeCodePool.Start = null; }
    }
  
    // ---- Brief GR: the Build chat on Claude Code ------------------------------------------------------------------

    [Fact]
    public void The_chat_runs_with_no_file_tools_and_only_Dwights_private_endpoint()
    {
      var mcp = ClaudeCodeArgs.ChatMcpConfig("http://127.0.0.1:5123/mcp", "TOKEN");
      var a = ClaudeCodeArgs.Chat("opus", "SYS", mcp);
      Assert.Equal("", a[a.IndexOf("--tools") + 1]);
      Assert.Contains("--strict-mcp-config", a);
      Assert.Equal(mcp, a[a.IndexOf("--mcp-config") + 1]);
      Assert.Equal("mcp__dwight__*", a[a.IndexOf("--allowedTools") + 1]);
      Assert.Equal("opus", a[a.IndexOf("--model") + 1]);
      Assert.Equal("SYS", a[a.IndexOf("--append-system-prompt") + 1]);
      Assert.DoesNotContain("--bare", a);
      var o = JsonNode.Parse(mcp)["mcpServers"]["dwight"];
      Assert.Equal("http", (string)o["type"]);
      Assert.Equal("http://127.0.0.1:5123/mcp", (string)o["url"]);
      Assert.Equal("Bearer TOKEN", (string)o["headers"]["Authorization"]);
      Assert.Equal("gh_connect", ClaudeCodeArgs.ToolName("mcp__dwight__gh_connect"));
      Assert.Equal("Read", ClaudeCodeArgs.ToolName("Read"));
    }

    [Fact]
    public void The_stream_reports_each_tool_the_conversation_calls()
    {
      var seen = new List<string>();
      var turn = new ClaudeTurn { OnTool = seen.Add };
      ClaudeStream.Read("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Placing.\"},{\"type\":\"tool_use\",\"name\":\"mcp__dwight__gh_add_components\",\"input\":{}}]}}", turn);
      Assert.Equal(new[] { "mcp__dwight__gh_add_components" }, seen);
      Assert.Equal(1, turn.ToolCalls);
      Assert.Equal("Placing.", turn.Text.ToString());
    }

    [Fact]
    public void A_chat_message_leads_with_the_facts_and_a_new_conversation_gets_the_transcript()
    {
      var history = new List<LlmMessage> { LlmMessage.User("make a box"), LlmMessage.Assistant(new List<LlmBlock> { LlmBlock.TextBlock("Done, three components.") }), LlmMessage.User("now twist it") };
      var fresh = ClaudeCodeChat.Message(history, 0, true, "FACT-1");
      Assert.StartsWith(ClaudeCodeChat.FactsHeading + "\nFACT-1", fresh);
      Assert.Contains("make a box", fresh);
      Assert.Contains("Done, three components.", fresh);
      Assert.EndsWith(ClaudeCodeChat.PersonHeading + "\nnow twist it", fresh);
      var later = ClaudeCodeChat.Message(history, 2, false, null);
      Assert.Equal(ClaudeCodeChat.PersonHeading + "\nnow twist it", later);
      Assert.DoesNotContain("make a box", later);
    }

    [Fact]
    public void A_thread_keeps_one_conversation_and_a_new_model_starts_another()
    {
      var started = new List<IReadOnlyList<string>>();
      var fakes = new List<FakeClaude>();
      ClaudeCodePool.Start = a => { started.Add(a); var f = new FakeClaude(t => new[] {
        "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"mcp__dwight__gh_read_document\"}]}}",
        Result("ok " + t.Length) }); fakes.Add(f); return f; };
      try
      {
        var tools = new List<string>();
        var h1 = new List<LlmMessage> { LlmMessage.User("one") };
        var t1 = ClaudeCodeChat.Ask("doc|t1", "sonnet", "SYS", "{}", h1, "F", tools.Add, CancellationToken.None);
        Assert.StartsWith("ok", t1.Answer);
        Assert.Equal(new[] { "gh_read_document" }, tools);
        var h2 = new List<LlmMessage> { LlmMessage.User("one"), LlmMessage.Assistant(new List<LlmBlock> { LlmBlock.TextBlock(t1.Answer) }), LlmMessage.User("two") };
        ClaudeCodeChat.Ask("doc|t1", "sonnet", "SYS changed facts are per message", "{}", h2, null, null, CancellationToken.None);
        Assert.Single(started);   // same model and endpoint: the same conversation, whatever the system text
        var second = (string)JsonNode.Parse(fakes[0].Sent[1])["message"]["content"];
        Assert.EndsWith("two", second);
        Assert.DoesNotContain("one", second);
        ClaudeCodeChat.Ask("doc|t1", "opus", "SYS", "{}", h2, null, null, CancellationToken.None);
        Assert.Equal(2, started.Count);   // a new model: a new conversation, given the transcript
        Assert.Contains("one", (string)JsonNode.Parse(fakes[1].Sent[0])["message"]["content"]);
        ClaudeCodeChat.Ask("doc|t2", "sonnet", "SYS", "{}", h1, null, null, CancellationToken.None);
        Assert.Equal(3, started.Count);   // another thread: its own conversation
        Assert.Equal(2, ClaudeCodeChat.Count);
      }
      finally { ClaudeCodePool.Shutdown(); ClaudeCodePool.Start = null; }
      Assert.Equal(0, ClaudeCodeChat.Count);
    }

    [Fact]
    public void The_chat_turn_wires_the_process_starter_before_it_asks()
    {
      // Gate 17 Dec, R1: with no verb run first, the pool's starter was never set and the chat said "could not find Claude Code".
      var dir = AppContext.BaseDirectory;
      while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir, "Dwight.sln"))) dir = System.IO.Path.GetDirectoryName(dir);
      Assert.NotNull(dir);
      var src = System.IO.File.ReadAllText(System.IO.Path.Combine(dir, "Dwight", "UI", "DwightScaffold.cs"));
      var body = src.Substring(src.IndexOf("private static void RunClaudeCodeTurn(", StringComparison.Ordinal));
      var wire = body.IndexOf("ClaudeCodeMode.EnsureWired()", StringComparison.Ordinal);
      var ask = body.IndexOf("ClaudeCodeChat.Ask(", StringComparison.Ordinal);
      Assert.True(wire > 0 && ask > wire, "RunClaudeCodeTurn must call ClaudeCodeMode.EnsureWired() before ClaudeCodeChat.Ask");
    }
}
}
