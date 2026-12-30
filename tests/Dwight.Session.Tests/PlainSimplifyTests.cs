using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Dwight.UI;
using Xunit;

namespace Dwight.Session.Tests
{
  /// <summary>Simplify without WebView2 (30 December): the plain windows draw the same JSON as the full panel, say the same sentences, and are answered through the same doors.</summary>
  public class PlainSimplifyTests
  {
    private const string Preview = "{\"title\":\"Fewer steps\",\"canApply\":true,\"changes\":[" +
      "{\"i\":0,\"cls\":\"dead\",\"text\":\"Drop the unused panel\",\"confirm\":false,\"removes\":[{\"type\":\"Panel\",\"id\":7}],\"adds\":[],\"renames\":[]}," +
      "{\"i\":3,\"cls\":\"rewrite\",\"text\":\"One series\",\"confirm\":true,\"removes\":[],\"adds\":[{\"type\":\"Series\",\"nick\":\"S\"}],\"renames\":[{\"type\":\"Number\",\"id\":9,\"nick\":\"Count\"}]}]," +
      "\"advice\":[{\"observation\":\"Two sliders agree\",\"suggestion\":\"Use one\"}]}";

    private static string Script(bool? verified, bool? replace, string source, string diagnosis = "") =>
      "{\"language\":\"C#\",\"summary\":\"Adds them\",\"source\":" + System.Text.Json.JsonSerializer.Serialize(source) +
      ",\"inputs\":[{\"name\":\"x\",\"type\":\"double\",\"access\":\"item\"}],\"outputs\":[{\"name\":\"r\",\"type\":\"object\",\"access\":\"list\"}],\"replaces\":4" +
      (verified == null ? "" : ",\"verified\":" + (verified.Value ? "true" : "false")) + (replace == null ? "" : ",\"allowReplace\":" + (replace.Value ? "true" : "false")) +
      ",\"diagnosis\":\"" + diagnosis + "\"}";

    [Fact]
    public void The_chooser_offers_only_the_modes_that_work_here()
    {
      var modes = PlainSimplify.Modes("[{\"id\":\"logic\",\"name\":\"Better logic\",\"desc\":\"d\",\"live\":true},{\"id\":\"python\",\"name\":\"P\",\"desc\":\"d\",\"live\":false,\"experimental\":true}]");
      Assert.Equal(new[] { "logic" }, modes.Select(m => m.Id));
    }

    [Fact]
    public void A_change_marked_confirm_starts_unticked_and_every_change_keeps_its_own_index()
    {
      var v = PlainSimplify.Preview(Preview);
      Assert.Equal(new[] { 0, 3 }, v.Changes.Select(c => c.Index));
      Assert.Equal(new[] { true, false }, v.Changes.Select(c => c.Ticked));
      Assert.Equal("remove Panel (7)", v.Changes[0].Operations);
      Assert.Equal("add Series (S); name Number (9) “Count”", v.Changes[1].Operations);
      Assert.Equal(new[] { "apply", "dismiss" }, v.Choices.Select(c => c.Command));
      Assert.Contains("Two sliders agree\nUse one", v.Advice);
    }

    [Fact]
    public void With_nothing_to_change_there_is_nothing_to_apply()
    {
      var v = PlainSimplify.Preview("{\"title\":\"Better logic\",\"canApply\":false,\"changes\":[]}");
      Assert.Contains(PlainSimplify.CleanNote, v.Notes);
      Assert.Equal(new[] { "dismiss" }, v.Choices.Select(c => c.Command));
    }

    /// <summary>The preview is where a person agrees to code running on their machine, so all of it is there, however long.</summary>
    [Fact]
    public void The_script_preview_carries_the_whole_source()
    {
      var source = string.Join("\n", Enumerable.Range(0, 3000).Select(i => "  var a" + i + " = \"<b>&\" + " + i + ";")) + "\n// the last line";
      var v = PlainSimplify.Script(Script(true, true, source));
      Assert.Equal(source, v.Source);
      Assert.Contains(source, v.AsText());
      Assert.Contains("x - double, item", v.Specification);
      Assert.Contains("r - object, list", v.Specification);
      var popup = Source("Dwight", "UI", "ResultPopup.cs");
      Assert.Contains("Text = view.Source, ReadOnly = true", popup);
      Assert.Contains("font.MeasureString(\"Mg\\nMg\\nMg\\nMg\").Height / 4f", popup);   // the reported line height is too small and hid the last lines
    }

