using System;
using System.Linq;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>v1.1 step 2 part B (Brief GB): run_csharp's wrapper, GH-free.</summary>
  public class CanvasReachBTests
  {
    [Fact]
    public void The_agents_usings_are_lifted_and_the_body_keeps_its_own_line_numbers()
    {
      var w = CSharpRunCore.Wrap("using System.IO;\nusing Rhino.Geometry;\n\nvar p = new Point3d(1,2,3);\nPrint(p);");
      Assert.Equal(3, w.UsingLines);
      Assert.Contains("using System.IO;", w.Text);
      Assert.Single(w.Text.Split('\n').Where(l => l == "using Rhino.Geometry;"));   // not doubled with the default
      Assert.Contains("#line 4\nvar p = new Point3d(1,2,3);", w.Text);
      Assert.Contains("public static void Run(GH_Document ghdoc, RhinoDoc rhdoc) {", w.Text);
      Assert.EndsWith("#line default\n  }\n}\n", w.Text);
    }

    [Fact]
    public void An_agents_own_header_is_dropped_and_its_usings_still_lifted()
    {
      var s = CSharpRunCore.ForRhinoCode("// #! csharp\nusing System.Text;\nvar sb = new StringBuilder();\nPrint(sb.Length);");
      var lines = s.Text.Split('\n');
      Assert.Equal(1, lines.Count(l => l.Contains("#!")));                       // only Dwight's own header
      var usingAt = Array.IndexOf(lines, "using System.Text;");
      var preludeAt = Array.FindIndex(lines, l => l == CSharpRunCore.ScriptPrelude);
      Assert.True(usingAt > 0 && usingAt < preludeAt);                           // above the first statement, where C# needs it
      Assert.Equal(2, s.AgentLine[usingAt]);
      var w = CSharpRunCore.Wrap("#! csharp\nusing System.Text;\nvar sb = new StringBuilder();");
      Assert.DoesNotContain("#!", w.Text);
      Assert.True(w.Text.IndexOf("using System.Text;") < w.Text.IndexOf("class " + CSharpRunCore.ClassName));
    }

    [Fact]
    public void A_body_with_no_usings_starts_at_line_one()
    {
      var w = CSharpRunCore.Wrap("Print(ghdoc.ObjectCount);");
      Assert.Equal(0, w.UsingLines);
      Assert.Contains("#line 1\nPrint(ghdoc.ObjectCount);", w.Text);
    }

    [Fact]
    public void A_single_string_is_printed_as_written_not_used_as_a_format()
    {
      // Print("{...}") binds to the (format, params) overload; with no arguments it must write the text, braces and all.
      var w = CSharpRunCore.Wrap("Print(\"{\\\"x\\\":1}\");");
      Assert.Contains("if (args == null || args.Length == 0) Out.WriteLine(format); else Out.WriteLine(format, args);", w.Text);
    }

    [Theory]
    [InlineData(3, 5, "line 3: CS0103 The name 'x' does not exist")]
    [InlineData(0, 5, "Dwight's wrapper")]
    [InlineData(9, 5, "Dwight's wrapper")]
    public void An_error_names_the_agents_line_or_says_it_is_the_wrappers(int line, int count, string expected) =>
      Assert.StartsWith(expected, CSharpRunCore.ErrorLine(line, "CS0103", "The name 'x' does not exist in the current context", count));
  
    // ---- Rhino 8 and later: RhinoCode (spike 13 Dec 2026) ------------------------------------------------------------

    [Fact]
    public void The_rhinocode_text_starts_with_the_header_the_spike_found_works_and_imports_system_and_linq()
    {
      var s = CSharpRunCore.ForRhinoCode("Print(ghdoc.ObjectCount);");
      var lines = s.Text.Split('\n');
      Assert.Equal("// #! csharp", lines[0]);
      Assert.Contains("using System;", lines);
      Assert.Contains("using System.Linq;", lines);
      Assert.DoesNotContain("using System.Drawing;", lines);   // Point would be ambiguous with Rhino.Geometry.Point
      Assert.Equal(CSharpRunCore.ScriptPrelude, lines[lines.Length - 2]);
      Assert.Equal("Print(ghdoc.ObjectCount);", lines[lines.Length - 1]);
      Assert.Equal(1, s.AgentLine[lines.Length - 1]);
      Assert.All(s.AgentLine.Take(lines.Length - 1), l => Assert.Equal(0, l));
    }

    [Fact]
    public void The_agents_usings_keep_their_line_numbers_and_are_not_doubled()
    {
      var s = CSharpRunCore.ForRhinoCode("using System.IO;\nusing System.Linq;\n\nvar x = 1;\nvar y = missingThing;");
      var lines = s.Text.Split('\n').ToList();
      Assert.Single(lines.Where(l => l == "using System.Linq;"));
      Assert.Equal(1, s.AgentLine[lines.IndexOf("using System.IO;")]);
      Assert.Equal(2, s.AgentLine[lines.IndexOf("using System.Linq;")]);
      Assert.Equal(5, s.AgentLine[lines.IndexOf("var y = missingThing;")]);
    }

    [Fact]
    public void A_runtime_position_reads_as_the_agents_line_and_a_wrapper_one_says_so()
    {
      var s = CSharpRunCore.ForRhinoCode("var a = 1;\nvar y = missingThing;");
      var runtimeLine = s.Text.Split('\n').ToList().IndexOf("var y = missingThing;") + 1;
      Assert.Equal("ExecuteException: The name 'missingThing' does not exist (at [2:9])",
        CSharpRunCore.AgentPositions("ExecuteException: The name 'missingThing' does not exist (at [" + runtimeLine + ":9])", s));
      Assert.Equal("Compile Error (at [Dwight's wrapper])", CSharpRunCore.AgentPositions("Compile Error (at [1:1])", s));
    }

    [Fact]
    public void The_staged_files_path_under_the_users_home_is_dropped()
    {
      var s = CSharpRunCore.ForRhinoCode("x;");
      var text = CSharpRunCore.AgentPositions(@"(Error CS0103) C:\Home\someone\.rhinocode\stage\abc123\script.cs [1:1]", s);
      Assert.DoesNotContain("someone", text);
      Assert.DoesNotContain(".rhinocode", text);
    }

    [Fact]
    public void A_file_uri_staged_path_is_dropped_whole()
    {
      // As Rhino 8 writes it (Brief GB gate, 13 Dec 2026): "file:" was read as a drive letter "e:", leaving "filscript[2:9]".
      var s = CSharpRunCore.ForRhinoCode("var x = 1;\nvar y = missingThing;");
      var line = System.Array.IndexOf(s.AgentLine, 2) + 1;
      var text = CSharpRunCore.AgentPositions("(Error CS0103) file:///C:/Home/someone/.rhinocode/stage/q3tv2z3p.hhc:[" + line + ":9]", s);
      Assert.Equal("(Error CS0103) script [2:9]", text);
      Assert.DoesNotContain("someone", text);
      Assert.DoesNotContain("fil", text);
    }
  }
}
