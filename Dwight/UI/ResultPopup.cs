using System;
using System.Collections.Generic;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using Dwight.Branding;
using Dwight.UI.Drawing;

namespace Dwight.UI
{
  /// <summary>
  /// The read-output surface (ADR-021), Phase-3 brand pass + ADR-045 custom rendering. A
  /// <b>frameless</b> window (no OS/Rhino title bar): its own custom title bar (the pixel-mantis
  /// glyph + action name + close), a custom-drawn Markdown body (<see cref="DocumentView"/>), and a
  /// footer with the model/time/cost line and pill buttons. Moved by its title bar, sized by the corner
  /// of its footer. Same public API the actions already call. Drive it from the UI thread.
  ///
  /// It is the whole of Dwight's result surface where WebView2 is missing, so everything a run can put on it has to be readable and answerable here: a run can be
  /// stopped, closing the window stops its run, and Simplify's chooser, previews and applied view are drawn from <see cref="PlainSimplify"/>.
  /// </summary>
  internal sealed class ResultPopup : Form, ISimplifyPanel
  {
    private static Color TitleBg => Brand.Bar;

    private readonly DocumentView _doc = new DocumentView();
    private readonly Label _cost;
    private readonly string _action;
    private string _raw = "";
    private bool _pinned, _closed;
    private Scrollable _scroll;
    private PillButton _stop;
    private readonly List<(int Index, CheckBox Box)> _ticks = new List<(int, CheckBox)>();
    private string _previewJson, _scriptJson;
    private readonly StackLayout _choices = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Padding = new Padding(22, 4, 12, 12), BackgroundColor = Brand.Surface, Visible = false };

    /// <summary>What the Retry button runs, set beside the failure it belongs to (as the full window's is).</summary>
    public Action OnRetry { get; set; }

    // Simplify's doors (ISimplifyPanel): set by LlmActions exactly as it sets the full panel's.
    public Action<string> OnSimplifyMode { get; set; }
    public Action<int[]> OnSimplifyApplySelected { get; set; }
    public Action<string> OnToScript { get; set; }
    public Action<int> OnLocate { get; set; }
    public Action OnGotoSelection { get; set; }
    public Action OnUndo { get; set; }
    public Action OnRestore { get; set; }

    private ResultPopup(string title)
    {
      _action = ActionFrom(title);
      Title = title;
      WindowStyle = WindowStyle.None;          // frameless - no OS title bar (ADR-046 surface)
      // MovableByWindowBackground swallowed every child click, so the title bar and the footer's corner ask Windows to move and size the window instead.
      ClientSize = new Size(600, 520);
      Resizable = false;
      ShowInTaskbar = false;
      BackgroundColor = Brand.Surface;

      Content = new TableLayout
      {
        BackgroundColor = Brand.Surface,
        Rows =
        {
          new TableRow(BuildTitleBar()),
          new TableRow(new Panel { Height = 1, BackgroundColor = Brand.Divider }),
          new TableRow(BuildBody()) { ScaleHeight = true },
          new TableRow(_choices),
          new TableRow(BuildFooter(out _cost)),
        },
      };

      KeyDown += (s, e) => { if (e.Key == Keys.Escape) { Close(); e.Handled = true; } };
      Closed += (s, e) => LetGo();
      NativeWindowEffects.HandBack(this);
      SizeChanged += (s, e) => FitContent();
      _open.Add(this);
    }

    /// <summary>A closed window takes its run and its glow with it. Left running, the run kept Dwight busy with nothing on the screen to stop it by.</summary>
    private void LetGo()
    {
      if (_closed) return;
      _closed = true;
      _open.Remove(this);
      try { if (ReferenceEquals(DwightSession.RunningPanel, this)) DwightSession.Stop(); } catch { }
      try { CanvasGlow.ClearIfOwner(this); } catch { }
    }

    // ---- chrome ------------------------------------------------------------------------

