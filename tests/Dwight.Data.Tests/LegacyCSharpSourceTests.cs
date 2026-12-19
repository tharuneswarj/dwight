using System.Linq;
using Dwight.Data;
using Xunit;

namespace Dwight.Data.Tests
{
  /// <summary>
  /// Rhino 7 port, phase 1: the translation from Dwight's Rhino 8-shaped C# to the three texts Rhino 7's C# Script stores,
  /// and the read back. What these cannot see is whether Rhino 7 compiles the result; that is the Rhino 7 gate's row, and
  /// the C# 5 compile check in <c>tools/rh7-compile-check</c> measured on 12 December.
  /// </summary>
  public class LegacyCSharpSourceTests
  {
    private const string BuildShaped =
"using System;\n" +
"using System.Collections.Generic;\n" +
"using System.Linq;\n" +
"using Rhino.Geometry;\n" +
"\n" +
"public class Script_Instance : GH_ScriptInstance\n" +
"{\n" +
"  private void RunScript(int count, double ratio, List<double> weights, ref List<Point3d> pts, ref object info)\n" +
"  {\n" +
"    pts = new List<Point3d>();\n" +
"    for (int i = 0; i < count; i++) pts.Add(new Point3d(i * ratio, Scale(i), 0));\n" +
"    info = \"{\" + weights.Count + \"}\";   // a brace in a string\n" +
"  }\n" +
"\n" +
"  private static double Scale(int i) { return i * 0.5; }\n" +
"}";

    [Fact]
    public void BuildShape_SplitsIntoUsingsAdapterAndTheScriptsOwnMethod()
    {
      Assert.True(LegacyCSharpSource.TrySplit(BuildShaped, out var p, out var error), error);

      // Rhino 7's template carries System, Generic, Rhino.Geometry; only Linq is extra
      Assert.Equal("using System.Linq;", p.Using);

      // the body Rhino 7 runs calls the script's own method with converted inputs and typed output locals
      Assert.Contains("List<Point3d> __dw_pts = default(List<Point3d>);", p.Script);
      Assert.Contains("object __dw_info = default(object);", p.Script);
      Assert.Contains("__DwightRunScript(__DwightAs<int>(count), __DwightAs<double>(ratio), __DwightList<double>(weights), ref __dw_pts, ref __dw_info);", p.Script);
      Assert.Contains("pts = __dw_pts;", p.Script);
      Assert.Contains("info = __dw_info;", p.Script);

      // the script's own RunScript is kept whole, renamed, and its other members travel with it
      Assert.Contains("private void __DwightRunScript(int count, double ratio, List<double> weights, ref List<Point3d> pts, ref object info)", p.Additional);
      Assert.Contains("pts.Add(new Point3d(i * ratio, Scale(i), 0));", p.Additional);
      Assert.Contains("private static double Scale(int i)", p.Additional);
      Assert.DoesNotContain("void RunScript(", p.Additional);
      Assert.Contains("private static T __DwightAs<T>(object o)", p.Additional);
      Assert.Contains("private static List<T> __DwightList<T>(object o)", p.Additional);
      Assert.DoesNotContain("__DwightTree", p.Additional);
    }

    [Fact]
    public void WhatDwightWrote_ReadsBackByteForByte()
    {
      Assert.True(LegacyCSharpSource.TrySplit(BuildShaped, out var p, out _));
      Assert.Equal(BuildShaped, LegacyCSharpSource.OriginalOf(p.Using, p.Script, p.Additional));
    }

    [Fact]
    public void ReadBack_SurvivesRhino7RewritingNewlines()
    {
      Assert.True(LegacyCSharpSource.TrySplit(BuildShaped, out var p, out _));
      string Crlf(string s) => s.Replace("\n", "\r\n");
      Assert.Equal(BuildShaped, LegacyCSharpSource.OriginalOf(Crlf(p.Using), Crlf(p.Script), Crlf(p.Additional)));
    }

