using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Dwight.Layout.Tests
{
  /// <summary>Reorganise places its block in open canvas (Tharun, 13 Dec): where it was when that is clear, otherwise
  /// the nearest clear spot, never on top of anything it is not arranging.</summary>
  public class OpenSpotTests
  {
    private static bool ClearOfAll(double x, double y, double w, double h, IEnumerable<SpotBox> obs, double m) =>
      obs.All(o => !new SpotBox(x, y, w, h).Overlaps(o, m - 1e-6));

    [Fact]
    public void A_clear_preferred_spot_is_kept()
    {
      var obs = new List<SpotBox> { new SpotBox(1000, 1000, 200, 100) };
      Assert.Equal((0.0, 0.0), OpenSpot.Find(300, 200, 0, 0, obs));
      Assert.Equal((5.0, 7.0), OpenSpot.Find(300, 200, 5, 7, new List<SpotBox>()));
    }

    [Fact]
    public void A_blocked_spot_moves_to_the_nearest_clear_one()
    {
      // a component sits just right of where the block was, inside its new, wider footprint
      var obs = new List<SpotBox> { new SpotBox(250, 50, 100, 60) };
      var (x, y) = OpenSpot.Find(600, 300, 0, 0, obs);
      Assert.True(ClearOfAll(x, y, 600, 300, obs, OpenSpot.Margin));
      // the nearest clear spot is just below it (a 170 move), not right of it (a 410 move)
      Assert.Equal(0.0, x);
      Assert.Equal(50 + 60 + OpenSpot.Margin, y);
    }

    [Fact]
    public void Surrounded_on_every_side_it_still_finds_open_canvas()
    {
      var rng = new Random(3);
      var obs = new List<SpotBox>();
      for (var i = 0; i < 300; i++) obs.Add(new SpotBox(rng.Next(-3000, 3000), rng.Next(-3000, 3000), 80 + rng.Next(200), 40 + rng.Next(100)));
      for (var t = 0; t < 20; t++)
      {
        double w = 200 + rng.Next(1500), h = 150 + rng.Next(1000);
        var (x, y) = OpenSpot.Find(w, h, rng.Next(-2000, 2000), rng.Next(-2000, 2000), obs);
        Assert.True(ClearOfAll(x, y, w, h, obs, OpenSpot.Margin), $"trial {t}");
      }
    }

    [Fact]
    public void It_is_deterministic()
    {
      var obs = Enumerable.Range(0, 50).Select(i => new SpotBox(i * 137 % 2000, i * 311 % 1500, 120, 60)).ToList();
      Assert.Equal(OpenSpot.Find(800, 500, 300, 300, obs), OpenSpot.Find(800, 500, 300, 300, obs.AsEnumerable().Reverse().ToList()));
    }
  }
}