    private Control BuildTitleBar()
    {
      var titleContent = new Drawable { BackgroundColor = TitleBg, Height = 40 };
      titleContent.Paint += (s, e) => PaintTitle(titleContent, e);
      NativeWindowEffects.MoveBy(this, titleContent);

      var close = new IconButton("✕");
      close.Clicked += (s, e) => Close();

      return new StackLayout
      {
        Orientation = Orientation.Horizontal,
        BackgroundColor = TitleBg,
        VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Padding(0, 0, 5, 0),
        Items = { new StackLayoutItem(titleContent, true), close },
      };
    }

    private void PaintTitle(Drawable bar, PaintEventArgs e)
    {
      var g = e.Graphics;
      g.AntiAlias = true;
      DwightGlyph.Draw(g, 13f, (bar.Height - 18f) / 2f, 18f);

      var font = Brand.Title(12.5f, FontStyle.Bold);
      var ty = (bar.Height - g.MeasureString(font, "Dwight").Height) / 2f;
      var x = 40f;
      g.DrawText(font, Brand.OnSurface, x, ty, "Dwight");
      x += g.MeasureString(font, "Dwight").Width + 5f;
      g.DrawText(font, Brand.Subtle, x, ty, "·");
      x += g.MeasureString(font, "·").Width + 5f;
      g.DrawText(font, Brand.AccentInk, x, ty, _action);
    }

    private Control BuildBody()
    {
      _doc.SetPlain("Thinking…", Brand.Subtle);
      _scroll = new Scrollable
      {
        Content = _doc,
        ExpandContentWidth = true,
        ExpandContentHeight = false,
        Border = BorderType.None,
        BackgroundColor = Brand.Surface,
      };
      // The platform moved a long answer a few lines at a time; three lines of its text a notch is what a page does.
      _scroll.MouseWheel += (s, e) =>
      {
        if (e.Delta.Height == 0) return;
        var at = _scroll.ScrollPosition;
        _scroll.ScrollPosition = new Point(at.X, Math.Max(0, at.Y - (int)Math.Round(e.Delta.Height * WheelStep)));
        e.Handled = true;
      };
      return _scroll;
    }

    private const int WheelStep = 100;

    private Control BuildFooter(out Label cost)
    {
      cost = new Label { Text = "", TextColor = Brand.Subtle, Font = Brand.Body(11f), VerticalAlignment = VerticalAlignment.Center };

      _stop = new PillButton("Stop");
      _stop.Clicked += (s, e) => { if (ReferenceEquals(DwightSession.RunningPanel, this)) DwightSession.Stop(); else Close(); };
      var pin = new PillButton("Pin");
      pin.Clicked += (s, e) => { _pinned = !_pinned; Topmost = _pinned; pin.Text = _pinned ? "Pinned" : "Pin"; };
      var copy = new PillButton("Copy");
      copy.Clicked += (s, e) => { try { new Clipboard().Text = _raw ?? ""; } catch { } };
      var done = new PillButton("Done", primary: true);
      done.Clicked += (s, e) => Close();
      var corner = new Drawable { Size = new Size(16, 30), Cursor = Cursors.SizeBottomRight, ToolTip = "Drag to size the window" };
      corner.Paint += (s, e) =>
      {
        var pen = new Pen(Brand.Subtle, 1f);
        for (var i = 4; i <= 12; i += 4) e.Graphics.DrawLine(pen, 15 - i, 29, 15, 29 - i);
      };
      NativeWindowEffects.SizeBy(this, corner, new Size(380, 260));

      var inner = new StackLayout
      {
        Orientation = Orientation.Horizontal,
        Spacing = 8,
        VerticalContentAlignment = VerticalAlignment.Center,
        Items = { new StackLayoutItem(cost, true), _stop, pin, copy, done, corner },
      };
      return new Panel { BackgroundColor = TitleBg, Padding = new Padding(12, 8), Content = inner };
    }

    // ---- show / content ----------------------------------------------------------------

    private static ResultPopup _answered;
    private static readonly List<ResultPopup> _open = new List<ResultPopup>();
    private static Rectangle? _place;   // where the window that asked the question stood, for the window its answer opens

