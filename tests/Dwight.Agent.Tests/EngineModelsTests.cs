using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using Dwight.Agent;
using Dwight.ClaudeCode;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GU: on Claude Code and Codex the models are the ones the app itself lists.</summary>
  public class EngineModelsTests
  {
    // The answer of Claude Code 2.1.346, 22 December 2026, cut to the fields that are read.
    private const string Answer = "{\"type\":\"control_response\",\"response\":{\"subtype\":\"success\",\"request_id\":\"dwight-models\",\"response\":{\"models\":[" +
      "{\"value\":\"default\",\"resolvedModel\":\"claude-opus-5-5\",\"displayName\":\"Default (recommended)\",\"description\":\"Opus 5.5\"}," +
      "{\"value\":\"opus\",\"resolvedModel\":\"claude-opus-5-5\",\"displayName\":\"Opus 5.5\",\"description\":\"For complex work and everyday tasks\"}," +
      "{\"value\":\"claude-opus-5\",\"resolvedModel\":\"claude-opus-5\",\"displayName\":\"Opus 5\",\"overflow\":true}," +
      "{\"value\":\"sonnet\",\"resolvedModel\":\"claude-sonnet-5-6\",\"displayName\":\"Sonnet\"}]}}}";

    [Fact]
    public void Claude_codes_own_list_is_read_and_its_default_row_is_left_to_dwights()
    {
      var m = EngineModels.ReadClaude(Answer);
      Assert.Equal(new[] { "opus", "claude-opus-5", "sonnet" }, m.Select(x => x.Id));
      Assert.Equal(new[] { "Opus 5.5", "Opus 5", "Sonnet 5.6" }, m.Select(x => x.Name));   // "Sonnet" alone takes its version from the id
      Assert.Equal(new[] { false, true, false }, m.Select(x => x.Older));
      Assert.Equal("For complex work and everyday tasks", m[0].Note);
    }

    [Fact]
    public void Only_the_answer_to_the_question_is_a_list_and_an_answer_without_one_is_empty()
    {
      Assert.Null(EngineModels.ReadClaude("{\"type\":\"system\",\"subtype\":\"hook_started\"}"));
      Assert.Null(EngineModels.ReadClaude("not json"));
      Assert.Null(EngineModels.ReadClaude(null));
      Assert.Null(EngineModels.ReadClaude(Answer.Replace("dwight-models", "other")));
      Assert.Empty(EngineModels.ReadClaude("{\"type\":\"control_response\",\"response\":{\"request_id\":\"dwight-models\",\"response\":{}}}"));
      Assert.Contains("\"request_id\":\"dwight-models\"", EngineModels.ClaudeQuestion());
    }

    [Theory]
    [InlineData("Opus", "claude-opus-5-6", "Opus 5.6")]
    [InlineData(null, "claude-haiku-4-5-20251001", "Haiku 4.5")]
    [InlineData(null, "claude-opus-5", "Opus 5")]
    [InlineData(null, "claude-opus-4-20250514", "Opus 4")]
    [InlineData(null, "claude-opus-5-6[1m]", "Opus 5.6 (1M context)")]
    [InlineData("My model", "company-model", "My model")]
    [InlineData(null, "company-model", "company-model")]
    public void A_name_always_says_its_version_when_the_id_does(string display, string id, string name) => Assert.Equal(name, EngineModels.ClaudeName(display, id));

    [Fact]
    public void A_chat_uses_its_own_pick_on_that_app_else_the_one_in_settings()
    {
      Assert.Equal("opus", EngineModels.Pick("claudecode", "claudecode:opus", "sonnet"));
      Assert.Equal("", EngineModels.Pick("claudecode", "claudecode:", "sonnet"));   // the default, picked on purpose
      Assert.Equal("sonnet", EngineModels.Pick("claudecode", null, "sonnet"));
      Assert.Equal("gpt-a", EngineModels.Pick("codex", "claudecode:opus", "gpt-a"));   // the other app's pick is not this one's
      Assert.Equal("claudecode:opus", EngineModels.Stored("claudecode", "opus"));
    }

    [Fact]
    public void Only_a_listed_model_or_the_default_can_be_picked()
    {
      var m = EngineModels.ReadClaude(Answer);
      Assert.True(EngineModels.IsOffered("", m));
      Assert.True(EngineModels.IsOffered("opus", m));
      Assert.False(EngineModels.IsOffered("--dangerous", m));
      Assert.False(EngineModels.IsOffered("opus", null));
    }

    [Fact]
    public void The_chats_menu_is_the_apps_list_with_older_ones_last_and_no_catalogue_model()
    {
      var json = JsonNode.Parse(ChatHeader.Json(new ChatHeaderInput { Engine = "Claude Code", EngineModels = EngineModels.ReadClaude(Answer), EngineModelId = "sonnet", EngineModelName = "Sonnet 5.6" }));
      var rows = json["model"]["choices"].AsArray();
      Assert.Equal(new[] { "engine:", "engine:opus", "engine:sonnet", "engine:claude-opus-5" }, rows.Select(r => (string)r["id"]));
      Assert.Equal("Claude Code's default", (string)rows[0]["label"]);
      Assert.Equal("engine:sonnet", (string)rows.Single(r => (bool)r["on"])["id"]);
      Assert.Equal("Older models", (string)rows[3]["group"]);
      Assert.Equal("Model: Sonnet 5.6", (string)json["model"]["title"]);
      Assert.Equal("Sonnet 5.6 on your own Claude Code", (string)json["cost"]["text"]);
    }

    [Fact]
    public void The_model_a_turn_ran_on_is_read_from_claude_codes_init()
    {
      var turn = new ClaudeTurn();
      ClaudeStream.Read("{\"type\":\"system\",\"subtype\":\"init\",\"model\":\"claude-opus-5-6\"}", turn);
      Assert.Equal("claude-opus-5-6", turn.Model);
      Assert.False(turn.Done);
    }

    [Fact]
    public void Asking_for_the_list_starts_none_of_the_persons_servers_or_hooks()
    {
      var a = ClaudeCodeArgs.ModelList();
      Assert.Contains("--strict-mcp-config", a);
      Assert.Contains("--no-session-persistence", a);
      Assert.Equal("{\"disableAllHooks\":true}", a[a.IndexOf("--settings") + 1]);
      Assert.DoesNotContain("--model", a);
    }
  }
}
