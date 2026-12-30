using System;
using System.Collections.Generic;
using Eto.Drawing;
using Eto.Forms;
using Dwight.Branding;
using Dwight.Config;
using Dwight.Credentials;
using Dwight.Llm;
using Dwight.UI.Drawing;

namespace Dwight.UI
{
  /// <summary>
  /// The plain Settings window, for a Rhino where WebView2 does not work: a frameless, branded dialog with the web panel's own choices - Run on, provider,
  /// profile, a pinned model, the provider's key, approval, Full control and MCP mode. The invocation trigger is fixed (Ctrl+Shift+Right-click, ADR-047), shown
  /// as info, not a choice.
  /// </summary>
  internal sealed class SettingsDialog : Dialog<bool>
  {
    // R11: these were dark whatever the theme, so in light a user could not read what they typed (1.18:1).
    private static Color TitleBg => Brand.Bar;
    private static Color FieldBg => Brand.SurfaceDeep;

    private readonly DropDown _provider = NewDrop();
    private static readonly string[] Postures = { DwightConfig.PostureEconomy, DwightConfig.PostureBalanced, DwightConfig.PostureQuality, DwightConfig.PostureUltra };
    private readonly DropDown _posture = NewDrop();
    private readonly DropDown _model = NewDrop();      // the pin: its first row is "use the profile"
    private readonly List<string> _modelIds = new List<string>();
    private readonly Label _appliesTo = Hint("");
    private PillButton _setKey, _clearKey;
    // Brief AL: the same three-way approval choice the Settings panel has, with the same sentences (ApprovalMode owns them).
    private readonly DropDown _approval = NewDrop();
    // Full control (U90): the same switch, the same sentence (FullControl owns it).
    private readonly CheckBox _fullControl = new CheckBox { Text = Dwight.Agent.FullControl.SettingLabel, TextColor = Brand.OnSurface, Font = Brand.Body(12.5f) };
    // Run on and MCP mode, as the web panel has them: without them a person on the fallback could not leave the API key or let an outside app in.
    private static readonly string[] Engines = { Dwight.ClaudeCode.ClaudeCodeMode.ApiKey, Dwight.ClaudeCode.ClaudeCodeMode.ClaudeCodeEngine, Dwight.ClaudeCode.ClaudeCodeMode.CodexEngine };
    private readonly DropDown _engine = NewDrop();
    private readonly CheckBox _mcp = new CheckBox { Text = "MCP mode", TextColor = Brand.OnSurface, Font = Brand.Body(12.5f) };
    private readonly Label _keyStatus = new Label { Font = Brand.Body(12.5f) };
    private readonly Drawable _keyDot = Dot(Brand.Warning);

    private const int DialogWidth = 480;
    private const int ScrollBarRoom = 20;   // the vertical bar takes 17; the page must not be wider than what is left, or it scrolls sideways

    /// <summary>760, or less where a screen is shorter, so Save is on the screen when it opens.</summary>
    private static int HeightThatFits()
    {
      var height = 760;
      try { foreach (var screen in Screen.Screens) height = Math.Min(height, (int)screen.WorkingArea.Height - 20); } catch { }
      return Math.Max(360, height);
    }

