using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Grasshopper.Kernel;
using Dwight.Direct;

namespace Dwight.Agent
{
  /// <summary>
  /// gh_run_csharp (v1.1 step 2 part B, Brief GB): run the agent's C# statements in Rhino against the open documents, through the same
  /// run as gh_run_python (<see cref="GhRunScript.RunWith"/>: the scheduled solution, one undo record for what it added, the report).
  ///
  /// TWO COMPILERS, ONE TOOL. Rhino 8 and later run it through RhinoCode (<c>RhinoCode.RunScript(string, RunContext)</c>, by reflection, as
  /// Python 3 runs) with the "// #! csharp" header - every fact the route leans on is from the run_csharp spike of 13 Dec 2026
  /// (Dwight's own measurements, not McNeel documentation). Rhino 7 has no RhinoCode, so the net48 build compiles the wrapped statements with the
  /// .NET Framework's CodeDOM compiler (C# 5, as Rhino 7's own C# Script does) and calls the method it made.
  /// </summary>
  internal static class GhRunCSharp
  {
    public static void Run(GH_Document doc, string source, string purpose, Action<RunOutcome> done) =>
      GhRunScript.RunWith(doc, purpose, d => RunOnce(d, source), done);

    /// <summary>rh_run_csharp (v1.1 finish): the same compile and run with no Grasshopper document needed (<paramref name="d"/> may be
    /// null; the source then sees ghdoc as null). The caller owns the undo record and the report.</summary>
    internal static GhRunScript.ScriptRun Execute(GH_Document d, string source) => RunOnce(d, source);

#if NETFRAMEWORK
    // ---- Rhino 7: CodeDOM, C# 5 -----------------------------------------------------------------------------------------

    private static GhRunScript.ScriptRun RunOnce(GH_Document d, string source)
    {
      var wrapped = CSharpRunCore.Wrap(source);
      var count = CSharpRunCore.LineCount(source);
      System.CodeDom.Compiler.CompilerResults compiled;
      try
      {
        using (var provider = new Microsoft.CSharp.CSharpCodeProvider())
        {
          var options = new System.CodeDom.Compiler.CompilerParameters
          {
            GenerateInMemory = true, GenerateExecutable = false, IncludeDebugInformation = true, TreatWarningsAsErrors = false,
          };
          foreach (var r in References()) options.ReferencedAssemblies.Add(r);
          compiled = provider.CompileAssemblyFromSource(options, wrapped.Text);
        }
      }
      catch (Exception ex)
      {
        return new GhRunScript.ScriptRun { Unavailable = "Dwight could not reach the C# compiler on this Rhino (" + ex.Message + ")." };
      }

      var errors = compiled.Errors.Cast<System.CodeDom.Compiler.CompilerError>().Where(e => !e.IsWarning).ToList();
      if (errors.Count > 0)
      {
        var lines = errors.Take(10).Select(e => CSharpRunCore.ErrorLine(e.Line, e.ErrorNumber, e.ErrorText, count));
        return new GhRunScript.ScriptRun
        {
          Exception = "Compile error (C# 5): " + string.Join("; ", lines) + (errors.Count > 10 ? "; and " + (errors.Count - 10) + " more" : ""),
        };
      }

      var output = new StringWriter();
      var oldOut = Console.Out;
      string exception = null;
      try
      {
        var type = compiled.CompiledAssembly.GetType(CSharpRunCore.ClassName);
        type.GetField("Out").SetValue(null, output);
        Console.SetOut(output);
        type.GetMethod(CSharpRunCore.MethodName).Invoke(null, new object[] { d, Rhino.RhinoDoc.ActiveDoc });
      }
      catch (TargetInvocationException tie)
      {
        var ex = tie.InnerException ?? tie;
        exception = ex.GetType().Name + ": " + ex.Message + AtLine(ex, count);
      }
      catch (Exception ex)
      {
        exception = ex.GetType().Name + ": " + ex.Message;
      }
      finally
      {
        try { Console.SetOut(oldOut); } catch { }
      }
      return new GhRunScript.ScriptRun { Stdout = output.ToString(), Exception = exception };
    }

