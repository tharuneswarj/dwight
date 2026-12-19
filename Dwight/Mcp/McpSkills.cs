using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Dwight.Direct;

namespace Dwight.Mcp
{
  /// <summary>
  /// BRIEF GQ: Dwight's skill library over the Skills extension (SEP-2640, <c>io.modelcontextprotocol/skills</c>), modern era only.
  /// <c>skills/list</c> and <c>skills/get</c> give each skill's frontmatter and its complete manifest (every file's URI, SHA-256
  /// digest and byte size); <c>resources/read</c> serves the files. The digest is computed from the exact UTF-8 bytes served, so a
  /// host's check passes by construction. Read-only and GH-free.
  /// </summary>
  internal static class McpSkills
  {
    public const string Scheme = "skill://";
    public const string MimeType = "text/markdown";

    /// <summary>The URI of one file in one skill: <c>skill://&lt;name&gt;/&lt;path&gt;</c>.</summary>
    public static string Uri(Skill s, string path) => Scheme + s.Name + "/" + path;

    /// <summary>Every file of a skill, SKILL.md first, as (path, text).</summary>
    public static IEnumerable<KeyValuePair<string, string>> FilesOf(Skill s)
    {
      yield return new KeyValuePair<string, string>(SkillLibrary.SkillFile, s.Raw ?? "");
      foreach (var f in s.Files) yield return f;
    }

    public static byte[] Bytes(string text) => new UTF8Encoding(false).GetBytes(text ?? "");

    public static string Digest(string text)
    {
      using (var sha = SHA256.Create())
        return "sha256:" + string.Concat(sha.ComputeHash(Bytes(text)).Select(b => b.ToString("x2")));
    }

    /// <summary>One skill's entry: the SKILL.md URI, every frontmatter field unchanged, and the manifest.</summary>
    public static JsonObject Entry(Skill s)
    {
      var front = new JsonObject();
      foreach (var kv in s.Frontmatter) front[kv.Key] = kv.Value;
      var manifest = new JsonArray();
      foreach (var f in FilesOf(s))
        manifest.Add(new JsonObject { ["uri"] = Uri(s, f.Key), ["digest"] = Digest(f.Value), ["size"] = Bytes(f.Value).Length });
      return new JsonObject { ["uri"] = Uri(s, SkillLibrary.SkillFile), ["frontmatter"] = front, ["resources"] = manifest };
    }

    /// <summary>Find a file by URI: its skill and text, or false.</summary>
    public static bool TryFind(IReadOnlyList<Skill> skills, string uri, out Skill skill, out string path, out string text)
    {
      skill = null; path = text = null;
      if (string.IsNullOrEmpty(uri) || !uri.StartsWith(Scheme, StringComparison.Ordinal)) return false;
      var rest = uri.Substring(Scheme.Length);
      var slash = rest.IndexOf('/');
      if (slash <= 0) return false;
      var name = rest.Substring(0, slash);
      var p = rest.Substring(slash + 1);
      skill = skills.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
      if (skill == null) return false;
      foreach (var f in FilesOf(skill))
        if (string.Equals(f.Key, p, StringComparison.Ordinal)) { path = f.Key; text = f.Value; return true; }
      skill = null;
      return false;
    }

    private static string Uri(McpProtocol.Request req) =>
      req.Params?["uri"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Result(McpProtocol.Request req, JsonObject result) =>
      new JsonObject { ["jsonrpc"] = "2.0", ["id"] = req.Id?.DeepClone(), ["result"] = result }.ToJsonString();

    /// <summary><c>skills/list</c>: every skill in one page (each entry is atomic; twelve fit easily).</summary>
    public static string List(McpProtocol.Request req, IReadOnlyList<Skill> skills) =>
      Result(req, new JsonObject { ["skills"] = new JsonArray(skills.Select(s => (JsonNode)Entry(s)).ToArray()) });

    /// <summary><c>skills/get</c>: one entry by its SKILL.md URI; an unknown URI is -32602.</summary>
    public static string Get(McpProtocol.Request req, IReadOnlyList<Skill> skills)
    {
      var uri = Uri(req);
      if (uri == null) return McpProtocol.Error(req.Id, McpProtocol.InvalidParams, "skills/get needs a uri.");
      if (!TryFind(skills, uri, out var skill, out var path, out _) || path != SkillLibrary.SkillFile)
        return McpProtocol.Error(req.Id, McpProtocol.InvalidParams, "No skill at \"" + uri + "\".");
      return Result(req, new JsonObject { ["skill"] = Entry(skill) });
    }

    /// <summary><c>resources/read</c>: one skill file's text; an unknown URI is -32602 (the modern code for "not found").</summary>
    public static string Read(McpProtocol.Request req, IReadOnlyList<Skill> skills)
    {
      var uri = Uri(req);
      if (uri == null) return McpProtocol.Error(req.Id, McpProtocol.InvalidParams, "resources/read needs a uri.");
      if (!TryFind(skills, uri, out _, out _, out var text))
        return McpProtocol.Error(req.Id, McpProtocol.InvalidParams, "No resource at \"" + uri + "\".");
      return Result(req, new JsonObject
      {
        ["contents"] = new JsonArray(new JsonObject { ["uri"] = uri, ["mimeType"] = MimeType, ["text"] = text }),
      });
    }

    /// <summary><c>resources/list</c>: every skill file, so the base Resources capability Dwight declares is whole.</summary>
    public static string ResourcesList(McpProtocol.Request req, IReadOnlyList<Skill> skills)
    {
      var list = new JsonArray();
      foreach (var s in skills)
        foreach (var f in FilesOf(s))
          list.Add(new JsonObject
          {
            ["uri"] = Uri(s, f.Key),
            ["name"] = s.Name + "/" + f.Key,
            ["mimeType"] = MimeType,
            ["size"] = Bytes(f.Value).Length,
          });
      return Result(req, new JsonObject { ["resources"] = list });
    }

    /// <summary><c>resources/templates/list</c>: none.</summary>
    public static string TemplatesList(McpProtocol.Request req) =>
      Result(req, new JsonObject { ["resourceTemplates"] = new JsonArray() });
  }
}