    [Fact]
    public void AnEditInRhino7sEditor_DropsTheOriginal()
    {
      Assert.True(LegacyCSharpSource.TrySplit(BuildShaped, out var p, out _));
      Assert.Null(LegacyCSharpSource.OriginalOf(p.Using, p.Script + "\nPrint(\"x\");", p.Additional));
      Assert.Null(LegacyCSharpSource.OriginalOf(p.Using, p.Script, p.Additional.Replace("0.5", "0.25")));
      Assert.Null(LegacyCSharpSource.OriginalOf(p.Using + "\nusing System.Text;", p.Script, p.Additional));
      Assert.DoesNotContain(LegacyCSharpSource.MarkerPrefix, LegacyCSharpSource.WithoutMarker(p.Additional));
    }

    [Fact]
    public void Statements_BecomeTheBodyAsTheyAre()
    {
      const string toScript = "using System.Linq;\nusing Rhino.Geometry;\n\nA = x + y;\nB = new[] { 1, 2 }.Sum();";
      Assert.True(LegacyCSharpSource.TrySplit(toScript, out var p, out var error), error);
      Assert.Equal("using System.Linq;", p.Using);
      Assert.Equal("A = x + y;\nB = new[] { 1, 2 }.Sum();", p.Script);
      Assert.StartsWith(LegacyCSharpSource.MarkerPrefix, p.Additional);
      Assert.Equal(toScript, LegacyCSharpSource.OriginalOf(p.Using, p.Script, p.Additional));
    }

    [Fact]
    public void ABareRunScript_WithNoClass_IsWrappedAndReadsBackAsWritten()
    {
      // Rhino 7 gate, 13 December: an agent sent RunScript as a bare method, and Dwight refused it
      const string bare =
"using System.Linq;\n" +
"private void RunScript(double r, ref object A)\n" +
"{\n" +
"  A = Math.PI * r * r + Extra();\n" +
"}\n" +
"\n" +
"private double Extra() { return new[] { 0.0 }.Sum(); }";
      Assert.True(LegacyCSharpSource.TrySplit(bare, out var p, out var error), error);
      Assert.Equal("using System.Linq;", p.Using);
      Assert.Contains("__DwightRunScript(__DwightAs<double>(r), ref __dw_A);", p.Script);
      Assert.Contains("private void __DwightRunScript(double r, ref object A)", p.Additional);
      Assert.Contains("private double Extra()", p.Additional);
      Assert.DoesNotContain("class Script_Instance", p.Additional);
      Assert.Equal(bare, LegacyCSharpSource.OriginalOf(p.Using, p.Script, p.Additional));
    }

    [Fact]
    public void AClassWithoutRunScript_IsRefusedWithAReason()
    {
      Assert.False(LegacyCSharpSource.TrySplit("public class Helper { int x; }", out _, out var error));
      Assert.Contains("no RunScript", error);
    }

    [Fact]
    public void ARunScriptInACommentOrString_IsNotTheMethod()
    {
      const string src =
"// void RunScript(int x) is what the template generates\n" +
"public class Script_Instance : GH_ScriptInstance\n" +
"{\n" +
"  string note = \"void RunScript(\";\n" +
"  private void RunScript(double x, ref object A)\n" +
"  {\n" +
"    A = x * 2;\n" +
"  }\n" +
"}";
      Assert.True(LegacyCSharpSource.TrySplit(src, out var p, out var error), error);
      Assert.Contains("__DwightRunScript(__DwightAs<double>(x), ref __dw_A);", p.Script);
      Assert.Contains("string note = \"void RunScript(\";", p.Additional);
      Assert.Contains("private void __DwightRunScript(double x, ref object A)", p.Additional);
    }

