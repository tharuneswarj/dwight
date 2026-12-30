using System;
using System.Linq;
using Eto.Drawing;
using Eto.Forms;
using Grasshopper.Kernel;
using Dwight.Branding;
using Dwight.Session;

namespace Dwight.UI
{
  /// <summary>
  /// The note editor's Eto twin (WebView2 missing or failed): the text, Save, Delete for a note that exists, and Cancel. It writes through the same doors as
  /// <see cref="DwightNotePanel"/>, so the bound and its sentence are the same. "Ask Dwight about this" and the pin switch stay with the web panel.
  /// </summary>
  internal sealed class EtoNoteDialog : Dialog
  {
    public static void Run(GH_Document doc, string noteId, Guid? anchor, System.Drawing.PointF point)
    {
      if (doc == null) return;
      try { new EtoNoteDialog(doc, noteId, anchor, point).ShowModal(); }
      catch (Exception ex) { Rhino.RhinoApp.WriteLine("Dwight: the note could not be opened - " + ex.Message); }
    }

    private EtoNoteDialog(GH_Document doc, string noteId, Guid? anchor, System.Drawing.PointF point)
    {
      var existing = noteId == null ? null : CommandHistory.Notes(doc).FirstOrDefault(n => n.Id == noteId);
      Title = existing == null ? "Dwight - New note" : "Dwight - Note";
      ClientSize = new Size(380, 300);
      Resizable = true;
      BackgroundColor = Brand.Surface;

      var text = new TextArea { Text = existing?.Text ?? "", Wrap = true, AcceptsTab = false, BackgroundColor = Brand.SurfaceDeep, TextColor = Brand.OnSurface, Font = Brand.Body(12.5f) };
      var status = new Label { TextColor = Brand.Error, Font = Brand.Body(11f), Wrap = WrapMode.Word };

      var save = new Button { Text = "Save" };
      save.Click += (s, e) =>
      {
        try
        {
          string why;
          if (existing != null)
          {
            if (!CommandHistory.EditNote(doc, noteId, text.Text, out why)) { status.Text = why; return; }
          }
          else
          {
            var made = DwightNotePanel.MakeNew(doc, anchor, point, text.Text, DwightNotes.ByYou, null, out why);
            if (made == null) { status.Text = why; return; }
            CanvasNotes.Reveal(made.Id);
            CommandHistory.AddNote(doc, made);
          }
          Close();
        }
        catch (Exception ex) { status.Text = "The note was not saved: " + ex.Message; }
      };
      var cancel = new Button { Text = "Cancel" };
      cancel.Click += (s, e) => Close();

      var buttons = new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8 };
      if (existing != null)
      {
        var delete = new Button { Text = "Delete", ToolTip = "A deleted note is gone: Dwight does not keep it." };
        delete.Click += (s, e) => { try { CommandHistory.DeleteNote(doc, noteId); Close(); } catch (Exception ex) { status.Text = "The note was not deleted: " + ex.Message; } };
        buttons.Items.Add(delete);
      }
      buttons.Items.Add(new StackLayoutItem(null, true));
      buttons.Items.Add(cancel);
      buttons.Items.Add(save);

      Content = new TableLayout
      {
        Padding = new Padding(14),
        Spacing = new Size(0, 8),
        Rows = { new TableRow(text) { ScaleHeight = true }, new TableRow(status), new TableRow(buttons) },
      };
      AbortButton = cancel;   // Escape
      WindowPlacer.PlaceCentred(this, "simple note, before show");
      Shown += (s, e) => { NativeWindowEffects.SetGhOwner(this); WindowPlacer.PlaceCentred(this, "simple note, after show"); text.Focus(); };
    }
  }
}
