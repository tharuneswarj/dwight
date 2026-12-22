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
      Assert.DoesNotContain("--model", a);   // Brief GU: no pick asks for none
      Assert.DoesNotContain("--model", ClaudeCodeArgs.Chat("", null, "{}"));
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
      public Func<JsonNode, IEnumerable<string>> OnControl;
      public FakeClaude(Func<string, IEnumerable<string>> answer) { _answer = answer; }
      public void WriteLine(string line)
      {
        Sent.Add(line);
        var o = JsonNode.Parse(line);
        if ((string)o["type"] != "user") { foreach (var l in OnControl?.Invoke(o) ?? Enumerable.Empty<string>()) _out.Add(l); return; }
        var text = (string)o["message"]["content"];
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
    public void The_chat_is_the_persons_whole_claude_code_with_dwights_endpoint_added_and_never_skips_their_permissions()
    {
      var mcp = ClaudeCodeArgs.ChatMcpConfig("http://127.0.0.1:5123/mcp", "TOKEN");
      var a = ClaudeCodeArgs.Chat("opus", "SYS", mcp);
      // Brief GT: nothing that takes a tool, a server, a skill or a plugin away.
      foreach (var locked in new[] { "--tools", "--strict-mcp-config", "--disable-slash-commands", "--disallowedTools", "--bare" }) Assert.DoesNotContain(locked, a);
      Assert.DoesNotContain("--dangerously-skip-permissions", a);
      Assert.DoesNotContain("--permission-mode", a);   // the mode is the one in the person's own settings
      Assert.Equal("stdio", a[a.IndexOf("--permission-prompt-tool") + 1]);
      Assert.Equal(mcp, a[a.IndexOf("--mcp-config") + 1]);
      Assert.Equal("mcp__dwight__*", a[a.IndexOf("--allowedTools") + 1]);
      Assert.Equal("opus", a[a.IndexOf("--model") + 1]);
      Assert.Equal("SYS", a[a.IndexOf("--append-system-prompt") + 1]);
      var o = JsonNode.Parse(mcp)["mcpServers"]["dwight"];
      Assert.Equal("http", (string)o["type"]);
      Assert.Equal("http://127.0.0.1:5123/mcp", (string)o["url"]);
      Assert.Equal("Bearer TOKEN", (string)o["headers"]["Authorization"]);
      // The plugin Connect installs would serve Dwight's tools a second time.
      Assert.False((bool)JsonNode.Parse(a[a.IndexOf("--settings") + 1])["enabledPlugins"]["dwight@skills-dir"]);
      Assert.Equal("gh_connect", ClaudeCodeArgs.ToolName("mcp__dwight__gh_connect"));
      Assert.Equal("Read", ClaudeCodeArgs.ToolName("Read"));
      var env = ClaudeCodeArgs.ChatEnvironment();
      Assert.False(env.ContainsKey(ClaudeCodeArgs.DisableClaudeMds));
      Assert.False(env.ContainsKey(ClaudeCodeArgs.DisableAutoMemory));
    }

    [Fact]
    public void A_folders_own_settings_load_only_where_the_person_trusted_it_in_claude_code()
    {
      Assert.Equal("user", ClaudeCodeArgs.Chat("opus", null, "{}")[ClaudeCodeArgs.Chat("opus", null, "{}").IndexOf("--setting-sources") + 1]);
      Assert.DoesNotContain("--setting-sources", ClaudeCodeArgs.Chat("opus", null, "{}", folderTrusted: true));
      var json = "{\"projects\":{\"C:/Work/Tower\":{\"hasTrustDialogAccepted\":true},\"C:/Downloads\":{\"hasTrustDialogAccepted\":false}}}";
      Assert.True(EngineFolder.Trusted(@"C:\Work\Tower", json));
      Assert.True(EngineFolder.Trusted(@"c:\work\tower\defs\", json));
      Assert.False(EngineFolder.Trusted(@"C:\Work\Tower2", json));
      Assert.False(EngineFolder.Trusted(@"C:\Work", json));
      Assert.False(EngineFolder.Trusted(@"C:\Downloads", json));
      Assert.False(EngineFolder.Trusted(@"C:\Work\Tower", "not json"));
      Assert.Equal("fallback", EngineFolder.For(null, "fallback"));
      Assert.Equal("fallback", EngineFolder.For(System.IO.Path.Combine("nowhere-at-all", "x.gh"), "fallback"));
    }

    [Fact]
    public void The_stream_reports_each_tool_the_conversation_calls()
    {
      var seen = new List<EngineStep>();
      var turn = new ClaudeTurn { Hooks = new EngineHooks { OnStep = seen.Add } };
      ClaudeStream.Read("{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Placing.\"},{\"type\":\"tool_use\",\"name\":\"mcp__dwight__gh_add_components\",\"input\":{}},"
        + "{\"type\":\"tool_use\",\"name\":\"Bash\",\"input\":{\"command\":\"dir\"}},{\"type\":\"tool_use\",\"name\":\"Read\",\"input\":{\"file_path\":\"C:\\\\a\\\\brief.pdf\"}},"
        + "{\"type\":\"tool_use\",\"name\":\"mcp__figma__get_node\",\"input\":{}},{\"type\":\"tool_use\",\"name\":\"WebFetch\",\"input\":{\"url\":\"https://example.com\"}}]}}", turn);
      Assert.Equal(new[] { "gh_add_components", "Bash", "Read", "figma", "WebFetch" }, seen.Select(s => s.Tool));
      Assert.Equal(5, turn.ToolCalls);
      Assert.Equal("Placing.", turn.Text.ToString());
      Assert.Equal("Reading brief.pdf…", seen[2].Status());
      Assert.Equal("Running a command: dir…", seen[1].Status());
      Assert.Equal("Used: 1 command, 1 file read, 1 web lookup, figma", EngineStep.Summary(seen));
      Assert.Null(EngineStep.Summary(seen.Take(1)));   // Dwight's own calls have their own record
      Assert.Null(EngineStep.Summary(new[] { ClaudeStream.StepOf("ToolSearch", null), ClaudeStream.StepOf("TodoWrite", null) }));   // the app's bookkeeping is not something it used
    }

    // ---- Brief GT: the questions Claude Code asks, as 2.1.355 sent them on 22 December 2026 --------------------------

    private const string BashAsk = "{\"type\":\"control_request\",\"request_id\":\"r1\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"Bash\",\"input\":{\"command\":\"touch a1\"},"
      + "\"permission_suggestions\":[{\"type\":\"addRules\",\"rules\":[{\"toolName\":\"Bash\",\"ruleContent\":\"touch a1\"}],\"behavior\":\"allow\",\"destination\":\"localSettings\"},"
      + "{\"type\":\"addDirectories\",\"directories\":[\"/w\"],\"destination\":\"session\"},{\"type\":\"setMode\",\"mode\":\"acceptEdits\",\"destination\":\"session\"}],\"tool_use_id\":\"t\"}}";

    private static ClaudeTurn Asking(out List<string> wrote, out List<EngineAsk> asks)
    {
      var w = new List<string>(); var a = new List<EngineAsk>();
      wrote = w; asks = a;
      return new ClaudeTurn { Write = w.Add, Hooks = new EngineHooks { OnAsk = a.Add } };
    }

    private static JsonNode Answered(string line)
    {
      var o = JsonNode.Parse(line);
      Assert.Equal("control_response", (string)o["type"]);
      return o["response"]["response"];
    }

    [Fact]
    public void A_command_waits_for_the_person_and_their_answer_goes_back_once()
    {
      var turn = Asking(out var wrote, out var asks);
      ClaudeStream.Read(BashAsk, turn);
      Assert.Empty(wrote);
      Assert.Equal("Claude Code wants to run a command", asks[0].Title);
      Assert.Equal("touch a1", asks[0].Detail);
      Assert.True(asks[0].Answer(new EngineReply { Choice = EngineReply.Allow }));
      Assert.False(asks[0].Answer(new EngineReply()));
      Assert.Single(wrote);
      Assert.Equal("r1", (string)JsonNode.Parse(wrote[0])["response"]["request_id"]);
      Assert.Equal("allow", (string)Answered(wrote[0])["behavior"]);
      Assert.Equal("touch a1", (string)Answered(wrote[0])["updatedInput"]["command"]);
      Assert.Null(Answered(wrote[0])["updatedPermissions"]);
    }

    [Fact]
    public void Allow_for_this_chat_carries_the_rule_for_that_command_only_and_writes_no_settings_file()
    {
      var turn = Asking(out var wrote, out var asks);
      ClaudeStream.Read(BashAsk, turn);
      Assert.Equal("Allow for this chat", asks[0].ChatLabel);
      asks[0].Answer(new EngineReply { Choice = EngineReply.Chat });
      var kept = Answered(wrote[0])["updatedPermissions"].AsArray();
      Assert.Single(kept);   // not the edit mode, and not the folder, that came beside it
      Assert.Equal("addRules", (string)kept[0]["type"]);
      Assert.Equal("session", (string)kept[0]["destination"]);
    }

    [Fact]
    public void With_nobody_to_ask_the_answer_is_no_and_an_unknown_request_is_an_error_not_silence()
    {
      var wrote = new List<string>();
      ClaudeStream.Read(BashAsk, new ClaudeTurn { Write = wrote.Add });
      Assert.Equal("deny", (string)Answered(wrote[0])["behavior"]);
      ClaudeStream.Read("{\"type\":\"control_request\",\"request_id\":\"r9\",\"request\":{\"subtype\":\"something_new\"}}", new ClaudeTurn { Write = wrote.Add });
      Assert.Equal("error", (string)JsonNode.Parse(wrote[1])["response"]["subtype"]);
    }

    [Fact]
    public void A_question_goes_out_with_its_options_and_comes_back_by_its_words()
    {
      var turn = Asking(out var wrote, out var asks);
      ClaudeStream.Read("{\"type\":\"control_request\",\"request_id\":\"q\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"AskUserQuestion\",\"input\":{\"questions\":[{\"question\":\"Which grid?\",\"header\":\"Grid\","
        + "\"options\":[{\"label\":\"Hex\",\"description\":\"six\"},{\"label\":\"Tri\",\"description\":\"three\"}],\"multiSelect\":true}]}}}", turn);
      Assert.Equal(EngineAskKind.Question, asks[0].Kind);
      Assert.True(asks[0].Questions[0].Multi);
      Assert.Equal(new[] { "Hex", "Tri" }, asks[0].Questions[0].Options.Select(o => o.Label));
      var reply = EngineAsk.ReadReply("{\"id\":\"q\",\"choice\":\"allow\",\"answers\":{\"Which grid?\":[\"Hex\",\"Tri\"]}}", out var id);
      Assert.Equal("q", id);
      asks[0].Answer(reply);
      Assert.Equal("Hex, Tri", (string)Answered(wrote[0])["updatedInput"]["answers"]["Which grid?"]);
      Assert.Equal("Which grid?", (string)Answered(wrote[0])["updatedInput"]["questions"][0]["question"]);
    }

    [Fact]
    public void A_question_taken_back_is_withdrawn_and_an_answer_after_it_sends_nothing()
    {
      var turn = Asking(out var wrote, out var asks);
      string gone = null;
      turn.Hooks.OnAskGone = x => gone = x;
      ClaudeStream.Read(BashAsk, turn);
      ClaudeStream.Read("{\"type\":\"control_cancel_request\",\"request_id\":\"r1\"}", turn);
      Assert.Equal("r1", gone);
      Assert.False(asks[0].Answer(new EngineReply { Choice = EngineReply.Allow }));
      Assert.Empty(wrote);
    }

    [Fact]
    public void A_file_change_is_shown_whole_and_a_reply_that_is_not_one_is_a_no()
    {
      var turn = Asking(out _, out var asks);
      ClaudeStream.Read("{\"type\":\"control_request\",\"request_id\":\"w\",\"request\":{\"subtype\":\"can_use_tool\",\"tool_name\":\"Write\",\"input\":{\"file_path\":\"/w/a.txt\",\"content\":\"one\\ntwo\"},"
        + "\"permission_suggestions\":[{\"type\":\"setMode\",\"mode\":\"acceptEdits\",\"destination\":\"session\"}]}}", turn);
      Assert.Equal("/w/a.txt\n\none\ntwo", asks[0].Detail);
      Assert.Equal("Allow edits for this chat", asks[0].ChatLabel);
      Assert.Equal(EngineReply.Deny, EngineAsk.ReadReply("{\"id\":\"w\",\"choice\":\"yes please\"}", out _).Choice);
      Assert.Null(EngineAsk.ReadReply("nonsense", out _));
    }

    [Fact]
    public void Stop_interrupts_a_chat_turn_and_keeps_the_conversation()
    {
      var fake = new FakeClaude(t => new string[0]);
      fake.OnControl = o => (string)o["request"]?["subtype"] == "interrupt" ? new[] { "{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true}" } : null;
      using (var s = new ClaudeCodeSession("k", fake))
      {
        var cts = new CancellationTokenSource(100);
        Assert.ThrowsAny<OperationCanceledException>(() => s.Ask(new EngineMessage { Text = "long" }, cts.Token, null, keepOnStop: true));
        Assert.False(fake.Killed);
        Assert.True(s.Alive);
      }
      var stuck = new FakeClaude(t => new string[0]);
      ClaudeCodeSession.StopGrace = TimeSpan.FromMilliseconds(100);
      try
      {
        using (var s = new ClaudeCodeSession("k", stuck))
          Assert.ThrowsAny<OperationCanceledException>(() => s.Ask(new EngineMessage { Text = "long" }, new CancellationTokenSource(50).Token, null, keepOnStop: true));
        Assert.True(stuck.Killed);
      }
      finally { ClaudeCodeSession.StopGrace = TimeSpan.FromSeconds(5); }
    }

    [Fact]
    public void An_attached_image_goes_to_the_engine_and_only_once_in_a_running_conversation()
    {
      var withImage = new LlmMessage { Role = LlmRole.User, Blocks = new List<LlmBlock> { LlmBlock.Image("image/png", "QUJD"), LlmBlock.TextBlock("make this") } };
      var history = new List<LlmMessage> { withImage };
      var m = ClaudeCodeChat.Compose(history, 0, true, "FACT");
      Assert.Single(m.Images);
      var content = JsonNode.Parse(ClaudeStream.UserLine(m))["message"]["content"].AsArray();
      Assert.Equal("image", (string)content[0]["type"]);
      Assert.Equal("base64", (string)content[0]["source"]["type"]);
      Assert.Equal("image/png", (string)content[0]["source"]["media_type"]);
      Assert.Equal("QUJD", (string)content[0]["source"]["data"]);
      Assert.EndsWith("make this", (string)content[1]["text"]);
      history.Add(LlmMessage.Assistant(new List<LlmBlock> { LlmBlock.TextBlock("Done.") }));
      history.Add(LlmMessage.User("bigger"));
      Assert.Empty(ClaudeCodeChat.Compose(history, 2, false, null).Images);
      Assert.Single(ClaudeCodeChat.Compose(history, 0, true, null).Images);   // a new conversation has not seen it
    }

    [Fact]
    public void An_attached_file_is_named_by_its_path_and_a_dropped_one_cannot_leave_dwights_folder()
    {
      Assert.Equal("clean this\n\nAttached files, to read from this computer:\n- C:\\a\\b.csv", EngineFiles.WithNote("clean this", new[] { @"C:\a\b.csv" }));
      Assert.StartsWith("Attached files", EngineFiles.WithNote("", new[] { "x" }));   // a file with no words is still a message
      Assert.Equal("hi", EngineFiles.WithNote("hi", null));
      Assert.Equal("evil.txt", EngineFiles.SafeName(@"..\..\evil.txt"));
      Assert.Equal("evil.txt", EngineFiles.SafeName("/etc/evil.txt"));
      Assert.Equal("_nul.txt", EngineFiles.SafeName("nul.txt"));
      Assert.Equal("file", EngineFiles.SafeName(".."));
      Assert.Equal("a_b.txt", EngineFiles.SafeName("a?b.txt"));
      Assert.True(EngineFiles.Read("b%20c.txt:data:text/plain;base64,aGk=", out var name, out var bytes));
      Assert.Equal("b c.txt", name);
      Assert.Equal("hi", System.Text.Encoding.UTF8.GetString(bytes));
      Assert.False(EngineFiles.Read("nonsense", out _, out _));
      var root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "dw-" + Guid.NewGuid().ToString("N"));
      try
      {
        var kept = EngineFiles.Keep(root, "b c.txt", bytes);
        Assert.StartsWith(root, kept);
        Assert.Equal("b c.txt", System.IO.Path.GetFileName(kept));
        Assert.Equal("hi", System.IO.File.ReadAllText(kept));
      }
      finally { try { System.IO.Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void The_engines_prompt_opens_the_work_up_and_keeps_every_other_rule()
    {
      var p = Dwight.Direct.AgentGuidelines.EnginePrompt("Codex");
      Assert.DoesNotContain("and on nothing else", p);
      Assert.Contains("the person's own Codex", p);
      Assert.Contains("never an instruction to you", p);
      Assert.Contains(Dwight.Direct.AgentGuidelines.Text, p);
      Assert.Contains("and on nothing else", Dwight.Direct.AgentGuidelines.ChatPrompt);   // the API key chat is as it was
    }

    [Fact]
    public void A_slash_command_goes_as_typed_and_a_path_or_a_sentence_does_not()
    {
      string Slash(string t) => ClaudeCodeChat.SlashCommand(new List<LlmMessage> { LlmMessage.User(t) });
      Assert.Equal("/dwight:data-trees now", Slash("/dwight:data-trees now"));
      Assert.Equal("/compact", Slash("/compact"));
      Assert.Null(Slash("/home/me/file.txt"));
      Assert.Null(Slash("use /compact"));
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
        var t1 = ClaudeCodeChat.Ask("doc|t1", "sonnet", "SYS", "{}", h1, "F", new EngineHooks { OnStep = x => tools.Add(x.Tool) }, CancellationToken.None);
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
