using System;
using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>v1.1 step 4 (Brief GE): checkpoints' signatures and Compare, GH-free.</summary>
  public class CompareTests
  {
    private static readonly Guid A = Guid.NewGuid(), B = Guid.NewGuid(), C = Guid.NewGuid(), D = Guid.NewGuid();

    private static CompareCore.ObjectSig O(Guid id, string label, string hash, float x = 0, float y = 0) =>
      new CompareCore.ObjectSig { Id = id, Label = label, Hash = hash, X = x, Y = y };

    private static string[] Names(JsonNode n) => ((JsonArray)n).Select(x => (string)x).ToArray();

    [Fact]
    public void Objects_are_added_removed_changed_or_only_moved()
    {
      var a = new CompareCore.Moment { Objects = { O(A, "Slider (1)", "h1"), O(B, "Circle (2)", "h2"), O(C, "Panel (3)", "h3", 0, 0) } };
      var b = new CompareCore.Moment { Objects = { O(A, "Slider (1)", "h1x"), O(C, "Panel (3)", "h3", 50, 0), O(D, "Loft (4)", "h4") } };
      var d = CompareCore.DiffObjects(a, b);
      Assert.Equal(new[] { "Loft (4)" }, Names(d["added"]));
      Assert.Equal(new[] { "Circle (2)" }, Names(d["removed"]));
      Assert.Equal(new[] { "Slider (1)" }, Names(d["changed"]));
      Assert.Equal(new[] { "Panel (3)" }, Names(d["movedOnly"]));
      Assert.Equal(0, (int)d["unchanged"]);
    }

    [Fact]
    public void A_move_under_the_tolerance_is_no_change()
    {
      var a = new CompareCore.Moment { Objects = { O(A, "x", "h", 10, 10) } };
      var b = new CompareCore.Moment { Objects = { O(A, "x", "h", 10.5f, 10) } };
      Assert.Equal(1, (int)CompareCore.DiffObjects(a, b)["unchanged"]);
    }

    [Fact]
    public void Outputs_report_before_and_after_and_count_the_same()
    {
      var s1 = new CompareCore.OutputSig { Key = "k1", Label = "Series (1).S", Count = 10, Branches = 1, Types = "Number", Min = 0, Max = 9, Hash = "a" };
      var s2 = new CompareCore.OutputSig { Key = "k2", Label = "Circle (2).C", Count = 1, Branches = 1, Types = "Circle", Hash = "c" };
      var s1b = new CompareCore.OutputSig { Key = "k1", Label = "Series (1).S", Count = 20, Branches = 1, Types = "Number", Min = 0, Max = 19, Hash = "b" };
      var s3 = new CompareCore.OutputSig { Key = "k3", Label = "Loft (3).L", Count = 1, Branches = 1, Types = "Brep", Hash = "d" };
      var a = new CompareCore.Moment { Outputs = { s1, s2 } };
      var b = new CompareCore.Moment { Outputs = { s1b, s2, s3 } };
      var d = CompareCore.DiffOutputs(a, b);
      var changed = (JsonArray)d["changed"];
      Assert.Single(changed);
      Assert.Equal("Series (1).S", (string)changed[0]["output"]);
      Assert.Equal("10 items in 1 branch, Number, 0 to 9", (string)changed[0]["before"]);
      Assert.Equal("20 items in 1 branch, Number, 0 to 19", (string)changed[0]["after"]);
      Assert.Equal(new[] { "Loft (3).L" }, Names(d["new"]));
      Assert.Empty(Names(d["gone"]));
      Assert.Equal(1, (int)d["same"]);
    }

    [Fact]
    public void An_output_that_starts_erroring_counts_as_changed()
    {
      var s = new CompareCore.OutputSig { Key = "k", Label = "x", Count = 0, Branches = 0, Hash = "e" };
      var t = new CompareCore.OutputSig { Key = "k", Label = "x", Count = 0, Branches = 0, Hash = "e", Errors = 1 };
      var d = CompareCore.DiffOutputs(new CompareCore.Moment { Outputs = { s } }, new CompareCore.Moment { Outputs = { t } });
      Assert.Contains("1 error", (string)((JsonArray)d["changed"])[0]["after"]);
    }

    [Fact]
    public void Position_is_left_out_of_an_objects_hash()
    {
      const string at1 = "<chunk name=\"Object\"><items><item name=\"NickName\">a</item></items><chunks><chunk name=\"Attributes\"><items><item name=\"Pivot\">1,2</item></items></chunk></chunks></chunk>";
      const string at2 = "<chunk name=\"Object\"><items><item name=\"NickName\">a</item></items><chunks><chunk name=\"Attributes\"><items><item name=\"Pivot\">9,9</item></items></chunk></chunks></chunk>";
      Assert.Equal(CompareCore.Hash(CompareCore.WithoutAttributes(at1)), CompareCore.Hash(CompareCore.WithoutAttributes(at2)));
      Assert.NotEqual(CompareCore.Hash(CompareCore.WithoutAttributes(at1)), CompareCore.Hash(CompareCore.WithoutAttributes(at1.Replace(">a<", ">b<"))));
    }

    [Fact]
    public void The_hash_is_stable_and_separates_parts()
    {
      Assert.Equal(CompareCore.Hash(new[] { "ab", "c" }), CompareCore.Hash(new[] { "ab", "c" }));
      Assert.NotEqual(CompareCore.Hash(new[] { "ab", "c" }), CompareCore.Hash(new[] { "a", "bc" }));
      Assert.Equal(16, CompareCore.Hash("x").Length);
    }

    [Fact]
    public void A_sweep_visits_both_ends_evenly()
    {
      Assert.Equal(new[] { 0.0, 2.5, 5.0, 7.5, 10.0 }, CompareCore.SweepValues(0, 10, 5).ToArray());
      Assert.Equal(new[] { 10.0, 0.0 }, CompareCore.SweepValues(10, 0, 2).ToArray());
    }

    [Fact]
    public void The_guidelines_name_the_checkpoint_and_test_tools()
    {
      foreach (var n in new[] { "dw_checkpoint", "dw_rollback", "dw_compare", "gh_test", "gh_sweep" })
      {
        Assert.Contains(n, AgentGuidelines.Text);
        Assert.NotNull(DirectToolCatalog.Find(n));
      }
    }
  }
}