    [Fact]
    public void TreeInputs_OutParameters_ObjectInputs_AndKeywordNames()
    {
      const string src =
"public class Script_Instance : GH_ScriptInstance\n" +
"{\n" +
"  private void RunScript(DataTree<Curve> crvs, object any, int @base, out DataTree<Point3d> ends)\n" +
"  {\n" +
"    ends = new DataTree<Point3d>();\n" +
"  }\n" +
"}";
      Assert.True(LegacyCSharpSource.TrySplit(src, out var p, out var error), error);
      Assert.Contains("DataTree<Point3d> __dw_ends = default(DataTree<Point3d>);", p.Script);
      Assert.Contains("__DwightRunScript(__DwightTree<Curve>(crvs), any, __DwightAs<int>(@base), out __dw_ends);", p.Script);
      Assert.Contains("ends = __dw_ends;", p.Script);
      Assert.Contains("private static DataTree<T> __DwightTree<T>(object o)", p.Additional);
    }

    [Fact]
    public void TypesAfterTheClass_TravelIntoTheClassAsNestedTypes()
    {
      const string src =
"public class Script_Instance : GH_ScriptInstance\n" +
"{\n" +
"  private void RunScript(double x, ref object A) { A = new Cell(x).Size; }\n" +
"}\n" +
"\n" +
"public class Cell { public double Size; public Cell(double s) { Size = s; } }";
      Assert.True(LegacyCSharpSource.TrySplit(src, out var p, out var error), error);
      Assert.Contains("public class Cell { public double Size;", p.Additional);
    }

    /// <summary>Rhino 7's own editor view of a script a person wrote: the template regions are stubs and must not travel.</summary>
    [Fact]
    public void Rhino7sEditorView_SplitsWithoutItsTemplateStubs()
    {
      const string editorView =
"using System;\n" +
"using System.Collections;\n" +
"using System.Collections.Generic;\n" +
"\n" +
"using Rhino;\n" +
"using Rhino.Geometry;\n" +
"\n" +
"using Grasshopper;\n" +
"using Grasshopper.Kernel;\n" +
"using Grasshopper.Kernel.Data;\n" +
"using Grasshopper.Kernel.Types;\n" +
"\n" +
"using System.IO;\n" +
"\n" +
"/// <summary>\n" +
"/// This class will be instantiated on demand by the Script component.\n" +
"/// </summary>\n" +
"public class Script_Instance : GH_ScriptInstance\n" +
"{\n" +
"#region Utility functions\n" +
"  /// <summary>Print a String to the [Out] Parameter of the Script component.</summary>\n" +
"  private void Print(string text) { /* Implementation hidden. */ }\n" +
"#endregion\n" +
"\n" +
"#region Members\n" +
"  /// <summary>Gets the current Rhino document.</summary>\n" +
"  private readonly RhinoDoc RhinoDocument;\n" +
"  private readonly int Iteration;\n" +
"#endregion\n" +
"\n" +
"  private void RunScript(double x, object y, ref object A)\n" +
"  {\n" +
"    A = x + 1;\n" +
"  }\n" +
"\n" +
"  // <Custom additional code> \n" +
"  int counter = 0;\n" +
"  // </Custom additional code> \n" +
"}";
      Assert.True(LegacyCSharpSource.TrySplit(editorView, out var p, out var error), error);
      Assert.Equal("using System.IO;", p.Using);
      Assert.DoesNotContain("Implementation hidden", p.Additional);
      Assert.DoesNotContain("private readonly RhinoDoc RhinoDocument;", p.Additional);
      Assert.Contains("int counter = 0;", p.Additional);
      Assert.Contains("__DwightRunScript(__DwightAs<double>(x), y, ref __dw_A);", p.Script);
    }

    [Fact]
    public void Parameters_KeepModifiersTypesAndNames()
    {
      var ps = LegacyCSharpSource.ParseParameters(" Dictionary<string, int> map, ref double[] values , out object A");
      Assert.Equal(3, ps.Count);
      Assert.Equal("Dictionary<string, int>", ps[0].Type);
      Assert.Null(ps[0].Modifier);
      Assert.Equal("ref", ps[1].Modifier);
      Assert.Equal("double[]", ps[1].Type);
      Assert.Equal("out", ps[2].Modifier);
      Assert.Equal("A", ps.Last().Name);
    }
  }
}