    public static ResultPopup ShowThinking(string title)
    {
      if (_answered != null) { _place = _answered.Bounds; _answered.Close(); }
      var place = _place;
      _place = null;
      var popup = new ResultPopup(title);
      if (place.HasValue) popup.Size = place.Value.Size;
      popup.Topmost = _open.Any(p => p._pinned);   // or it would open under a pinned one
      Place(popup, place);
      popup.Show();
      NativeWindowEffects.SetGhOwner(popup);   // no taskbar button of its own: without an owner it falls behind Grasshopper and is lost
      Place(popup, place);   // again: it has no size to keep on the screen until it is shown
      return popup;
    }

    private static void Place(ResultPopup popup, Rectangle? place)
    {
      if (place.HasValue) popup.Location = place.Value.Location; else WindowPlacer.PlaceByMouse(popup);
    }

    private void Working(bool on) { if (_stop != null) _stop.Visible = on; }

    private void ShowText() { _ticks.Clear(); if (!ReferenceEquals(_scroll.Content, _doc)) _scroll.Content = _doc; }

    /// <summary>Render Markdown (Explain output) - custom-drawn (ADR-045).</summary>
    public void SetMarkdown(string markdown) => RunOnUi(() => { ShowText(); _raw = markdown ?? ""; _doc.SetMarkdown(_raw); Offer(); });

    /// <summary>Show plain text (Reorganise status / simple messages).</summary>
    public void SetContent(string content) => RunOnUi(() => { ShowText(); _raw = content ?? ""; _doc.SetPlain(_raw, Brand.OnSurface); Offer(); });

    public void SetError(string message) => RunOnUi(() =>
    {
      ShowText();
      _raw = message ?? "Something went wrong.";
      _doc.SetPlain(_raw, Brand.Error);
      Offer();
      _cost.Text = "Error";
      _cost.TextColor = Brand.Error;
    });

    /// <summary>The model/time/cost line in the footer (ADR-041).</summary>
    public void SetStatus(string text) => RunOnUi(() => { _cost.Text = text ?? ""; _cost.TextColor = Brand.Subtle; });

    // ---- shared-shell members (the Eto fallback degrades gracefully: no staged strip) ----

    public void SetThinking(string label, bool withStages) => RunOnUi(() =>
    {
      ShowText();
      _raw = label ?? "Thinking…";
      _doc.SetPlain(_raw, Brand.Subtle);
      Offer();
      Working(true);
    });

    public void SetRunMeta(string text) => SetStatus(text);

    public void SetStage(int activeIndex) { /* the Eto fallback has no staged strip */ }



    public void ShowState(string kind, string title, string message, string actionLabel, string actionCmd,
      string actionLabel2 = null, string actionCmd2 = null) => RunOnUi(() =>
    {
      ShowText();
      _raw = string.IsNullOrEmpty(title) ? (message ?? "") : (title + "\n\n" + (message ?? ""));
      _doc.SetPlain(_raw, kind == "error" ? Brand.Error : Brand.OnSurface);
      Offer(actionLabel, actionCmd, actionLabel2, actionCmd2);
      OfferTheWayBack();
    });

    /// <summary>The state's own buttons under its text: Reorganise's two questions, Open Settings, Retry. No arguments clears them.</summary>
    private void Offer(string label = null, string cmd = null, string label2 = null, string cmd2 = null)
    {
      Working(false);
      _choices.Items.Clear();
      if (!string.IsNullOrEmpty(label)) _choices.Items.Add(ChoiceButton(label, cmd, true));
      if (!string.IsNullOrEmpty(label2)) _choices.Items.Add(ChoiceButton(label2, cmd2, false));
      _choices.Visible = _choices.Items.Count > 0;
    }

    private PillButton ChoiceButton(string label, string cmd, bool primary)
    {
      var button = new PillButton(label, primary);
      button.Clicked += (s, e) => RunOnUi(() => DwightCanvasPopup.Safe(() => Choose(cmd)));
      return button;
    }

