using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GQ: "Install Dwight skills" writes only into folders Dwight owns, in the shapes Claude Code and Agent Skills readers load.</summary>
  public class SkillInstallerTests : IDisposable
  {
    private readonly string _home = Path.Combine(Path.GetTempPath(), "dwight-skillinst-" + Guid.NewGuid().ToString("N"));
    private static readonly SkillInstaller.Server Server = new SkillInstaller.Server { Name = "dwight", Url = "http://127.0.0.1:3017/mcp", Token = "made-up" };

    public void Dispose() { try { Directory.Delete(_home, true); } catch { } }

    [Fact]
    public void The_Claude_plugin_has_a_manifest_every_skill_byte_for_byte_and_the_server()
    {
      var skills = SkillLibrary.All();
      var r = SkillInstaller.InstallClaude(skills, Server, "1.0.3", _home);
      Assert.True(r.Ok, r.Message);
      var root = SkillInstaller.ClaudePluginFolder(_home);
      Assert.Equal(Path.Combine(_home, ".claude", "skills", "dwight"), root);

      var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".claude-plugin", "plugin.json")));
      Assert.Equal("dwight", (string)manifest["name"]);
      Assert.Equal("1.0.3", (string)manifest["version"]);

      foreach (var s in skills)
        Assert.Equal(s.Raw, File.ReadAllText(Path.Combine(root, "skills", s.Name, "SKILL.md")));

      var mcp = JsonNode.Parse(File.ReadAllText(Path.Combine(root, ".mcp.json")))["mcpServers"]["dwight"];
      Assert.Equal("http", (string)mcp["type"]);
      Assert.Equal(Server.Url, (string)mcp["url"]);
      Assert.Equal("Bearer made-up", (string)mcp["headers"]["Authorization"]);
      Assert.True(SkillInstaller.ClaudeInstalled(_home));
      Assert.Empty(Directory.GetDirectories(Path.Combine(_home, ".claude", "skills")).Where(d => d.Contains(".tmp-")));
    }

    [Fact]
    public void Installing_again_replaces_Dwights_own_folder_and_drops_stale_files()
    {
      Assert.True(SkillInstaller.InstallClaude(SkillLibrary.All(), Server, "1", _home).Ok);
      var stale = Path.Combine(SkillInstaller.ClaudePluginFolder(_home), "skills", "old-skill", "SKILL.md");
      Directory.CreateDirectory(Path.GetDirectoryName(stale));
      File.WriteAllText(stale, "old");
      Assert.True(SkillInstaller.InstallClaude(SkillLibrary.All(), null, "2", _home).Ok);
      Assert.False(File.Exists(stale));
      Assert.False(File.Exists(Path.Combine(SkillInstaller.ClaudePluginFolder(_home), ".mcp.json")));
    }

    [Fact]
    public void A_folder_Dwight_did_not_write_is_left_alone()
    {
      var root = SkillInstaller.ClaudePluginFolder(_home);
      Directory.CreateDirectory(root);
      File.WriteAllText(Path.Combine(root, "mine.txt"), "the person's");
      var r = SkillInstaller.InstallClaude(SkillLibrary.All(), Server, "1", _home);
      Assert.False(r.Ok);
      Assert.Contains("did not write", r.Message);
      Assert.Equal(new[] { "mine.txt" }, Directory.GetFileSystemEntries(root).Select(Path.GetFileName).ToArray());
    }

    [Fact]
    public void Agents_skills_are_prefixed_renamed_to_their_folder_and_skip_foreign_folders()
    {
      var foreign = Path.Combine(SkillInstaller.AgentsSkillsFolder(_home), "dwight-gh-debug");
      Directory.CreateDirectory(foreign);
      File.WriteAllText(Path.Combine(foreign, "SKILL.md"), "someone else's");

      var r = SkillInstaller.InstallAgents(SkillLibrary.All(), _home);
      Assert.False(r.Ok);
      Assert.Contains("dwight-gh-debug", r.Message);
      Assert.Equal("someone else's", File.ReadAllText(Path.Combine(foreign, "SKILL.md")));

      Assert.True(Directory.Exists(Path.Combine(SkillInstaller.AgentsSkillsFolder(_home), "dwight-working-loop")));
      Assert.False(Directory.Exists(Path.Combine(SkillInstaller.AgentsSkillsFolder(_home), "dwight-dwight-working-loop")));

      var trees = File.ReadAllText(Path.Combine(SkillInstaller.AgentsSkillsFolder(_home), "dwight-gh-data-trees", "SKILL.md"));
      Assert.Null(SkillLibrary.Parse(trees, out var name, out var description, out _));
      Assert.Equal("dwight-gh-data-trees", name);
      Assert.Equal(SkillLibrary.Find("gh-data-trees").Description, description);
    }

    [Fact]
    public void The_plugin_can_start_dwight_mcp_over_stdio_with_no_token()
    {
      var stdio = new SkillInstaller.Server { Name = "dwight", Command = @"C:\Home\a\AppData\Roaming\Dwight\bin\dwight-mcp.exe" };
      Assert.True(SkillInstaller.InstallClaude(SkillLibrary.All(), stdio, "1", _home).Ok);
      var text = File.ReadAllText(Path.Combine(SkillInstaller.ClaudePluginFolder(_home), ".mcp.json"));
      var mcp = JsonNode.Parse(text)["mcpServers"]["dwight"];
      Assert.Equal(stdio.Command, (string)mcp["command"]);
      Assert.Empty(mcp["args"].AsArray());
      Assert.DoesNotContain("Bearer", text);
      Assert.Equal(new[] { "mcp", "add", "--scope", "user", "dwight", "--", "x.exe" }, Dwight.ClaudeCode.ClaudeCodeArgs.McpAdd("dwight", "x.exe"));
      Assert.Equal("claude mcp add --scope user dwight -- \"C:\\b\\dwight-mcp.exe\"", Dwight.Mcp.McpSettings.StdioConnectCommand(@"C:\b\dwight-mcp.exe"));
    }
  }
}
