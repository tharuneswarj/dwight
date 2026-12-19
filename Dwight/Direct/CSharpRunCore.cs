using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Dwight.Direct
{
  /// <summary>
  /// run_csharp's GH-free half (v1.1 step 2 part B): wrap the agent's C# statements in a class Dwight compiles on Rhino 7 (CodeDOM,
  /// C# 5), and map a compiler's line numbers back to the lines the agent sent. The agent writes statements; any `using` lines at the
  /// top are lifted above the class. Inside, `ghdoc` is the open Grasshopper document, `rhdoc` the Rhino document, and `Print(x)` writes
  /// a line to what the tool returns (Console.WriteLine does too).
  /// </summary>
  internal static class CSharpRunCore
  {
    public const string ClassName = "DwightRun";
    public const string MethodName = "Run";

    /// <summary>The usings every run has, so `Point3d`, `GH_Document` and LINQ work without the agent naming them.</summary>
    public static readonly string[] DefaultUsings =
    {
      // Not System.Drawing: its Point would make `Point` ambiguous with Rhino.Geometry.Point.
      "System", "System.Collections.Generic", "System.Linq",
      "Rhino", "Rhino.Geometry", "Grasshopper", "Grasshopper.Kernel", "Grasshopper.Kernel.Data", "Grasshopper.Kernel.Types",
    };

    private static readonly Regex UsingLine = new Regex(@"^\s*using\s+[A-Za-z_][\w\.]*\s*(=\s*[\w\.<>, ]+\s*)?;\s*(//.*)?$", RegexOptions.Compiled);

    /// <summary>A language header the agent wrote itself ("// #! csharp", "#! csharp", "// r System.Text.Json"-style lines are not this).
    /// GQ finding 3 (13 Dec): a source starting with its own header kept its `using` lines in the body, where they did not apply.</summary>
    private static readonly Regex HeaderLine = new Regex(@"^\s*(//\s*)?#!", RegexOptions.Compiled);

    /// <summary>How many leading lines are usings, blank lines or the agent's own language header; those are lifted (the header dropped).</summary>
    private static int Lifted(string[] lines)
    {
      var n = 0;
      while (n < lines.Length && (UsingLine.IsMatch(lines[n]) || HeaderLine.IsMatch(lines[n]) || string.IsNullOrWhiteSpace(lines[n]))) n++;
      return n;
    }

    private static bool IsUsing(string line) => !string.IsNullOrWhiteSpace(line) && !HeaderLine.IsMatch(line);

    public sealed class Wrapped
    {
      public string Text;
      /// <summary>The compiled text's line (1-based) that holds the agent's first body line.</summary>
      public int BodyFirstLine;
      /// <summary>How many of the agent's lines were lifted as usings before the body starts.</summary>
      public int UsingLines;
    }

    public static Wrapped Wrap(string source)
    {
      var lines = (source ?? "").Replace("\r\n", "\n").Split('\n');
      var lifted = Lifted(lines);
      // Blank lines after the last using stay in the body, so the body's first line is the agent's next line either way.
      var ownUsings = lines.Take(lifted).Where(IsUsing).Select(l => l.Trim()).ToList();
      var body = lines.Skip(lifted).ToList();

      var head = new List<string>();
      head.AddRange(DefaultUsings.Select(u => "using " + u + ";").Where(u => !ownUsings.Contains(u)));
      head.AddRange(ownUsings);
      head.Add("public static class " + ClassName + " {");
      head.Add("  public static System.IO.TextWriter Out;");
      head.Add("  static void Print(object o) { Out.WriteLine(o); }");
      // C# picks this overload for a single string (string beats object), so a string with braces in it, such as JSON, must not go through
      // string.Format: measured 13 Dec 2026 on Rhino 7, Print("{\"x\":1}") raised FormatException before this guard.
      head.Add("  static void Print(string format, params object[] args) { if (args == null || args.Length == 0) Out.WriteLine(format); else Out.WriteLine(format, args); }");
      head.Add("  public static void " + MethodName + "(GH_Document ghdoc, RhinoDoc rhdoc) {");
      // #line keeps the compiler's own numbers on the agent's lines, so an error names the line the agent wrote.
      head.Add("#line " + (lifted + 1));
      var text = string.Join("\n", head) + "\n" + string.Join("\n", body) + "\n#line default\n  }\n}\n";
      return new Wrapped { Text = text, BodyFirstLine = head.Count + 1, UsingLines = lifted };
    }

    /// <summary>One compiler error as the agent reads it: "line 3: CS0103 The name 'x' does not exist in the current context".
    /// A line outside what the agent sent (the wrapper's own) is said as such rather than as a number.</summary>
    public static string ErrorLine(int line, string code, string message, int sourceLines)
    {
      var where = line >= 1 && line <= Math.Max(1, sourceLines) ? "line " + line : "Dwight's wrapper (check braces and that the body is statements)";
      return where + ": " + (string.IsNullOrEmpty(code) ? "" : code + " ") + (message ?? "").Trim();
    }

    // ---- Rhino 8 and later: RhinoCode runs C# as a script (top-level statements) -----------------------------------------

    /// <summary>The header RhinoCode reads the language from. Measured (run_csharp spike, 13 Dec 2026, Rhino 8): "// #! csharp"
    /// runs; "#! csharp" is refused with a bare "Compile Error"; no header raises CodeLanguageNotFoundException.</summary>
    public const string ScriptHeader = "// #! csharp";

    /// <summary>One line, so the agent's lines move by a fixed count. Binds what the Python preamble binds, and Print.</summary>
    public const string ScriptPrelude =
      "var ghdoc = Grasshopper.Instances.ActiveCanvas?.Document; var rhdoc = Rhino.RhinoDoc.ActiveDoc; " +
      "void Print(object o) => System.Console.WriteLine(o);";

    public sealed class Script
    {
      public string Text;
      /// <summary>For each line of <see cref="Text"/> (index 0 is line 1), the agent's line it came from, or 0 for Dwight's own.</summary>
      public int[] AgentLine;
    }

    /// <summary>
    /// The text handed to RhinoCode: the header, the default usings (the spike found System and System.Linq are NOT implied - only
    /// Console.WriteLine is special-cased), the agent's own usings, the prelude, then the agent's body. Positions in what comes back
    /// count from the header (spike S3), so <see cref="Script.AgentLine"/> maps them back.
    /// </summary>
    public static Script ForRhinoCode(string source)
    {
      var lines = (source ?? "").Replace("\r\n", "\n").Split('\n');
      var lifted = Lifted(lines);
      var own = new List<string>();
      var map = new List<int>();
      for (var i = 0; i < lifted; i++) if (IsUsing(lines[i])) own.Add(lines[i].Trim());

      var text = new List<string> { ScriptHeader }; map.Add(0);
      foreach (var u in DefaultUsings.Select(u => "using " + u + ";").Where(u => !own.Contains(u))) { text.Add(u); map.Add(0); }
      for (var i = 0; i < lifted; i++) if (IsUsing(lines[i])) { text.Add(lines[i].Trim()); map.Add(i + 1); }
      text.Add(ScriptPrelude); map.Add(0);
      for (var i = lifted; i < lines.Length; i++) { text.Add(lines[i]); map.Add(i + 1); }
      return new Script { Text = string.Join("\n", text), AgentLine = map.ToArray() };
    }

    private static readonly Regex Position = new Regex(@"\[(\d+):(\d+)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex StagedPath = new Regex(@"(?:file:/*)?(?:(?<![A-Za-z])[A-Za-z]:)?[\\/][^\s\[\]""']*rhinocode[^\s\[\]""']*", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>RhinoCode's "[line:col]" rewritten to the agent's line ("[3:27]" is line 3 of what the agent sent), one inside Dwight's
    /// own lines read as "[Dwight's wrapper]", and the staged file's path under the user's home dropped.</summary>
    public static string AgentPositions(string text, Script script)
    {
      if (string.IsNullOrEmpty(text) || script == null) return text;
      text = StagedPath.Replace(text, "script ");
      return Position.Replace(text, m =>
      {
        var l = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var agent = l >= 1 && l <= script.AgentLine.Length ? script.AgentLine[l - 1] : 0;
        return agent == 0 ? "[Dwight's wrapper]" : "[" + agent + ":" + m.Groups[2].Value + "]";
      });
    }

    public static int LineCount(string source) => (source ?? "").Replace("\r\n", "\n").Split('\n').Length;
  }
}
