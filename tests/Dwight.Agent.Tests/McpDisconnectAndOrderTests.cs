using System.IO;
using System.Linq;
using Dwight.Agent;
using Dwight.Direct;
using Dwight.Models;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Tharun, 18 Dec: the chat's model list newest first, and Disconnect on the MCP page.</summary>
  public class McpDisconnectAndOrderTests
  {
    private static ModelInfo M(string id, string name, string tier) => new ModelInfo(id, name, "anthropic", tier, 0, 0, 0, agentic: true);

    [Fact]
    public void The_chats_models_are_listed_newest_first_the_higher_tier_first_within_a_version()
    {
      var rows = new[]
      {
        M("s5", "Claude Sonnet 5", "Strong"), M("o5", "Claude Opus 5", "Top"), M("s55", "Claude Sonnet 5.5", "Strong"),
        M("o55", "Claude Opus 5.5", "Top"), M("s46", "Claude Sonnet 4.6", "Strong"), M("o48", "Claude Opus 4.8", "Top"), M("x", "Local thing", "Mid"),
      };
      var ids = ChatHeader.ModelChoices(rows).Where(c => c.Group == "model").Select(c => c.Id).ToArray();
      Assert.Equal(new[] { "o55", "s55", "o5", "s5", "o48", "s46", "x" }, ids);
      Assert.Equal(5.5, ChatHeader.VersionOf("GPT-5.5"));
      Assert.Null(ChatHeader.VersionOf("o3-mini"));
    }

    [Fact]
    public void Disconnect_takes_dwights_codex_entry_out_and_leaves_everything_else()
    {
      var text = "model = \"x\"\n\n[mcp_servers.figma]\nurl = \"https://f\"\n\n" + CodexConfig.Block("dwight", null, null, @"C:\d\dwight-mcp.exe");
      var after = CodexConfig.Unmerge(text, "dwight");
      Assert.DoesNotContain("dwight", after);
      Assert.Contains("[mcp_servers.figma]", after);
      // An older hand-written entry that reaches Dwight goes too; one of that name pointing elsewhere stays.
      Assert.DoesNotContain("mcp_servers.dwight", CodexConfig.Unmerge("[mcp_servers.dwight]\nurl = \"http://127.0.0.1:3017/mcp\"\n", "dwight"));
      Assert.Contains("mcp_servers.dwight", CodexConfig.Unmerge("[mcp_servers.dwight]\nurl = \"https://elsewhere\"\n", "dwight"));
    }

    [Fact]
    public void Disconnect_removes_the_claude_code_plugin_only_when_dwight_wrote_it()
    {
      var home = Path.Combine(Path.GetTempPath(), "dw-disc-" + System.Guid.NewGuid().ToString("N"));
      try
      {
        var folder = SkillInstaller.ClaudePluginFolder(home);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "x.txt"), "someone else's");
        Assert.False(SkillInstaller.UninstallClaude(home).Ok);
        Assert.True(Directory.Exists(folder));
        File.WriteAllText(Path.Combine(folder, SkillInstaller.Marker), "Written by Dwight.");
        Assert.True(SkillInstaller.UninstallClaude(home).Ok);
        Assert.False(Directory.Exists(folder));
        var agents = SkillInstaller.AgentsSkillsFolder(home);
        Directory.CreateDirectory(Path.Combine(agents, "dwight-a")); File.WriteAllText(Path.Combine(agents, "dwight-a", SkillInstaller.Marker), "");
        Directory.CreateDirectory(Path.Combine(agents, "dwight-b"));
        Assert.Equal(1, SkillInstaller.UninstallAgents(home));
        Assert.True(Directory.Exists(Path.Combine(agents, "dwight-b")));
      }
      finally { try { Directory.Delete(home, true); } catch { } }
    }
  }
}
