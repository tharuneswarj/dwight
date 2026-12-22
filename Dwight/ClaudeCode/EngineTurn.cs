using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dwight.Llm;

namespace Dwight.ClaudeCode
{
  /// <summary>
  /// Brief GT (GH-free): what a Build chat turn on Run on: Claude Code or Codex gives the engine to report through. The person ruled full
  /// control there (18 December 2026): the engine has everything it has in its own window, so it can ask the person before it acts, and
  /// Dwight shows that question in the chat. Every callback comes from the engine's reader thread and must return at once.
  /// </summary>
  internal sealed class EngineHooks
  {
    /// <summary>Each tool as it is called, by Dwight's name for Dwight's own.</summary>
    public Action<EngineStep> OnStep;
    /// <summary>The engine waits for the person. The answer goes back through <see cref="EngineAsk.Answer"/>.</summary>
    public Action<EngineAsk> OnAsk;
    /// <summary>A question no longer needs its answer (the engine took it back), by <see cref="EngineAsk.Id"/>.</summary>
    public Action<string> OnAskGone;

    public void Step(EngineStep s) { try { OnStep?.Invoke(s); } catch { } }
    public void Gone(string id) { try { OnAskGone?.Invoke(id); } catch { } }
  }

  /// <summary>One message to an engine: its text and the images that go with it.</summary>
  internal sealed class EngineMessage
  {
    public string Text = "";
    public readonly List<LlmBlock> Images = new List<LlmBlock>();
  }

  internal enum EngineStepKind { Dwight, Command, Read, Edit, Search, Web, Mcp, Skill, Agent, Other }

  /// <summary>One tool call of an engine's turn, sorted into what it does, with the words the status line and the summary use.</summary>
  internal sealed class EngineStep
  {
    public EngineStepKind Kind;
    public string Tool;      // Dwight's name for its own tools, the engine's name for the rest
    public string Detail;    // the command, the file, the address or the query; null when there is none

    /// <summary>The live status line. Text only: the shell escapes it.</summary>
    public string Status()
    {
      switch (Kind)
      {
        case EngineStepKind.Command: return "Running a command" + With(Detail) + "…";
        case EngineStepKind.Read: return "Reading " + (Name(Detail) ?? "a file") + "…";
        case EngineStepKind.Edit: return "Writing " + (Name(Detail) ?? "a file") + "…";
        case EngineStepKind.Search: return "Searching files…";
        case EngineStepKind.Web: return "On the web" + With(Detail) + "…";
        case EngineStepKind.Mcp: return "Using " + Tool + "…";
        case EngineStepKind.Skill: return "Using the skill" + With(Detail) + "…";
        case EngineStepKind.Agent: return "Working with a subagent" + With(Detail) + "…";
        default: return "Working (" + Tool + ")…";
      }
    }

    private static string With(string d) => string.IsNullOrWhiteSpace(d) ? "" : ": " + Short(d);
    internal static string Short(string s, int max = 60)
    {
      s = Regex.Replace(s ?? "", @"\s+", " ").Trim();
      return s.Length <= max ? s : s.Substring(0, max) + "…";
    }

    /// <summary>A path's last part, for either kind of separator.</summary>
    internal static string Name(string path)
    {
      if (string.IsNullOrWhiteSpace(path)) return null;
      var p = path.TrimEnd('/', '\\');
      var i = p.LastIndexOfAny(new[] { '/', '\\' });
      return i >= 0 && i < p.Length - 1 ? p.Substring(i + 1) : p;
    }

    /// <summary>Claude Code's calls about its own turn, which touch nothing of the person's: finding a tool, its to-do list, a plan, a question already shown as a card.</summary>
    private static readonly HashSet<string> OwnBookkeeping = new HashSet<string>(StringComparer.Ordinal)
      { "ToolSearch", "TodoWrite", "TaskCreate", "TaskGet", "TaskList", "TaskUpdate", "EnterPlanMode", "ExitPlanMode", "AskUserQuestion" };

