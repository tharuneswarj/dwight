using System;
using Eto.Drawing;
using Eto.Forms;
using Grasshopper;
using Dwight.Branding;
using Dwight.UI.Drawing;

namespace Dwight.UI
{
  /// <summary>
  /// The dock's Eto twin, for a Rhino where WebView2 is missing or fails: the mark in the same corner of the canvas, and a click opens the chord's own
  /// menu (<see cref="DwightCanvasPopup.ShowMenu"/>). It holds no History, Notes list or chat: those are pages of the web window. It is made only by
  /// <see cref="DwightDock"/>, when that window cannot exist. Fail-safe; never crashes Rhino.
  /// </summary>
  internal sealed class EtoChip : Form
  {
    private static EtoChip _instance;
    private readonly UITimer _tick;
    private bool _hover;

    internal static void Attach()
    {
      if (_instance != null) return;
      try
      {
        _instance = new EtoChip();
        _instance.Show();
        NativeWindowEffects.ApplyFloating(_instance);
        NativeWindowEffects.SetGhOwner(_instance);
        _instance.Follow();
      }
      catch (Exception ex)
      {
        Rhino.RhinoApp.WriteLine($"Dwight: the simple chip did not attach - {ex.GetType().Name}: {ex.Message}. The Dwight menu and {DwightChord.Label} still work.");
        _instance = null;
      }
    }

    private EtoChip()
    {
      WindowStyle = WindowStyle.None;
      ShowInTaskbar = false;
      ShowActivated = false;   // it comes up with Grasshopper and must not take the keyboard from it
      Topmost = false;
      Resizable = false;
      BackgroundColor = Brand.Surface;
      ClientSize = new Size(OneWindowCore.ChipSize, OneWindowCore.ChipSize);

      var face = new Drawable { BackgroundColor = Brand.Surface, Cursor = Cursors.Pointer, ToolTip = "Dwight" };
      face.Paint += (s, e) =>
      {
        if (_hover) e.Graphics.FillRectangle(Brand.Bar, 0, 0, face.Width, face.Height);
        const float mark = 26f;
        DwightGlyph.Draw(e.Graphics, (face.Width - mark) / 2f, (face.Height - mark) / 2f, mark);
      };
      face.MouseEnter += (s, e) => { _hover = true; face.Invalidate(); };
      face.MouseLeave += (s, e) => { _hover = false; face.Invalidate(); };
      face.MouseUp += (s, e) => { if (e.Buttons == MouseButtons.Primary) DwightCanvasPopup.Safe(OpenMenu); };
      Content = face;

      _tick = new UITimer { Interval = 0.7 };
      _tick.Elapsed += (s, e) => Follow();
      _tick.Start();
      Closed += (s, e) =>
      {
        try { _tick.Stop(); } catch { }
        if (_instance == this) _instance = null;
      };
    }

    /// <summary>The chord's menu, in the canvas's own bottom right corner; "Note here" with nothing selected lands in the middle of the view, as the dock's New note does.</summary>
    private static void OpenMenu()
    {
      var canvas = Instances.ActiveCanvas;
      if (canvas == null) return;
      DwightCanvasPopup.ShowMenu(new System.Drawing.Point(canvas.Width, canvas.Height), canvas.Viewport.MidPoint);
    }

    /// <summary>The chip goes where the canvas is, and hides with it.</summary>
    private void Follow()
    {
      try
      {
        var change = OneWindowCore.FollowCanvas(WalkBar.CanvasShowingNow(), Visible);
        if (change != null)
        {
          Visible = change.Value;
          if (change.Value) NativeWindowEffects.SetGhOwner(this);   // the editor may exist now when it did not at attach
        }
        var canvas = DwightDock.CanvasLogical();
        if (canvas == null) return;
        var box = OneWindowCore.Chip(canvas.Value, 0);
        var size = new Size(box.W, box.H);
        if (ClientSize != size) ClientSize = size;
        var at = new Point(box.X, box.Y);
        if (Location != at) Location = at;
      }
      catch { }
    }
  }
}
