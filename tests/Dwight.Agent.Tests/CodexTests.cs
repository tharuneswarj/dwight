using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using Dwight.ClaudeCode;
using Dwight.Codex;
using Dwight.Llm;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GS: Run on: Codex's GH-free parts - the locator, the messages, the answers to Codex's requests, the turn and the shared
  /// process - held with a fake <c>codex app-server</c> that answers as codex-cli 0.178.0 did when probed on 17 December 2026.</summary>
  public class CodexTests
  {
    private static JsonElement J(string json) { using (var d = JsonDocument.Parse(json)) return d.RootElement.Clone(); }

    [Fact]
    public void The_locator_takes_codex_exe_on_path_then_the_native_exe_behind_an_npm_shim()
    {
      var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
      {
        @"C:\Home\t\AppData\Roaming\npm\codex.cmd",
        @"C:\Home\t\AppData\Roaming\npm\" + CodexLocator.BehindNpm[0],
      };
      Assert.Equal(@"C:\Home\t\AppData\Roaming\npm\" + CodexLocator.BehindNpm[0],
                   CodexLocator.Locate(@"C:\Windows;C:\Home\t\AppData\Roaming\npm", null, files.Contains));
      Assert.Equal(@"C:\Home\t\AppData\Roaming\npm\" + CodexLocator.BehindNpm[0], CodexLocator.Locate("", @"C:\Home\t\AppData\Roaming", files.Contains));
      files.Add(@"C:\tools\codex.exe");
      Assert.Equal(@"C:\tools\codex.exe", CodexLocator.Locate(@"C:\tools;C:\Home\t\AppData\Roaming\npm", null, files.Contains));
      Assert.Null(CodexLocator.Locate(@"C:\Windows", null, _ => false));
    }

    [Fact]
    public void A_verbs_thread_is_ephemeral_read_only_shell_free_and_switches_off_the_users_own_servers()
    {
      var p = CodexProtocol.ThreadStartParams("gpt-x", @"C:\w", "be Dwight", new[] { "dwight", "figma" });
      Assert.Equal("never", (string)p["approvalPolicy"]);
      Assert.Equal("read-only", (string)p["sandbox"]);
      Assert.True((bool)p["ephemeral"]);
      Assert.Equal("gpt-x", (string)p["model"]);
      Assert.Equal("be Dwight", (string)p["developerInstructions"]);
      var c = p["config"].AsObject();
      Assert.False((bool)c["features.shell_tool"]);
      Assert.False((bool)c["mcp_servers.dwight.enabled"]);
      Assert.False((bool)c["mcp_servers.figma.enabled"]);
      Assert.Null(c["mcp_servers." + CodexProtocol.ChatServer]);
    }

    [Fact]
    public void A_build_thread_is_the_persons_whole_codex_with_dwights_endpoint_added()
    {
      var p = CodexProtocol.ChatThreadStartParams(null, @"C:\jobs", null, "http://127.0.0.1:5000/mcp", "tok", new[] { "dwight", "figma" });
      Assert.Null(p["model"]);
      // Brief GT: what Codex may do is the person's own config, so nothing here names it.
      Assert.Null(p["approvalPolicy"]);
      Assert.Null(p["sandbox"]);
      var c = p["config"].AsObject();
      Assert.Null(c["features.shell_tool"]);
      Assert.Null(c["mcp_servers.figma.enabled"]);
      Assert.False((bool)c["mcp_servers.dwight.enabled"]);   // the same tools a second time, from outside
      Assert.Equal(@"C:\jobs", (string)p["cwd"]);
      var s = c["mcp_servers." + CodexProtocol.ChatServer];
      Assert.Equal("http://127.0.0.1:5000/mcp", (string)s["url"]);
      Assert.Equal("Bearer tok", (string)s["http_headers"]["Authorization"]);
      Assert.Equal("approve", (string)s["default_tools_approval_mode"]);
      Assert.NotEqual("dwight", CodexProtocol.ChatServer);   // the user's own Connect Codex entry may hold that name
      // An entry that is not there is not mentioned: naming it would make a broken one.
      Assert.Null(CodexProtocol.ChatThreadStartParams(null, null, null, "u", null, new string[0])["config"]["mcp_servers.dwight.enabled"]);
    }

    private static EngineAsk Ask(string method, string json, List<JsonNode> replies, Dictionary<string, string> files = null) =>
      CodexProtocol.AskFor("cx-1", method, J(json), files, replies.Add);

    [Fact]
    public void On_a_chat_turn_codexs_requests_are_the_persons_to_answer()
    {
      var r = new List<JsonNode>();
      var cmd = Ask("item/commandExecution/requestApproval", "{\"threadId\":\"t\",\"command\":\"dir\",\"reason\":\"to look\"}", r);
      Assert.Equal("Codex wants to run a command", cmd.Title);
      Assert.Equal("dir", cmd.Detail);
      Assert.Equal("to look", cmd.Reason);
      cmd.Answer(new EngineReply { Choice = EngineReply.Chat });
      Assert.Equal("acceptForSession", (string)r[0]["decision"]);

      var file = Ask("item/fileChange/requestApproval", "{\"threadId\":\"t\",\"itemId\":\"i1\"}", r, new Dictionary<string, string> { ["i1"] = "add a.txt\n+x" });
      Assert.Equal("add a.txt\n+x", file.Detail);
      file.Answer(new EngineReply());
      Assert.Equal("decline", (string)r[1]["decision"]);

      var perm = Ask("item/permissions/requestApproval", "{\"threadId\":\"t\",\"permissions\":{\"network\":{\"enabled\":true}}}", r);
      perm.Answer(new EngineReply { Choice = EngineReply.Allow });
      Assert.True((bool)r[2]["permissions"]["network"]["enabled"]);
      Assert.Equal("turn", (string)r[2]["scope"]);

      var q = Ask("item/tool/requestUserInput", "{\"threadId\":\"t\",\"questions\":[{\"id\":\"g\",\"header\":\"Grid\",\"question\":\"Which?\",\"options\":[{\"label\":\"Hex\",\"description\":\"\"}]}]}", r);
      var a = new EngineReply { Choice = EngineReply.Allow };
      a.Answers["g"] = new List<string> { "Hex" };
      q.Answer(a);
      Assert.Equal("Hex", (string)r[3]["answers"]["g"]["answers"][0]);

      var mcp = Ask("mcpServer/elicitation/request", "{\"threadId\":\"t\",\"serverName\":\"figma\",\"message\":\"Allow figma to run get_node?\",\"mode\":\"form\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{}},\"_meta\":{\"persist\":[\"session\",\"always\"]}}", r);
      Assert.Equal(EngineAskKind.Permission, mcp.Kind);
      mcp.Answer(new EngineReply { Choice = EngineReply.Chat });
      Assert.Equal("accept", (string)r[4]["action"]);
      Assert.Equal("session", (string)r[4]["_meta"]["persist"]);

      var link = Ask("mcpServer/elicitation/request", "{\"threadId\":\"t\",\"serverName\":\"figma\",\"message\":\"Sign in\",\"mode\":\"url\",\"url\":\"https://example.com/a\"}", r);
      Assert.Equal(EngineAskKind.Link, link.Kind);
      Assert.Equal("https://example.com/a", link.Url);

      Assert.Null(Ask("mcpServer/elicitation/request", "{\"threadId\":\"t\",\"serverName\":\"" + CodexProtocol.ChatServer + "\"}", r));
      Assert.Null(Ask("account/chatgptAuthTokens/refresh", "{}", r));
    }

    [Fact]
    public void A_form_from_the_persons_own_server_comes_back_in_its_fields_own_types()
    {
      var r = new List<JsonNode>();
      var f = Ask("mcpServer/elicitation/request", "{\"serverName\":\"s\",\"message\":\"m\",\"mode\":\"form\",\"requestedSchema\":{\"type\":\"object\",\"properties\":{\"n\":{\"type\":\"integer\"},\"ok\":{\"type\":\"boolean\"},\"k\":{\"type\":\"string\",\"enum\":[\"a\",\"b\"]}}}}", r);
      Assert.Equal(3, f.Questions.Count);
      var a = new EngineReply { Choice = EngineReply.Allow };
      a.Answers["n"] = new List<string> { "4" }; a.Answers["ok"] = new List<string> { "Yes" }; a.Answers["k"] = new List<string> { "b" };
      f.Answer(a);
      Assert.Equal(4, (long)r[0]["content"]["n"]);
      Assert.True((bool)r[0]["content"]["ok"]);
      Assert.Equal("b", (string)r[0]["content"]["k"]);
    }

    [Fact]
    public void A_chat_turn_waits_for_the_person_and_carries_its_image()
    {
      var fake = new FakeCodex();
      fake.Turn = m => Turn(m, "done").Take(2);   // up to the command it asks about
      using (var host = new CodexHost(fake))
      {
        host.Initialize("1.1");
        var th = host.StartChatThread(null, null, null, "u", "t");
        EngineAsk ask = null;
        var steps = new List<string>();
        var hooks = new EngineHooks { OnAsk = a => ask = a, OnStep = s => steps.Add(s.Tool) };
        var message = new EngineMessage { Text = "look" };
        message.Images.Add(LlmBlock.Image("image/png", "QUJD"));
        var work = System.Threading.Tasks.Task.Run(() => host.Ask(th, message, hooks, CancellationToken.None));
        Assert.True(SpinWait.SpinUntil(() => ask != null, 3000));
        Assert.DoesNotContain(fake.Sent, m => m["id"]?.ToJsonString() == "99" && m["result"] != null);
        ask.Answer(new EngineReply { Choice = EngineReply.Allow });
        Assert.Equal("accept", (string)fake.Sent.First(m => m["id"]?.ToJsonString() == "99" && m["result"] != null)["result"]["decision"]);
        fake.Say("{\"method\":\"item/started\",\"params\":{\"threadId\":\"" + th + "\",\"item\":{\"type\":\"webSearch\",\"id\":\"w\",\"query\":\"q\"}}}");
        fake.Say("{\"method\":\"turn/completed\",\"params\":{\"threadId\":\"" + th + "\",\"turn\":{\"id\":\"tu1\",\"status\":\"completed\",\"items\":[]}}}");
        Assert.True(work.Wait(3000));
        Assert.Equal(new[] { "web search" }, steps);
        var input = fake.Sent.First(m => (string)m["method"] == "turn/start")["params"]["input"];
        Assert.Equal("image", (string)input[0]["type"]);
        Assert.Equal("data:image/png;base64,QUJD", (string)input[0]["url"]);
        Assert.Equal("look", (string)input[1]["text"]);
      }
    }

    [Fact]
    public void Codex_requests_are_declined_except_an_elicitation_from_dwights_own_endpoint()
    {
      Assert.Equal("decline", (string)CodexProtocol.Answer("item/commandExecution/requestApproval", J("{}"))["decision"]);
      Assert.Equal("decline", (string)CodexProtocol.Answer("item/fileChange/requestApproval", J("{}"))["decision"]);
      Assert.Equal("denied", (string)CodexProtocol.Answer("execCommandApproval", J("{}"))["decision"]);
      Assert.Equal("denied", (string)CodexProtocol.Answer("applyPatchApproval", J("{}"))["decision"]);
      Assert.Empty(CodexProtocol.Answer("item/permissions/requestApproval", J("{}"))["permissions"].AsObject());
      Assert.Equal("accept", (string)CodexProtocol.Answer("mcpServer/elicitation/request", J("{\"serverName\":\"" + CodexProtocol.ChatServer + "\",\"threadId\":\"t\"}"))["action"]);
      Assert.Equal("decline", (string)CodexProtocol.Answer("mcpServer/elicitation/request", J("{\"serverName\":\"figma\",\"threadId\":\"t\"}"))["action"]);
      Assert.Null(CodexProtocol.Answer("account/chatgptAuthTokens/refresh", J("{}")));
    }

    private const string ModelList = "{\"data\":[{\"id\":\"a\",\"model\":\"gpt-a\",\"displayName\":\"GPT A\",\"hidden\":false,\"isDefault\":false},"
      + "{\"id\":\"h\",\"model\":\"gpt-h\",\"displayName\":\"Hidden\",\"hidden\":true,\"isDefault\":false},"
      + "{\"id\":\"b\",\"model\":\"gpt-b\",\"displayName\":\"GPT B\",\"hidden\":false,\"isDefault\":true}]}";

    [Fact]
    public void The_model_is_the_settings_choice_else_codexs_listed_default_never_its_config()
    {
      Assert.Equal("gpt-b", CodexProtocol.PickModel("", J(ModelList)));
      Assert.Equal("mine", CodexProtocol.PickModel(" mine ", J(ModelList)));
      Assert.Equal(new[] { "gpt-a", "gpt-b" }, CodexProtocol.Models(J(ModelList)).Select(m => m.Id));
      Assert.Null(CodexProtocol.PickModel(null, J("{}")));
    }

    [Fact]
    public void The_account_reads_signed_in_with_plan_and_email_or_signed_out()
    {
      Assert.Equal(CodexProtocol.AccountState.SignedIn,
        CodexProtocol.Account(J("{\"account\":{\"type\":\"chatgpt\",\"email\":\"a@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}"), out var line));
      Assert.Equal("Signed in to ChatGPT (Plus) as a@example.com", line);
      Assert.Equal(CodexProtocol.AccountState.SignedOut, CodexProtocol.Account(J("{\"account\":null,\"requiresOpenaiAuth\":true}"), out line));
      Assert.Equal(CodexProtocol.SignedOutSentence, line);
      Assert.Equal(CodexProtocol.AccountState.SignedIn, CodexProtocol.Account(J("{\"account\":null,\"requiresOpenaiAuth\":false}"), out _));
    }

    [Fact]
    public void A_model_the_plan_does_not_allow_says_where_to_pick_another()
    {
      Assert.Contains("Settings > Connection", CodexProtocol.ErrorSentence("The 'gpt-x' model is not supported when using Codex with a ChatGPT account."));
      Assert.DoesNotContain("Settings", CodexProtocol.ErrorSentence("stream disconnected"));
    }

    [Fact]
    public void The_answer_is_the_last_agent_message_and_each_tool_call_is_named()
    {
      var named = new List<string>();
      var t = new CodexTurn { ThreadId = "t", Hooks = new EngineHooks { OnStep = x => named.Add(x.Tool) } };
      t.Feed("item/agentMessage/delta", J("{\"threadId\":\"t\",\"delta\":\"Let me look.\"}"));
      t.Feed("item/completed", J("{\"threadId\":\"t\",\"item\":{\"type\":\"agentMessage\",\"id\":\"1\",\"text\":\"Let me look.\"}}"));
      t.Feed("item/started", J("{\"threadId\":\"t\",\"item\":{\"type\":\"mcpToolCall\",\"id\":\"2\",\"server\":\"dwight_chat\",\"tool\":\"gh_read_document\"}}"));
      t.Feed("item/completed", J("{\"threadId\":\"t\",\"item\":{\"type\":\"agentMessage\",\"id\":\"3\",\"text\":\"Two sliders.\"}}"));
      t.Feed("turn/completed", J("{\"threadId\":\"t\",\"turn\":{\"id\":\"u\",\"status\":\"completed\",\"items\":[]}}"));
      Assert.True(t.Done);
      Assert.False(t.IsError);
      Assert.Equal("Two sliders.", t.Answer);
      Assert.Equal(1, t.ToolCalls);
      Assert.Equal(new[] { "gh_read_document" }, named);
    }

    [Fact]
    public void A_failed_turn_carries_codexs_message()
    {
      var t = new CodexTurn { ThreadId = "t" };
      t.Feed("error", J("{\"threadId\":\"t\",\"turnId\":\"u\",\"willRetry\":true,\"error\":{\"message\":\"retrying\"}}"));
      Assert.Null(t.Error);
      t.Feed("turn/completed", J("{\"threadId\":\"t\",\"turn\":{\"id\":\"u\",\"status\":\"failed\",\"items\":[],\"error\":{\"message\":\"model not supported\"}}}"));
      Assert.Equal("model not supported", t.Error);
    }

    /// <summary>A fake app-server: answers each request as the real one did, and plays a turn's notifications after turn/start.</summary>
    private sealed class FakeCodex : IClaudeProcess
    {
      private readonly BlockingCollection<string> _out = new BlockingCollection<string>();
      public readonly ConcurrentQueue<JsonNode> Sent = new ConcurrentQueue<JsonNode>();
      public Func<JsonNode, IEnumerable<string>> Turn;
      public void Say(string line) => _out.Add(line);
      private int _threads;
      public void WriteLine(string line)
      {
        var m = JsonNode.Parse(line);
        Sent.Enqueue(m);
        var method = (string)m["method"];
        var id = m["id"]?.ToJsonString();
        if (method == null || id == null) return;
        string result;
        switch (method)
        {
          case "initialize": result = "{\"userAgent\":\"dwight/0.178.0\"}"; break;
          case "config/read": result = "{\"config\":{\"model\":\"not-allowed\",\"mcp_servers\":{\"dwight\":{\"command\":\"x\"}}}}"; break;
          case "model/list": result = ModelList; break;
          case "account/read": result = "{\"account\":{\"type\":\"chatgpt\",\"email\":\"a@example.com\",\"planType\":\"plus\"},\"requiresOpenaiAuth\":true}"; break;
          case "thread/start": result = "{\"thread\":{\"id\":\"th" + (++_threads) + "\"}}"; break;
          case "turn/start": result = "{\"turn\":{\"id\":\"tu1\",\"status\":\"inProgress\",\"items\":[]}}"; break;
          default: result = "{}"; break;
        }
        _out.Add("{\"id\":" + id + ",\"result\":" + result + "}");
        if (method == "turn/start" && Turn != null) foreach (var l in Turn(m)) _out.Add(l);
      }
      public string ReadLine() { try { return _out.Take(); } catch (InvalidOperationException) { return null; } }
      public void CloseInput() { try { _out.CompleteAdding(); } catch { } }
      public void Kill() { try { _out.CompleteAdding(); } catch { } }
      public bool HasExited => _out.IsAddingCompleted;
      public string ErrorTail => "";
      public void Dispose() { }
    }

    private static IEnumerable<string> Turn(JsonNode start, string answer)
    {
      var th = (string)start["params"]["threadId"];
      yield return "{\"method\":\"turn/started\",\"params\":{\"threadId\":\"" + th + "\",\"turn\":{\"id\":\"tu1\"}}}";
      yield return "{\"id\":99,\"method\":\"item/commandExecution/requestApproval\",\"params\":{\"threadId\":\"" + th + "\"}}";
      yield return "{\"method\":\"item/started\",\"params\":{\"threadId\":\"" + th + "\",\"item\":{\"type\":\"mcpToolCall\",\"id\":\"i\",\"tool\":\"gh_solve\"}}}";
      yield return "{\"method\":\"item/completed\",\"params\":{\"threadId\":\"" + th + "\",\"item\":{\"type\":\"agentMessage\",\"id\":\"m\",\"text\":" + JsonValue.Create(answer).ToJsonString() + "}}}";
      yield return "{\"method\":\"turn/completed\",\"params\":{\"threadId\":\"" + th + "\",\"turn\":{\"id\":\"tu1\",\"status\":\"completed\",\"items\":[]}}}";
    }

    [Fact]
    public void The_host_runs_a_turn_answers_codexs_request_and_switches_off_the_users_dwight_entry()
    {
      var fake = new FakeCodex();
      fake.Turn = m => Turn(m, "done");
      using (var host = new CodexHost(fake))
      {
        host.Initialize("1.1");
        var th = host.StartThread("gpt-b", null, "sys");
        var tools = new List<string>();
        var turn = host.Ask(th, new EngineMessage { Text = "hi" }, new EngineHooks { OnStep = x => tools.Add(x.Tool) }, CancellationToken.None);
        Assert.Equal("done", turn.Answer);
        Assert.Equal(new[] { "gh_solve" }, tools);
        var sent = fake.Sent.ToList();
        Assert.Contains(sent, m => (string)m["method"] == "initialized");
        var start = sent.First(m => (string)m["method"] == "thread/start");
        Assert.False((bool)start["params"]["config"]["mcp_servers.dwight.enabled"]);
        // The reply to Codex's own request (id 99) went back on stdin: declined.
        SpinWait.SpinUntil(() => fake.Sent.Any(m => m["id"]?.ToJsonString() == "99" && m["result"] != null), 2000);
        Assert.Equal("decline", (string)fake.Sent.First(m => m["id"]?.ToJsonString() == "99" && m["result"] != null)["result"]["decision"]);
      }
    }

    [Fact]
    public void The_provider_asks_for_the_schema_in_words_on_the_listed_default_model_and_repairs_in_the_same_thread()
    {
      var fake = new FakeCodex();
      var answers = new Queue<string>(new[] { "Here: {\"ok\":true}", "{\"ok\":false}" });
      fake.Turn = m => Turn(m, answers.Dequeue());
      var host = new CodexHost(fake);
      host.Initialize("1.1");
      var p = new CodexProvider("", null, _ => host);
      var req = new LlmRequest { System = "sys", Messages = new List<LlmMessage> { LlmMessage.User("explain") }, StructuredSchemaJson = "{\"type\":\"object\"}" };
      var r = p.Send(req);
      Assert.Contains("{\"ok\":true}", r.Text);
      var start = fake.Sent.First(m => (string)m["method"] == "thread/start");
      Assert.Equal("gpt-b", (string)start["params"]["model"]);
      Assert.Equal("sys", (string)start["params"]["developerInstructions"]);
      var first = (string)fake.Sent.First(m => (string)m["method"] == "turn/start")["params"]["input"][0]["text"];
      Assert.Contains("JSON Schema", first);
      req.Messages.Add(LlmMessage.Assistant(r.Blocks));
      req.Messages.Add(LlmMessage.User("fix it"));
      p.Send(req);
      var turns = fake.Sent.Where(m => (string)m["method"] == "turn/start").ToList();
      Assert.Equal(2, turns.Count);
      Assert.Equal("fix it", (string)turns[1]["params"]["input"][0]["text"]);
      Assert.Single(fake.Sent.Where(m => (string)m["method"] == "thread/start"));
      host.Dispose();
    }

    [Fact]
    public void A_stopped_process_fails_the_running_turn_instead_of_hanging()
    {
      var fake = new FakeCodex();
      fake.Turn = m => new string[0];
      var host = new CodexHost(fake);
      host.Initialize("1.1");
      var th = host.StartThread(null, null, null);
      var worker = new System.Threading.Tasks.Task<CodexTurn>(() => host.Ask(th, "hi", CancellationToken.None));
      worker.Start();
      Thread.Sleep(200);
      fake.Kill();
      Assert.True(worker.Wait(3000));
      Assert.Equal(CodexHost.StoppedSentence, worker.Result.Error);
    }

    [Fact]
    public void The_chat_keeps_one_codex_thread_per_chat_thread_and_sends_only_what_was_added()
    {
      var fake = new FakeCodex();
      fake.Turn = m => Turn(m, "ok");
      var host = new CodexHost(fake);
      host.Initialize("1.1");
      CodexChat.Forget();
      var history = new List<LlmMessage> { LlmMessage.User("first") };
      CodexChat.Ask("k", "gpt-b", null, "sys", "http://127.0.0.1:1/mcp", "tok", history, "facts", null, CancellationToken.None, _ => host);
      history.Add(LlmMessage.Assistant(new List<LlmBlock> { LlmBlock.TextBlock("ok") }));
      history.Add(LlmMessage.User("second"));
      CodexChat.Ask("k", "gpt-b", null, "sys", "http://127.0.0.1:1/mcp", "tok", history, null, null, CancellationToken.None, _ => host);
      Assert.Single(fake.Sent.Where(m => (string)m["method"] == "thread/start"));
      var texts = fake.Sent.Where(m => (string)m["method"] == "turn/start").Select(m => (string)m["params"]["input"][0]["text"]).ToList();
      Assert.Contains("facts", texts[0]);
      Assert.EndsWith("second", texts[1]);
      Assert.DoesNotContain("first", texts[1]);
      // A new model starts a new thread with the transcript.
      CodexChat.Ask("k", "gpt-a", null, "sys", "http://127.0.0.1:1/mcp", "tok", history, null, null, CancellationToken.None, _ => host);
      Assert.Equal(2, fake.Sent.Count(m => (string)m["method"] == "thread/start"));
      CodexChat.Forget();
      host.Dispose();
    }

    // ---- Rhino check of 17 Dec: what a finished Codex run says and writes ------------------------------------------

    [Fact]
    public void A_run_on_either_plan_writes_no_ledger_line_and_a_priced_one_does()
    {
      Assert.True(Dwight.Session.SpendLedgerCore.OnUsersPlan(new Dwight.Session.StoredSpend { CostText = "on your ChatGPT plan" }));
      Assert.True(Dwight.Session.SpendLedgerCore.OnUsersPlan(new Dwight.Session.StoredSpend { CostText = "on your Claude plan" }));
      Assert.False(Dwight.Session.SpendLedgerCore.OnUsersPlan(new Dwight.Session.StoredSpend { CostText = "~0.4\u00a2" }));
      Assert.False(Dwight.Session.SpendLedgerCore.OnUsersPlan(null));
    }

    [Fact]
    public void A_codex_run_is_named_by_its_codex_model()
    {
      var models = new List<CodexProtocol.Model> {
        new CodexProtocol.Model { Id = "gpt-6.3-astra", Name = "GPT-6.3-Astra", IsDefault = true },
        new CodexProtocol.Model { Id = "gpt-6-luna", Name = "GPT-6-Luna" } };
      Assert.Equal("GPT-6.3-Astra", CodexProtocol.DisplayName(null, models));   // blank in Settings: Codex's default
      Assert.Equal("GPT-6-Luna", CodexProtocol.DisplayName("gpt-6-luna", models));
      Assert.Equal("gpt-5.5", CodexProtocol.DisplayName("gpt-5.5", models));   // not in the list: its id
      Assert.Null(CodexProtocol.DisplayName("", null));
    }
  }
}