    /// <summary>The line of the agent's source a runtime exception was thrown from, read from the stack frame inside the run class
    /// (the #line directives put the agent's numbers there), or nothing when the frame has no line.</summary>
    private static string AtLine(Exception ex, int count)
    {
      try
      {
        var frame = new System.Diagnostics.StackTrace(ex, true).GetFrames()?
          .FirstOrDefault(f => f.GetMethod()?.DeclaringType?.Name == CSharpRunCore.ClassName && f.GetFileLineNumber() > 0);
        var line = frame?.GetFileLineNumber() ?? 0;
        return line >= 1 && line <= count ? " (at line " + line + ")" : "";
      }
      catch { return ""; }
    }

    /// <summary>The framework, RhinoCommon, Grasshopper, and what Grasshopper itself references, from the files Rhino loaded.</summary>
    private static System.Collections.Generic.IEnumerable<string> References()
    {
      var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
      foreach (var name in new[] { "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Xml.dll" })
        if (seen.Add(name)) yield return name;
      var loaded = AppDomain.CurrentDomain.GetAssemblies();
      foreach (var a in new[] { typeof(Rhino.RhinoDoc).Assembly, typeof(GH_Document).Assembly })
      {
        var names = new[] { a.GetName().Name }.Concat(a.GetReferencedAssemblies().Select(r => r.Name));
        foreach (var n in names)
        {
          var hit = loaded.FirstOrDefault(l => l.GetName().Name == n);
          string path = null;
          try { if (hit != null && !hit.IsDynamic) path = hit.Location; } catch { }
          if (!string.IsNullOrEmpty(path) && seen.Add(Path.GetFileName(path))) yield return path;
        }
      }
    }
#else
    // ---- Rhino 8 and later: RhinoCode ---------------------------------------------------------------------------------------

    private static GhRunScript.ScriptRun RunOnce(GH_Document d, string source)
    {
      var route = RhinoPython3.Probe(out var unavailable);   // the same RunScript(string, RunContext) route; the header picks the language
      if (route == null) return new GhRunScript.ScriptRun { Unavailable = unavailable.Replace("Python 3 runtime", "script runtime") };
      CSharpWarmup.Ensure();
      var script = CSharpRunCore.ForRhinoCode(source);
      route.Run(script.Text, out var stdout, out var stderr, out var exception);
      // v1.1 finish: a fresh Rhino 8 refuses the language until a script component has run once (see ScriptLanguageWarmup).
      if (PythonWarmup.IsLanguageNotFound(exception) && ScriptLanguageWarmup.Ensure(Dwight.Simplify.ScriptLanguage.CSharp))
        route.Run(script.Text, out stdout, out stderr, out exception);
      return new GhRunScript.ScriptRun
      {
        Stdout = stdout,
        Stderr = CSharpRunCore.AgentPositions(stderr, script),
        Exception = CSharpRunCore.AgentPositions(exception, script),
      };
    }

    /// <summary><c>RhinoCode.Languages.WaitStatusComplete(LanguageSpec.CSharp)</c> once per session. The spike measured it returning at once
    /// and saw no first-run failure with the header; it is kept because Python 3 needed it (Brief FX) and it costs nothing.</summary>
    private static class CSharpWarmup
    {
      private static bool _done;

      public static void Ensure()
      {
        if (_done) return;
        _done = true;
        try
        {
          var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rhino.Runtime.Code");
          var rhinoCode = asm?.GetType("Rhino.Runtime.Code.RhinoCode");
          var specType = asm?.GetType("Rhino.Runtime.Code.Languages.LanguageSpec");
          var languages = rhinoCode?.GetProperty("Languages", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
          var csharp = specType?.GetProperty("CSharp", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
          var wait = languages?.GetType().GetMethod("WaitStatusComplete", new[] { specType });
          if (csharp != null && wait != null) wait.Invoke(languages, new[] { csharp });
        }
        catch { }
      }
    }
#endif
  }
}