    [Theory]
    [InlineData(true, true, "replace,alongside,dismiss")]
    [InlineData(true, false, "alongside,dismiss")]
    [InlineData(false, false, "alongside,dismiss")]
    [InlineData(null, null, "alongside,dismiss")]   // a missing field is never read as verified or as leave to replace
    public void Replace_is_offered_only_when_the_run_said_so(bool? verified, bool? replace, string commands)
    {
      var v = PlainSimplify.Script(Script(verified, replace, "a = x;", "Its results differ."));
      Assert.Equal(commands, string.Join(",", v.Choices.Select(c => c.Command)));
      Assert.Equal(verified == true, v.Notes.Any(n => n.StartsWith("Verified.", StringComparison.Ordinal)));
      Assert.Equal(verified != true, v.Notes.Contains(PlainSimplify.DraftNote));
      Assert.Equal(verified == true && replace == true, !v.Notes.Contains("Its results differ."));
      Assert.Contains(PlainSimplify.WhatWasSent, v.After);
    }

    [Fact]
    public void An_applied_change_can_be_undone_and_an_undone_one_applied_again()
    {
      const string body = ",\"summary\":\"1 removed\",\"verified\":\"verified by re-solve\",\"changes\":[{\"i\":2,\"cls\":\"dead\",\"text\":\"t\",\"ops\":[{\"k\":\"remove\",\"type\":\"Panel\",\"id\":7},{\"k\":\"rename\",\"type\":\"N\",\"id\":8,\"to\":\"C\"}]}],\"skipped\":[\"Couldn't externalize 5\"],\"advice\":[]}";
      var on = PlainSimplify.Applied("{\"inPlace\":true" + body, out var verified);
      Assert.Equal("verified by re-solve", verified);
      Assert.Equal(new[] { "undo", "dismiss" }, on.Choices.Select(c => c.Command));
      Assert.Contains("Couldn't externalize 5", on.Notes);
      Assert.Equal("removed Panel (7); named N (8) “C”", on.Changes[0].Operations);
      var off = PlainSimplify.Applied("{\"inPlace\":false" + body, out _);
      Assert.Equal(new[] { "reapply", "dismiss" }, off.Choices.Select(c => c.Command));
      Assert.Contains(PlainSimplify.UndoneNote, off.Notes);
    }

    [Fact]
    public void A_failed_apply_keeps_its_message_its_advice_and_its_retry()
    {
      var v = PlainSimplify.Outcome("Reverted", "The results changed.", "[{\"observation\":\"o\"}]", "Try a corrected proposal");
      Assert.Equal("Reverted", v.Lead);
      Assert.Contains("The results changed.", v.Notes);
      Assert.Equal("retry", Assert.Single(v.Choices).Command);
      Assert.EndsWith("o", v.Advice);
    }

    [Fact]
    public void Broken_JSON_draws_a_window_and_never_offers_to_replace()
    {
      Assert.Equal(new[] { "dismiss" }, PlainSimplify.Preview("{").Choices.Select(c => c.Command));
      Assert.DoesNotContain(PlainSimplify.Script("{").Choices, c => c.Command == "replace");
      Assert.Empty(PlainSimplify.Modes(null));
    }

    [Fact]
    public void The_plain_windows_say_what_the_full_panel_says()
    {
      var shell = Regex.Replace(Source("Dwight", "Resources", "panel-shell.html").Replace("\\'", "'"), "</?b>", "");
      foreach (var said in new[] { PlainSimplify.ChooserLead, PlainSimplify.ChooserNote, PlainSimplify.TickNote, PlainSimplify.CleanNote, PlainSimplify.ReadFirst, PlainSimplify.BuiltAndMatched,
        PlainSimplify.DraftUse, PlainSimplify.SolvesFirst, PlainSimplify.WhatWasSent, PlainSimplify.UndoneNote })
        Assert.Contains(said, shell);
      Assert.Contains(PlainSimplify.DraftNote.Substring("Unverified draft. ".Length), shell);
      Assert.Contains(PlainSimplify.AppliedDraft.Substring("Unverified draft. ".Length), shell);
    }

