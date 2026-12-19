using System;
using System.IO;
using System.Linq;
using Dwight.Memory;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GP: the first-chat card's suggestion, the name it offers, and what Settings lists and clears.</summary>
  public class MemoryPreviewTests : IDisposable
  {
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dwight-preview-tests-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime T0 = new DateTime(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void The_Memory_page_shows_a_file_as_the_lines_it_knows()
    {
      // Tharun, 18 Dec: Settings' Memory page shows what Dwight knows; front matter, blank lines and Markdown's marks are left out.
      var text = "---\nname: user\n---\n# About you\n\n- Architect in Coimbatore\n* Likes short answers\n1. Rhino 8\n- [x] Metres\n> quoted\n";
      Assert.Equal(new[] { "About you", "Architect in Coimbatore", "Likes short answers", "Rhino 8", "Metres", "quoted" }, MemoryOverview.Lines(text));
      Assert.Empty(MemoryOverview.Lines(""));
      Assert.Empty(MemoryOverview.Lines(null));
      var longLine = MemoryOverview.Lines(new string('a', 500)).Single();
      Assert.Equal(MemoryOverview.MaxShownChars, longLine.Length);
      Assert.EndsWith("\u2026", longLine);
      Assert.Equal(MemoryOverview.MaxShownLines, MemoryOverview.Lines(string.Join("\n", Enumerable.Range(0, 200).Select(n => "line " + n))).Count);

      Directory.CreateDirectory(Path.Combine(_dir, "user"));
      File.WriteAllText(Path.Combine(_dir, "user", "user.md"), "- Tharun\n");
      var json = MemoryOverview.Json(MemoryOverview.List(_dir)).ToJsonString();
      Assert.Contains("\"lines\":[\"Tharun\"]", json);
      Assert.Contains("\"lines\":[]", json);   // workflow, empty
    }

    [Fact]
    public void The_card_suggests_the_project_of_a_file_in_the_same_folder_else_the_most_recent()
    {
      ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      ProjectStore.Create(_dir, "Pavilion", T0.AddMinutes(1), () => "bbbb");
      Assert.Equal("bbbb", ProjectStore.Suggest(ProjectStore.List(_dir), @"E:\Jobs\New\x.gh").Id);   // nothing used yet: the newest

      ProjectStore.AddFile(_dir, "aaaa", "doc-1", T0.AddHours(1), @"E:\Jobs\Tower\massing.gh");
      ProjectStore.AddFile(_dir, "bbbb", "doc-2", T0.AddHours(2), @"E:\Jobs\Pavilion\roof.gh");
      Assert.Equal("aaaa", ProjectStore.Suggest(ProjectStore.List(_dir), @"E:\Jobs\Tower\facade.gh").Id);   // same folder wins over recency
      Assert.Equal("aaaa", ProjectStore.Suggest(ProjectStore.List(_dir), "E:/Jobs/Tower/facade.gh").Id);
      Assert.Equal("bbbb", ProjectStore.Suggest(ProjectStore.List(_dir), @"E:\Elsewhere\x.gh").Id);       // else the most recently used
      Assert.Equal("bbbb", ProjectStore.Suggest(ProjectStore.List(_dir), null).Id);
      Assert.Null(ProjectStore.Suggest(Enumerable.Empty<ProjectRecord>(), @"E:\a\b.gh"));
    }

    [Theory]
    [InlineData(@"E:\Jobs\Tower\massing.gh", "Tower")]
    [InlineData("E:/Jobs/Pavilion/roof.gh", "Pavilion")]
    [InlineData(@"C:\x.gh", "New project")]
    [InlineData("x.gh", "New project")]
    [InlineData(null, "New project")]
    public void A_new_project_is_offered_under_its_folder_name(string path, string name) => Assert.Equal(name, ProjectStore.NameFromFolder(path));

    [Fact]
    public void Settings_lists_workflow_you_and_each_project_and_clears_only_what_it_names()
    {
      ProjectStore.Create(_dir, "Tower", T0, () => "aaaa");
      Directory.CreateDirectory(Path.Combine(_dir, "user"));
      File.WriteAllText(Path.Combine(_dir, "user", "user.md"), "hello");
      var list = MemoryOverview.List(_dir);
      Assert.Equal(new[] { "workflow", "user", "project:aaaa" }, list.Select(e => e.Key).ToArray());
      Assert.Equal(5, list[1].Bytes);
      Assert.Equal("Empty", MemoryOverview.SizeWords(0));
      Assert.Equal("5 bytes", MemoryOverview.SizeWords(5));
      Assert.Equal("2.0 KB", MemoryOverview.SizeWords(2048));

      Assert.Null(MemoryOverview.FileFor(_dir, "project:../../x"));
      Assert.Null(MemoryOverview.FileFor(_dir, "project:zzzz"));
      Assert.Null(MemoryOverview.FileFor(_dir, "C:\\Windows\\win.ini"));
      Assert.False(MemoryOverview.Clear(_dir, "nonsense"));
      Assert.True(MemoryOverview.Clear(_dir, "user"));
      Assert.Equal("", File.ReadAllText(Path.Combine(_dir, "user", "user.md")));
      var json = MemoryOverview.Json(MemoryOverview.List(_dir));
      Assert.True((bool)json[1]["empty"]);
    }
  }
}
