using System;
using System.Collections.Generic;
using System.Linq;

namespace Dwight.Layout
{
  /// <summary>An axis-aligned rectangle in canvas units: left, top, width, height (y grows down, as on the canvas).</summary>
  internal readonly struct SpotBox
  {
    public readonly double X, Y, W, H;
    public SpotBox(double x, double y, double w, double h) { X = x; Y = y; W = Math.Max(0, w); H = Math.Max(0, h); }
    public double R => X + W;
    public double B => Y + H;
    public bool Overlaps(SpotBox o, double margin) =>
      X < o.R + margin && o.X < R + margin && Y < o.B + margin && o.Y < B + margin;
  }

  /// <summary>
  /// Where a laid-out block goes on a canvas that already holds other things (Tharun, 13 Dec: "it shouldn't place it
  /// where there are existing components; it should place it in open areas"). The block keeps its preferred top-left
  /// (where the arranged components were) when that is clear; otherwise it moves to the nearest spot that is clear of
  /// every obstacle by the margin. The candidates are the preferred spot and the spots that touch an obstacle's edge
  /// on each side, on the preferred row or column or the obstacle's own; past everything to the right is always clear,
  /// so an answer always exists. GH-free and deterministic.
  /// </summary>
  internal static class OpenSpot
  {
    public const double Margin = 60;

    public static (double X, double Y) Find(double width, double height, double preferX, double preferY,
      IReadOnlyList<SpotBox> obstacles, double margin = Margin)
    {
      if (obstacles == null || obstacles.Count == 0) return (preferX, preferY);
      bool Clear(double x, double y)
      {
        var b = new SpotBox(x, y, width, height);
        for (var i = 0; i < obstacles.Count; i++) if (b.Overlaps(obstacles[i], margin)) return false;
        return true;
      }
      if (Clear(preferX, preferY)) return (preferX, preferY);

      var candidates = new List<(double X, double Y)>();
      foreach (var o in obstacles)
      {
        var right = o.R + margin; var left = o.X - margin - width; var below = o.B + margin; var above = o.Y - margin - height;
        candidates.Add((right, preferY)); candidates.Add((left, preferY));
        candidates.Add((preferX, below)); candidates.Add((preferX, above));
        candidates.Add((right, o.Y)); candidates.Add((left, o.Y));
        candidates.Add((o.X, below)); candidates.Add((o.X, above));
      }
      var bestD = double.MaxValue; (double X, double Y) best = (0, 0); var found = false;
      foreach (var c in candidates.Distinct().OrderBy(c => Dist(c.X, c.Y, preferX, preferY)).ThenBy(c => c.X).ThenBy(c => c.Y))
      {
        var dd = Dist(c.X, c.Y, preferX, preferY);
        if (found && dd >= bestD) break;
        if (Clear(c.X, c.Y)) { best = c; bestD = dd; found = true; }
      }
      if (found) return best;
      return (obstacles.Max(o => o.R) + margin, preferY);   // past everything: always clear
    }

    private static double Dist(double x, double y, double px, double py) => (x - px) * (x - px) + (y - py) * (y - py);
  }
}