    /// <summary>The same commands <c>WebPanel.DoAction</c> takes. A choice that starts a run opens that run's own window, so this one closes first; while
    /// Dwight is busy nothing could start, so it says so and the question stays.</summary>
    private void Choose(string what)
    {
      if (what == "dismiss") { Close(); return; }
      if (what == "settings") { DwightSettingsPanel.Open(); return; }
      if (what == "webview2") { GetWebView2(); return; }
      if (what == "back-to-changes") { SetSimplifyPreview(_previewJson); return; }
      if (what == "back-to-script") { SetToScriptPreview(_scriptJson); return; }
      if (what == "addkey") { ApiKeyDialog.RunForConfiguredProvider(); return; }
      if (DwightSession.Occupied) { DwightToast.Show(DwightSession.BusyLine); return; }
      if (AnswerSimplify(what)) return;
      var retry = OnRetry;
      _place = Bounds;   // the next question, or the run, opens where this one stood
      Close();
      if (what == "reorganise-whole") LlmActions.ReorganiseWholeConfirmed();
      else if (what == "reorganise-tidy") LlmActions.ReorganiseBoundaries(true);
      else if (what == "reorganise-plain") LlmActions.ReorganiseBoundaries(false);
      else if (what == "retry") retry?.Invoke();
      _place = null;
    }

    // ---- Simplify ----------------------------------------------------------------------

    /// <summary>Simplify's own answers stay in this window: the run they start draws on it. True when <paramref name="what"/> was one.</summary>
    private bool AnswerSimplify(string what)
    {
      if (what.StartsWith("mode:", StringComparison.Ordinal)) { OnSimplifyMode?.Invoke(what.Substring(5)); return true; }
      if (what == "apply")
      {
        var ticked = _ticks.Where(t => t.Box.Checked == true).Select(t => t.Index).ToArray();
        if (ticked.Length == 0) DwightToast.Show("Tick at least one change to apply");
        else { _kept = ticked; OnSimplifyApplySelected?.Invoke(ticked); }
        return true;
      }
      if (what == "replace" || what == "alongside") { OnToScript?.Invoke(what); return true; }
      if (what == "undo") { OnUndo?.Invoke(); return true; }
      if (what == "reapply") { OnRestore?.Invoke(); return true; }
      return false;
    }

    private int[] _kept;   // the ticks last sent, so going back to the changes finds them as they were left

    public void SetSimplifyChooser(string modesJson) => RunOnUi(() =>
    {
      var page = Page();
      page.Items.Add(Words(PlainSimplify.ChooserLead, 13f));
      page.Items.Add(Words(PlainSimplify.ChooserNote, 11.5f, Brand.Subtle));
      foreach (var mode in PlainSimplify.Modes(modesJson))
      {
        page.Items.Add(new StackLayoutItem(ChoiceButton(mode.Name + (mode.Experimental ? " (experimental)" : ""), "mode:" + mode.Id, true), HorizontalAlignment.Left));
        page.Items.Add(Words(mode.Description, 12f));
      }
      _raw = PlainSimplify.ChooserLead;
      ShowPage(page, null);
      SetStatus("");
    });

    public void SetSimplifyPreview(string previewJson) => RunOnUi(() =>
    {
      _previewJson = previewJson;
      _scriptJson = null;
      var view = PlainSimplify.Preview(previewJson);
      if (_kept != null) foreach (var c in view.Changes) c.Ticked = _kept.Contains(c.Index);
      ShowView(view, tick: true);
    });

    public void SetToScriptPreview(string json) => RunOnUi(() =>
    {
      _scriptJson = json;
      _previewJson = null;
      ShowView(PlainSimplify.Script(json), tick: false);
    });

    public void SetSimplifyApplied(string json) => RunOnUi(() =>
    {
      _previewJson = _scriptJson = null;   // applied: nothing left to go back to
      var view = PlainSimplify.Applied(json, out var verified);
      ShowView(view, tick: false);
      SetStatus(verified);
    });

    public void SetSimplifyOutcome(string kind, string title, string message, string statusText, string adviceJson, string retryLabel = null) => RunOnUi(() =>
    {
      ShowView(PlainSimplify.Outcome(title, message, adviceJson, retryLabel), tick: false, lead: kind == "error" ? Brand.Error : (Color?)null);
      OfferTheWayBack();
      if (!string.IsNullOrEmpty(statusText)) SetStatus(statusText);
    });