    /// <summary>One copy of the checks: the busy gate, the document, the re-validation of the ticked subset and the solve beside the components are in methods that take either window.</summary>
    [Fact]
    public void Both_windows_are_answered_through_the_same_checks()
    {
      Assert.Contains("internal sealed class WebPanel : ISimplifyPanel", Source("Dwight", "UI", "WebPanel.cs"));
      var popup = Source("Dwight", "UI", "ResultPopup.cs");
      Assert.Contains("internal sealed class ResultPopup : Form, ISimplifyPanel", popup);
      var actions = Source("Dwight", "LlmActions.cs");
      foreach (var door in new[] { "ApplySelected(DwightSession.Context ctx, ISimplifyPanel", "ApplyToScript(DwightSession.Context ctx, ISimplifyPanel", "RunSimplifyApply(DwightSession.Context ctx, ISimplifyPanel",
        "UndoApplied(ISimplifyPanel", "ReapplySimplify(ISimplifyPanel", "UndoToScript(ISimplifyPanel", "ReapplyToScript(ISimplifyPanel" })
        Assert.Contains(door, actions);
      foreach (var own in new[] { "ToScriptApply", "SimplifyApply.", "ProposalValidator", "SimplifyResolveBuilder" }) Assert.DoesNotContain(own, popup);
      Assert.Contains("OnSimplifyApplySelected?.Invoke(ticked)", popup);
      Assert.Contains("OnToScript?.Invoke(what)", popup);
    }

    /// <summary>The height is measured while painting, and nothing with no height is painted: the refusal after the chooser was blank.</summary>
    [Fact]
    public void The_text_view_has_a_height_before_it_is_first_painted()
    {
      var view = Source("Dwight", "UI", "Drawing", "DocumentView.cs");
      Assert.InRange(view.IndexOf("Height = FirstHeight;", StringComparison.Ordinal), 0, view.IndexOf("Paint += OnPaint;", StringComparison.Ordinal));
    }

    [Fact]
    public void Diagnose_reads_as_words_and_never_as_tags()
    {
      const string json = "{\"lead\":\"Found 1 issue.\",\"chains\":[{\"root\":{\"title\":\"Division (7)\",\"cause\":\"<p><code>Division</code> (7) divides by <strong>0</strong>, x &lt; 1 &amp; y</p>\",\"fix\":\"<ul><li>Raise it</li><li>Or guard it</li></ul>\"}," +
        "\"members\":[{\"title\":\"Area (6)\",\"cause\":\"\",\"fix\":\"\"}]}],\"stray\":[{\"title\":\"Panel (2)\"}]}";
      Assert.Equal("Found 1 issue.\n\n\u2022 Division (7) (root cause)\n   Division (7) divides by 0, x < 1 & y\n   Fix: Raise it\n   Or guard it\n   - Area (6)\n\nNot wired in (may be intentional):\n  - Panel (2)", PlainDiagnose.AsText(json));
      Assert.Equal(PlainDiagnose.Unreadable, PlainDiagnose.AsText("{"));
      Assert.DoesNotContain("Diagnose results render in the WebView panel", Source("Dwight", "UI", "ResultPopup.cs"));
    }

    /// <summary>Every button a view can offer has an answer in the window.</summary>
    [Fact]
    public void Every_choice_a_view_offers_has_a_door()
    {
      var popup = Source("Dwight", "UI", "ResultPopup.cs");
      foreach (Match m in Regex.Matches(Source("Dwight", "UI", "PlainSimplify.cs"), "Command = \"([a-z]+)\""))
        Assert.Contains("what == \"" + m.Groups[1].Value + "\"", popup);
    }

    private static string Source(params string[] parts)
    {
      var dir = AppContext.BaseDirectory;
      while (dir != null && !File.Exists(Path.Combine(dir, "Dwight.sln"))) dir = Path.GetDirectoryName(dir);
      Assert.NotNull(dir);
      return File.ReadAllText(Path.Combine(new[] { dir }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }
  }
}
