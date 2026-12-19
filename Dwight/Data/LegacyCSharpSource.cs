using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Dwight.Data
{
  /// <summary>The three texts Rhino 7's C# Script component stores (<c>ScriptComponents.ScriptSource</c>).</summary>
  internal sealed class LegacyCSharpParts
  {
    /// <summary>Placed above the class, after Rhino 7's own fixed usings (it replaces them only when CustomUsing is false).</summary>
    public string Using { get; set; } = "";

    /// <summary>The body of the <c>RunScript</c> Rhino 7 generates from the component's ports.</summary>
    public string Script { get; set; } = "";

    /// <summary>Members placed inside the <c>Script_Instance</c> class, after <c>RunScript</c>.</summary>
    public string Additional { get; set; } = "";
  }

  /// <summary>
  /// RHINO 7'S C# SCRIPT COMPONENT, THE GH-FREE HALF (Rhino 7 port, phase 1; audit #1 and #4).
  ///
  /// Rhino 8's C# component holds one source text, the whole <c>Script_Instance</c> class with the script's own
  /// <c>RunScript(...)</c>, and Dwight's scripts are written in that shape. Rhino 7's component (decompiled from
  /// ScriptComponents.gha 7.38) holds three texts instead - extra usings, the BODY of RunScript, and additional members -
  /// and it GENERATES RunScript's signature from its ports: an input's type is its type hint's name (<c>List&lt;T&gt;</c>
  /// and <c>DataTree&lt;T&gt;</c> for list and tree access), and every output is <c>ref object</c>.
  ///
  /// So this translates, and it does not rewrite the script. The script's own RunScript is kept whole as a private
  /// method called <see cref="RenamedRunScript"/> in the additional code, and the body Rhino 7 generates calls it: each
  /// input converted to the type the script declared, each output passed through a local of the declared type and
  /// assigned to Rhino 7's <c>ref object</c> afterwards. A script that declares <c>ref List&lt;Point3d&gt; pts</c> and
  /// calls <c>pts.Add</c> therefore compiles on Rhino 7 exactly as written.
  ///
  /// A MARKER makes the read exact. The additional code ends with one comment line holding the source as it was given,
  /// compressed, and a hash of the three texts it was translated into. Reading back, a matching hash returns the given
  /// text byte for byte, so Dwight's compare-and-set and its fingerprints see what they wrote. A script someone has since
  /// edited in Rhino 7's own editor no longer matches, and reads as that editor shows it - which <see cref="TrySplit"/>
  /// can split again, because it drops the two template regions only Rhino 7's editor view carries.
  ///
  /// The compiler is Rhino 7's CodeDOM <c>CSharpCodeProvider</c>: C# 5. Nothing here makes C# 6 or later compile;
  /// the prompt says so on Rhino 7, and the component's own errors say the rest.
  /// </summary>
  internal static class LegacyCSharpSource
  {
    public const string RenamedRunScript = "__DwightRunScript";
    public const string MarkerPrefix = "// dwight-source ";

    /// <summary>The usings Rhino 7's compile template always carries above the custom block; never repeated in it.</summary>
    public static readonly string[] TemplateUsings =
    {
      "System", "System.Collections", "System.Collections.Generic", "Rhino", "Rhino.Geometry",
      "Grasshopper", "Grasshopper.Kernel", "Grasshopper.Kernel.Data", "Grasshopper.Kernel.Types",
    };

    private static readonly Regex PlainUsing = new Regex(@"^[ \t]*using[ \t]+([A-Za-z_][\w]*(?:[ \t]*\.[ \t]*[A-Za-z_][\w]*)*)[ \t]*;[ \t]*$");
    private static readonly Regex AnyUsing = new Regex(@"^[ \t]*using[ \t]+[^(]*;[ \t]*$");
    private static readonly Regex RunScriptDecl = new Regex(@"(?<lead>(?:(?:public|private|protected|internal|static)[ \t]+)*void[ \t]+)RunScript(?<open>[ \t]*\()",
      RegexOptions.Multiline);
    private static readonly Regex ClassDecl = new Regex(@"^[ \t]*(?:(?:public|internal|private|static|sealed|partial|abstract)[ \t]+)*class[ \t]+[A-Za-z_]\w*",
      RegexOptions.Multiline);

    // ---------------------------------------------------------------------------------------------------------------
    // WRITE: a Rhino 8-shaped source -> the three Rhino 7 texts
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Split <paramref name="source"/> for Rhino 7. Three shapes, as <c>UsingNormalizer.ToComponentTemplate</c> decides them:
    /// a class with a <c>RunScript</c> (Build's and the direct tools' shape, and Rhino 7's own editor view); statements with
    /// no class (To Script's shape), which become the body as they are; anything else is refused with a reason.
    /// </summary>
    public static bool TrySplit(string source, out LegacyCSharpParts parts, out string error)
    {
      parts = null;
      error = null;
      var given = source ?? "";
      var s = Lf(given);

      var run = FindRunScript(s);
      if (run == null)
      {
        if (ClassDecl.IsMatch(s))
        {
          error = "the script declares a class but no RunScript method, so Rhino 7's C# component has nothing to run";
          return false;
        }
        SplitUsings(s, out var usingText, out var statements);
        parts = new LegacyCSharpParts { Using = usingText, Script = statements.Trim('\n'), Additional = "" };
        parts.Additional = WithMarker(parts, given);
        return true;
      }

      // the class that holds RunScript: the last class declaration before it whose braces enclose it
      int classStart = -1, open = -1, close = -1;
      foreach (Match c in ClassDecl.Matches(s))
      {
        if (c.Index > run.Index) break;
        var o = IndexOfCode(s, '{', c.Index + c.Length);
        if (o < 0) continue;
        var e = MatchingBrace(s, o);
        if (e > run.Index) { classStart = c.Index; open = o; close = e; }
      }
      if (classStart < 0)
      {
        // A bare RunScript method with no class around it (how an agent often writes it, and how Rhino 7's editor shows the
        // members): its members run to the end of the text, so wrap them in a class and split that. The marker keeps the
        // text as it was given, so it reads back as written. (Rhino 7 gate, 13 December: this shape was refused.)
        if (s.IndexOf("class Script_Instance", StringComparison.Ordinal) >= 0) { error = "the script's RunScript is not inside a class, so Dwight cannot tell where the script's members end"; return false; }
        SplitUsings(s, out var lead0, out var members);
        var wrapped = (lead0.Length > 0 ? lead0 + "\n\n" : "") + "public class Script_Instance\n{\n" + members.Trim('\n') + "\n}\n";
        if (!TrySplit(wrapped, out parts, out error)) return false;
        parts.Additional = WithoutMarker(parts.Additional);
        parts.Additional = WithMarker(parts, given);
        return true;
      }

      var sigOpen = run.Index + run.Length - 1;
      var sigClose = MatchingParen(s, sigOpen);
      if (sigClose < 0) { error = "the script's RunScript declaration is not closed"; return false; }
      var parameters = ParseParameters(s.Substring(sigOpen + 1, sigClose - sigOpen - 1));
      if (parameters == null) { error = "Dwight could not read the parameters of the script's RunScript"; return false; }

      SplitUsings(s.Substring(0, classStart), out var usings, out _);
      var inner = s.Substring(open + 1, close - open - 1);
      var trailer = s.Substring(close + 1);

      // rename the script's own RunScript (its declaration only), then drop Rhino 7's editor-only template regions
      var lead = run.Groups["lead"];
      var relLead = lead.Index - (open + 1);
      var nameAt = relLead + lead.Length;
      inner = inner.Substring(0, nameAt) + RenamedRunScript + inner.Substring(nameAt + "RunScript".Length);
      inner = DropEditorRegions(inner);

      var helpers = new HashSet<string>();
      var body = Adapter(parameters, helpers);

      var add = new StringBuilder();
      add.Append(Dedent(inner).Trim('\n'));
      var tail = trailer.Trim();
      if (tail.Length > 0) add.Append("\n\n").Append(tail);
      foreach (var h in new[] { "as", "list", "tree" })
        if (helpers.Contains(h)) add.Append("\n\n").Append(Helper(h));

      parts = new LegacyCSharpParts { Using = usings, Script = body, Additional = add.ToString() };
      parts.Additional = WithMarker(parts, given);
      return true;
    }

    private static Match FindRunScript(string s)
    {
      foreach (Match m in RunScriptDecl.Matches(s))
        if (IsCode(s, m.Index)) return m;
      return null;
    }

    /// <summary>The body Rhino 7's generated RunScript runs: convert, call the script's own method, hand the outputs back.</summary>
    private static string Adapter(List<Parameter> parameters, HashSet<string> helpers)
    {
      var sb = new StringBuilder();
      sb.Append("// Dwight: the script's own RunScript is below, as ").Append(RenamedRunScript).Append(". Rhino 7 makes every output an object.\n");
      var args = new List<string>();
      foreach (var p in parameters.Where(q => q.Modifier != null))
        sb.Append(p.Type).Append(" __dw_").Append(p.Bare).Append(" = default(").Append(p.Type).Append(");\n");
      foreach (var p in parameters)
      {
        if (p.Modifier != null) { args.Add(p.Modifier + " __dw_" + p.Bare); continue; }
        args.Add(Convert(p, helpers));
      }
      sb.Append(RenamedRunScript).Append('(').Append(string.Join(", ", args)).Append(");\n");
      foreach (var p in parameters.Where(q => q.Modifier != null))
        sb.Append(p.Name).Append(" = __dw_").Append(p.Bare).Append(";\n");
      return sb.ToString().TrimEnd('\n');
    }

    private static string Convert(Parameter p, HashSet<string> helpers)
    {
      var t = StripGlobal(p.Type);
      if (t == "object" || t == "System.Object" || t == "Object") return p.Name;
      var element = Generic(t, "List", "IList", "IEnumerable", "IReadOnlyList", "ICollection", "System.Collections.Generic.List",
                               "System.Collections.Generic.IList", "System.Collections.Generic.IEnumerable");
      if (element != null) { helpers.Add("as"); helpers.Add("list"); return "__DwightList<" + element + ">(" + p.Name + ")"; }
      element = Generic(t, "DataTree", "Grasshopper.DataTree");
      if (element != null) { helpers.Add("as"); helpers.Add("tree"); return "__DwightTree<" + element + ">(" + p.Name + ")"; }
      helpers.Add("as");
      return "__DwightAs<" + p.Type + ">(" + p.Name + ")";
    }

    private static string Generic(string t, params string[] names)
    {
      foreach (var n in names)
        if (t.StartsWith(n + "<", StringComparison.Ordinal) && t.EndsWith(">", StringComparison.Ordinal))
          return t.Substring(n.Length + 1, t.Length - n.Length - 2).Trim();
      return null;
    }

    private static string StripGlobal(string t) => t.StartsWith("global::", StringComparison.Ordinal) ? t.Substring(8) : t;

    /// <summary>C# 5 throughout: Rhino 7 compiles these with the CodeDOM compiler.</summary>
    private static string Helper(string which)
    {
      switch (which)
      {
        case "as":
          return
"private static T __DwightAs<T>(object o)\n" +
"{\n" +
"  if (o == null) return default(T);\n" +
"  if (o is T) return (T)o;\n" +
"  var goo = o as Grasshopper.Kernel.Types.IGH_Goo;\n" +
"  if (goo != null)\n" +
"  {\n" +
"    T cast;\n" +
"    if (goo.CastTo<T>(out cast)) return cast;\n" +
"    o = goo.ScriptVariable();\n" +
"    if (o is T) return (T)o;\n" +
"  }\n" +
"  if (o is IConvertible && typeof(IConvertible).IsAssignableFrom(typeof(T)))\n" +
"    return (T)System.Convert.ChangeType(o, typeof(T), System.Globalization.CultureInfo.InvariantCulture);\n" +
"  return (T)o;\n" +
"}";
        case "list":
          return
"private static List<T> __DwightList<T>(object o)\n" +
"{\n" +
"  var same = o as List<T>;\n" +
"  if (same != null) return same;\n" +
"  var list = new List<T>();\n" +
"  var items = o as System.Collections.IEnumerable;\n" +
"  if (items != null && !(o is string)) { foreach (var item in items) list.Add(__DwightAs<T>(item)); }\n" +
"  else if (o != null) list.Add(__DwightAs<T>(o));\n" +
"  return list;\n" +
"}";
        default:
          return
"private static DataTree<T> __DwightTree<T>(object o)\n" +
"{\n" +
"  var same = o as DataTree<T>;\n" +
"  if (same != null) return same;\n" +
"  var tree = new DataTree<T>();\n" +
"  var objects = o as DataTree<object>;\n" +
"  if (objects == null) return (DataTree<T>)o;\n" +
"  foreach (var path in objects.Paths)\n" +
"  {\n" +
"    var branch = new List<T>();\n" +
"    foreach (var item in objects.Branch(path)) branch.Add(__DwightAs<T>(item));\n" +
"    tree.AddRange(branch, path);\n" +
"  }\n" +
"  return tree;\n" +
"}";
      }
    }

    /// <summary>Lift the using lines out of a header: Rhino 7's template usings are dropped (it carries them), every
    /// other using, alias or <c>using static</c> is kept in order. Returns the remaining text as <paramref name="rest"/>.</summary>
    private static void SplitUsings(string text, out string usings, out string rest)
    {
      var kept = new List<string>();
      var seen = new HashSet<string>(StringComparer.Ordinal);
      var body = new List<string>();
      foreach (var line in text.Split('\n'))
      {
        var m = PlainUsing.Match(line);
        if (m.Success)
        {
          var ns = string.Join(".", m.Groups[1].Value.Split('.').Select(x => x.Trim()));
          if (!TemplateUsings.Contains(ns) && seen.Add(ns)) kept.Add("using " + ns + ";");
          continue;
        }
        if (AnyUsing.IsMatch(line)) { if (seen.Add(line.Trim())) kept.Add(line.Trim()); continue; }
        body.Add(line);
      }
      usings = string.Join("\n", kept);
      rest = string.Join("\n", body);
    }

    private static readonly string[] EditorRegionTells =
    {
      "/* Implementation hidden. */",          // #region Utility functions in Rhino 7's edit template
      "private readonly RhinoDoc RhinoDocument;", // #region Members in Rhino 7's edit template
    };

    /// <summary>Rhino 7's EDITOR view declares Print, Reflect and the document members as stubs inside two regions; the
    /// compile template declares them for real, so the stubs must not travel into the additional code.</summary>
    private static string DropEditorRegions(string inner)
    {
      var lines = inner.Split('\n').ToList();
      for (var i = 0; i < lines.Count; i++)
      {
        if (!lines[i].TrimStart().StartsWith("#region", StringComparison.Ordinal)) continue;
        var end = -1;
        for (var j = i + 1; j < lines.Count; j++)
        {
          if (lines[j].TrimStart().StartsWith("#region", StringComparison.Ordinal)) break;
          if (lines[j].TrimStart().StartsWith("#endregion", StringComparison.Ordinal)) { end = j; break; }
        }
        if (end < 0) continue;
        var block = string.Join("\n", lines.Skip(i).Take(end - i + 1));
        if (!EditorRegionTells.Any(t => block.Contains(t))) continue;
        lines.RemoveRange(i, end - i + 1);
        i--;
      }
      return string.Join("\n", lines);
    }

    private static string Dedent(string text)
    {
      var lines = text.Split('\n');
      var indents = lines.Where(l => l.Trim().Length > 0).Select(l => l.Length - l.TrimStart(' ', '\t').Length).ToList();
      var cut = indents.Count == 0 ? 0 : indents.Min();
      return string.Join("\n", lines.Select(l => l.Trim().Length == 0 ? "" : l.Substring(Math.Min(cut, l.Length))));
    }

    // ---------------------------------------------------------------------------------------------------------------
    // THE MARKER
    // ---------------------------------------------------------------------------------------------------------------

    private static string WithMarker(LegacyCSharpParts parts, string given)
    {
      var add = parts.Additional ?? "";
      var marker = MarkerPrefix + Hash(parts.Using, parts.Script, add) + " " + Pack(given);
      return add.Length == 0 ? marker : add + "\n\n" + marker;
    }

    /// <summary>
    /// READ: the source Dwight wrote, when the three texts are still exactly what it wrote them as; otherwise null, and the
    /// caller reads the component as Rhino 7's editor shows it. Newlines are compared as \n, because Rhino 7 rewrites them
    /// when it loads a file.
    /// </summary>
    public static string OriginalOf(string usingCode, string scriptCode, string additionalCode)
    {
      var add = Lf(additionalCode ?? "");
      var at = add.LastIndexOf(MarkerPrefix, StringComparison.Ordinal);
      if (at < 0) return null;
      var line = add.Substring(at + MarkerPrefix.Length).Trim();
      var space = line.IndexOf(' ');
      if (space <= 0) return null;
      var hash = line.Substring(0, space);
      var packed = line.Substring(space + 1).Trim();
      var before = add.Substring(0, at);
      if (before.EndsWith("\n\n", StringComparison.Ordinal)) before = before.Substring(0, before.Length - 2);
      if (!string.Equals(hash, Hash(Lf(usingCode ?? ""), Lf(scriptCode ?? ""), before), StringComparison.Ordinal)) return null;
      try { return Unpack(packed); } catch { return null; }
    }

    /// <summary>The additional code without Dwight's marker line: what a person reading the script should be shown.</summary>
    public static string WithoutMarker(string additionalCode)
    {
      var add = Lf(additionalCode ?? "");
      var at = add.LastIndexOf(MarkerPrefix, StringComparison.Ordinal);
      return at < 0 ? add : add.Substring(0, at).TrimEnd('\n');
    }

    private static string Hash(string u, string s, string a)
    {
      using (var sha = SHA256.Create())
      {
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(Lf(u) + "\u0000" + Lf(s) + "\u0000" + Lf(a)));
        return Dwight.Hex.ToHexString(bytes, 0, 8).ToLowerInvariant();
      }
    }

    private static string Pack(string text)
    {
      using (var ms = new MemoryStream())
      {
        using (var z = new DeflateStream(ms, CompressionLevel.Optimal, true))
        {
          var b = Encoding.UTF8.GetBytes(text ?? "");
          z.Write(b, 0, b.Length);
        }
        return System.Convert.ToBase64String(ms.ToArray());
      }
    }

    private static string Unpack(string packed)
    {
      using (var ms = new MemoryStream(System.Convert.FromBase64String(packed)))
      using (var z = new DeflateStream(ms, CompressionMode.Decompress))
      using (var r = new StreamReader(z, Encoding.UTF8))
        return r.ReadToEnd();
    }

    // ---------------------------------------------------------------------------------------------------------------
    // A SMALL C# LEXER: enough to find braces and parentheses that are code, not text in a string or a comment
    // ---------------------------------------------------------------------------------------------------------------

    private static string Lf(string s) => (s ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Is <paramref name="at"/> in code (not in a comment, string or char literal)?</summary>
    private static bool IsCode(string s, int at)
    {
      var i = 0;
      while (i < s.Length && i <= at)
      {
        var next = SkipNonCode(s, i);
        if (next != i) { if (at < next) return false; i = next; continue; }
        i++;
      }
      return true;
    }

    /// <summary>If a comment or literal starts at <paramref name="i"/>, the index just past it; otherwise <paramref name="i"/>.</summary>
    private static int SkipNonCode(string s, int i)
    {
      var c = s[i];
      var n = i + 1 < s.Length ? s[i + 1] : '\0';
      if (c == '/' && n == '/') { var e = s.IndexOf('\n', i); return e < 0 ? s.Length : e; }
      if (c == '/' && n == '*') { var e = s.IndexOf("*/", i + 2, StringComparison.Ordinal); return e < 0 ? s.Length : e + 2; }
      if (c == '@' && n == '"') return SkipVerbatim(s, i + 2);
      if ((c == '$' && n == '@') || (c == '@' && n == '$'))
        return i + 2 < s.Length && s[i + 2] == '"' ? SkipVerbatim(s, i + 3) : i;
      if (c == '$' && n == '"') return SkipQuoted(s, i + 2, '"');
      if (c == '"') return SkipQuoted(s, i + 1, '"');
      if (c == '\'') return SkipQuoted(s, i + 1, '\'');
      return i;
    }

    private static int SkipQuoted(string s, int i, char q)
    {
      for (; i < s.Length; i++)
      {
        if (s[i] == '\\') { i++; continue; }
        if (s[i] == q || s[i] == '\n') return i + 1;
      }
      return s.Length;
    }

    private static int SkipVerbatim(string s, int i)
    {
      for (; i < s.Length; i++)
      {
        if (s[i] != '"') continue;
        if (i + 1 < s.Length && s[i + 1] == '"') { i++; continue; }
        return i + 1;
      }
      return s.Length;
    }

    private static int IndexOfCode(string s, char ch, int from)
    {
      for (var i = from; i < s.Length;)
      {
        var next = SkipNonCode(s, i);
        if (next != i) { i = next; continue; }
        if (s[i] == ch) return i;
        i++;
      }
      return -1;
    }

    private static int MatchingBrace(string s, int open) => Matching(s, open, '{', '}');
    private static int MatchingParen(string s, int open) => Matching(s, open, '(', ')');

    private static int Matching(string s, int open, char o, char c)
    {
      var depth = 0;
      for (var i = open; i < s.Length;)
      {
        var next = SkipNonCode(s, i);
        if (next != i) { i = next; continue; }
        if (s[i] == o) depth++;
        else if (s[i] == c && --depth == 0) return i;
        i++;
      }
      return -1;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // RunScript's parameters, with their modifiers (CSharpSignature reads the types; this needs ref and out exactly)
    // ---------------------------------------------------------------------------------------------------------------

    internal sealed class Parameter
    {
      public string Modifier;   // "ref", "out" or null
      public string Type;
      public string Name;
      public string Bare => (Name ?? "").TrimStart('@');
    }

    internal static List<Parameter> ParseParameters(string text)
    {
      var list = new List<Parameter>();
      var parts = new List<string>();
      int depthAngle = 0, depthParen = 0;
      var cur = new StringBuilder();
      foreach (var ch in text)
      {
        if (ch == '<') depthAngle++;
        else if (ch == '>') depthAngle = Math.Max(0, depthAngle - 1);
        else if (ch == '(') depthParen++;
        else if (ch == ')') depthParen = Math.Max(0, depthParen - 1);
        if (ch == ',' && depthAngle == 0 && depthParen == 0) { parts.Add(cur.ToString()); cur.Clear(); continue; }
        cur.Append(ch);
      }
      parts.Add(cur.ToString());
      foreach (var raw0 in parts)
      {
        var raw = Regex.Replace(raw0, @"/\*.*?\*/", " ");
        raw = Regex.Replace(raw, @"//[^\n]*", " ");
        var eq = raw.IndexOf('=');
        if (eq >= 0) raw = raw.Substring(0, eq);
        raw = Regex.Replace(raw, @"^(?:\s*\[[^\]]*\])+", " ");   // leading attributes, never an array's []
        raw = Regex.Replace(raw, @"\s+", " ").Trim();
        if (raw.Length == 0) continue;
        var tokens = raw.Split(' ').ToList();
        string modifier = null;
        while (tokens.Count > 0 && (tokens[0] == "ref" || tokens[0] == "out" || tokens[0] == "in" || tokens[0] == "params" || tokens[0] == "this"))
        {
          if (tokens[0] == "ref" || tokens[0] == "out") modifier = tokens[0];
          tokens.RemoveAt(0);
        }
        if (tokens.Count < 2) return null;
        var name = tokens[tokens.Count - 1].TrimStart('@');
        if (!Regex.IsMatch(name, @"^[A-Za-z_]\w*$")) return null;
        list.Add(new Parameter { Modifier = modifier, Type = string.Join(" ", tokens.Take(tokens.Count - 1)), Name = tokens[tokens.Count - 1] });
      }
      return list;
    }
  }
}
