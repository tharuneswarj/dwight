using System.Linq;
using Dwight.Mcp;
using Xunit;

namespace Dwight.Agent.Tests
{
  /// <summary>17 Dec: a busy or Windows-reserved MCP port falls back to a free one and says why.</summary>
  public class McpPortsTests
  {
    private const string Netsh = "\r\nProtocol tcp Port Exclusion Ranges\r\n\r\nStart Port    End Port\r\n----------    --------\r\n      2980        3079\r\n     50000       50059     *\r\n\r\n* - Administered port exclusions.\r\n";

    [Fact]
    public void Candidates_start_at_the_saved_port_and_skip_the_other_rhinos()
    {
      var c = McpPorts.Candidates(3017, new[] { 3018, 3019 });
      Assert.Equal(3017, c[0]);
      Assert.Equal(3020, c[1]);
      Assert.Equal(21, c.Count);
      Assert.DoesNotContain(3018, c);
    }

    [Fact]
    public void Netsh_ranges_are_read_and_a_reserved_port_is_named_as_windows()
    {
      var r = McpPorts.ParseExcluded(Netsh);
      Assert.Equal(new[] { (2980, 3079), (50000, 50059) }, r.Select(kv => (kv.Key, kv.Value)).ToArray());
      Assert.Contains("reserved by Windows (range 2980-3079", McpPorts.Why(3017, Netsh));
      Assert.Contains("in use by another program", McpPorts.Why(4000, Netsh));
      Assert.Contains("in use", McpPorts.Why(3017, ""));
    }

    [Fact]
    public void Any_free_gives_a_usable_port()
    {
      var p = McpPorts.AnyFree();
      Assert.InRange(p, 1024, 65535);
    }
  }
}
