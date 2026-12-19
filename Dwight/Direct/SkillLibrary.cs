using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>One skill: a folder under <c>Dwight/Skills/</c> in the open Agent Skills format (SKILL.md with name and description
  /// frontmatter, then the body), and the reference files it ships beside it.</summary>
  internal sealed class Skill
  {
    public string Name { get; set; }
    public string Description { get; set; }
    public string Body { get; set; }

    /// <summary>Brief GQ: the SKILL.md exactly as shipped, served byte for byte over MCP (its digest is computed from these bytes).</summary>
    public string Raw { get; set; }

    /// <summary>Brief GQ: every frontmatter field as written, in order (SEP-2640 asks for all of them, unchanged).</summary>
    public List<KeyValuePair<string, string>> Frontmatter { get; } = new List<KeyValuePair<string, string>>();

    /// <summary>The skill's other files, by their path inside the skill folder with forward slashes (e.g. "references/paths.md").</summary>
    public SortedDictionary<string, string> Files { get; } = new SortedDictionary<string, string>(StringComparer.Ordinal);
  }

  /// <summary>
  /// THE SKILL LIBRARY (phase 15, Brief GN): Dwight's generic know-how, shipped inside the .gha as embedded resources and served by one
  /// read-only tool, <c>dw_guide</c>, on the shared surface, so the API chat, Claude Code mode and any MCP client read the same words.
  /// The catalogue (one line per skill) rides in the MCP <c>instructions</c> and in the direct turn's system prompt, so an agent knows
  /// what there is before it asks. GH-free: tests hold every skill to the format and to the real tool names.
  /// </summary>
  internal static class SkillLibrary
  {
    /// <summary>Every skill file is embedded with the logical name <c>Dwight.Skills/&lt;skill&gt;/&lt;path&gt;</c> (the csproj sets it).</summary>
    public const string ResourcePrefix = "Dwight.Skills/";
    public const string SkillFile = "SKILL.md";
    public const int MaxDescription = 200, MaxCatalogue = 2000, MaxNameLength = 64;

    /// <summary>The line that makes an agent actually open a skill (agents skip a bare list), first in the catalogue.</summary>
    public const string CatalogueHead =
      "Dwight's skills: before a task one of these covers, call dw_guide with its name and follow it.";

    /// <summary>Brief GQ: the same instruction for a client that lists Dwight's skills itself over the MCP Skills extension.</summary>
    public const string NativeHead =
      "Dwight's skills are listed by your client: before a task one of them covers, load that skill and follow it.";

    private static IReadOnlyList<Skill> _all;

    public static IReadOnlyList<Skill> All() => _all ?? (_all = Load(FromResources(typeof(SkillLibrary).Assembly), null));

    public static Skill Find(string name) =>
      string.IsNullOrWhiteSpace(name) ? null : All().FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The catalogue: the head line, then one line per skill, name and description.</summary>
    public static string Catalogue() => Catalogue(All());

    public static string Catalogue(IEnumerable<Skill> skills)
    {
      var sb = new StringBuilder(CatalogueHead);
      foreach (var s in skills) sb.Append("\n- ").Append(s.Name).Append(": ").Append(s.Description);
      return sb.ToString();
    }

    // ---- loading --------------------------------------------------------------------------------------------------

    /// <summary>Every embedded skill file, keyed by its path under the library ("gh-data-trees/SKILL.md").</summary>
    internal static Dictionary<string, string> FromResources(Assembly asm)
    {
      var files = new Dictionary<string, string>(StringComparer.Ordinal);
      foreach (var res in asm.GetManifestResourceNames())
      {
        if (!res.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
        using (var stream = asm.GetManifestResourceStream(res))
        {
          if (stream == null) continue;
          using (var reader = new StreamReader(stream, Encoding.UTF8))
            files[res.Substring(ResourcePrefix.Length).Replace('\\', '/')] = reader.ReadToEnd();
        }
      }
      return files;
    }

    /// <summary>Build the skills from their files. A folder whose SKILL.md is missing or malformed is left out, and the reason is added
    /// to <paramref name="problems"/> when one is given (the tests read it; the plugin serves what is sound).</summary>
    internal static List<Skill> Load(IDictionary<string, string> files, List<string> problems)
    {
      var byFolder = new SortedDictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);
      foreach (var kv in files)
      {
        var slash = kv.Key.IndexOf('/');
        if (slash <= 0) { problems?.Add("\"" + kv.Key + "\" is not inside a skill folder."); continue; }
        var folder = kv.Key.Substring(0, slash);
        if (!byFolder.TryGetValue(folder, out var inner)) byFolder[folder] = inner = new Dictionary<string, string>(StringComparer.Ordinal);
        inner[kv.Key.Substring(slash + 1)] = kv.Value;
      }

      var skills = new List<Skill>();
      foreach (var folder in byFolder)
      {
        if (!folder.Value.TryGetValue(SkillFile, out var text)) { problems?.Add(folder.Key + ": no " + SkillFile + "."); continue; }
        var problem = Parse(text, out var name, out var description, out var body);
        if (problem == null && !string.Equals(name, folder.Key, StringComparison.Ordinal))
          problem = "the name \"" + name + "\" does not match its folder.";
        if (problem == null && !ValidName(name)) problem = "the name must be lowercase letters, digits and hyphens, at most " + MaxNameLength + ".";
        if (problem == null && description.Length > MaxDescription) problem = "the description is over " + MaxDescription + " characters.";
        if (problem != null) { problems?.Add(folder.Key + ": " + problem); continue; }
        var skill = new Skill { Name = name, Description = description, Body = body, Raw = text };
        skill.Frontmatter.AddRange(FrontmatterOf(text));
        foreach (var f in folder.Value) if (f.Key != SkillFile) skill.Files[f.Key] = f.Value;
        skills.Add(skill);
      }
      return skills;
    }

    internal static bool ValidName(string name) =>
      !string.IsNullOrEmpty(name) && name.Length <= MaxNameLength && name[0] != '-' && name[name.Length - 1] != '-' &&
      name.All(c => (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-');

    /// <summary>Split a SKILL.md into its frontmatter's name and description and the body. Returns the problem, or null.</summary>
    internal static string Parse(string text, out string name, out string description, out string body)
    {
      name = description = body = null;
      var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
      if (lines.Length == 0 || lines[0].Trim() != "---") return "it does not open with --- frontmatter.";
      var end = -1;
      for (var i = 1; i < lines.Length; i++) if (lines[i].Trim() == "---") { end = i; break; }
      if (end < 0) return "its frontmatter is not closed with ---.";
      for (var i = 1; i < end; i++)
      {
        var colon = lines[i].IndexOf(':');
        if (colon <= 0) continue;
        var key = lines[i].Substring(0, colon).Trim();
        var value = Unquote(lines[i].Substring(colon + 1).Trim());
        if (key == "name") name = value;
        else if (key == "description") description = value;
      }
      if (string.IsNullOrWhiteSpace(name)) return "the frontmatter has no name.";
      if (string.IsNullOrWhiteSpace(description)) return "the frontmatter has no description.";
      body = string.Join("\n", lines.Skip(end + 1)).Trim('\n') + "\n";
      return null;
    }

    /// <summary>Brief GQ: the frontmatter's key: value lines, in order, values unquoted. Lines without a key are skipped.</summary>
    internal static List<KeyValuePair<string, string>> FrontmatterOf(string text)
    {
      var list = new List<KeyValuePair<string, string>>();
      var lines = (text ?? "").Replace("\r\n", "\n").Split('\n');
      if (lines.Length == 0 || lines[0].Trim() != "---") return list;
      for (var i = 1; i < lines.Length && lines[i].Trim() != "---"; i++)
      {
        var colon = lines[i].IndexOf(':');
        if (colon <= 0 || char.IsWhiteSpace(lines[i][0])) continue;
        list.Add(new KeyValuePair<string, string>(lines[i].Substring(0, colon).Trim(), Unquote(lines[i].Substring(colon + 1).Trim())));
      }
      return list;
    }

    private static string Unquote(string v) =>
      v.Length >= 2 && ((v[0] == '"' && v[v.Length - 1] == '"') || (v[0] == '\'' && v[v.Length - 1] == '\'')) ? v.Substring(1, v.Length - 2) : v;

    // ---- dw_guide ----------------------------------------------------------------------------------------------

    /// <summary><c>dw_guide</c>: the catalogue, one skill's body, or one of its files. Read-only, no document needed.</summary>
    public static ToolResult Guide(JsonObject args) => Guide(args, All());

    internal static ToolResult Guide(JsonObject args, IReadOnlyList<Skill> skills)
    {
      var name = Str(args, "name");
      var file = Str(args, "file");
      if (string.IsNullOrWhiteSpace(name))
      {
        if (!string.IsNullOrWhiteSpace(file)) return ToolResult.Fail(ToolErrors.InvalidArgs, "Give the skill's name with the file.");
        var list = new JsonArray();
        foreach (var s in skills) list.Add(new JsonObject { ["name"] = s.Name, ["description"] = s.Description });
        return ToolResult.Success(new JsonObject { ["skills"] = list, ["next"] = "Call dw_guide with a name to read that skill." });
      }

      var skill = skills.FirstOrDefault(s => string.Equals(s.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
      if (skill == null)
        return ToolResult.Fail(ToolErrors.InvalidArgs, "No skill named \"" + name + "\". The skills are: " + string.Join(", ", skills.Select(s => s.Name)) + ".");

      if (string.IsNullOrWhiteSpace(file))
      {
        var answer = new JsonObject { ["name"] = skill.Name, ["description"] = skill.Description, ["body"] = skill.Body };
        if (skill.Files.Count > 0) answer["files"] = new JsonArray(skill.Files.Keys.Select(k => (JsonNode)JsonValue.Create(k)).ToArray());
        return ToolResult.Success(answer);
      }

      // Only a file the skill holds, named exactly: no "..", no absolute path, no reaching into another skill or onto the disk.
      var path = file.Trim().Replace('\\', '/');
      if (path.StartsWith("/", StringComparison.Ordinal) || path.Contains("..") || path.Contains(":") || !skill.Files.TryGetValue(path, out var content))
        return ToolResult.Fail(ToolErrors.InvalidArgs, "The skill \"" + skill.Name + "\" has no file \"" + file + "\"." +
          (skill.Files.Count > 0 ? " Its files are: " + string.Join(", ", skill.Files.Keys) + "." : " It has no files besides its body."));
      return ToolResult.Success(new JsonObject { ["name"] = skill.Name, ["file"] = path, ["content"] = content });
    }

    private static string Str(JsonObject a, string k) { try { return (a?[k] as JsonValue)?.GetValue<string>(); } catch { return null; } }
  }
}