    /// <summary>What a turn did outside Dwight's own tools, in one line for the reply's foot ("Used: 2 commands, 1 web page, figma"), or
    /// null when it used nothing else. Dwight's own calls are in the Activity panel and on the undo list already.</summary>
    public static string Summary(IEnumerable<EngineStep> steps)
    {
      var all = (steps ?? Enumerable.Empty<EngineStep>()).Where(s => s != null && s.Kind != EngineStepKind.Dwight && !(s.Kind == EngineStepKind.Other && OwnBookkeeping.Contains(s.Tool ?? ""))).ToList();
      if (all.Count == 0) return null;
      var parts = new List<string>();
      void Count(EngineStepKind k, string one, string many)
      {
        var n = all.Count(s => s.Kind == k);
        if (n > 0) parts.Add(n == 1 ? "1 " + one : n + " " + many);
      }
      Count(EngineStepKind.Command, "command", "commands");
      Count(EngineStepKind.Read, "file read", "file reads");
      Count(EngineStepKind.Edit, "file write", "file writes");
      Count(EngineStepKind.Search, "file search", "file searches");
      Count(EngineStepKind.Web, "web lookup", "web lookups");
      Count(EngineStepKind.Skill, "skill", "skills");
      Count(EngineStepKind.Agent, "subagent", "subagents");
      parts.AddRange(all.Where(s => s.Kind == EngineStepKind.Mcp || s.Kind == EngineStepKind.Other).Select(s => s.Tool)
                        .Where(t => !string.IsNullOrEmpty(t)).Distinct(StringComparer.Ordinal));
      return parts.Count == 0 ? null : "Used: " + string.Join(", ", parts);
    }
  }

  internal enum EngineAskKind { Permission, Question, Link }

  internal sealed class EngineOption { public string Label; public string Description; }

  internal sealed class EngineQuestion
  {
    public string Id;
    public string Header;
    public string Text;
    public bool Multi;
    /// <summary>The person may type an answer of their own.</summary>
    public bool Free = true;
    public bool Secret;
    public List<EngineOption> Options = new List<EngineOption>();
  }

  internal sealed class EngineReply
  {
    /// <summary>"allow", "chat" (allow for the rest of this conversation) or "deny".</summary>
    public string Choice = Deny;
    public Dictionary<string, List<string>> Answers = new Dictionary<string, List<string>>(StringComparer.Ordinal);

    public const string Allow = "allow";
    public const string Chat = "chat";
    public const string Deny = "deny";
    public bool Allows => Choice == Allow || Choice == Chat;
  }

  /// <summary>
  /// A question an engine asked the person: may it do this, which of these, or open this link. Answered once: a second answer, or one
  /// after the engine took the question back, changes nothing.
  /// </summary>
  internal sealed class EngineAsk
  {
    private readonly Action<EngineReply> _reply;
    private int _answered;

    public EngineAsk(string id, EngineAskKind kind, Action<EngineReply> reply) { Id = id; Kind = kind; _reply = reply; }

    public string Id { get; }
    public EngineAskKind Kind { get; }
    /// <summary>"Claude Code wants to run a command".</summary>
    public string Title;
    /// <summary>The whole of what it wants to do: the command, the file and its change, the address. Never shortened out of sight.</summary>
    public string Detail;
    /// <summary>The engine's own reason, when it gave one.</summary>
    public string Reason;
    /// <summary>The words of the third button, or null when the engine offers no lasting answer.</summary>
    public string ChatLabel;
    /// <summary>A <see cref="EngineAskKind.Link"/>'s address. Only http and https are ever opened.</summary>
    public string Url;
    public List<EngineQuestion> Questions = new List<EngineQuestion>();
    /// <summary>For an engine that asks to read a file: which. The host lets through a file the person attached to this chat.</summary>
    public string ReadsFile;

    public bool Done => _answered != 0;

    public bool Answer(EngineReply reply)
    {
      if (System.Threading.Interlocked.Exchange(ref _answered, 1) != 0) return false;
      _reply?.Invoke(reply ?? new EngineReply());
      return true;
    }

    /// <summary>The engine took the question back, or the turn ended: no answer goes out any more.</summary>
    public void Withdraw() => System.Threading.Interlocked.Exchange(ref _answered, 1);

