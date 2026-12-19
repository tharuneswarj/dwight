using System.Linq;
using Dwight.Agent;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>Brief GH: the fixes the ten-task evaluation pointed to, on their GH-free side.</summary>
  public class EvaluationFixTests
  {
    [Fact]
    public void A_direct_turn_never_gets_the_card_flow_note()
    {
      // The ten-task run's task 7: a direct turn that announced a change drew "you made no request_mutation call", which a direct turn cannot make.
      var r = new TurnResult { Outcome = TurnOutcome.Complete, Text = "I'll raise the card to add the script now." };
      Assert.False(AgentLoopCore.AnnouncedNothingAsked(TurnCapability.Direct, r));
      Assert.Null(AgentLoopCore.NothingAskedHtml(TurnCapability.Direct, r));
      Assert.Null(AgentLoopCore.NothingAskedReport(TurnCapability.Direct, r));
    }

    [Fact]
    public void Solve_offers_a_fresh_timed_solve()
    {
      var d = DirectToolCatalog.Find(DirectToolCatalog.Solve);
      Assert.NotNull(d.InputSchema["properties"]["fresh"]);
      Assert.Contains("solveMs", d.InputSchema["properties"]["fresh"]["description"].ToString());
    }

    [Fact]
    public void Bake_takes_one_layer_per_branch_with_colours()
    {
      var p = DirectToolCatalog.Find(DirectToolCatalog.RhBake).InputSchema["properties"];
      Assert.Equal("array", (string)p["layers"]["type"]);
      Assert.Equal("array", (string)p["layerColours"]["type"]);
    }

    [Fact]
    public void Data_lists_a_bounded_number_of_branches()
    {
      Assert.InRange(DirectToolCatalog.MaxDataBranches, 1, DirectToolCatalog.MaxDataLimit);
    }
  }
}
