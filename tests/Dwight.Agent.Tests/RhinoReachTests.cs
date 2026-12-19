using System;
using System.Linq;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>v1.1 step 3 part A (Brief GC): which commands a script names and which ask first, and the Rhino short ids. GH-free.</summary>
  public class RhinoReachTests
  {
    [Theory]
    [InlineData("-_Box 0,0,0 10,10,0 5", "Box")]
    [InlineData("_-Layer _New Walls _Enter", "Layer,New,Enter")]
    [InlineData("!_Delete", "Delete")]
    [InlineData("-_Text \"_Delete me\" 0,0,0", "Text")]
    [InlineData("-_Circle 0,0,0 5\n-_Purge _Enter", "Circle,Purge,Enter")]
    public void The_commands_a_script_names(string script, string expected) =>
      Assert.Equal(expected.Split(','), RhinoReachCore.CommandWords(script).ToArray());

    [Fact]
    public void Deletes_purge_save_and_export_ask_first_and_ordinary_commands_do_not()
    {
      Assert.Equal(new[] { "Delete" }, RhinoReachCore.AskFirstIn("-_SelAll\n-_Delete", RhinoReachCore.DefaultAskFirst));
      Assert.Equal(new[] { "Purge" }, RhinoReachCore.AskFirstIn("_-Purge _Enter", RhinoReachCore.DefaultAskFirst));
      Assert.Equal(new[] { "Export" }, RhinoReachCore.AskFirstIn("-_Export \"C:\\out.3dm\" _Enter", RhinoReachCore.DefaultAskFirst));
      Assert.Empty(RhinoReachCore.AskFirstIn("-_Box 0,0,0 10,10,0 5", RhinoReachCore.DefaultAskFirst));
      Assert.Empty(RhinoReachCore.AskFirstIn("-_Layer _New GateLayer _Enter", RhinoReachCore.DefaultAskFirst));   // PR 359 gate row 7
      Assert.Equal(new[] { "Delete" }, RhinoReachCore.AskFirstIn("-_SelAll _Delete", RhinoReachCore.DefaultAskFirst));
      Assert.Empty(RhinoReachCore.AskFirstIn("-_Text \"_Delete me\" 0,0,0", RhinoReachCore.DefaultAskFirst));   // quoted text is not a command
      Assert.Contains("personApproved: true", RhinoReachCore.AskFirstRefusal(new[] { "Delete" }));
    }

    [Fact]
    public void The_setting_parses_blank_as_the_default_and_none_as_empty()
    {
      Assert.Equal(RhinoReachCore.DefaultAskFirst, RhinoReachCore.ParseList(""));
      Assert.Empty(RhinoReachCore.ParseList("none"));
      Assert.Equal(new[] { "Delete", "Export" }, RhinoReachCore.ParseList("-_Delete, Export;export"));
      Assert.Equal(RhinoReachCore.DefaultAskFirst, RhinoReachCore.ParseList(RhinoReachCore.DefaultAskFirstSetting));
    }

    [Fact]
    public void A_rhino_object_keeps_its_short_id_and_an_unknown_one_is_refused()
    {
      var map = RhinoIdMap.For(uint.MaxValue - 7);
      var a = Guid.NewGuid(); var b = Guid.NewGuid();
      var ia = map.IdOf(a);
      Assert.StartsWith("r", ia);
      Assert.Equal(ia, map.IdOf(a));
      Assert.NotEqual(ia, map.IdOf(b));
      Assert.True(map.TryGuid(ia, out var g) && g == a);
      Assert.False(map.TryGuid("r9999", out _));
      Assert.False(map.TryGuid("x1", out _));
      Assert.Same(map, RhinoIdMap.For(uint.MaxValue - 7));
    }

    [Fact]
    public void The_rhino_tools_are_served_and_say_they_need_no_grasshopper_document()
    {
      foreach (var n in new[] { "rh_read", "rh_command", "gh_documents" })
      {
        var d = DirectToolCatalog.Find(n);
        Assert.NotNull(d);
        Assert.Contains("no", d.Description);
      }
      Assert.Contains("rh_command", AgentGuidelines.Text);
    }
  }
}
