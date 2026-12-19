using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Claude Desktop connection: the launcher's relay logic and the config writer. Temp folders only; no real profile.</summary>
  public class DesktopConnectTests : IDisposable
  {
    private readonly string _root = Path.Combine(Path.GetTempPath(), "dwight-desktop-" + Guid.NewGuid().ToString("N"));
    private string AppData => Path.Combine(_root, "Roaming");
    private string Local => Path.Combine(_root, "Local");
    private static readonly byte[] Exe = Encoding.ASCII.GetBytes("MZ-fake-launcher");
    private static readonly DateTime Now = new DateTime(2026, 12, 14, 6, 40, 0);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    // ---- the config writer ----------------------------------------------------------------------------------------

    [Fact]
    public void Connect_writes_the_launcher_and_an_entry_that_holds_no_token()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var r = DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now);
      Assert.True(r.Ok, r.Message);
      var exe = Path.Combine(AppData, "Dwight", "bin", "dwight-mcp.exe");
      Assert.Equal(Exe, File.ReadAllBytes(exe));
      var cfg = JsonNode.Parse(File.ReadAllText(Path.Combine(AppData, "Claude", "claude_desktop_config.json")));
      Assert.Equal(exe, (string)cfg["mcpServers"]["dwight"]["command"]);
      Assert.Equal(new[] { "--rhino", "8" }, cfg["mcpServers"]["dwight"]["args"].AsArray().Select(a => (string)a).ToArray());
      Assert.DoesNotContain("Bearer", cfg.ToJsonString());
      Assert.Null(cfg["mcpServers"]["dwight"]["url"]);   // Desktop's file takes commands only
    }

    [Fact]
    public void Every_other_server_and_setting_is_kept_and_the_old_file_is_backed_up()
    {
      var dir = Path.Combine(AppData, "Claude");
      Directory.CreateDirectory(dir);
      var path = Path.Combine(dir, "claude_desktop_config.json");
      const string before = "{\"globalShortcut\":\"Ctrl+Space\",\"mcpServers\":{\"figma\":{\"command\":\"npx\",\"args\":[\"figma-mcp\"]},\"dwight\":{\"command\":\"old\"}}}";
      File.WriteAllText(path, before);
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      var cfg = JsonNode.Parse(File.ReadAllText(path));
      Assert.Equal("Ctrl+Space", (string)cfg["globalShortcut"]);
      Assert.Equal("npx", (string)cfg["mcpServers"]["figma"]["command"]);
      Assert.EndsWith("dwight-mcp.exe", (string)cfg["mcpServers"]["dwight"]["command"]);
      var bak = Directory.GetFiles(dir, "*.bak").Single();
      Assert.Equal(before, File.ReadAllText(bak));
    }

    [Fact]
    public void A_config_that_is_not_JSON_is_never_overwritten()
    {
      var dir = Path.Combine(AppData, "Claude");
      Directory.CreateDirectory(dir);
      var path = Path.Combine(dir, "claude_desktop_config.json");
      File.WriteAllText(path, "{ not json");
      var r = DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now);
      Assert.False(r.Ok);
      Assert.Equal("{ not json", File.ReadAllText(path));
      Assert.Contains("left it alone", r.Message);
    }

    [Fact]
    public void The_Store_install_config_is_written_too_and_Rhino_7_gets_its_own_name()
    {
      var store = Path.Combine(Local, "Packages", "Claude_abc123", "LocalCache", "Roaming", "Claude");
      Directory.CreateDirectory(store);
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var r = DesktopConnect.Connect(Exe, AppData, Local, "dwight-rh7", 7, Now);
      Assert.True(r.Ok, r.Message);
      Assert.Equal(2, r.Configs.Count);
      var cfg = JsonNode.Parse(File.ReadAllText(Path.Combine(store, "claude_desktop_config.json")));
      Assert.Equal("7", (string)cfg["mcpServers"]["dwight-rh7"]["args"][1]);
    }

    [Fact]
    public void With_no_Desktop_folder_the_usual_path_is_created_and_a_missing_launcher_is_refused()
    {
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      Assert.True(File.Exists(Path.Combine(AppData, "Claude", "claude_desktop_config.json")));
      Assert.False(DesktopConnect.Connect(null, AppData, Local, "dwight", 8, Now).Ok);
    }

    // ---- the launcher's relay -------------------------------------------------------------------------------------

    [Fact]
    public void The_first_run_offer_is_made_once_only_when_Desktop_is_installed_and_not_connected()
    {
      Assert.False(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));            // no Desktop: never asked
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      Assert.True(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));             // installed, not connected
      DesktopConnect.MarkOffered(AppData, "not now", Now);
      Assert.False(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));            // asked once
    }

    [Fact]
    public void A_Desktop_that_already_names_Dwight_is_not_asked()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      Assert.False(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));
      Assert.True(DesktopConnect.ShouldOffer(AppData, Local, "dwight-rh7"));         // Rhino 7's own name is separate
    }

    // ---- the bundle ----------------------------------------------------------------------------------------------------

    [Fact]
    public void The_bundle_names_Dwight_its_publisher_and_icon_and_runs_the_launcher_inside_it()
    {
      var icon = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
      var bytes = DesktopConnect.BuildBundle(Exe, "dwight", 8, "1.0.3", icon);
      using (var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes)))
      {
        JsonNode man;
        using (var r = new StreamReader(zip.GetEntry("manifest.json").Open())) man = JsonNode.Parse(r.ReadToEnd());
        Assert.Equal("0.3", (string)man["manifest_version"]);
        Assert.Equal("dwight", (string)man["name"]);
        Assert.Equal("Dwight", (string)man["display_name"]);
        Assert.Equal("Tharun Eswar", (string)man["author"]["name"]);
        Assert.Equal("icon.png", (string)man["icon"]);
        Assert.Equal("binary", (string)man["server"]["type"]);
        Assert.Equal("server/dwight-mcp.exe", (string)man["server"]["entry_point"]);
        Assert.Equal("${__dirname}/server/dwight-mcp.exe", (string)man["server"]["mcp_config"]["command"]);
        Assert.Equal(new[] { "--rhino", "8" }, man["server"]["mcp_config"]["args"].AsArray().Select(a => (string)a).ToArray());
        Assert.DoesNotContain("Bearer", man.ToJsonString());
        using (var ms = new MemoryStream()) { zip.GetEntry("server/dwight-mcp.exe").Open().CopyTo(ms); Assert.Equal(Exe, ms.ToArray()); }
        using (var ms = new MemoryStream()) { zip.GetEntry("icon.png").Open().CopyTo(ms); Assert.Equal(icon, ms.ToArray()); }
      }
      var rh7 = JsonNode.Parse(DesktopConnect.Manifest("dwight-rh7", 7, "1.0.3"));
      Assert.Equal("Dwight (Rhino 7)", (string)rh7["display_name"]);
      Assert.Null(rh7["icon"]);
      Assert.Equal("Dwight-rh7.mcpb", DesktopConnect.BundleFile("dwight-rh7"));
    }

    [Fact]
    public void Writing_the_bundle_takes_out_an_earlier_config_entry_and_keeps_the_rest()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      File.WriteAllText(cfg, "{\"mcpServers\":{\"other\":{\"command\":\"x\"}}}");
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      var r = DesktopConnect.WriteBundle(Exe, null, AppData, Local, "dwight", 8, "1.0.3", Now.AddMinutes(1), out var bundle);
      Assert.True(r.Ok, r.Message);
      Assert.True(File.Exists(bundle));
      Assert.EndsWith("Dwight.mcpb", bundle);
      var after = JsonNode.Parse(File.ReadAllText(cfg));
      Assert.Null(after["mcpServers"]["dwight"]);
      Assert.Equal("x", (string)after["mcpServers"]["other"]["command"]);
    }

    [Fact]
    public void An_installed_Dwight_extension_is_not_offered_again()
    {
      var ext = Path.Combine(AppData, "Claude", "Claude Extensions", "local.mcpb.tharuneswar.dwight");
      Directory.CreateDirectory(ext);
      Assert.True(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));
      File.WriteAllText(Path.Combine(ext, "manifest.json"), DesktopConnect.Manifest("dwight", 8, "1.0.3"));
      Assert.True(DesktopConnect.ExtensionInstalled(AppData, Local, "dwight"));
      Assert.False(DesktopConnect.ShouldOffer(AppData, Local, "dwight"));
    }

    // Gate of 14 Dec 2026, R6: on the Store Desktop nothing opens a .mcpb, Windows showed its "Select an app" list, and the
    // working config entry had already been taken out, so Desktop lost Dwight. Tharun, 18 Dec: install the extension, not a plain
    // entry - so the bundle is written, its folder shown with the steps, no entry written, and an earlier one left in place.
    [Fact]
    public void With_nothing_to_open_a_bundle_its_folder_is_shown_with_the_steps_and_no_entry_is_written()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      File.WriteAllText(cfg, "{\"mcpServers\":{\"other\":{\"command\":\"x\"}}}");
      var opened = new List<string>(); var shown = new List<string>();
      var r = DesktopConnect.ConnectChoosing(Exe, null, AppData, Local, "dwight", 8, "1.0.3", Now, false, p => { opened.Add(p); return true; }, p => { shown.Add(p); return true; });
      Assert.True(r.Ok, r.Message);
      Assert.Empty(opened);
      var bundle = Path.Combine(AppData, "Dwight", "bin", "Dwight.mcpb");
      Assert.Equal(new[] { bundle }, shown.ToArray());
      Assert.True(File.Exists(bundle));
      Assert.Contains(DesktopConnect.InstallSteps, r.Message);
      var after = JsonNode.Parse(File.ReadAllText(cfg));
      Assert.Null(after["mcpServers"]["dwight"]);
      Assert.Equal("x", (string)after["mcpServers"]["other"]["command"]);
      Assert.False(DesktopConnect.HasConfigEntry(AppData, Local, "dwight"));
    }

    [Fact]
    public void An_entry_an_earlier_Connect_wrote_stays_until_the_extension_is_in()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      Assert.True(DesktopConnect.HasConfigEntry(AppData, Local, "dwight"));
      var r = DesktopConnect.ConnectChoosing(Exe, null, AppData, Local, "dwight", 8, "1.0.3", Now.AddMinutes(1), false, p => true, p => false);
      Assert.True(r.Ok, r.Message);
      Assert.True(DesktopConnect.HasConfigEntry(AppData, Local, "dwight"));   // Desktop keeps Dwight meanwhile
      Assert.Contains(Path.Combine(AppData, "Dwight", "bin", "Dwight.mcpb"), r.Message);   // nothing was shown, so the path is named
    }

    [Fact]
    public void With_a_bundle_handler_the_bundle_opens_and_an_earlier_entry_waits_for_the_extension()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      File.WriteAllText(cfg, "{\"mcpServers\":{\"other\":{\"command\":\"x\"}}}");
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      var opened = new List<string>();
      var r = DesktopConnect.ConnectChoosing(Exe, null, AppData, Local, "dwight", 8, "1.0.3", Now.AddMinutes(1), true, p => { opened.Add(p); return true; });
      Assert.True(r.Ok, r.Message);
      Assert.Equal(new[] { Path.Combine(AppData, "Dwight", "bin", "Dwight.mcpb") }, opened.ToArray());
      // 18 Dec: the install window can be cancelled, so the entry stays until the extension is in (TidyAfterExtension takes it out then).
      Assert.NotNull(JsonNode.Parse(File.ReadAllText(cfg))["mcpServers"]["dwight"]);
    }

    [Fact]
    public void A_bundle_that_fails_to_open_shows_its_folder_and_writes_no_entry()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      var shown = new List<string>();
      var r = DesktopConnect.ConnectChoosing(Exe, null, AppData, Local, "dwight", 8, "1.0.3", Now, true, p => throw new InvalidOperationException("no handler"), p => { shown.Add(p); return true; });
      Assert.True(r.Ok, r.Message);
      Assert.Single(shown);
      Assert.False(File.Exists(cfg) && JsonNode.Parse(File.ReadAllText(cfg))?["mcpServers"]?["dwight"] != null);
    }

    [Fact]
    public void Once_the_extension_is_installed_the_plain_entry_is_taken_out_with_a_backup()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      File.WriteAllText(cfg, "{\"mcpServers\":{\"other\":{\"command\":\"x\"}}}");
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      Assert.False(DesktopConnect.TidyAfterExtension(AppData, Local, "dwight", Now.AddMinutes(1)));   // no extension: untouched
      Assert.NotNull(JsonNode.Parse(File.ReadAllText(cfg))["mcpServers"]["dwight"]);
      var ext = Path.Combine(AppData, "Claude", "Claude Extensions", "local.mcpb.tharun-eswar.dwight");
      Directory.CreateDirectory(ext);
      File.WriteAllText(Path.Combine(ext, "manifest.json"), DesktopConnect.Manifest("dwight", 8, "1.0.3"));
      Assert.True(DesktopConnect.TidyAfterExtension(AppData, Local, "dwight", Now.AddMinutes(2)));
      var after = JsonNode.Parse(File.ReadAllText(cfg));
      Assert.Null(after["mcpServers"]["dwight"]);
      Assert.Equal("x", (string)after["mcpServers"]["other"]["command"]);
      Assert.Contains(Directory.GetFiles(Path.Combine(AppData, "Claude")), f => f.Contains(".before-dwight-") && f.EndsWith(".bak"));
      Assert.False(DesktopConnect.TidyAfterExtension(AppData, Local, "dwight", Now.AddMinutes(3)));   // nothing left to take out
    }

    [Fact]
    public void A_registered_extension_has_a_handler_and_an_unknown_one_does_not()
    {
      Assert.True(DesktopConnect.HasFileHandler(".txt"));
      Assert.False(DesktopConnect.HasFileHandler(".dwight-no-such-ext-" + Guid.NewGuid().ToString("N").Substring(0, 8)));
    }

    private sealed class Fake
    {
      public readonly List<(string body, IDictionary<string, string> headers)> Sent = new List<(string, IDictionary<string, string>)>();
      public McpLauncherCore.HttpReply Reply = new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\"id\":1,\"result\":{}}");
      public McpLauncherCore.HttpReply Post(string b, IDictionary<string, string> h) { Sent.Add((b, h)); return Reply; }
    }

    [Fact]
    public void The_relay_is_replaced_in_place_with_no_tmp_left_and_old_copies_cleared()
    {
      var dir = Path.Combine(Path.GetTempPath(), "dwight-place-" + Guid.NewGuid().ToString("N"));
      try
      {
        var exe = Path.Combine(dir, "dwight-mcp.exe");
        DesktopConnect.Place(new byte[] { 1, 2 }, exe);
        File.WriteAllBytes(exe + ".old-1", new byte[] { 9 });
        DesktopConnect.Place(new byte[] { 3, 4 }, exe);
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(exe));
        Assert.Equal(new[] { exe }, Directory.GetFiles(dir));
      }
      finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void A_request_is_relayed_and_the_reply_is_one_line()
    {
      var f = new Fake { Reply = new McpLauncherCore.HttpReply(200, "{\"jsonrpc\":\"2.0\",\n\"id\":7,\"result\":{\"tools\":[]}}\n") };
      var core = new McpLauncherCore(f.Post);
      var outl = core.Handle("{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/list\"}");
      Assert.Single(outl);
      Assert.DoesNotContain("\n", outl[0]);
      Assert.Equal(7, (int)JsonNode.Parse(outl[0])["id"]);
      Assert.Equal(new[] { "User-Agent" }, f.Sent[0].headers.Keys);   // a legacy request mirrors nothing but the app's name
      Assert.Equal("dwight-mcp", f.Sent[0].headers["User-Agent"]);
    }

    [Fact]
    public void Every_request_after_initialize_names_the_app_that_sent_it()
    {
      var f = new Fake();
      var core = new McpLauncherCore(f.Post);
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\",\"clientInfo\":{\"name\":\"claude-code\",\"version\":\"2.1\"}}}");
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_solve\"}}");
      Assert.Equal("claude-code via dwight-mcp", f.Sent[0].headers["User-Agent"]);
      Assert.Equal("claude-code via dwight-mcp", f.Sent[1].headers["User-Agent"]);
    }

    [Fact]
    public void A_notification_writes_nothing_back()
    {
      var f = new Fake { Reply = new McpLauncherCore.HttpReply(202, "") };
      Assert.Empty(new McpLauncherCore(f.Post).Handle("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}"));
    }

    [Fact]
    public void A_modern_request_gets_its_headers_mirrored_with_base64_for_unsafe_names()
    {
      var f = new Fake();
      var core = new McpLauncherCore(f.Post);
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"gh_read_document\",\"_meta\":{\"io.modelcontextprotocol/protocolVersion\":\"2026-07-28\"}}}");
      var h = f.Sent[0].headers;
      Assert.Equal("2026-07-28", h["MCP-Protocol-Version"]);
      Assert.Equal("tools/call", h["Mcp-Method"]);
      Assert.Equal("gh_read_document", h["Mcp-Name"]);
      Assert.Equal("=?base64?" + Convert.ToBase64String(Encoding.UTF8.GetBytes("skill://café/SKILL.md")) + "?=", McpLauncherCore.HeaderValue("skill://café/SKILL.md"));
      // and the server's own decoder reads it back
      Assert.Equal("skill://café/SKILL.md", McpModern.DecodeHeader(McpLauncherCore.HeaderValue("skill://café/SKILL.md")));
    }

    [Fact]
    public void With_Grasshopper_closed_initialize_is_answered_here_and_the_tools_follow_when_it_opens()
    {
      var f = new Fake { Reply = new McpLauncherCore.HttpReply(0, null) };
      var core = new McpLauncherCore(f.Post);
      var init = JsonNode.Parse(core.Handle("{\"jsonrpc\":\"2.0\",\"id\":\"a\",\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}").Single());
      Assert.Equal("a", (string)init["id"]);
      Assert.Equal("2025-06-18", (string)init["result"]["protocolVersion"]);
      Assert.True((bool)init["result"]["capabilities"]["tools"]["listChanged"]);
      Assert.Empty(JsonNode.Parse(core.Handle("{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"tools/list\"}").Single())["result"]["tools"].AsArray());
      var call = JsonNode.Parse(core.Handle("{\"jsonrpc\":\"2.0\",\"id\":3,\"method\":\"tools/call\",\"params\":{\"name\":\"x\"}}").Single());
      Assert.Equal(McpLauncherCore.ServerDown, (int)call["error"]["code"]);
      Assert.Contains("Open Rhino with Grasshopper", (string)call["error"]["message"]);

      Assert.Null(core.Poll(() => false));
      Assert.Equal(McpLauncherCore.ToolsListChanged, core.Poll(() => true));
      Assert.Null(core.Poll(() => true));   // once
    }

    [Fact]
    public void With_Grasshopper_open_from_the_start_no_list_changed_is_sent()
    {
      var core = new McpLauncherCore(new Fake().Post);
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}");
      Assert.Null(core.Poll(() => true));
    }

    [Fact]
    public void Grasshopper_closed_and_opened_again_after_connecting_tells_the_client_again()
    {
      var core = new McpLauncherCore(new Fake().Post);
      core.Handle("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{}}");
      Assert.Null(core.Poll(() => true));
      Assert.Null(core.Poll(() => false));                                   // Grasshopper closed
      Assert.Equal(McpLauncherCore.ToolsListChanged, core.Poll(() => true)); // and opened again
      Assert.Null(core.Poll(() => true));
    }

    [Fact]
    public void Nothing_is_sent_before_the_client_has_initialized()
    {
      var core = new McpLauncherCore(new Fake().Post);
      Assert.Null(core.Poll(() => false));
      Assert.Null(core.Poll(() => true));
    }

    [Fact]
    public void The_config_keeps_plus_signs_quotes_and_ampersands_as_written()
    {
      Directory.CreateDirectory(Path.Combine(AppData, "Claude"));
      var cfg = Path.Combine(AppData, "Claude", "claude_desktop_config.json");
      File.WriteAllText(cfg, "{\"mcpServers\":{\"x\":{\"command\":\"C:\\\\a+b\\\\run.exe\",\"args\":[\"a&b\",\"say \\\"hi\\\"\"]}}}");
      Assert.True(DesktopConnect.Connect(Exe, AppData, Local, "dwight", 8, Now).Ok);
      var text = File.ReadAllText(cfg);
      Assert.Contains("a+b", text);
      Assert.Contains("a&b", text);
      Assert.Contains("say \\\"hi\\\"", text);
      Assert.DoesNotContain("\\u00", text);
    }

    [Fact]
    public void A_refused_token_says_how_to_fix_it_and_bad_JSON_is_a_parse_error()
    {
      var core = new McpLauncherCore(new Fake { Reply = new McpLauncherCore.HttpReply(401, "") }.Post);
      var r = JsonNode.Parse(core.Handle("{\"jsonrpc\":\"2.0\",\"id\":9,\"method\":\"tools/list\"}").Single());
      Assert.Contains("Connect Claude Desktop again", (string)r["error"]["message"]);
      var bad = JsonNode.Parse(new McpLauncherCore(new Fake().Post).Handle("{nope").Single());
      Assert.Equal(-32700, (int)bad["error"]["code"]);
    }

    [Theory]
    [InlineData("{\"port\":3025,\"token\":\"abc\",\"autoStart\":true}", 8, 3025, "abc")]
    [InlineData("{\"token\":\"abc\"}", 8, 3017, "abc")]
    [InlineData("{\"token\":\"abc\"}", 7, 3018, "abc")]
    [InlineData("not json", 8, 3017, null)]
    [InlineData("{\"port\":80,\"token\":\"\"}", 8, 3017, null)]
    public void The_settings_file_is_read_with_McpSettings_defaults(string text, int major, int port, string token)
    {
      McpLauncherCore.ReadSettings(text, major, out var p, out var t);
      Assert.Equal(port, p);
      Assert.Equal(token, t);
      Assert.Equal(McpSettings.DefaultPortFor(major), McpLauncherCore.DefaultPortFor(major));
      Assert.Equal(McpSettings.FileNameFor(major), McpLauncherCore.FileNameFor(major));
    }

    [Theory]
    [InlineData("{\"a\":[1,-2.5e3,true,false,null,\"x\\u00e9\\n\"],\"b\":{}}")]
    [InlineData("  [ ]  ")]
    public void MiniJson_reads_what_JSON_allows(string text) => MiniJson.Parse(text);

    [Theory]
    [InlineData("{\"a\":}")]
    [InlineData("[1,]")]
    [InlineData("\"open")]
    [InlineData("{} x")]
    public void MiniJson_refuses_what_JSON_does_not(string text) => Assert.Throws<FormatException>(() => MiniJson.Parse(text));

    [Fact]
    public void Ids_go_back_exactly_as_they_came()
    {
      Assert.Equal("12345678901234567890", MiniJson.Write(((Dictionary<string, object>)MiniJson.Parse("{\"id\":12345678901234567890}"))["id"]));
      Assert.Equal("\"a\\\"b\"", MiniJson.Write("a\"b"));
    }
  }
}