    /// <summary>What the shell draws. Every string is placed as text there.</summary>
    public string ToJson()
    {
      var qs = new JsonArray();
      foreach (var q in Questions)
      {
        var opts = new JsonArray();
        foreach (var o in q.Options) opts.Add(new JsonObject { ["label"] = o.Label ?? "", ["description"] = o.Description ?? "" });
        qs.Add(new JsonObject { ["id"] = q.Id ?? "", ["header"] = q.Header ?? "", ["text"] = q.Text ?? "", ["multi"] = q.Multi, ["free"] = q.Free, ["secret"] = q.Secret, ["options"] = opts });
      }
      return new JsonObject
      {
        ["id"] = Id, ["kind"] = Kind == EngineAskKind.Question ? "question" : Kind == EngineAskKind.Link ? "link" : "permission",
        ["title"] = Title ?? "", ["detail"] = Detail ?? "", ["reason"] = Reason ?? "", ["chat"] = ChatLabel ?? "", ["url"] = Url ?? "", ["questions"] = qs,
      }.ToJsonString();
    }

    /// <summary>The shell's answer: <c>{"id":"..","choice":"allow","answers":{"q":["a"]}}</c>. Null when it is not one.</summary>
    public static EngineReply ReadReply(string json, out string id)
    {
      id = null;
      try
      {
        if (!(JsonNode.Parse(json ?? "") is JsonObject o)) return null;
        id = (string)o["id"];
        var c = (string)o["choice"];
        var r = new EngineReply { Choice = c == EngineReply.Allow || c == EngineReply.Chat ? c : EngineReply.Deny };
        if (o["answers"] is JsonObject a)
          foreach (var kv in a)
            if (kv.Value is JsonArray arr) r.Answers[kv.Key] = arr.Select(x => (string)x).Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
        return string.IsNullOrEmpty(id) ? null : r;
      }
      catch { return null; }
    }

    /// <summary>The one line the card leaves once it is answered.</summary>
    public string AnsweredLine(EngineReply r)
    {
      if (Kind == EngineAskKind.Question)
        return r.Allows ? "Answered: " + EngineStep.Short(string.Join("; ", r.Answers.Values.Select(v => string.Join(", ", v))), 120) : "Skipped the question";
      var what = EngineStep.Short(Detail ?? Url ?? Title, 120);
      return (r.Choice == EngineReply.Chat ? "Allowed for this chat: " : r.Allows ? "Allowed: " : "Not allowed: ") + what;
    }
  }

  /// <summary>
  /// Where a Build chat's engine works: the folder of the Grasshopper file, as opening the engine in that folder would, else Dwight's own
  /// folder. A folder's own Claude Code settings can start programs (hooks, MCP servers) with no question asked in <c>-p</c>, measured on
  /// 22 December 2026 with 2.1.355; the real window asks the person to trust the folder first. So Dwight loads them only where the person
  /// has already given that trust in Claude Code, and otherwise only their own user settings.
  /// </summary>
  internal static class EngineFolder
  {
    public static string For(string ghFilePath, string fallback)
    {
      try
      {
        var dir = string.IsNullOrWhiteSpace(ghFilePath) ? null : Path.GetDirectoryName(ghFilePath);
        return !string.IsNullOrEmpty(dir) && Directory.Exists(dir) ? dir : fallback;
      }
      catch { return fallback; }
    }

    /// <summary>Is this folder, or one above it, marked trusted in the person's own <c>.claude.json</c>?</summary>
    public static bool Trusted(string folder, string claudeJson)
    {
      if (string.IsNullOrWhiteSpace(folder) || string.IsNullOrWhiteSpace(claudeJson)) return false;
      try
      {
        if (!(JsonNode.Parse(claudeJson)?["projects"] is JsonObject projects)) return false;
        var trusted = projects.Where(p => p.Value is JsonObject o && o["hasTrustDialogAccepted"] is JsonValue v && v.TryGetValue<bool>(out var b) && b)
                              .Select(p => Norm(p.Key)).Where(p => p.Length > 0).ToList();
        var f = Norm(folder);
        return trusted.Any(t => f == t || f.StartsWith(t + "/", StringComparison.Ordinal));
      }
      catch { return false; }
    }

