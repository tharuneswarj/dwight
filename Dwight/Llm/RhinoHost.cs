using System;
using System.Text.RegularExpressions;

namespace Dwight.Llm
{
  /// <summary>
  /// WHICH RHINO DWIGHT IS RUNNING IN, for the words the model reads (Rhino 7 port, phase 1; audit #5).
  ///
  /// The prompts were written for Rhino 8 and say so ("Grasshopper (Rhino 8)", "Rhino 8's C# component"). On another Rhino
  /// those words are false, and on Rhino 7 one of them is costly: Rhino 7's C# Script compiles with the .NET Framework's
  /// CodeDOM compiler, C# 5 (measured from ScriptComponents.gha 7.38 on 12 December 2026), so a script written as for Rhino 8
  /// fails to compile for reasons the model cannot see.
  ///
  /// So the text is FITTED where it leaves for the model - <see cref="LlmRequest.System"/> and <see cref="LlmTool.Description"/>,
  /// and the direct tools' descriptions - rather than every prompt being rewritten. On Rhino 8 <see cref="Fit"/> returns its
  /// input unchanged, so nothing a Rhino 8 user sends changes by a byte. GH-free: the plugin sets <see cref="Major"/> once at
  /// load from <c>RhinoApp.Version</c>; until then it is the major the build targets.
  /// </summary>
  internal static class RhinoHost
  {
#if NETFRAMEWORK
    private static int _major = 7;
#else
    private static int _major = 8;
#endif

    /// <summary>The running Rhino's major version.</summary>
    public static int Major { get => _major; set { if (value >= 6) _major = value; } }

    /// <summary>Rhino 8 and later run Python 3 (RhinoCode); Rhino 7 has only GhPython's IronPython 2.7.</summary>
    public static bool HasPython3 => _major >= 8;

    /// <summary>The rule for C# on Rhino 7, appended where the text speaks of C#. Every item is a C# 6+ feature that CodeDOM's
    /// compiler rejects; the list is what a model writing modern C# reaches for first.</summary>
    public const string CSharp5Rule =
      "THIS IS RHINO 7. Its C# Script component compiles with the C# 5 compiler and RhinoCommon 7: write C# 5. Not available: " +
      "$\"...\" interpolated strings (use string.Format), the ?. operator, expression-bodied members (=>) on methods and " +
      "properties, out var, tuples, 'is T x' patterns, switch on types, nameof, local functions, " +
      "auto-property initialisers, 'using static', default literals (use default(T)), and any RhinoCommon 8 API.";

    private static readonly Regex Rhino8 = new Regex(@"\bRhino 8\b", RegexOptions.Compiled);
    private static readonly Regex MentionsCSharp = new Regex(@"C#|csharp", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>Fit a system prompt written for Rhino 8 to the running Rhino: the version named, and on Rhino 7 the C# 5 rule
    /// appended where the prompt speaks of C#. Identity on Rhino 8.</summary>
    public static string Fit(string text) => Fit(text, _major, true);

    /// <summary>Fit a short description (a tool's): the version named only, so the rule is said once, in the system prompt.</summary>
    public static string FitWords(string text) => Fit(text, _major, false);

    /// <summary>The same, for a given major (tests).</summary>
    public static string Fit(string text, int major, bool withRule)
    {
      if (string.IsNullOrEmpty(text) || major == 8) return text;
      var fitted = Rhino8.Replace(text, "Rhino " + major);
      if (withRule && major == 7 && MentionsCSharp.IsMatch(fitted) && fitted.IndexOf(CSharp5Rule, StringComparison.Ordinal) < 0)
        fitted = fitted.TrimEnd() + "\n\n" + CSharp5Rule;
      return fitted;
    }
  }
}
