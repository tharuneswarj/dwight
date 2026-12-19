using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dwight.Agent;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GN: the skill library is held to the Agent Skills format, to the size of the catalogue, and to the real tool
  /// names (rule 10: a skill that names a tool is a claim that the tool exists).</summary>
  public class SkillLibraryTests
  {
    private static readonly string[] Expected =
    {
      "dwight-working-loop", "gh-build-a-definition", "gh-data-out", "gh-data-trees", "gh-debug", "gh-document-a-definition",
      "gh-performance", "gh-plugins", "gh-scripting", "rhino-bake-and-export", "rhino-checks", "rhino-commands",
    };

    private static List<Skill> LoadAll(out List<string> problems)
    {
      problems = new List<string>();
      return SkillLibrary.Load(SkillLibrary.FromResources(typeof(SkillLibrary).Assembly), problems);
    }

    [Fact]
    public void Every_shipped_skill_parses_and_its_name_matches_its_folder()
    {
      var skills = LoadAll(out var problems);
      Assert.Empty(problems);
      Assert.Equal(Expected, skills.Select(s => s.Name).ToArray());
      foreach (var s in skills)
      {
        Assert.True(SkillLibrary.ValidName(s.Name), s.Name);
        Assert.InRange(s.Description.Length, 20, SkillLibrary.MaxDescription);
        Assert.False(string.IsNullOrWhiteSpace(s.Body), s.Name + " has no body");
        Assert.DoesNotContain("\u2014", s.Body);   // hyphens, never em dashes
        Assert.DoesNotContain("\u2014", s.Description);
      }
    }

    /// <summary>Brief GQ gate finding 1: Claude Code parses the frontmatter as YAML, and an unquoted value holding ": " fails to parse,
    /// so the skill loads with no name or description. Every value must be a plain scalar YAML reads as itself, or double-quoted
    /// with nothing inside that needs escaping.</summary>
    [Fact]
    public void Every_frontmatter_value_is_valid_yaml_that_reads_back_as_written()
    {
      foreach (var skill in SkillLibrary.All())
        foreach (var line in skill.Raw.Replace("\r\n", "\n").Split('\n').Skip(1).TakeWhile(l => l.Trim() != "---"))
        {
          var colon = line.IndexOf(':');
          if (colon <= 0) continue;
          var raw = line.Substring(colon + 1).Trim();
          var where = skill.Name + ": " + line;
          if (raw.StartsWith("\"", StringComparison.Ordinal))
          {
            Assert.True(raw.Length >= 2 && raw.EndsWith("\"", StringComparison.Ordinal), where);
            var inner = raw.Substring(1, raw.Length - 2);
            Assert.DoesNotContain("\"", inner);
            Assert.DoesNotContain("\\", inner);
          }
          else
          {
            Assert.DoesNotContain(": ", raw);
            Assert.DoesNotContain(" #", raw);
            Assert.False(raw.Length > 0 && "[]{}&*!|>'%@`#,?-".IndexOf(raw[0]) >= 0, where);
          }
        }
    }

    [Fact]
    public void The_catalogue_is_short_and_names_every_skill()
    {
      var cat = SkillLibrary.Catalogue();
      Assert.True(cat.Length < SkillLibrary.MaxCatalogue, "catalogue is " + cat.Length + " characters");
      Assert.StartsWith(SkillLibrary.CatalogueHead, cat, StringComparison.Ordinal);
      Assert.Contains("dw_guide", SkillLibrary.CatalogueHead);
      foreach (var s in SkillLibrary.All()) Assert.Contains("- " + s.Name + ": " + s.Description, cat);
    }

    [Fact]
    public void Every_tool_a_skill_names_exists_on_the_surface()
    {
      var known = new HashSet<string>(DirectToolCatalog.All().Select(d => d.Name)) { DirectToolCatalog.RunPython };   // Rhino 7 hides it, the skills say so
      foreach (var s in SkillLibrary.All())
        foreach (var text in new[] { s.Body }.Concat(s.Files.Values))
          foreach (Match m in Regex.Matches(text, @"\b(?:gh|rh|dw)_[a-z_]+"))
            Assert.True(known.Contains(m.Value), s.Name + " names " + m.Value + ", which is no tool");
    }

    [Fact]
    public void Every_skill_a_skill_points_to_exists()
    {
      var names = new HashSet<string>(SkillLibrary.All().Select(s => s.Name));
      foreach (var s in SkillLibrary.All())
        foreach (Match m in Regex.Matches(s.Body, @"`((?:gh|rhino|dwight)-[a-z-]+)`"))
          Assert.True(names.Contains(m.Groups[1].Value), s.Name + " points to " + m.Groups[1].Value + ", which is no skill");
    }

    [Fact]
    public void Every_file_a_skill_ships_is_named_in_its_body_and_every_named_file_ships()
    {
      foreach (var s in SkillLibrary.All())
      {
        foreach (var f in s.Files.Keys) Assert.Contains(f, s.Body);
        foreach (Match m in Regex.Matches(s.Body, @"references/[A-Za-z0-9._-]+")) Assert.True(s.Files.ContainsKey(m.Value), s.Name + " names " + m.Value);
      }
      Assert.Contains("references/paths.md", SkillLibrary.Find("gh-data-trees").Files.Keys);
    }

    [Fact]
    public void Dw_guide_lists_reads_a_skill_and_reads_its_file()
    {
      var list = SkillLibrary.Guide(new JsonObject());
      Assert.True(list.Ok);
      Assert.Equal(SkillLibrary.All().Count, ((JsonArray)list.Result["skills"]).Count);

      var one = SkillLibrary.Guide(new JsonObject { ["name"] = "GH-Data-Trees" });
      Assert.True(one.Ok);
      Assert.Equal("gh-data-trees", (string)one.Result["name"]);
      Assert.Contains("graft", (string)one.Result["body"]);
      Assert.Equal("references/paths.md", (string)((JsonArray)one.Result["files"])[0]);

      var file = SkillLibrary.Guide(new JsonObject { ["name"] = "gh-data-trees", ["file"] = "references/paths.md" });
      Assert.True(file.Ok);
      Assert.Contains("Path Mapper", (string)file.Result["content"]);
    }

    [Theory]
    [InlineData("../x")]
    [InlineData("../dwight-working-loop/SKILL.md")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\win.ini")]
    [InlineData("references/../SKILL.md")]
    [InlineData("references/missing.md")]
    [InlineData("SKILL.md")]
    public void Dw_guide_refuses_any_path_the_skill_does_not_hold(string path)
    {
      var r = SkillLibrary.Guide(new JsonObject { ["name"] = "gh-data-trees", ["file"] = path });
      Assert.False(r.Ok);
      Assert.Equal(ToolErrors.InvalidArgs, r.Code);
    }

    [Fact]
    public void Dw_guide_refuses_an_unknown_skill_and_names_the_real_ones()
    {
      var r = SkillLibrary.Guide(new JsonObject { ["name"] = "kangaroo-secrets" });
      Assert.False(r.Ok);
      Assert.Contains("gh-data-trees", r.Message);
      Assert.False(SkillLibrary.Guide(new JsonObject { ["file"] = "references/paths.md" }).Ok);
    }

    [Fact]
    public void Dw_guide_is_a_read_on_the_shared_surface()
    {
      var d = DirectToolCatalog.Find(DirectToolCatalog.Guide);
      Assert.NotNull(d);
      Assert.False(d.Mutates);
      Assert.False(d.Solves);
      Assert.False(DirectToolCatalog.Acts(DirectToolCatalog.Guide));
    }

    [Fact]
    public void Malformed_skills_are_left_out_with_a_reason()
    {
      var problems = new List<string>();
      var skills = SkillLibrary.Load(new Dictionary<string, string>
      {
        ["good-one/SKILL.md"] = "---\nname: good-one\ndescription: A sound skill for the test.\n---\n# Body\n",
        ["wrong-name/SKILL.md"] = "---\nname: other\ndescription: Name differs.\n---\nbody",
        ["no-front/SKILL.md"] = "# no frontmatter",
        ["no-desc/SKILL.md"] = "---\nname: no-desc\n---\nbody",
        ["long-desc/SKILL.md"] = "---\nname: long-desc\ndescription: " + new string('x', 201) + "\n---\nbody",
        ["Bad_Name/SKILL.md"] = "---\nname: Bad_Name\ndescription: Bad characters.\n---\nbody",
        ["no-skill/references/a.md"] = "orphan",
        ["loose.md"] = "not in a folder",
      }, problems);
      Assert.Equal(new[] { "good-one" }, skills.Select(s => s.Name).ToArray());
      Assert.Equal(7, problems.Count);
    }
  }
}