    /// <summary>The settings a folder carries for Claude Code, which an untrusted folder's chat runs without. Null when it has none.</summary>
    public static bool HasOwnSettings(string folder)
    {
      try { return File.Exists(Path.Combine(folder, ".mcp.json")) || File.Exists(Path.Combine(folder, ".claude", "settings.json")) || File.Exists(Path.Combine(folder, "CLAUDE.md")); }
      catch { return false; }
    }

    private static string Norm(string p) => (p ?? "").Replace('\\', '/').TrimEnd('/').ToLowerInvariant();
  }

  /// <summary>
  /// Brief GT: the files a person attaches to a chat on Run on: Claude Code or Codex. A picked file is read where it is; one that was
  /// dropped or pasted has no path the shell may say, so its bytes are kept in Dwight's own folder. Either way the message names the path.
  /// </summary>
  internal static class EngineFiles
  {
    public const string NeedsEngineLine = "Attaching files needs Run on: Claude Code or Codex, under Dwight > Settings > Connection. On an API key, Dwight takes one PNG or JPEG image a turn.";
    public const string NotKeptLine = "Dwight could not keep that file, so it was not attached.";

    /// <summary>The shell's "NAME:data:TYPE;base64,BYTES", its name percent-encoded. False when it is not that.</summary>
    public static bool Read(string posted, out string name, out byte[] bytes)
    {
      name = null; bytes = null;
      var i = (posted ?? "").IndexOf(':');
      if (i < 0) return false;
      try
      {
        name = SafeName(Uri.UnescapeDataString(posted.Substring(0, i)));
        var comma = posted.IndexOf(',', i);
        if (comma < 0) { bytes = new byte[0]; return posted.Length == i + 1 || posted.IndexOf("data:", i, StringComparison.Ordinal) == i + 1; }
        if (posted.IndexOf(";base64", i, comma - i, StringComparison.OrdinalIgnoreCase) < 0) return false;
        bytes = Convert.FromBase64String(posted.Substring(comma + 1));
        return true;
      }
      catch { return false; }
    }

    /// <summary>A name with nothing in it that could leave the folder it is put in. The same on every system, so a test can hold it.</summary>
    public static string SafeName(string name)
    {
      var n = EngineStep.Name((name ?? "").Trim()) ?? "";
      n = Regex.Replace(n, "[\\x00-\\x1f<>:\"/\\\\|?*]", "_").Trim(' ', '.');
      if (n.Length > 120) { var ext = Path.GetExtension(n); n = n.Substring(0, 120 - Math.Min(ext.Length, 20)) + (ext.Length <= 20 ? ext : ""); }
      if (Regex.IsMatch(n, @"^(con|prn|aux|nul|com\d|lpt\d)(\.|$)", RegexOptions.IgnoreCase)) n = "_" + n;
      return n.Length == 0 ? "file" : n;
    }

    /// <summary>Keep the bytes under a folder of their own, so the file keeps its name. Null when it could not be written.</summary>
    public static string Keep(string root, string name, byte[] bytes)
    {
      try
      {
        var dir = Path.Combine(root, Guid.NewGuid().ToString("N").Substring(0, 12));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, SafeName(name));
        File.WriteAllBytes(path, bytes ?? new byte[0]);
        return path;
      }
      catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException) { return null; }
    }

    /// <summary>What the message says of its files, after the person's own words.</summary>
    public static string Note(IReadOnlyList<string> paths) =>
      paths == null || paths.Count == 0 ? "" : "Attached files, to read from this computer:\n" + string.Join("\n", paths.Select(p => "- " + p));

    public static string WithNote(string text, IReadOnlyList<string> paths)
    {
      var note = Note(paths);
      return note.Length == 0 ? text ?? "" : string.IsNullOrWhiteSpace(text) ? note : text + "\n\n" + note;
    }
  }
}