    /// <summary>A refusal ("these changes don't combine", "document changed") takes the preview's place. The proposal was paid for and is still open, so the window leads back to it.</summary>
    private void OfferTheWayBack()
    {
      if (_previewJson != null && OnSimplifyApplySelected != null) _choices.Items.Add(ChoiceButton("Back to the changes", "back-to-changes", false));
      else if (_scriptJson != null && OnToScript != null) _choices.Items.Add(ChoiceButton("Back to the script", "back-to-script", false));
      _choices.Visible = _choices.Items.Count > 0;
    }

    private void ShowView(PlainSimplify.View view, bool tick, Color? lead = null)
    {
      var page = Page();
      var ticks = new List<(int, CheckBox)>();
      page.Items.Add(Words(view.Lead, 13f, lead));
      foreach (var note in view.Notes) page.Items.Add(Words(note, 12f));
      if (view.CanGoToSelection && OnGotoSelection != null)
        page.Items.Add(new StackLayoutItem(ActionButton("Show the selection on the canvas", () => OnGotoSelection?.Invoke()), HorizontalAlignment.Left));
      foreach (var change in view.Changes)
      {
        var index = change.Index;
        var text = new StackLayout { Orientation = Orientation.Vertical, HorizontalContentAlignment = HorizontalAlignment.Stretch, Spacing = 2, Items = { Words(PlainSimplify.ChangeLine(change), 12f) } };
        if (change.Operations.Length > 0) text.Items.Add(Words(change.Operations, 11f, Brand.Subtle));
        var row = new TableRow();
        if (tick)
        {
          var box = new CheckBox { Checked = change.Ticked };
          ticks.Add((index, box));
          row.Cells.Add(new TableCell(new StackLayout { Items = { box } }));
        }
        row.Cells.Add(new TableCell(text, true));
        row.Cells.Add(new TableCell(new StackLayout { Items = { ActionButton("Find", () => OnLocate?.Invoke(index)) } }));
        page.Items.Add(new TableLayout { Spacing = new Size(8, 0), Rows = { row } });
      }
      if (view.Specification.Length > 0) page.Items.Add(Words(view.Specification.TrimEnd(), 12f));
      if (view.Source.Length > 0) page.Items.Add(new TextArea
      {
        Text = view.Source, ReadOnly = true, Wrap = true, Font = Brand.Mono(11.5f), BackgroundColor = Brand.SurfaceDeep, TextColor = Brand.OnSurface, Tag = SourceTag,
      });
      if (view.After.Length > 0) page.Items.Add(Words(view.After, 11.5f, Brand.Subtle));
      if (view.Advice.Length > 0) page.Items.Add(Words(view.Advice, 12f));
      _raw = view.AsText();
      ShowPage(page, view.Choices);
      _ticks.AddRange(ticks);
    }

    private const string SourceTag = "source";

    private static StackLayout Page() => new StackLayout
    {
      Orientation = Orientation.Vertical, HorizontalContentAlignment = HorizontalAlignment.Stretch, Spacing = 10, Padding = new Padding(22, 16), BackgroundColor = Brand.Surface,
    };

    private static Label Words(string text, float size, Color? colour = null) => new Label { Text = (text ?? "").Replace("&", "&&"), Font = Brand.Body(size), TextColor = colour ?? Brand.OnSurface, Wrap = WrapMode.Word };

    private void ShowPage(StackLayout page, List<PlainSimplify.Choice> choices)
    {
      _ticks.Clear();
      _scroll.Content = page;
      _scroll.ScrollPosition = Point.Empty;
      FitContent();
      Offer();
      if (choices != null) foreach (var c in choices) _choices.Items.Add(ChoiceButton(c.Label, c.Command, c.Primary));
      _choices.Visible = _choices.Items.Count > 0;
    }

    /// <summary>The page as wide as the window less its scroll bar (a Scrollable gives its content the width it asks for), and the script tall enough to show every line of it.</summary>
    private void FitContent()
    {
      if (!(_scroll?.Content is StackLayout page)) return;
      var width = ClientSize.Width - 20;
      if (width < 100 || page.Width == width) return;
      page.Width = width;
      foreach (var box in page.Items.Select(i => i.Control).OfType<TextArea>().Where(t => Equals(t.Tag, SourceTag)))
        box.Height = SourceHeight(box.Text, box.Font, width - 44);
    }

