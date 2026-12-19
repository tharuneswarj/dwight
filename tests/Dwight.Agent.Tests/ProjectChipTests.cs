using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Memory;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GP part 2: the chat's project, the chip, the first-chat card, the memory chip's Undo, Edit in place, a chat without memory.</summary>
  public class ProjectChipTests : IDisposable
  {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwight-chip-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime T0 = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static ProjectRecord P(string id, string name, params (string doc, string used)[] files)
    {
      var p = new ProjectRecord { Id = id, Name = name, CreatedUtc = "2026-12-01T00:00:00Z" };
      foreach (var f in files) { p.Files.Add(f.doc); p.LastUsed[f.doc] = f.used; }
      return p;
    }

    [Fact]
    public void A_chat_is_in_its_own_choice_else_the_files_last_used_project_else_none()
    {
      var all = new List<ProjectRecord> { P("a", "Tower", ("d1", "2026-12-10T00:00:00Z")), P("b", "Pavilion", ("d1", "2026-12-12T00:00:00Z")) };
      Assert.Equal("b", ProjectChip.Effective(new ProjectChipInput { Projects = all, DocumentKey = "d1" }).Id);       // last used
      Assert.Equal("a", ProjectChip.Effective(new ProjectChipInput { Projects = all, DocumentKey = "d1", ThreadProjectId = "a" }).Id);
      Assert.Null(ProjectChip.Effective(new ProjectChipInput { Projects = all, DocumentKey = "d1", ThreadProjectId = "" }));   // "No project"
      Assert.Null(ProjectChip.Effective(new ProjectChipInput { Projects = all, DocumentKey = "d1", ThreadProjectId = "gone" }));
      Assert.Null(ProjectChip.Effective(new ProjectChipInput { Projects = all, DocumentKey = "d9" }));
      Assert.Null(ProjectChip.Effective(new ProjectChipInput { Projects = all }));
    }

    [Fact]
    public void The_card_shows_only_for_a_first_chat_on_a_file_in_no_project_never_declined()
    {
      var all = new List<ProjectRecord> { P("a", "Tower", ("d1", "2026-12-10T00:00:00Z")) };
      ProjectChipInput I() => new ProjectChipInput { Projects = all, DocumentKey = "d2", FilePath = @"E:\Jobs\Tower\b.gh" };
      Assert.True(ProjectChip.CardShows(I()));
      var i = I(); i.HasTurns = true; Assert.False(ProjectChip.CardShows(i));
      i = I(); i.FileMarkedNoProject = true; Assert.False(ProjectChip.CardShows(i));
      i = I(); i.ThreadProjectId = ""; Assert.False(ProjectChip.CardShows(i));
      i = I(); i.Incognito = true; Assert.False(ProjectChip.CardShows(i));
      i = I(); i.DocumentKey = "d1"; Assert.False(ProjectChip.CardShows(i));   // already in a project
      i = I(); i.DocumentKey = null; Assert.False(ProjectChip.CardShows(i));   // no file

      var card = ProjectChip.Json(I())["card"];
      Assert.Equal("a", (string)card["suggestId"]);
      Assert.Equal("Tower", (string)card["suggestName"]);
      Assert.Equal("Tower", (string)card["newName"]);
      Assert.Null(ProjectChip.Json(new ProjectChipInput { Projects = new List<ProjectRecord>(), DocumentKey = "d2" })["card"]["suggestId"]);
    }

    [Fact]
    public void The_chip_lists_the_files_projects_then_recent_ones_then_the_actions()
    {
      var all = new List<ProjectRecord>
      {
        P("a", "Tower", ("d1", "2026-12-10T00:00:00Z")),
        P("b", "Pavilion", ("d2", "2026-12-12T00:00:00Z")),
        P("c", "Kiosk"),
      };
      var j = ProjectChip.Json(new ProjectChipInput { Projects = all, DocumentKey = "d1" });
      Assert.Equal("Tower", (string)j["text"]);
      var ids = ((JsonArray)j["choices"]).Select(c => (string)c["id"]).ToArray();
      Assert.Equal(new[] { "p:a", "p:b", "p:c", "none", "new", "incognito", "manage" }, ids);
      Assert.True((bool)j["choices"][0]["on"]);
      Assert.Equal("This file's projects", (string)j["choices"][0]["group"]);
      Assert.Equal("Recent projects", (string)j["choices"][1]["group"]);
      Assert.Null(j["card"]);

      var none = ProjectChip.Json(new ProjectChipInput { Projects = all, DocumentKey = "d1", ThreadProjectId = "" });
      Assert.Equal(ProjectChip.NoProject, (string)none["text"]);

      var pc = ProjectChip.Json(new ProjectChipInput { Projects = all, ThreadProjectId = "b", ProjectChat = true });
      Assert.Equal("Pavilion", (string)pc["text"]);
      Assert.Equal(new[] { "incognito", "manage" }, ((JsonArray)pc["choices"]).Select(c => (string)c["id"]).ToArray());   // a project chat stays put
      Assert.Null(pc["card"]);

      var incog = ProjectChip.Json(new ProjectChipInput { Projects = all, DocumentKey = "d1", Incognito = true });
      Assert.Equal(ProjectChip.WithoutMemory, (string)incog["text"]);
      Assert.True((bool)incog["incognito"]);
      Assert.Equal(new[] { "incognito", "manage" }, ((JsonArray)incog["choices"]).Select(c => (string)c["id"]).ToArray());
    }

    [Fact]
    public void Names_stay_unique_and_a_declined_file_is_remembered()
    {
      ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      Assert.Equal("Tower 2", ProjectStore.UniqueName(_dir, "Tower"));
      Assert.Equal("Kiosk", ProjectStore.UniqueName(_dir, "Kiosk"));
      Assert.Equal("New project", ProjectStore.UniqueName(_dir, "  "));

      Assert.False(ProjectStore.IsMarkedNoProject(_dir, "doc-1"));
      ProjectStore.MarkNoProject(_dir, "doc-1");
      ProjectStore.MarkNoProject(_dir, "doc-1");
      ProjectStore.MarkNoProject(_dir, "../x");
      Assert.True(ProjectStore.IsMarkedNoProject(_dir, "doc-1"));
      Assert.False(ProjectStore.IsMarkedNoProject(_dir, "doc-2"));
      Assert.Single(ProjectStore.List(_dir));   // the mark is not a project
    }

    private ToolResult Run(MemoryContext c, string json) => MemoryStore.Run((JsonObject)JsonNode.Parse(json), c, () => T0);

    [Fact]
    public void Undo_puts_back_what_the_save_found_only_while_the_file_still_holds_what_it_left()
    {
      ProjectStore.Create(_dir, "Tower", T0, () => "p1");
      var ctx = new MemoryContext { BaseDir = _dir, ProjectId = "p1", ProjectName = "Tower", DocumentKey = "doc-1" };
      Assert.True(Run(ctx, "{\"command\":\"create\",\"path\":\"/project/project.md\",\"file_text\":\"one\\n\"}").Ok);
      var mark = MemoryStore.Mark();
      Assert.True(Run(ctx, "{\"command\":\"insert\",\"path\":\"/project/project.md\",\"insert_line\":1,\"insert_text\":\"two\"}").Ok);
      var writes = MemoryStore.Since(mark).Where(w => w.File.StartsWith(_dir, StringComparison.Ordinal)).ToList();   // other test classes write too
      Assert.Single(writes);
      Assert.Equal("Saved to project memory", ProjectChip.ChipWords(writes[0].Path));
      var file = writes[0].File;
      Assert.Contains("two", File.ReadAllText(file));

      Assert.Null(MemoryStore.Undo(writes[0].Id));
      Assert.Equal("one\n", File.ReadAllText(file));
      Assert.Null(MemoryStore.Undo(writes[0].Id));   // twice is still done

      var mark2 = MemoryStore.Mark();
      Assert.True(Run(ctx, "{\"command\":\"insert\",\"path\":\"/project/project.md\",\"insert_line\":1,\"insert_text\":\"three\"}").Ok);
      var w2 = MemoryStore.Since(mark2).Single(w => w.File.StartsWith(_dir, StringComparison.Ordinal));
      File.WriteAllText(file, "the person changed it");
      Assert.Equal(MemoryStore.UndoChanged, MemoryStore.Undo(w2.Id));
      Assert.Equal("the person changed it", File.ReadAllText(file));
      Assert.Equal(MemoryStore.UndoGone, MemoryStore.Undo(-5));
    }

    [Fact]
    public void Edit_in_place_saves_the_persons_text_but_never_a_secret_or_past_the_cap()
    {
      Assert.Null(MemoryOverview.Save(_dir, "user", "I work in metres.\r\nI like short answers."));
      Assert.Equal("I work in metres.\nI like short answers.", MemoryOverview.Read(_dir, "user"));
      var refused = MemoryOverview.Save(_dir, "user", "I work in metres.\nmy key sk-" + "ant-api03-abcdefghijklmnopqrstuvwxyz0123456789");
      Assert.NotNull(refused);
      Assert.StartsWith("Not saved", refused);
      Assert.Equal("I work in metres.\nI like short answers.", MemoryOverview.Read(_dir, "user"));
      Assert.StartsWith("Not saved", MemoryOverview.Save(_dir, "user", new string('x', MemoryPaths.MaxFileBytes + 1)));
      Assert.NotNull(MemoryOverview.Save(_dir, "project:zzzz", "x"));
      Assert.Null(MemoryOverview.Read(_dir, "nonsense"));
    }

    [Fact]
    public void A_chats_scope_holds_for_its_turn_and_ends_with_it()
    {
      Assert.Null(ChatMemory.Current);
      var s = new ChatMemoryScope { ProjectId = "p1", Incognito = true };
      using (ChatMemory.Enter(s)) Assert.Same(s, ChatMemory.Current);
      Assert.Null(ChatMemory.Current);
    }

    [Fact]
    public void The_resume_card_shows_the_note_the_last_three_changes_that_stand_and_continue()
    {
      var now = new DateTime(2026, 12, 13, 12, 0, 0, DateTimeKind.Utc);
      var changes = new[]
      {
        new ResumeChange { Words = "first", Utc = "2026-12-13T08:00:00Z" },
        new ResumeChange { Words = "second", Utc = "2026-12-13T09:00:00Z" },
        new ResumeChange { Words = "undone", Utc = "2026-12-13T11:30:00Z", Reverted = true },
        new ResumeChange { Words = "third", Utc = "2026-12-13T10:00:00Z" },
        new ResumeChange { Words = "fourth", Utc = "2026-12-13T11:00:00Z" },
        new ResumeChange { Words = " ", Utc = "2026-12-13T11:59:00Z" },
      };
      var j = ResumeCard.Json("  Panels done to level 12.\n", changes, 2, now);
      Assert.Equal("Panels done to level 12.", (string)j["note"]);
      Assert.Equal(new[] { "fourth", "third", "second" }, ((JsonArray)j["changes"]).Select(c => (string)c["words"]).ToArray());
      Assert.Equal("1 h ago", (string)j["changes"][0]["ago"]);
      Assert.Equal(2, (int)j["open"]);
      Assert.Null(ResumeCard.Json("N", changes, -1, now)["open"]);
      Assert.Null(ResumeCard.Json("  ", changes, 0, now));
      Assert.Equal("yesterday", ResumeCard.Ago("2026-12-12T11:00:00Z", now));
      Assert.Equal("", ResumeCard.Ago("nonsense", now));
    }

    [Fact]
    public void The_project_page_lists_its_files_newest_first_by_the_name_last_seen()
    {
      ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      ProjectStore.AddFile(_dir, "aaaa", "doc-1", T0, @"E:\Jobs\Tower\massing.gh");
      ProjectStore.AddFile(_dir, "aaaa", "doc-2", T0.AddDays(1));
      var page = MemoryOverview.ProjectJson(_dir, "aaaa");
      Assert.Equal("Tower", (string)page["name"]);
      Assert.Equal("doc-2", (string)page["files"][0]["doc"]);
      Assert.Equal("A file not seen on this computer", (string)page["files"][0]["name"]);
      Assert.Equal("massing.gh", (string)page["files"][1]["name"]);
      Assert.Equal("last opened 2026-12-13", (string)page["files"][1]["last"]);
      Assert.Null(MemoryOverview.ProjectJson(_dir, "zzzz"));
      Assert.Null(MemoryOverview.ProjectJson(_dir, "../x"));
    }

    [Fact]
    public void A_verb_with_no_memory_hook_sends_its_system_text_unchanged()
    {
      Assert.Null(Dwight.Llm.StructuredOutput.VerbMemory);   // only the plugin sets it; the tests never do
      Assert.Equal("SYSTEM", Dwight.Llm.StructuredOutput.WithVerbMemory("SYSTEM"));
      Assert.Equal("Who you are", MemoryPreamble.ForVerb("Who you are").Split('\n')[1]);
      Assert.Equal("", MemoryPreamble.ForVerb(""));
    }
  }
}
