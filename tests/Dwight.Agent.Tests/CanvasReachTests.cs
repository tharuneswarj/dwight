using System.Linq;
using System.Text.Json.Nodes;
using Dwight.Agent;
using Dwight.Direct;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>v1.1 step 2 part A (Brief GA): the canvas-reach tools' GH-free half - what they are served as and how their arguments parse.</summary>
  public class CanvasReachTests
  {
    private static JsonObject A(string json) => (JsonObject)JsonNode.Parse(json);

    [Theory]
    [InlineData(DirectToolCatalog.Data, false, false)]
    [InlineData(DirectToolCatalog.Trace, false, false)]
    [InlineData(DirectToolCatalog.SetProperties, true, false)]
    [InlineData(DirectToolCatalog.Replace, true, false)]
    public void The_new_tools_are_served_with_the_right_hints(string name, bool mutates, bool solves)
    {
      var d = DirectToolCatalog.Find(name);
      Assert.NotNull(d);
      Assert.Equal(mutates, d.Mutates);
      Assert.Equal(solves, d.Solves);
      Assert.Contains(AgentLoopCore.ToolsFor(TurnCapability.Direct), t => t.Name == name);
    }

    [Fact]
    public void Read_takes_the_selection_and_a_concise_form_and_defaults_to_the_whole_document_in_full()
    {
      Assert.True(ReachArgs.TryRead(A("{}"), out var o, out _));
      Assert.False(o.Selection); Assert.False(o.Concise);
      Assert.True(ReachArgs.TryRead(A("{\"selection\":true,\"detail\":\"concise\"}"), out o, out _));
      Assert.True(o.Selection); Assert.True(o.Concise);
      Assert.False(ReachArgs.TryRead(A("{\"detail\":\"short\"}"), out _, out var err));
      Assert.Contains(ToolErrors.InvalidArgs, err.ToJson());
    }

    [Fact]
    public void Data_reads_a_port_a_branch_and_a_page()
    {
      Assert.True(ReachArgs.TryData(A("{\"id\":3,\"port\":\"S\",\"branch\":\"{0;1}\",\"start\":10,\"limit\":5}"), out var r, out _));
      Assert.Equal(3, r.Port.Id); Assert.Equal("S", r.Port.PortName); Assert.False(r.Input);
      Assert.Equal("{0;1}", r.Branch); Assert.Equal(10, r.Start); Assert.Equal(5, r.Limit);
      Assert.True(ReachArgs.TryData(A("{\"id\":3,\"side\":\"input\"}"), out r, out _));
      Assert.True(r.Input); Assert.Equal(DirectToolCatalog.DefaultDataLimit, r.Limit);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"id\":1,\"branch\":\"0;1\"}")]
    [InlineData("{\"id\":1,\"branch\":\"{a}\"}")]
    [InlineData("{\"id\":1,\"limit\":0}")]
    [InlineData("{\"id\":1,\"limit\":501}")]
    [InlineData("{\"id\":1,\"side\":\"left\"}")]
    public void Data_refuses_what_it_cannot_read(string json) =>
      Assert.False(ReachArgs.TryData(A(json), out _, out _));

    [Theory]
    [InlineData("{0}", true)]
    [InlineData("{0;12;3}", true)]
    [InlineData("{}", false)]
    [InlineData("{0;}", false)]
    [InlineData("0", false)]
    public void A_path_is_braces_round_whole_numbers(string text, bool ok) => Assert.Equal(ok, ReachArgs.IsPath(text));

    [Fact]
    public void Trace_goes_upstream_unless_told_and_bounds_its_depth()
    {
      Assert.True(ReachArgs.TryTrace(A("{\"id\":7}"), out var t, out _));
      Assert.True(t.Upstream); Assert.Equal(DirectToolCatalog.DefaultTraceDepth, t.Depth);
      Assert.True(ReachArgs.TryTrace(A("{\"id\":7,\"direction\":\"downstream\",\"depth\":3}"), out t, out _));
      Assert.False(t.Upstream); Assert.Equal(3, t.Depth);
      Assert.False(ReachArgs.TryTrace(A("{\"id\":7,\"depth\":201}"), out _, out _));
      Assert.False(ReachArgs.TryTrace(A("{\"id\":7,\"direction\":\"sideways\"}"), out _, out _));
    }

    [Fact]
    public void Properties_take_any_mix_and_refuse_an_empty_change_or_a_port_on_a_whole_object_field()
    {
      Assert.True(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":1,\"port\":\"C\",\"mapping\":\"graft\",\"reverse\":true},{\"id\":2,\"enabled\":false,\"preview\":false,\"nickname\":\" Base \"}]}"), out var s, out _));
      Assert.Equal(DataMapping.Graft, s[0].Mapping); Assert.True(s[0].Reverse); Assert.True(s[0].PortOnly);
      Assert.False(s[1].Enabled); Assert.False(s[1].Preview); Assert.Equal("Base", s[1].Nickname); Assert.False(s[1].PortOnly);

      Assert.False(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":1}]}"), out _, out var e1));
      Assert.Contains("changes nothing", e1.ToJson());
      Assert.False(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":1,\"port\":0,\"enabled\":false}]}"), out _, out var e2));
      Assert.Contains("whole component", e2.ToJson());
      Assert.False(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":1,\"mapping\":\"flat\"}]}"), out _, out _));
    }

    [Fact]
    public void Properties_side_names_which_port_and_needs_a_port()
    {
      Assert.True(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":2,\"port\":\"S\",\"side\":\"output\",\"mapping\":\"graft\"}]}"), out var s, out _));
      Assert.Equal("output", s[0].Side);
      Assert.True(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":2,\"port\":\"S\",\"mapping\":\"graft\"}]}"), out s, out _));
      Assert.Null(s[0].Side);
      Assert.False(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":2,\"port\":\"S\",\"side\":\"left\",\"reverse\":true}]}"), out _, out _));
      Assert.False(ReachArgs.TryProperties(A("{\"settings\":[{\"id\":2,\"side\":\"output\",\"nickname\":\"x\"}]}"), out _, out var e));
      Assert.Contains("too", e.ToJson());
    }

    [Fact]
    public void Replace_keeps_the_nickname_unless_told()
    {
      Assert.True(ReachArgs.TryReplace(A("{\"id\":4,\"type\":\"Loft\"}"), out var r, out _));
      Assert.True(r.KeepNickname); Assert.Equal("Loft", r.Type);
      Assert.True(ReachArgs.TryReplace(A("{\"id\":4,\"type\":\"Loft\",\"keepNickname\":false}"), out r, out _));
      Assert.False(r.KeepNickname);
      Assert.False(ReachArgs.TryReplace(A("{\"id\":4}"), out _, out _));
    }

    [Fact]
    public void A_wire_moves_by_name_then_nickname_then_position_and_never_by_guess()
    {
      var fresh = new[] { ("Curves", "C"), ("Options", "O") };
      Assert.Equal(1, ReachArgs.MatchPort(fresh, "Options", "X", 0, 5));
      Assert.Equal(0, ReachArgs.MatchPort(fresh, "Sections", "C", 1, 5));
      Assert.Equal(1, ReachArgs.MatchPort(fresh, "Other", "Z", 1, 2));   // counts match: by position
      Assert.Equal(-1, ReachArgs.MatchPort(fresh, "Other", "Z", 1, 3));  // counts differ: dropped, not guessed
    }
  }
}