    private SettingsDialog()
    {
      Title = "Dwight - Settings";
      WindowStyle = WindowStyle.None;
      ClientSize = new Size(DialogWidth, HeightThatFits());
      Resizable = false;
      BackgroundColor = Brand.Surface;

      var s = DwightSettings.Current;

      foreach (var p in DwightConfig.Providers) _provider.Items.Add(DwightConfig.ProviderLabel(p));
      _provider.SelectedIndex = Math.Max(0, Array.IndexOf(DwightConfig.Providers, s.EffectiveProvider));
      foreach (var name in new[] { "Economy", "Balanced", "Quality", "Ultra" }) _posture.Items.Add(name);
      _posture.SelectedIndex = Array.IndexOf(Postures, s.Posture) >= 0 ? Array.IndexOf(Postures, s.Posture) : 1;
      FillModels(s.OverrideModelId);
      _provider.SelectedIndexChanged += (o, e) => { FillModels(ChosenModel); RefreshKeyStatus(); };
      foreach (var mode in Dwight.Agent.ApprovalMode.All) _approval.Items.Add(Dwight.Agent.ApprovalMode.Label(mode));
      _approval.SelectedIndex = Math.Max(0, Array.IndexOf(Dwight.Agent.ApprovalMode.All, Dwight.Agent.ApprovalMode.Normalise(s.ApprovalMode)));
      _approval.SelectedIndexChanged += (o, e) => UpdateApprovalHint();
      UpdateApprovalHint();
      _fullControl.Checked = s.FullControl;
      foreach (var name in new[] { "API key", "Claude Code", "Codex" }) _engine.Items.Add(name);
      _engine.SelectedIndex = Math.Max(0, Array.IndexOf(Engines, Dwight.ClaudeCode.ClaudeCodeMode.Normalise(s.Engine)));
      try { _mcp.Checked = Dwight.Mcp.McpHost.ModeOn; } catch { }

      _setKey = new PillButton("Set / replace key");
      _setKey.Clicked += (o, e) =>
      {
        var target = LlmProviders.TargetFor(ChosenProvider);
        if (target != null) ApiKeyDialog.Run(target, DwightConfig.ProviderLabel(ChosenProvider));
        RefreshKeyStatus();
      };
      _clearKey = new PillButton("Remove");
      _clearKey.Clicked += (o, e) =>
      {
        var target = LlmProviders.TargetFor(ChosenProvider);
        if (target != null) try { CredentialStore.Delete(target); } catch { }
        RefreshKeyStatus();
      };
      RefreshKeyStatus();
      _engine.SelectedIndexChanged += (o, e) => UpdateAppliesTo();
      UpdateAppliesTo();

      var ok = new PillButton("Save", primary: true);
      ok.Clicked += (o, e) => Save(s);
      var cancel = new PillButton("Cancel");
      cancel.Clicked += (o, e) => Close(false);

      var body = new StackLayout
      {
        Orientation = Orientation.Vertical,
        HorizontalContentAlignment = HorizontalAlignment.Stretch,
        Spacing = 6,
        Width = DialogWidth - ScrollBarRoom,   // a Scrollable gives its content the width it asks for, and the longest Usage line asked for 900
        Padding = new Padding(18, 14),
        Items =
        {
          // Brief BC: the web panel's order - provider and key, the Build controls, Usage, then the shortcut - with the same short
          // labels, and every explanation as a tooltip on its control, since this dialog has no info icons.
          Hint("WebView2 is not working in this Rhino, so this is the simple Settings window."),
          Row("Run on", _engine),
          Spacer(10),
          GroupHeader("Provider & models"),
          _appliesTo,
          Row("Provider", _provider),
          WithTip(Row("Profile", _posture), "How strong a model Dwight picks for each task. Economy costs least, Ultra most."),
          WithTip(Row("Model", _model), "Pins one model for every task. The first row leaves the choice to the profile."),
          Spacer(10),
          GroupHeader("API key"),
          Row("Status", new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, VerticalContentAlignment = VerticalAlignment.Center, Items = { _keyDot, _keyStatus } }),
          new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { _setKey, _clearKey } },
          Spacer(10),
          WithTip(GroupHeader("Build"), Dwight.Agent.ChatHeader.SettingsHint),
          Row("Approval", _approval),
          WithTip(_fullControl, Dwight.Agent.FullControl.SettingSentence),
        },
      };
      AddUsage(body);
      body.Items.Add(Spacer(10));
      body.Items.Add(GroupHeader("MCP"));
      body.Items.Add(WithTip(_mcp, "Lets Claude Code, Codex or Claude Desktop work in this Grasshopper. The Connect commands are in the Dwight menu while it is on."));
      body.Items.Add(Spacer(10));
      body.Items.Add(GroupHeader("Invocation"));
      body.Items.Add(WithTip(Row("Pop-up trigger", Field("Ctrl + Shift + Right-click")), "The only trigger - leaves Grasshopper's native menu intact."));

