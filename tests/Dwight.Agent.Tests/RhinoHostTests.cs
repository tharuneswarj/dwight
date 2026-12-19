using Dwight.Llm;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Rhino 7 port, phase 1 (audit #5): the words the model reads name the Rhino it is in, and on Rhino 7 carry the C# 5 rule.</summary>
  public class RhinoHostTests
  {
    private const string Prompt = "You are Dwight, working inside Grasshopper (Rhino 8). Script conventions (Rhino 8): C# scripts declare usings.";

    [Fact]
    public void Rhino8_IsUnchangedByAByte()
    {
      Assert.Same(Prompt, RhinoHost.Fit(Prompt, 8, true));
      Assert.Same(Prompt, RhinoHost.Fit(Prompt, 8, false));
    }

    [Fact]
    public void Rhino7_NamesRhino7_AndAddsTheCSharp5RuleOnce()
    {
      var fitted = RhinoHost.Fit(Prompt, 7, true);
      Assert.DoesNotContain("Rhino 8", fitted);
      Assert.Contains("Grasshopper (Rhino 7)", fitted);
      Assert.EndsWith(RhinoHost.CSharp5Rule, fitted);
      Assert.Equal(fitted, RhinoHost.Fit(fitted, 7, true));   // idempotent: never said twice
    }

    [Fact]
    public void Rhino7_WithoutCSharp_OrForAToolDescription_GetsNoRule()
    {
      Assert.DoesNotContain(RhinoHost.CSharp5Rule, RhinoHost.Fit("Explain this canvas (Rhino 8).", 7, true));
      Assert.DoesNotContain(RhinoHost.CSharp5Rule, RhinoHost.Fit("C#: statements as Rhino 8's C# component runs them.", 7, false));
      Assert.Contains("Rhino 7's C# component", RhinoHost.Fit("C#: statements as Rhino 8's C# component runs them.", 7, false));
    }

    [Fact]
    public void Rhino9_IsNamed_WithoutTheRhino7Rule()
    {
      var fitted = RhinoHost.Fit(Prompt, 9, true);
      Assert.Contains("Grasshopper (Rhino 9)", fitted);
      Assert.DoesNotContain(RhinoHost.CSharp5Rule, fitted);
    }

    [Fact]
    public void TheRequestAndTheToolFitAsTheyAreSet_OnTheBuildsOwnRhino()
    {
      var r = new LlmRequest { System = Prompt };
      Assert.Equal(RhinoHost.Fit(Prompt), r.System);
      var t = new LlmTool { Description = "Rhino 8 tool" };
      Assert.Equal(RhinoHost.FitWords("Rhino 8 tool"), t.Description);
    }
  }
}
