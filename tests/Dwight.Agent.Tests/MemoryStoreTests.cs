using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Memory;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GO: the virtual paths, the six commands, the guard, the caps, projects and the preamble.</summary>
  public class MemoryStoreTests : IDisposable
  {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwight-memory-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime T0 = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private MemoryContext Ctx(string project = "p1", string doc = "doc-1") =>
      new MemoryContext { BaseDir = _dir, ProjectId = project, ProjectName = project == null ? null : "Tower", DocumentKey = doc, McpToken = "TOKEN-abcdef123456" };

    private ToolResult Run(MemoryContext c, string json) => MemoryStore.Run((JsonObject)JsonNode.Parse(json), c, () => T0);
    private static string Text(ToolResult r) => (string)r.Result["text"];

    // ---- paths -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("/user/user.md", "User")]
    [InlineData("/USER/User.md", "User")]
    [InlineData("/user/workflow.md", "Workflow")]
    [InlineData("/project/project.md", "Project")]
    [InlineData("/file/resume.md", "Resume")]
    [InlineData("/user", "UserFolder")]
    [InlineData("/user/", "UserFolder")]
    [InlineData("/project", "ProjectFolder")]
    [InlineData("/file", "FileFolder")]
    [InlineData("/", "Root")]
    [InlineData("/user/../x", "None")]
    [InlineData("/user/%2e%2e/x", "None")]
    [InlineData("/etc/passwd", "None")]
    [InlineData("C:\\Windows\\win.ini", "None")]
    [InlineData("/user\\user.md", "None")]
    [InlineData("/user/user.txt", "None")]
    [InlineData("/user/notes.md", "None")]
    [InlineData("user/user.md", "None")]
    [InlineData("/memories/user.md", "None")]
    [InlineData("", "None")]
    public void Only_the_four_files_and_their_folders_exist(string path, string kind) => Assert.Equal(kind, MemoryPaths.Parse(path).ToString());

    [Fact]
    public void A_physical_path_is_built_from_ids_never_from_text()
    {
      Assert.Null(MemoryPaths.Physical(_dir, MemoryPathKind.Project, "../evil", "d"));
      Assert.Null(MemoryPaths.Physical(_dir, MemoryPathKind.Resume, "p", "a\\b"));
      Assert.Equal(Path.Combine(_dir, "projects", "p1", "project.md"), MemoryPaths.Physical(_dir, MemoryPathKind.Project, "p1", "d"));
      Assert.Equal(Path.Combine(_dir, "resume", "doc-1.md"), MemoryPaths.Physical(_dir, MemoryPathKind.Resume, "p1", "doc-1"));
    }

    [Fact]
    public void A_refused_path_says_what_to_use()
    {
      var r = Run(Ctx(), "{\"command\":\"view\",\"path\":\"/etc/passwd\"}");
      Assert.False(r.Ok);
      Assert.Contains("/user/user.md", r.Message);
      Assert.False(Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/../x\",\"file_text\":\"x\"}").Ok);
      Assert.False(Directory.Exists(_dir) && Directory.GetFiles(_dir, "*", SearchOption.AllDirectories).Any());
    }

    // ---- the six commands -----------------------------------------------------------------------------------

    [Fact]
    public void Create_then_view_with_line_numbers()
    {
      Assert.Equal("File created successfully at: /user/user.md", Text(Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/user.md\",\"file_text\":\"Tharun\\nPrefers metres\\n\"}")));
      var v = Text(Run(Ctx(), "{\"command\":\"view\",\"path\":\"/user/user.md\"}"));
      Assert.Contains("     1\tTharun", v);
      Assert.Contains("     2\tPrefers metres", v);
      Assert.Equal("Tharun\nPrefers metres\n", File.ReadAllText(Path.Combine(_dir, "user", "user.md")));
      var ranged = Text(Run(Ctx(), "{\"command\":\"view\",\"path\":\"/user/user.md\",\"view_range\":[2,-1]}"));
      Assert.DoesNotContain("Tharun", ranged);
    }

    [Fact]
    public void View_a_folder_lists_its_files()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/user.md\",\"file_text\":\"abc\"}");
      var v = Text(Run(Ctx(), "{\"command\":\"view\",\"path\":\"/user\"}"));
      Assert.Contains("/user/user.md (3 bytes)", v);
      Assert.Contains("/user/workflow.md (0 bytes)", v);
      var root = Text(Run(Ctx(), "{\"command\":\"view\",\"path\":\"/\"}"));
      Assert.Contains("/project/project.md", root);
      Assert.Contains("/file/resume.md", root);
      Assert.Contains("\"Tower\"", root);
    }

    [Fact]
    public void Str_replace_needs_exactly_one_match()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"Levels: 10\\nLevels: 10\\nGrid: 8.4\\n\"}");
      var none = Run(Ctx(), "{\"command\":\"str_replace\",\"path\":\"/project/project.md\",\"old_str\":\"Height\",\"new_str\":\"x\"}");
      Assert.False(none.Ok);
      Assert.Contains("did not appear verbatim", none.Message);
      var many = Run(Ctx(), "{\"command\":\"str_replace\",\"path\":\"/project/project.md\",\"old_str\":\"Levels: 10\",\"new_str\":\"x\"}");
      Assert.False(many.Ok);
      Assert.Contains("Multiple occurrences", many.Message);
      Assert.True(Run(Ctx(), "{\"command\":\"str_replace\",\"path\":\"/project/project.md\",\"old_str\":\"Grid: 8.4\",\"new_str\":\"Grid: 9.0\"}").Ok);
      Assert.Contains("Grid: 9.0", File.ReadAllText(Path.Combine(_dir, "projects", "p1", "project.md")));
    }

    [Fact]
    public void Insert_at_a_line_and_refuse_past_the_end()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/workflow.md\",\"file_text\":\"a\\nc\\n\"}");
      Assert.True(Run(Ctx(), "{\"command\":\"insert\",\"path\":\"/user/workflow.md\",\"insert_line\":1,\"insert_text\":\"b\"}").Ok);
      Assert.Equal("a\nb\nc\n", File.ReadAllText(Path.Combine(_dir, "user", "workflow.md")));
      Assert.True(Run(Ctx(), "{\"command\":\"insert\",\"path\":\"/user/workflow.md\",\"insert_line\":0,\"insert_text\":\"top\"}").Ok);
      Assert.StartsWith("top\n", File.ReadAllText(Path.Combine(_dir, "user", "workflow.md")));
      Assert.False(Run(Ctx(), "{\"command\":\"insert\",\"path\":\"/user/workflow.md\",\"insert_line\":99,\"insert_text\":\"x\"}").Ok);
    }

    [Fact]
    public void Delete_empties_and_never_removes_the_project()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"keep me?\"}");
      Assert.True(Run(Ctx(), "{\"command\":\"delete\",\"path\":\"/project/project.md\"}").Ok);
      Assert.Equal("", File.ReadAllText(Path.Combine(_dir, "projects", "p1", "project.md")));
      Assert.True(Directory.Exists(Path.Combine(_dir, "projects", "p1")));
    }

    [Fact]
    public void Rename_moves_content_into_an_empty_file_only()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/user.md\",\"file_text\":\"Studio rule: layers in CAPS\"}");
      Assert.True(Run(Ctx(), "{\"command\":\"rename\",\"old_path\":\"/user/user.md\",\"new_path\":\"/user/workflow.md\"}").Ok);
      Assert.Equal("", File.ReadAllText(Path.Combine(_dir, "user", "user.md")));
      Assert.Equal("Studio rule: layers in CAPS", File.ReadAllText(Path.Combine(_dir, "user", "workflow.md")));
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/user.md\",\"file_text\":\"x\"}");
      Assert.False(Run(Ctx(), "{\"command\":\"rename\",\"old_path\":\"/user/user.md\",\"new_path\":\"/user/workflow.md\"}").Ok);
      Assert.False(Run(Ctx(), "{\"command\":\"rename\",\"old_path\":\"/user/user.md\",\"new_path\":\"/user/other.md\"}").Ok);
    }

    [Fact]
    public void No_project_or_no_file_is_said_plainly()
    {
      var r = Run(Ctx(project: null), "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"x\"}");
      Assert.False(r.Ok);
      Assert.Contains("no project", r.Message);
      var f = Run(Ctx(doc: null), "{\"command\":\"view\",\"path\":\"/file/resume.md\"}");
      Assert.False(f.Ok);
      Assert.Contains("No Grasshopper file", f.Message);
      Assert.False(Run(Ctx(), "{\"command\":\"forget\"}").Ok);
    }

    // ---- guard and caps -------------------------------------------------------------------------------------

    [Theory]
    [InlineData("my key is sk-" + "ant-api03-AAAAAAAAAAAAAAAAAAAAAAAAAAAA")]   // split: the public-tree scan reads source text
    [InlineData("openai sk-proj-abcdefghijklmnopqrstuvwx")]
    [InlineData("AIza" + "SyA1234567890abcdefghijklmnopqrstu")]
    [InlineData("ghp_abcdefghijklmnopqrstuvwxyz0123456789")]
    [InlineData("xoxb-1234567890-abcdefghij")]
    [InlineData("AKIAABCDEFGHIJKLMNOP")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nMIIE")]
    [InlineData("token: 3f9a8b7c6d5e4f3a" + "2b1c0d9e8f7a6b5c")]
    [InlineData("the licence key = ABCD-EFGH-IJKL-MNOP-QRST")]
    [InlineData("password: hunter2!")]
    [InlineData("the MCP token is TOKEN-abcdef123456")]
    public void A_secret_is_refused_and_nothing_is_saved(string text)
    {
      var r = MemoryStore.Run(new JsonObject { ["command"] = "create", ["path"] = "/user/user.md", ["file_text"] = text }, Ctx(), () => T0);
      Assert.False(r.Ok);
      Assert.StartsWith("Not saved:", r.Message);
      Assert.DoesNotContain(text.Length > 12 ? text.Substring(text.Length - 12) : text, r.Message);   // never echoes the value
      Assert.False(File.Exists(Path.Combine(_dir, "user", "user.md")));
    }

    [Theory]
    [InlineData("The key idea is to keep inputs on the left.")]
    [InlineData("Keyboard shortcuts matter to Tharun; he hates dialogs.")]
    [InlineData("Token budget: keep answers short.")]
    [InlineData("Password policy is the client's IT team's business.")]
    public void Ordinary_sentences_with_those_words_are_saved(string text)
    {
      var r = MemoryStore.Run(new JsonObject { ["command"] = "create", ["path"] = "/user/user.md", ["file_text"] = text }, Ctx(), () => T0);
      Assert.True(r.Ok, r.Message);
    }

    [Fact]
    public void Over_the_cap_is_refused_with_the_size()
    {
      var big = new string('a', MemoryPaths.MaxFileBytes + 1);
      var r = MemoryStore.Run(new JsonObject { ["command"] = "create", ["path"] = "/user/user.md", ["file_text"] = big }, Ctx(), () => T0);
      Assert.False(r.Ok);
      Assert.Contains((MemoryPaths.MaxFileBytes + 1).ToString(), r.Message);
      var note = MemoryStore.Run(new JsonObject { ["command"] = "create", ["path"] = "/file/resume.md", ["file_text"] = new string('n', 1501) }, Ctx(), () => T0);
      Assert.False(note.Ok);
      Assert.Contains("1500", note.Message);
      Assert.True(MemoryStore.Run(new JsonObject { ["command"] = "create", ["path"] = "/file/resume.md", ["file_text"] = new string('n', 1500) }, Ctx(), () => T0).Ok);
    }

    [Fact]
    public void Every_write_leaves_a_fact_with_before_and_after()
    {
      Run(Ctx(), "{\"command\":\"create\",\"path\":\"/user/workflow.md\",\"file_text\":\"one\"}");
      Run(Ctx(), "{\"command\":\"str_replace\",\"path\":\"/user/workflow.md\",\"old_str\":\"one\",\"new_str\":\"two\"}");
      var last = MemoryStore.Writes().Last(w => w.Path == "/user/workflow.md");
      Assert.Equal("one", last.Before);
      Assert.Equal("two", last.After);
      Assert.Equal(T0, last.Utc);
    }

    // ---- projects -------------------------------------------------------------------------------------------

    [Fact]
    public void Projects_are_named_containers_and_a_file_joins_its_last_used_one()
    {
      var a = ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      var b = ProjectStore.Create(_dir, "Pavilion", T0.AddMinutes(1), () => "bbbb");
      Assert.Null(ProjectStore.Create(_dir, "tower", T0));   // names stay unique
      Assert.True(ProjectStore.Rename(_dir, "bbbb", "Pavilion 2"));
      Assert.Equal("Pavilion 2", ProjectStore.Read(_dir, "bbbb").Name);

      Assert.Null(ProjectStore.ChooseFor(_dir, "doc-x"));
      Assert.True(ProjectStore.AddFile(_dir, "aaaa", "doc-x", T0.AddHours(1)));
      Assert.Equal("aaaa", ProjectStore.ChooseFor(_dir, "doc-x").Id);   // the only one
      Assert.True(ProjectStore.AddFile(_dir, "bbbb", "doc-x", T0.AddHours(2)));
      Assert.Equal("bbbb", ProjectStore.ChooseFor(_dir, "doc-x").Id);   // the last used
      Assert.True(ProjectStore.AddFile(_dir, "aaaa", "doc-x", T0.AddHours(3)));
      Assert.Equal("aaaa", ProjectStore.ChooseFor(_dir, "doc-x").Id);
      Assert.Equal(new[] { "Pavilion 2", "Tower" }, ProjectStore.List(_dir).Select(p => p.Name).ToArray());
      Assert.Equal("Tower", ProjectStore.FindByName(_dir, "TOWER").Name);
    }

    // ---- the doors -----------------------------------------------------------------------------------------

    [Fact]
    public void Dw_memory_is_on_the_shared_surface_with_the_six_commands()
    {
      var d = Dwight.Direct.DirectToolCatalog.Find(Dwight.Direct.DirectToolCatalog.Memory);
      Assert.NotNull(d);
      var commands = d.InputSchema["properties"]["command"]["enum"].AsArray().Select(n => (string)n).ToArray();
      Assert.Equal(new[] { "view", "create", "str_replace", "insert", "delete", "rename" }, commands);
      Assert.Contains("Never save secrets", d.Description);
    }

    [Fact]
    public void The_mcp_instructions_carry_the_memory_after_the_rules_and_skills()
    {
      var before = Dwight.Mcp.McpProtocol.Memory;
      try
      {
        Dwight.Mcp.McpProtocol.Memory = () => MemoryPreamble.Rules + "\n\nPROJECT-LINE";
        Assert.Null(Dwight.Mcp.McpProtocol.TryParse("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"2025-06-18\"}}", out var req));
        var text = (string)JsonNode.Parse(Dwight.Mcp.McpProtocol.InitializeResponse(req, "1"))["result"]["instructions"];
        Assert.True(text.IndexOf(Dwight.Direct.SkillLibrary.CatalogueHead, StringComparison.Ordinal) < text.IndexOf("PROJECT-LINE", StringComparison.Ordinal));
        Assert.EndsWith("PROJECT-LINE", text);
        Dwight.Mcp.McpProtocol.Memory = () => "";
        var off = (string)JsonNode.Parse(Dwight.Mcp.McpProtocol.InitializeResponse(req, "1"))["result"]["instructions"];
        Assert.DoesNotContain("dw_memory", off.Substring(0, Math.Min(off.Length, off.IndexOf(Dwight.Direct.SkillLibrary.CatalogueHead, StringComparison.Ordinal))));
      }
      finally { Dwight.Mcp.McpProtocol.Memory = before; }
    }

    [Fact]
    public void The_rules_say_never_secrets_and_ask_before_personal_or_confidential()
    {
      Assert.Contains("Never save secrets", MemoryPreamble.Rules);
      Assert.Contains("ask the person", MemoryPreamble.Rules);
      Assert.Contains("workflow.md", MemoryPreamble.Rules);
      Assert.Contains("/file/resume.md", MemoryPreamble.Rules);
    }

    // ---- preamble -------------------------------------------------------------------------------------------

    [Fact]
    public void The_preamble_is_workflow_user_project_resume_in_that_order_and_skips_empty_ones()
    {
      var p = MemoryPreamble.Build("W1", "U1", "P1", "Tower", "R1");
      Assert.StartsWith(MemoryPreamble.Intro, p);
      var w = p.IndexOf("W1"); var u = p.IndexOf("U1"); var pr = p.IndexOf("P1"); var r = p.IndexOf("R1");
      Assert.True(w < u && u < pr && pr < r);
      Assert.Contains("project \"Tower\"", p);
      Assert.DoesNotContain("workflow.md", MemoryPreamble.Build("", "U1", null, null, null));
      Assert.Equal("", MemoryPreamble.Build(null, " ", "", null, "\n"));
    }

    [Fact]
    public void Over_the_cap_the_oldest_lines_of_the_longest_file_go_first_and_a_line_says_so()
    {
      var user = string.Join("\n", Enumerable.Range(1, 300).Select(i => "user line " + i));
      var p = MemoryPreamble.Build("rule", user, null, null, "left here");
      Assert.True(p.Split('\n').Length <= MemoryPreamble.MaxLines + 1);
      Assert.Contains("older lines left out", p);
      Assert.Contains("user line 300", p);
      Assert.DoesNotContain("user line 1\n", p);
      Assert.Contains("rule", p);
      Assert.Contains("left here", p);
    }

    [Fact]
    public void A_verb_gets_only_the_first_twenty_lines_of_user_md()
    {
      var user = string.Join("\n", Enumerable.Range(1, 40).Select(i => "u" + i));
      var v = MemoryPreamble.ForVerb(user);
      Assert.Contains("u20", v);
      Assert.DoesNotContain("u21", v);
      Assert.Equal("", MemoryPreamble.ForVerb(""));
    }

    // ---- the per-project switch (phase 15 follow-up) ------------------------------------------------------------

    [Fact]
    public void A_project_with_memory_off_refuses_project_md_both_ways_and_keeps_user_md()
    {
      Assert.True(Run(Ctx(), "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"kept\"}").Ok);
      var off = Ctx();
      off.ProjectMemoryOff = true;
      var view = Run(off, "{\"command\":\"view\",\"path\":\"/project/project.md\"}");
      Assert.False(view.Ok);
      Assert.Contains("turned memory off for the project", view.ToJson());
      Assert.Contains("Tower", view.ToJson());
      Assert.False(Run(off, "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"new\"}").Ok);
      Assert.True(Run(off, "{\"command\":\"create\",\"path\":\"/user/user.md\",\"file_text\":\"mine\"}").Ok);
      Assert.Contains("kept", Text(Run(Ctx(), "{\"command\":\"view\",\"path\":\"/project/project.md\"}")));
    }

    [Fact]
    public void The_switch_is_kept_in_the_project_record_and_on_the_project_page()
    {
      var p = ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      Assert.False(ProjectStore.Read(_dir, "aaaa").MemoryOff);
      Assert.True((bool)MemoryOverview.ProjectJson(_dir, "aaaa")["memoryOn"]);
      Assert.True(ProjectStore.SetMemoryOff(_dir, "aaaa", true));
      Assert.True(ProjectStore.Read(_dir, "aaaa").MemoryOff);
      Assert.False((bool)MemoryOverview.ProjectJson(_dir, "aaaa")["memoryOn"]);
      Assert.StartsWith("Off:", (string)MemoryOverview.ProjectJson(_dir, "aaaa")["memoryHint"]);
      Assert.True(ProjectStore.SetMemoryOff(_dir, "aaaa", false));
      Assert.False(ProjectStore.Read(_dir, "aaaa").MemoryOff);
      Assert.False(ProjectStore.SetMemoryOff(_dir, "nope", true));
    }
  }
}