      var footerInner = new StackLayout
      {
        Orientation = Orientation.Horizontal, Spacing = 8,
        Items = { new StackLayoutItem(null, true), cancel, ok },
      };
      var footer = new Panel { BackgroundColor = Brand.Bar, Padding = new Padding(14, 10), Content = footerInner };

      Content = new TableLayout
      {
        BackgroundColor = Brand.Surface,
        Rows =
        {
          new TableRow(TitleBar()),
          new TableRow(new Panel { Height = 1, BackgroundColor = Brand.Divider }),
          new TableRow(new Scrollable { Content = body, ExpandContentWidth = true, ExpandContentHeight = false, Border = BorderType.None, BackgroundColor = Brand.Surface }) { ScaleHeight = true },
          new TableRow(footer),
        },
      };

      WindowPlacer.PlaceCentred(this, "simple settings, before show");
      Shown += (s2, e) => { NativeWindowEffects.SetGhOwner(this); WindowPlacer.PlaceCentred(this, "simple settings, after show"); };
      KeyDown += (s2, e) => { if (e.Key == Keys.Escape) { Close(false); e.Handled = true; } };
    }

    /// <summary>Brief AK: the four period totals as text and the two buttons, nothing more. The wording is
    /// <see cref="Dwight.Session.SpendLedgerCore.PeriodLine"/>, the same words the tests pin.</summary>
    private void AddUsage(StackLayout body)
    {
      body.Items.Add(Spacer(10));
      body.Items.Add(GroupHeader("Usage"));
      try
      {
        var path = Dwight.Session.SpendLedger.LedgerPath;
        var sum = Dwight.Session.SpendLedgerCore.Summarise(Dwight.Session.SpendLedgerCore.ReadLines(path), DateTime.Now);
        foreach (var p in Dwight.Session.LedgerSummary.Periods)
          body.Items.Add(new Label { Text = Dwight.Session.SpendLedgerCore.PeriodLine(sum.Total(p)), TextColor = Brand.OnSurface, Font = Brand.Body(11.5f), Wrap = WrapMode.Word });
      }
      catch { body.Items.Add(Hint(Dwight.Session.SpendLedgerCore.UnreadableLine)); }

      var export = new PillButton("Export CSV...");
      export.Clicked += (o, e) =>
      {
        using (var dlg = new SaveFileDialog { Title = "Export your spend", FileName = "dwight-spend.csv" })
        {
          dlg.Filters.Add(new FileFilter("CSV", ".csv"));
          if (dlg.ShowDialog(this) != DialogResult.Ok || string.IsNullOrEmpty(dlg.FileName)) return;
          try { Dwight.Session.SpendLedgerCore.ExportCsv(Dwight.Session.SpendLedger.LedgerPath, dlg.FileName); } catch { }
        }
      };
      var folder = new PillButton("Open folder");
      folder.Clicked += (o, e) => DwightSettingsPanel.OpenLedgerFolder();
      body.Items.Add(new StackLayout { Orientation = Orientation.Horizontal, Spacing = 8, Items = { export, folder } });
    }

    private Control TitleBar()
    {
      var content = new Drawable { BackgroundColor = TitleBg, Height = 40 };
      content.Paint += (s, e) =>
      {
        var g = e.Graphics; g.AntiAlias = true;
        DwightGlyph.Draw(g, 13f, (content.Height - 18f) / 2f, 18f);
        var font = Brand.Title(12.5f, FontStyle.Bold);
        var ty = (content.Height - g.MeasureString(font, "Dwight").Height) / 2f;
        var x = 40f;
        g.DrawText(font, Brand.OnSurface, x, ty, "Dwight");
        x += g.MeasureString(font, "Dwight").Width + 5f;
        g.DrawText(font, Brand.Subtle, x, ty, "·");
        x += g.MeasureString(font, "·").Width + 5f;
        g.DrawText(font, Brand.AccentInk, x, ty, "Settings");
      };
      NativeWindowEffects.MoveBy(this, content);
      var close = new IconButton("✕");
      close.Clicked += (s, e) => Close(false);
      return new StackLayout
      {
        Orientation = Orientation.Horizontal, BackgroundColor = TitleBg, VerticalContentAlignment = VerticalAlignment.Center,
        Padding = new Padding(0, 0, 5, 0),
        Items = { new StackLayoutItem(content, true), close },
      };
    }

    private void Save(DwightSettings s)
    {
      s.Provider = ChosenProvider;
      s.Posture = _posture.SelectedIndex >= 0 ? Postures[_posture.SelectedIndex] : DwightConfig.PostureBalanced;
      s.OverrideModelId = ChosenModel;   // always one of the chosen provider's own, or none: another provider's id would be refused by this one (U52)
      s.ApprovalMode = ApprovalModeAt(_approval.SelectedIndex);
      s.FullControl = _fullControl.Checked == true;
      var engine = _engine.SelectedIndex >= 0 && _engine.SelectedIndex < Engines.Length ? Engines[_engine.SelectedIndex] : Engines[0];
      var engineChanged = engine != Dwight.ClaudeCode.ClaudeCodeMode.Normalise(s.Engine);
      s.Engine = engine;
      s.Save();
      if (engineChanged)
      {
        // As the web panel does on a change: the one left behind keeps no process running.
        try { if (engine != Dwight.ClaudeCode.ClaudeCodeMode.ClaudeCodeEngine) Dwight.ClaudeCode.ClaudeCodePool.Shutdown(); } catch { }
        try { if (engine != Dwight.ClaudeCode.ClaudeCodeMode.CodexEngine) Dwight.Codex.CodexHub.Shutdown(); } catch { }
        try { Dwight.Codex.LocalEngine.RaiseChanged(); } catch { }
      }
      try
      {
        var on = _mcp.Checked == true;
        if (on != Dwight.Mcp.McpHost.ModeOn) Rhino.RhinoApp.WriteLine("Dwight: " + Dwight.Mcp.McpHost.SetMode(on));
      }
      catch (Exception ex) { Rhino.RhinoApp.WriteLine("Dwight: MCP mode could not change - " + ex.Message); }
      Close(true);
    }

    private static string ApprovalModeAt(int index) =>
      index >= 0 && index < Dwight.Agent.ApprovalMode.All.Length ? Dwight.Agent.ApprovalMode.All[index] : Dwight.Agent.ApprovalMode.Ask;

    /// <summary>Brief BC: the chosen mode's sentence and the thread line, as the dropdown's tooltip (the web panel shows them behind its info icon).</summary>
    private void UpdateApprovalHint()
    {
      _approval.ToolTip = Dwight.Agent.ApprovalMode.Description(ApprovalModeAt(_approval.SelectedIndex)) + " " + Dwight.Agent.ApprovalMode.ThreadHint;
      _approval.ToolTip = Wrapped(_approval.ToolTip);
    }

    /// <summary>A control with its explanation as a tooltip.</summary>
    private static T WithTip<T>(T control, string tip) where T : Control { control.ToolTip = Wrapped(tip); return control; }

    /// <summary>A tooltip in lines of about 70 characters: the platform draws one as a single line, which ran off the screen.</summary>
    private static string Wrapped(string tip)
    {
      var sb = new System.Text.StringBuilder();
      var line = 0;
      foreach (var word in (tip ?? "").Split(' '))
      {
        if (line > 0 && line + 1 + word.Length > 70) { sb.Append(Environment.NewLine); line = 0; }
        else if (line > 0) { sb.Append(' '); line++; }
        sb.Append(word);
        line += word.Length;
      }
      return sb.ToString();
    }

    private string ChosenProvider => _provider.SelectedIndex >= 0 ? DwightConfig.Providers[_provider.SelectedIndex] : DwightConfig.ProviderAnthropic;

    private string ChosenModel => _model.SelectedIndex > 0 && _model.SelectedIndex < _modelIds.Count ? _modelIds[_model.SelectedIndex] : "";

    /// <summary>The chosen provider's models. A pin that is not one of them goes back to the profile, as in the web panel.</summary>
    private void FillModels(string pinned)
    {
      _model.Items.Clear();
      _modelIds.Clear();
      _model.Items.Add("Off (use the profile)");
      _modelIds.Add("");
      foreach (var m in DwightConfig.ModelsForProvider(ChosenProvider)) { _model.Items.Add(m.DisplayName); _modelIds.Add(m.Id); }
      _model.SelectedIndex = Math.Max(0, _modelIds.IndexOf(pinned ?? ""));
    }

    private void UpdateAppliesTo()
    {
      var key = _engine.SelectedIndex <= 0;
      _appliesTo.Text = key ? "Used while Run on is API key." : "Not used now: Run on is " + (_engine.SelectedIndex == 1 ? "Claude Code" : "Codex") + ", which brings its own models.";
      _provider.Enabled = _posture.Enabled = _model.Enabled = key;
    }

    private void RefreshKeyStatus()
    {
      var needs = DwightConfig.ProviderNeedsKey(ChosenProvider);
      var has = LlmProviders.HasKey(ChosenProvider);
      _keyStatus.Text = !needs ? DwightConfig.ProviderLabel(ChosenProvider) + " needs no key" : has ? "Stored in Windows Credential Manager" : "Not set for " + DwightConfig.ProviderLabel(ChosenProvider);
      _setKey.Visible = _clearKey.Visible = needs;
      _keyStatus.TextColor = has ? Brand.OnSurface : Brand.Subtle;
      _keyDot.BackgroundColor = Colors.Transparent;
      _keyDotColor = has ? Brand.Success : Brand.Warning;
      _keyDot.Invalidate();
    }

    // ---- small branded building blocks ----

    private static DropDown NewDrop() => new DropDown { BackgroundColor = FieldBg, TextColor = Brand.OnSurface, Font = Brand.Body(12.5f) };

    private static Label GroupHeader(string text) => new Label
    {
      Text = text.ToUpperInvariant().Replace("&", "&&"), Font = Brand.Title(11f, FontStyle.Bold), TextColor = Brand.AccentInk,
    };

    private static Control Row(string label, Control field) => new TableLayout
    {
      Spacing = new Size(12, 0),
      Rows = { new TableRow(
        new TableCell(new Label { Text = label, TextColor = Brand.OnSurface, Font = Brand.Body(12.5f), VerticalAlignment = VerticalAlignment.Center }) { ScaleWidth = false },
        new TableCell(field, true)) },
    };

    private static Label Hint(string text) => new Label { Text = text, TextColor = Brand.Subtle, Font = Brand.Body(10.5f), Wrap = WrapMode.Word };

    private static Control Field(string text) => new Panel
    {
      BackgroundColor = FieldBg, Padding = new Padding(10, 7),
      Content = new Label { Text = text, TextColor = Brand.OnSurface, Font = Brand.Body(12.5f) },
    };

    private static Control Spacer(int h) => new Panel { Height = h };

    private static Color _keyDotColor = Brand.Warning;

    private static Drawable Dot(Color color)
    {
      _keyDotColor = color;
      var d = new Drawable { Width = 14, Height = 14 };
      d.Paint += (s, e) =>
      {
        var g = e.Graphics; g.AntiAlias = true;
        g.FillEllipse(new Color(_keyDotColor, 0.25f), 0, 0, 14, 14);
        g.FillEllipse(_keyDotColor, 3.5f, 3.5f, 7, 7);
      };
      return d;
    }

    /// <summary>Show the settings dialog; returns true if saved.</summary>
    public static bool Run()
    {
      try { return new SettingsDialog().ShowModal(); }
      catch { return false; }
    }
  }
}
