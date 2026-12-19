using System;
using System.IO;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Connect Codex writes one marked table in Codex's config.toml, replaces only its own block, and leaves a table it did not write alone.</summary>
  public class CodexConfigTests : IDisposable
  {
    private readonly string _home = Path.Combine(Path.GetTempPath(), "dwight-codex-" + Guid.NewGuid().ToString("N"));
    private const string Url = "http://127.0.0.1:3017/mcp";

    public void Dispose() { try { Directory.Delete(_home, true); } catch { } }

    [Fact]
    public void An_empty_file_gets_the_url_and_bearer_header()
    {
      var t = CodexConfig.Merge("", "dwight", Url, "tok", out var why);
      Assert.Null(why);
      Assert.Contains("[mcp_servers.dwight]\nurl = \"http://127.0.0.1:3017/mcp\"\nhttp_headers = { Authorization = \"Bearer tok\" }\n", t);
      Assert.True(CodexConfig.Connected(t));
    }

    [Fact]
    public void Connecting_again_replaces_the_block_and_keeps_the_rest()
    {
      var before = "model = \"gpt-5\"\n\n[mcp_servers.other]\ncommand = \"x\"\n";
      var once = CodexConfig.Merge(before, "dwight", Url, "old", out _);
      var twice = CodexConfig.Merge(once, "dwight", Url, "new", out _);
      Assert.Contains("model = \"gpt-5\"", twice);
      Assert.Contains("[mcp_servers.other]", twice);
      Assert.DoesNotContain("Bearer old", twice);
      Assert.Equal(1, twice.Split(new[] { CodexConfig.Begin }, StringSplitOptions.None).Length - 1);
    }

    [Fact]
    public void With_the_launcher_the_block_is_command_only_with_no_token()
    {
      var t = CodexConfig.Merge("", "dwight", Url, "tok", out var why, @"C:\b\dwight-mcp.exe");
      Assert.Null(why);
      Assert.Contains("[mcp_servers.dwight]\ncommand = \"C:\\\\b\\\\dwight-mcp.exe\"\n", t);
      Assert.DoesNotContain("tok", t);
      Assert.DoesNotContain("url", t);
      var back = CodexConfig.Merge(t, "dwight", Url, "tok", out _);
      Assert.DoesNotContain("command", back);
    }

    [Fact]
    public void An_older_http_entry_for_Dwight_becomes_the_command_only_block()
    {
      var old = "[mcp_servers.dwight]\nurl = \"http://127.0.0.1:3017/mcp\"\nbearer_token_env_var = \"X\"\n";
      var t = CodexConfig.Merge(old, "dwight", Url, "tok", out var why, @"C:\b\dwight-mcp.exe");
      Assert.Null(why);
      Assert.DoesNotContain("3017", t);
      Assert.Equal(1, t.Split(new[] { "[mcp_servers.dwight]" }, StringSplitOptions.None).Length - 1);
      Assert.Contains("dwight-mcp.exe", t);
    }

    [Fact]
    public void A_table_of_that_name_pointing_elsewhere_is_left_alone()
    {
      Assert.Null(CodexConfig.Merge("[mcp_servers.dwight]\ncommand = \"mine\"\n", "dwight", Url, "t", out var why));
      Assert.Contains("somewhere other than Dwight", why);
    }

    [Fact]
    public void An_older_entry_that_reaches_Dwight_is_taken_over_with_its_sub_tables()
    {
      var before = "model = \"x\"\n\n[mcp_servers.dwight]\nurl = \"http://127.0.0.1:3017/mcp\"\n\n[mcp_servers.dwight.http_headers]\nAuthorization = \"Bearer old\"\n\n[mcp_servers.other]\ncommand = \"y\"\n";
      var t = CodexConfig.Merge(before, "dwight", Url, "new", out var why);
      Assert.Null(why);
      Assert.DoesNotContain("Bearer old", t);
      Assert.DoesNotContain("[mcp_servers.dwight.http_headers]", t);
      Assert.Contains("[mcp_servers.other]\ncommand = \"y\"", t);
      Assert.Contains("model = \"x\"", t);
      Assert.True(CodexConfig.Connected(t));
    }

    [Fact]
    public void An_older_entry_that_reaches_Dwight_counts_as_connected()
    {
      var codexHome = Path.Combine(_home, "old");
      Directory.CreateDirectory(codexHome);
      File.WriteAllText(Path.Combine(codexHome, "config.toml"), "[mcp_servers.dwight]\ncommand = 'C:\\Home\\t\\AppData\\Roaming\\Dwight\\bin\\dwight-mcp.exe'\n");
      Assert.True(CodexConfig.IsConnected(_home, codexHome));
      Assert.True(CodexConfig.Write("dwight", Url, "t", out var msg, _home, codexHome), msg);
      Assert.True(File.Exists(Path.Combine(codexHome, "config.toml.dwight-backup")));
    }

    [Fact]
    public void Write_honours_CODEX_HOME_and_reports_connected()
    {
      var codexHome = Path.Combine(_home, "ch");
      Assert.True(CodexConfig.Write("dwight", Url, "t", out var msg, _home, codexHome), msg);
      Assert.True(File.Exists(Path.Combine(codexHome, "config.toml")));
      Assert.True(CodexConfig.IsConnected(_home, codexHome));
      Assert.False(CodexConfig.IsConnected(_home, Path.Combine(_home, "none")));
    }
  }
}