    private static int SourceHeight(string source, Font font, int width)
    {
      var letter = Math.Max(1f, font.MeasureString("MMMMMMMMMM").Width / 10f);
      var columns = Math.Max(20, (int)((width - 24) / letter) - 4);   // a word that does not fit moves down whole, so a line holds a little less than its letters
      var lines = source.Replace("\r", "").Split('\n').Sum(l => 1 + l.Length / columns);
      // Measured, not Font.LineHeight: that says about 13 where Windows draws 18, which hid the script's last lines (Rhino 7, 30 December).
      var line = Math.Max(font.LineHeight, font.MeasureString("Mg\nMg\nMg\nMg").Height / 4f);
      return (int)Math.Ceiling(lines * (line + 1f)) + 24;
    }

    private static PillButton ActionButton(string label, Action action)
    {
      var button = new PillButton(label);
      button.Clicked += (s, e) => DwightCanvasPopup.Safe(action);
      return button;
    }

    /// <summary>Brief CS: this surface renders no state buttons, so the question is a plain dialog, with the sentence left in the window behind it.</summary>
    public void AskToContinue(string title, string sentence, Action onContinue, Action onCancel) => RunOnUi(() =>
    {
      ShowText();
      _raw = title + "\n\n" + sentence;
      _doc.SetPlain(_raw, Brand.OnSurface);
      Offer();
      Working(true);   // Continue goes on in this window
      _answered = this;   // Reorganise continues in a new window, and then this one, with its answered question, goes
      try
      {
        if (LargeRunDialog.Ask(this, title, sentence)) onContinue?.Invoke();
        else onCancel?.Invoke();
      }
      finally { _answered = null; }
    });

    public void SetSteps(string stepsJson) => SetContent("Step by step renders in the WebView panel.");

    /// <summary>The fallback degrades to a plain readout of the lead, each chain (root + downstream), and
    /// the stray list (the interactive glow-on-click + collapsible rows live in the WebView panel).</summary>
    public void SetFaults(string faultsJson) => RunOnUi(() =>
    {
      ShowText();
      _raw = PlainDiagnose.AsText(faultsJson);
      _doc.SetPlain(_raw, Brand.OnSurface);
      Offer();
    });

    /// <summary>The one verb with no plain window. It says why, and both ways forward are buttons.</summary>
    public void SetChat(string messagesJson) => ShowState("notice", "The Build chat needs Microsoft WebView2",
      "It is not working in this Rhino. Explain, Diagnose, Reorganise and Simplify work without it.\n\n" +
      "To build now, turn on MCP mode in Settings and ask Claude Code, Codex or Claude Desktop. They use the same tools on this canvas.\n\n" +
      "To get the Build chat back, install or repair the Microsoft Edge WebView2 Runtime, then restart Rhino. " +
      "The reason it is not working is on Rhino's command line (F2), on the lines that begin with Dwight: WebView2.",
      "Open Settings", "settings", "Get WebView2", "webview2");

    /// <summary>Microsoft's own page, in the person's browser. Nothing is downloaded from here.</summary>
    private static void GetWebView2()
    {
      const string page = "https://developer.microsoft.com/microsoft-edge/webview2/";
      try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(page) { UseShellExecute = true }); }
      catch { Rhino.RhinoApp.WriteLine("Dwight: get WebView2 at " + page); }
    }
    public void AppendChat(string who, string html) { /* fallback: no live chat */ }

    private static string ActionFrom(string title)
    {
      if (string.IsNullOrEmpty(title)) return "";
      var i = title.IndexOf(" - ", StringComparison.Ordinal);
      return i >= 0 ? title.Substring(i + 3) : title;
    }

    /// <summary>On the UI thread, and never on a closed window: a stopped run still reports to the one it had.</summary>
    private void RunOnUi(Action action)
    {
      Action safe = () => { if (!_closed) action(); };
      var app = Application.Instance;
      if (app != null) app.AsyncInvoke(safe); else safe();
    }
  }
}
