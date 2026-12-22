using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Eto.Drawing;
using Eto.Forms;
using Dwight.Branding;
using Dwight.Config;
using Dwight.Credentials;
using Dwight.Llm;
using Dwight.Models;

namespace Dwight.UI
{
  /// <summary>The Settings surface on the shared WebView shell (ADR-041; spec §8): provider + per-action
  /// model picker with an honest cost/speed estimate, the global theme toggle, and API-key management
  /// (the key goes to the OS credential store via <see cref="ApiKeyDialog"/>, never the settings file).
  /// Replaces the Eto SettingsDialog (kept as a fallback).</summary>
  internal sealed class DwightSettingsPanel : Form
  {
    private static DwightSettingsPanel _current;
    private readonly WebView _web;
    private readonly List<string> _pending = new List<string>();
    private bool _loaded;
    private bool _usageOnLoad;
    private bool _memoryOnLoad;   // Brief GP
    private bool _keyOnLoad;

    /// <summary>Brief BI: Settings, opened at Usage with its totals read. What a click on the chat's cost does.</summary>
    public static void OpenAtUsage()
    {
      Open();
      try
      {
        // A window just opened asks when it has loaded; the shell's own Show opens the section, which asks the plugin for the totals.
        if (_current != null) { if (_current._loaded) _current.Run("dwightOpenUsage()"); else _current._usageOnLoad = true; }
      }
      catch { }
    }

    /// <summary>Brief GP: Settings, opened on Memory (its own page since 18 Dec). The chat's "Manage projects" comes here until the project page lands.</summary>
    public static void OpenAtMemory()
    {
      Open();
      try { if (_current != null) { if (_current._loaded) _current.Run("dwightSettingsGo('Memory')"); else _current._memoryOnLoad = true; } }
      catch { }
    }

    /// <summary>Brief GP: a memory file in the person's own editor (made empty first so the editor opens on something).</summary>
    public static bool OpenFile(string file)
    {
      try
      {
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
        if (!System.IO.File.Exists(file)) System.IO.File.WriteAllText(file, "");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
        return true;
      }
      catch { return false; }
    }

    /// <summary>Brief BO: Settings, opened on Connection with the key field showing. What the tour's "Add your API key" does: it is what that user came for.</summary>
    public static void OpenAtKey()
    {
      Open();
      try
      {
        if (_current != null) { if (_current._loaded) _current.Run("dwightOpenKey()"); else _current._keyOnLoad = true; }
      }
      catch { }
    }

    /// <summary>Settings, opened on one group of the rail (the MCP menu's "MCP settings..." opens it on MCP).</summary>
    public static void OpenAt(string group)
    {
      Open();
      try { _current?.Run("dwightSettingsGo(" + Js(group) + ")"); } catch { }
    }

    public static void Open()
    {
      try { _current?.Close(); } catch { }
      try
      {
        var p = new DwightSettingsPanel();
        _current = p;
        p.Closed += (s, e) => { if (_current == p) _current = null; };
        // The shared placement (WindowPlacer), called exactly as the tour calls it: the two surfaces had the
        // identical centre-on-PrimaryScreen line with constant half-sizes, so the fix is to the class (#877).
        WindowPlacer.PlaceCentred(p, "settings, before show");
        p.Show();
        NativeWindowEffects.ApplyFloating(p);
        NativeWindowEffects.SetGhOwner(p);
        WindowPlacer.PlaceCentred(p, "settings, after show");
      }
      catch { _current = null; try { SettingsDialog.Run(); } catch { } }   // WP-5.6: WebView2 unavailable -> Eto settings dialog
    }

    private DwightSettingsPanel()
    {
      // WP-5.6: probe WebView2 first so a missing runtime throws here (-> Open's catch -> Eto SettingsDialog),
      // rather than an async failure leaving a dead blank panel.
      if (!WebViewSupport.IsWebView2Available())
        throw new InvalidOperationException("WebView2 runtime is not available");

      WindowStyle = WindowStyle.None; ShowInTaskbar = false; Topmost = false; Resizable = false;
      ClientSize = new Size(620, 560);   // Tharun, 18 Dec: room for a named sidebar beside the page
      BackgroundColor = DwightTheme.Current() == "dark" ? Brand.Dark : Brand.White;

      WebViewSupport.ForceWebView2();
      _web = new WebView { BrowserContextMenuEnabled = false };
      WebViewSupport.HardenNavigation(_web);   // WP-2.2: block external navigation
      _web.DocumentLoaded += (s, e) =>
      {
        _loaded = true;
        WindowPlacer.PlaceCentred(this, "settings, page loaded");   // the settled moment - see WindowPlacer
        foreach (var js in _pending) Exec(js);
        _pending.Clear();
        PushInit();
      };
      WebViewSupport.OnMessage(_web, Handle);
      _web.DocumentTitleChanged += (s, e) => { var t = e.Title; if (!string.IsNullOrEmpty(t) && t.StartsWith("dwight:", StringComparison.Ordinal)) Handle(t.Substring(7)); };
      Content = _web;

      var html = ShellAssets.Inline(WebViewSupport.LoadResource("Dwight.Settings.html"));
      if (html != null) _web.LoadHtml(html, null);
      KeyDown += (s, e) => { if (e.Key == Keys.Escape) Close(); };

      Action<string> onTheme = t => Run($"dwightSetTheme({Js(t)})");
      DwightTheme.Changed += onTheme;
      Closed += (s, e) => DwightTheme.Changed -= onTheme;
      Action onNotes = () => Run($"dwightShowNotes({(CanvasNotes.Shown ? "true" : "false")})");   // the chord or the dock moved it while this was open
      CanvasNotes.ShownChanged += onNotes;
      Closed += (s, e) => CanvasNotes.ShownChanged -= onNotes;
      Action onModels = () => Application.Instance.AsyncInvoke(() => { try { ShowClaudeModels(); } catch { } });
      Dwight.ClaudeCode.ClaudeCodeMode.ModelsListed += onModels;
      Closed += (s, e) => Dwight.ClaudeCode.ClaudeCodeMode.ModelsListed -= onModels;
    }

    private void PushInit()
    {
      var s = DwightSettings.Current;

      var providers = new JsonArray();
      foreach (var p in DwightConfig.Providers)
        providers.Add(new JsonObject { ["id"] = p, ["name"] = DwightConfig.ProviderLabel(p), ["local"] = DwightConfig.IsLocalProvider(p), ["needsKey"] = DwightConfig.ProviderNeedsKey(p) });

      var postures = new JsonArray
      {
        new JsonObject { ["id"] = DwightConfig.PostureEconomy, ["name"] = "Economy" },
        new JsonObject { ["id"] = DwightConfig.PostureBalanced, ["name"] = "Balanced" },
        new JsonObject { ["id"] = DwightConfig.PostureQuality, ["name"] = "Quality" },
        new JsonObject { ["id"] = DwightConfig.PostureUltra, ["name"] = "Ultra" },
      };

      // Advanced override = a model pinned for every action (off = use posture).
      var overrides = new JsonArray { new JsonObject { ["id"] = "", ["name"] = "Off (use the profile)" } };
      var balanced = s.BalancedChatModel();
      foreach (var m in DwightConfig.ModelsForProvider(s.EffectiveProvider))
        overrides.Add(new JsonObject { ["id"] = m.Id, ["name"] = m.DisplayName + (m.IsLocal ? " · free" : m.IsSubscription ? " · " + Dwight.Session.SpendMath.OllamaCloudCostPick : $" · ~{Cents(m):0.0}¢"), ["sentence"] = Dwight.Agent.ChatHeader.RowTitle(m, balanced) });

      var init = new JsonObject
      {
        ["providers"] = providers,
        ["provider"] = s.EffectiveProvider,
        ["postures"] = postures,
        ["posture"] = s.Posture,
        ["postureLine"] = PostureLine(s),
        ["overrides"] = overrides,
        ["override"] = s.OverrideModelId ?? "",
        ["models"] = ModelsView(s.EffectiveProvider),
        ["theme"] = s.Theme,
        ["applied"] = DwightTheme.Current(),
        ["isLocal"] = s.IsLocal,
        ["needsKey"] = DwightConfig.ProviderNeedsKey(s.EffectiveProvider),
        ["hasKey"] = HasKey(s.EffectiveProvider),
        ["name"] = s.UserName,
        ["engine"] = Dwight.ClaudeCode.ClaudeCodeMode.Normalise(s.Engine),
        ["ccState"] = CcState(Dwight.ClaudeCode.ClaudeCodeMode.Last.State),
        ["ccSentence"] = Dwight.ClaudeCode.ClaudeCodeMode.Last.Sentence,
        ["ccModels"] = ClaudeModels(),   // Brief GU: Claude Code's own list
        ["ccModel"] = s.ClaudeCodeModel ?? "",
        ["ccOwnClaudeMd"] = s.ClaudeCodeUseMyClaudeMd,   // Brief GM
        ["cxState"] = CcState(Dwight.Codex.CodexMode.Last.State),   // Brief GS: the Codex row
        ["cxSentence"] = Dwight.Codex.CodexMode.Last.Sentence,
        ["cxModels"] = CodexModels(Dwight.Codex.CodexMode.Last),
        ["cxModel"] = s.CodexModel ?? "",
        ["mcp"] = Dwight.Mcp.McpHost.StatusJson(),   // streamline redesign: the MCP page
        ["wires"] = s.ReorganiseWireDisplay,
        ["arrangement"] = s.ReorganiseArrangement,
        ["inputsColumn"] = s.ReorganiseInputsColumn ? "on" : "off",
        ["buildStyle"] = Dwight.Agent.BuildStyle.Normalise(s.BuildStyle),
        ["approvalMode"] = Dwight.Agent.ApprovalMode.Normalise(s.ApprovalMode),
        ["fullControl"] = s.FullControl,
        ["projectsPreview"] = Dwight.Memory.MemoryHost.On,   // Brief GP: what is in force, the setting or the gate's variable, so the page never says off while memory is on
        ["memory"] = MemoryList(),
        ["showNotes"] = s.ShowNotes,
        ["stepsPerTurn"] = Dwight.Agent.ChatSteps.Clamp(s.StepsPerTurn),
        ["askOverCents"] = Math.Max(0, s.AskBeforeRunOverCents),
        ["webSearch"] = s.WebSearchEnabled,
        ["walkDim"] = s.WalkDim,
        ["localBadge"] = Dwight.Agent.LocalBadge.Text(s.IsLocal, s.WebSearchEnabled),
        ["modelsHeading"] = Dwight.Agent.LocalBadge.ModelsHeading(s.IsLocal),   // Brief FN: follows the provider, sent again with every init a change of provider pushes
        // Empty until the documentation page exists, and the Help button stays hidden until it does.
        ["docs"] = FirstRunCore.DocsUrl,
        // Brief EN: the hint under the key input shows only when the keys page is offered; the click sends a bare "keys".
        ["keys"] = FirstRunCore.KeysUrl,
        // Brief ES unit 3: About's build line, the one Report a problem sends.
        ["build"] = DwightFeedbackPanel.ThisBuild,
      };
      Run($"dwightSettingsInit({Js(init.ToJsonString())})");
      // Brief FY: in Claude Code mode a first look at Settings checks Claude Code, so the row says what is true now.
      // 17 Dec: checked every time Settings opens, so a sign-in finished elsewhere (a terminal, Claude Desktop) shows at once.
      if (Dwight.ClaudeCode.ClaudeCodeMode.On) CheckClaude();
      if (Dwight.Codex.CodexMode.On) CheckCodex();   // Brief GS
      // Phase 9: the "What Dwight sends" block renders from the payload contract, the one source both the
      // in-product statement and the public page draw on - held to the code by PayloadContractTests.
      Run($"dwightSetSends({Js(Dwight.Data.PayloadContract.SettingsHtml())})");
      if (_usageOnLoad) { _usageOnLoad = false; Run("dwightOpenUsage()"); }
      if (_memoryOnLoad) { _memoryOnLoad = false; Run("dwightSettingsGo('Memory')"); }
      if (_keyOnLoad) { _keyOnLoad = false; Run("dwightOpenKey()"); }
      // Brief BC: Usage is closed by default and reads the ledger when it is opened (usage:open), not when Settings opens.
    }

    /// <summary>Brief AK: the Usage section, read from the central ledger off the UI thread (the reader streams,
    /// but a long ledger is still a file read the panel must not wait on).</summary>
    private void PushUsage()
    {
      Task.Run(() =>
      {
        try
        {
          var path = Dwight.Session.SpendLedger.LedgerPath;
          long? bytes = null;
          try { var fi = new System.IO.FileInfo(path); if (fi.Exists) bytes = fi.Length; } catch { }
          var sum = Dwight.Session.SpendLedgerCore.Summarise(Dwight.Session.SpendLedgerCore.ReadLines(path), DateTime.Now);
          // Brief FN: a model's row is named as the catalogue names it; an id it no longer holds is named by its id.
          Run($"dwightUsage({Js(Dwight.Session.SpendLedgerCore.UsageJson(sum, bytes, id => DwightConfig.FindModel(id)?.DisplayName))})");
        }
        catch { }
      });
    }

    private void ExportUsage()
    {
      using (var dlg = new SaveFileDialog { Title = "Export your spend", FileName = "dwight-spend.csv" })
      {
        dlg.Filters.Add(new FileFilter("CSV", ".csv"));
        if (dlg.ShowDialog(this) != DialogResult.Ok || string.IsNullOrEmpty(dlg.FileName)) return;
        try
        {
          var rows = Dwight.Session.SpendLedgerCore.ExportCsv(Dwight.Session.SpendLedger.LedgerPath, dlg.FileName);
          Run($"dwightSetStatus({Js(Dwight.Session.SpendLedgerCore.ExportedLine(rows))})");
        }
        catch { Run($"dwightSetStatus({Js("Could not write the export.")})"); }
      }
    }

    /// <summary>Open the folder that holds spend.jsonl (created if it is missing, so the click always lands).</summary>
    internal static void OpenLedgerFolder()
    {
      try
      {
        var dir = System.IO.Path.GetDirectoryName(Dwight.Session.SpendLedger.LedgerPath);
        System.IO.Directory.CreateDirectory(dir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
      }
      catch { }
    }

    /// <summary>Brief GP: the memory files Settings lists. Never throws: a failure lists nothing.</summary>
    private static JsonArray MemoryList()
    {
      try { return Dwight.Memory.MemoryOverview.Json(Dwight.Memory.MemoryOverview.List(Dwight.Memory.MemoryHost.BaseDir)); } catch { return new JsonArray(); }
    }

    /// <summary>Brief FY: the state word the page reads.</summary>
    private static string CcState(Dwight.ClaudeCode.ClaudeState st)
    {
      switch (st)
      {
        case Dwight.ClaudeCode.ClaudeState.Ready: return "ready";
        case Dwight.ClaudeCode.ClaudeState.SignedOut: return "signedout";
        case Dwight.ClaudeCode.ClaudeState.Missing: return "missing";
        case Dwight.ClaudeCode.ClaudeState.Broken: return "broken";
        default: return "unknown";
      }
    }

    /// <summary>Brief FY: run the check off the UI thread and show what it says.</summary>
    private void CheckClaude()
    {
      var engine = Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine);
      Run($"dwightClaude({Js(engine)},{Js("checking")},{Js("Checking Claude Code…")})");
      Dwight.ClaudeCode.ClaudeCodeMode.EnsureWired();
      Dwight.ClaudeCode.ClaudeCodeMode.AskModels();   // Brief GU: asked at every check, so an updated Claude Code's new models show
      Dwight.ClaudeCode.ClaudeCodeMode.CheckAsync().ContinueWith(t =>
      {
        try
        {
          var st = t.Result;
          ShowClaude(engine, st);
        }
        catch { }
      });
    }

    /// <summary>Brief GS: the Codex check, off the UI thread: who is signed in, and Codex's own model list for the model pick.</summary>
    private void CheckCodex()
    {
      var engine = Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine);
      Run($"dwightCodex({Js(engine)},{Js("checking")},{Js("Checking Codex…")})");
      Dwight.Codex.CodexMode.CheckAsync().ContinueWith(t => { try { ShowCodex(engine, t.Result); } catch { } });
    }

    private void ShowCodex(string engine, Dwight.Codex.CodexMode.Status st)
    {
      var models = CodexModels(st).ToJsonString();
      var chosen = DwightSettings.Current.CodexModel ?? "";
      Application.Instance.AsyncInvoke(() => { try { Run($"dwightCodex({Js(engine)},{Js(CcState(st.State))},{Js(st.Sentence ?? "")},{Js(models)},{Js(chosen)})"); } catch { } });
    }

    private void OnCodexSignedIn(Dwight.Codex.CodexMode.Status st)
    {
      try { ShowCodex(Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine), st); } catch { }
    }

    /// <summary>Brief GU: the models Claude Code last listed, its older ones after the others.</summary>
    private static JsonArray ClaudeModels()
    {
      var arr = new JsonArray();
      foreach (var m in Dwight.ClaudeCode.ClaudeCodeMode.Models.OrderBy(x => x.Older ? 1 : 0)) arr.Add(new JsonObject { ["id"] = m.Id, ["name"] = m.Name });
      return arr;
    }

    private void ShowClaudeModels() =>
      Run($"dwightClaudeModels({Js(Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine))},{Js(ClaudeModels().ToJsonString())},{Js(DwightSettings.Current.ClaudeCodeModel ?? "")})");

    private static JsonArray CodexModels(Dwight.Codex.CodexMode.Status st)
    {
      var arr = new JsonArray();
      foreach (var m in st?.Models ?? new System.Collections.Generic.List<Dwight.Codex.CodexProtocol.Model>())
        arr.Add(new JsonObject { ["id"] = m.Id, ["name"] = m.IsDefault ? m.Name + " (Codex's default)" : m.Name });
      return arr;
    }

    /// <summary>Put a check's result on the page: Ready reads "Signed in as &lt;account&gt;".</summary>
    private void ShowClaude(string engine, Dwight.ClaudeCode.ClaudeAuth.Status st)
    {
      var line = st.State == Dwight.ClaudeCode.ClaudeState.Ready ? st.SignedInLine() : (st.Sentence ?? "");
      Application.Instance.AsyncInvoke(() => { try { Run($"dwightClaude({Js(engine)},{Js(CcState(st.State))},{Js(line)})"); } catch { } });
    }

    private void OnClaudeSignedIn(Dwight.ClaudeCode.ClaudeAuth.Status st)
    {
      try { ShowClaude(Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine), st); } catch { }
    }

    private static bool HasKey(string provider) { try { return LlmProviders.HasKey(provider); } catch { return false; } }
    private static double Cents(ModelInfo m) => (4000 / 1_000_000.0 * m.InputPerMTok + 500 / 1_000_000.0 * m.OutputPerMTok) * 100.0;

    /// <summary>Brief CW: the line under the Profile control, from the function the chat's picker uses, for the provider in force.</summary>
    private static string PostureLine(DwightSettings s)
    {
      var resolved = s.ResolveChatModel("", s.Posture, out _, out var pinId);
      return Dwight.Agent.ChatHeader.SettingsLine(s.Posture, resolved?.Model, s.BalancedChatModel(), !string.IsNullOrEmpty(pinId));
    }

    /// <summary>The provider's catalogue models for the Advanced reconcile view: name, tier, and the
    /// current green/amber/red/unknown status (ADR-081).</summary>
    private static JsonArray ModelsView(string provider)
    {
      var arr = new JsonArray();
      foreach (var m in DwightConfig.ModelsForProvider(provider))
        arr.Add(new JsonObject { ["name"] = m.DisplayName, ["tier"] = m.Tier, ["status"] = m.Reconcile });
      return arr;
    }

    private void HandleMcp(string c)
    {
      string said = null;
      if (c == "mode:on") said = Dwight.Mcp.McpHost.SetMode(true);
      else if (c == "mode:off") said = Dwight.Mcp.McpHost.SetMode(false);
      else if (c == "connect:desktop") said = Dwight.Mcp.McpHost.ConnectDesktop().Message;
      else if (c == "connect:claudecode") said = Dwight.Mcp.McpHost.ConnectClaudeCode();
      else if (c == "connect:codex") said = Dwight.Mcp.McpHost.ConnectCodex();
      // Tharun, 18 Dec: a connected app's button reads Disconnect.
      else if (c == "disconnect:desktop") said = Dwight.Mcp.McpHost.DisconnectDesktop();
      else if (c == "disconnect:claudecode") said = Dwight.Mcp.McpHost.DisconnectClaudeCode();
      else if (c == "disconnect:codex") said = Dwight.Mcp.McpHost.DisconnectCodex();
      else if (c == "copy") said = Dwight.Mcp.McpHost.CopyConnectCommand();
      else if (c == "newtoken") said = Dwight.Mcp.McpHost.NewToken();
      Run($"dwightMcp({Js(Dwight.Mcp.McpHost.StatusJson().ToJsonString())})");
      if (said != null) Run($"dwightMcpSaid({Js(said)})");   // Tharun, 18 Dec: under the rows, whole, not cut off in the footer
    }

    private void Handle(string cmd)
    {
      var app = Application.Instance;
      Action act = () =>
      {
        try
        {
          if (cmd == "close") { Close(); return; }
          // Help. The tour is centred like this panel, so this window steps aside rather than sitting
          // underneath it. Reopening the tour deliberately does NOT reset TourSeen - asking to see it
          // again is a request, not a change of state.
          if (cmd == "tour") { Close(); FirstRunTour.Open(); return; }
          if (cmd == "docs" || cmd == "keys") { FirstRunTour.OpenLink(cmd); return; }   // Documentation; Brief EN's hint under the key input
          if (cmd == "usage:open") { PushUsage(); return; }   // Brief BC: the totals load when the section is opened
          if (cmd == "usage:export") { ExportUsage(); return; }
          if (cmd == "usage:folder") { OpenLedgerFolder(); return; }
          if (cmd.StartsWith("theme:", StringComparison.Ordinal)) { DwightTheme.Set(cmd.Substring(6)); return; }
          if (cmd.StartsWith("name:", StringComparison.Ordinal)) { var st = DwightSettings.Current; st.UserName = cmd.Substring(5); st.Save(); return; }
          if (cmd.StartsWith("engine:", StringComparison.Ordinal))
          {
            var v = Dwight.ClaudeCode.ClaudeCodeMode.Normalise(cmd.Substring(7));
            var st = DwightSettings.Current; st.Engine = v; st.Save();
            if (v == Dwight.ClaudeCode.ClaudeCodeMode.ClaudeCodeEngine) CheckClaude();
            else Dwight.ClaudeCode.ClaudeCodePool.Shutdown();   // back to the API key: no Claude Code process stays behind
            if (v == Dwight.ClaudeCode.ClaudeCodeMode.CodexEngine) CheckCodex();
            else Dwight.Codex.CodexHub.Shutdown();   // Brief GS: nor a Codex one
            Dwight.Codex.LocalEngine.RaiseChanged();
            return;
          }
          if (cmd == "cc:check") { CheckClaude(); return; }
          if (cmd == "cx:check") { CheckCodex(); return; }
          if (cmd.StartsWith("cxmodel:", StringComparison.Ordinal))
          {
            // Brief GS: the next Codex thread asks for it; open Build threads start a new Codex thread with the transcript.
            var v = cmd.Substring(8).Trim();
            if (v.Length <= 100) { var st = DwightSettings.Current; st.CodexModel = v; st.Save(); Dwight.Codex.LocalEngine.RaiseChanged(); }
            return;
          }
          if (cmd.StartsWith("ccmodel:", StringComparison.Ordinal))
          {
            // Brief GU: only a model Claude Code listed, or its default. An open chat starts it at its next message, with the chat so far.
            var v = cmd.Substring(8).Trim();
            if (Dwight.ClaudeCode.EngineModels.IsOffered(v, Dwight.ClaudeCode.ClaudeCodeMode.Models)) { var st = DwightSettings.Current; st.ClaudeCodeModel = v; st.Save(); Dwight.Codex.LocalEngine.RaiseChanged(); }
            return;
          }
          if (cmd == "cx:signin")
          {
            Dwight.Codex.CodexMode.SignedIn -= OnCodexSignedIn;
            Dwight.Codex.CodexMode.SignedIn += OnCodexSignedIn;
            if (!Dwight.Codex.CodexMode.OpenSignIn()) Run($"dwightSetStatus({Js(Dwight.Codex.CodexProtocol.MissingSentence)})");
            else Run($"dwightCodex({Js(Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine))},{Js("signedout")},{Js("Finish signing in in the window that opened. This updates by itself.")})");
            return;
          }
          // Streamline redesign (17 Dec): the MCP page. Each answer comes back as the page's status line and a fresh MCP state.
          if (cmd.StartsWith("mcp:", StringComparison.Ordinal)) { HandleMcp(cmd.Substring(4)); return; }
          if (cmd.StartsWith("ccownmd:", StringComparison.Ordinal))
          {
            // Brief GM: the next conversation Claude Code starts reads it; the warm ones are closed so none keeps the old environment.
            var v = cmd.Substring(8);
            if (v == "on" || v == "off") { var st = DwightSettings.Current; st.ClaudeCodeUseMyClaudeMd = v == "on"; st.Save(); Dwight.ClaudeCode.ClaudeCodePool.Shutdown(); }
            return;
          }
          if (cmd == "cc:signin")
          {
            Dwight.ClaudeCode.ClaudeCodeMode.SignedIn -= OnClaudeSignedIn;
            Dwight.ClaudeCode.ClaudeCodeMode.SignedIn += OnClaudeSignedIn;
            if (!Dwight.ClaudeCode.ClaudeCodeMode.OpenSignIn()) Run($"dwightSetStatus({Js(Dwight.ClaudeCode.ClaudeAuth.MissingSentence)})");
            else Run($"dwightClaude({Js(Dwight.ClaudeCode.ClaudeCodeMode.Normalise(DwightSettings.Current.Engine))},{Js("signedout")},{Js("Finish signing in in the window that opened. This updates by itself.")})");
            return;
          }
          if (cmd.StartsWith("wires:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(6);
            if (v == "faint" || v == "hidden" || v == "solid") { var st = DwightSettings.Current; st.ReorganiseWireDisplay = v; st.Save(); }
            return;
          }
          if (cmd.StartsWith("arrangement:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(12);
            if (v == "flow" || v == "compact" || v == "hchain" || v == "vertical" || v == "grid") { var st = DwightSettings.Current; st.ReorganiseArrangement = v; st.Save(); }
            return;
          }
          if (cmd.StartsWith("inputscol:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(10);
            if (v == "on" || v == "off") { var st = DwightSettings.Current; st.ReorganiseInputsColumn = v == "on"; st.Save(); }
            return;
          }

          if (cmd.StartsWith("buildstyle:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(11);
            if (Dwight.Agent.BuildStyle.IsValid(v)) { var st = DwightSettings.Current; st.BuildStyle = v; st.Save(); }
            return;
          }
          if (cmd.StartsWith("shownotes:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(10);
            if (v == "on" || v == "off") CanvasNotes.SetShown(v == "on");
            return;
          }
          if (cmd.StartsWith("projects:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(9);
            if (v == "on" || v == "off") { var st = DwightSettings.Current; st.ProjectsPreview = v == "on"; st.Save(); Run($"dwightMemory({Js(MemoryList().ToJsonString())})"); }
            return;
          }
          if (cmd.StartsWith("memory:open:", StringComparison.Ordinal))
          {
            // Brief GP: only a file MemoryOverview names; made empty first so the editor opens on something.
            var file = Dwight.Memory.MemoryOverview.FileFor(Dwight.Memory.MemoryHost.BaseDir, cmd.Substring(12));
            if (file != null && !OpenFile(file)) Run($"dwightSetStatus({Js("Could not open the file.")})");
            return;
          }
          if (cmd.StartsWith("project:", StringComparison.Ordinal) && !cmd.StartsWith("projects:", StringComparison.Ordinal))
          {
            // Brief GP's project page: open, rename (a newline before the name), remove a file. Every id is checked against the store.
            var baseDir = Dwight.Memory.MemoryHost.BaseDir;
            if (!Dwight.Memory.MemoryHost.On) return;   // found at the 3b gate: with Projects (preview) off, no project command does anything
            var rest = cmd.Substring(8);
            if (rest.StartsWith("chat:new:", StringComparison.Ordinal)) { DwightScaffold.OpenProjectChat(rest.Substring(9)); return; }
            if (rest.StartsWith("chat:open:", StringComparison.Ordinal))
            {
              var ids = rest.Substring(10).Split(':');
              if (ids.Length == 2) DwightScaffold.ReopenProjectChat(ids[0], ids[1]);
              return;
            }
            string id = null, note = "";
            if (rest.StartsWith("open:", StringComparison.Ordinal)) id = rest.Substring(5);
            else if (rest.StartsWith("memory:", StringComparison.Ordinal))
            {
              // Phase 15 follow-up: the per-project memory switch, "project:memory:ID:on|off".
              var body = rest.Substring(7);
              var c = body.LastIndexOf(':');
              if (c > 0)
              {
                id = body.Substring(0, c);
                var v = body.Substring(c + 1);
                if (v == "on" || v == "off") Dwight.Memory.ProjectStore.SetMemoryOff(baseDir, id, v == "off");
              }
            }
            else if (rest.StartsWith("rename:", StringComparison.Ordinal))
            {
              var body = rest.Substring(7);
              var nl = body.IndexOf('\n');
              if (nl > 0)
              {
                id = body.Substring(0, nl);
                if (!Dwight.Memory.ProjectStore.Rename(baseDir, id, body.Substring(nl + 1))) note = "Not renamed: give a name of 1 to 80 characters that no other project uses.";
              }
            }
            else if (rest.StartsWith("remove:", StringComparison.Ordinal))
            {
              var body = rest.Substring(7);
              var c = body.IndexOf(':');
              if (c > 0) { id = body.Substring(0, c); Dwight.Memory.ProjectStore.RemoveFile(baseDir, id, body.Substring(c + 1)); }
            }
            var page = id == null ? null : Dwight.Memory.MemoryOverview.ProjectJson(baseDir, id);
            if (page != null)
            {
              page["note"] = note;
              var chats = new JsonArray();   // Brief GP part 3b: the project's chats with no file
              foreach (var c in Dwight.Session.CommandHistory.ProjectChats(id))
                chats.Add(new JsonObject { ["id"] = c.Id, ["title"] = c.Title, ["when"] = c.Utc.Length >= 10 ? c.Utc.Substring(0, 10) : "" });
              page["chats"] = chats;
              page["newChat"] = "New project chat";
            }
            Run($"dwightMemory({Js(MemoryList().ToJsonString())})");   // the list first: it redraws the box the page sits in
            if (page != null) Run($"dwightProjectPage({Js(page.ToJsonString())})");
            return;
          }
          if (cmd.StartsWith("memory:edit:", StringComparison.Ordinal))
          {
            // Brief GP: Edit in place. The text goes to the page as data; the page puts it in a plain textarea.
            var key = cmd.Substring(12);
            var text = Dwight.Memory.MemoryOverview.Read(Dwight.Memory.MemoryHost.BaseDir, key);
            if (text != null) Run($"dwightMemoryEdit({Js(key)},{Js(text)})");
            return;
          }
          if (cmd.StartsWith("memory:save:", StringComparison.Ordinal))
          {
            // memory:save:KEY, a newline, then the text (a project's key holds a colon, so the text is split off by the newline).
            var rest = cmd.Substring(12);
            var nl = rest.IndexOf('\n');
            if (nl <= 0) return;
            string why;
            string token = null;
            try { token = Dwight.Mcp.McpSettings.Load(Dwight.Mcp.McpSettings.DefaultPath)?.Token; } catch { }
            try { why = Dwight.Memory.MemoryOverview.Save(Dwight.Memory.MemoryHost.BaseDir, rest.Substring(0, nl), rest.Substring(nl + 1), token); }
            catch { why = "Could not save the file."; }
            Run($"dwightMemorySaved({Js(rest.Substring(0, nl))},{Js(why ?? "")})");
            if (why == null) Run($"dwightMemory({Js(MemoryList().ToJsonString())})");
            return;
          }
          if (cmd.StartsWith("memory:clear:", StringComparison.Ordinal))
          {
            try { Dwight.Memory.MemoryOverview.Clear(Dwight.Memory.MemoryHost.BaseDir, cmd.Substring(13)); } catch { }
            Run($"dwightMemory({Js(MemoryList().ToJsonString())})");
            return;
          }
          if (cmd.StartsWith("fullcontrol:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(12);
            if (v == "on" || v == "off") { var st = DwightSettings.Current; st.FullControl = v == "on"; st.Save(); }
            return;
          }
          if (cmd.StartsWith("approval:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(9);
            if (Dwight.Agent.ApprovalMode.IsValid(v)) { var st = DwightSettings.Current; st.ApprovalMode = v; st.Save(); }
            return;
          }
          if (cmd.StartsWith("askover:", StringComparison.Ordinal))
          {
            if (int.TryParse(cmd.Substring(8), out var askOver)) { var st = DwightSettings.Current; st.AskBeforeRunOverCents = Math.Max(0, askOver); st.Save(); }
            return;
          }
          if (cmd.StartsWith("steps:", StringComparison.Ordinal))
          {
            if (int.TryParse(cmd.Substring(6), out var steps)) { var st = DwightSettings.Current; st.StepsPerTurn = Dwight.Agent.ChatSteps.Clamp(steps); st.Save(); }
            return;
          }
          if (cmd.StartsWith("walkdim:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(8);
            if (v == "on" || v == "off") WalkSession.SetDim(v == "on");   // Brief EC unit 2: saved, and a Walk on a step takes it at once, as the panel's and the bar's switches do
            return;
          }
          if (cmd.StartsWith("websearch:", StringComparison.Ordinal))
          {
            var v = cmd.Substring(10);
            if (v == "on" || v == "off") { var st = DwightSettings.Current; st.WebSearchEnabled = v == "on"; st.Save(); PushInit(); }   // the privacy badge reads this setting
            return;
          }

          if (cmd.StartsWith("provider:", StringComparison.Ordinal))
          {
            var p = cmd.Substring(9);
            string cleared = null;
            if (Array.IndexOf(DwightConfig.Providers, p) >= 0)
            {
              var st = DwightSettings.Current;
              st.Provider = p;
              // U52: the pin is one id for every provider. One that belongs to the old provider would 404 on the new
              // one, so it is cleared here and the panel says so.
              var pin = string.IsNullOrEmpty(st.OverrideModelId) ? null : DwightConfig.FindModel(st.OverrideModelId);
              if (pin != null && !ModelPick.PinBelongsTo(pin, p))
              {
                st.OverrideModelId = "";
                cleared = ModelPick.PinClearedMessage(pin);
              }
              st.Save();
            }
            PushInit();   // refresh override list + key status for the new provider
            if (cleared != null) Run($"dwightSetStatus({Js(cleared)})");
            return;
          }
          if (cmd.StartsWith("posture:", StringComparison.Ordinal))
          {
            var p = cmd.Substring(8);
            if (Array.IndexOf(DwightConfig.Postures, p) >= 0) { var st = DwightSettings.Current; st.Posture = p; st.Save(); Run($"dwightSetStatus({Js("Saved")})"); Run($"dwightPostureLine({Js(PostureLine(st))})"); }
            return;
          }
          if (cmd.StartsWith("override:", StringComparison.Ordinal))
          {
            var id = cmd.Substring(9);
            var st = DwightSettings.Current; st.OverrideModelId = (id == "" || DwightConfig.FindModel(id) != null) ? id : st.OverrideModelId; st.Save();
            Run($"dwightSetStatus({Js("Saved")})");
            Run($"dwightPostureLine({Js(PostureLine(st))})");
            return;
          }
          if (cmd.StartsWith("setkey:", StringComparison.Ordinal))
          {
            // Inline key entry (ADR-048/011): the key arrived over the in-process WebView bridge; write it
            // straight to the OS credential store and never hold, log, or echo it.
            var val = cmd.Substring(7).Trim();
            var target = LlmProviders.TargetFor(DwightSettings.Current.EffectiveProvider);
            if (target != null && val.Length > 0) { try { CredentialStore.Save(target, val); } catch { } }
            RefreshKey();
            Run($"dwightSetStatus({Js("Key saved")})");
            return;
          }
          if (cmd == "removekey")
          {
            var target = LlmProviders.TargetFor(DwightSettings.Current.EffectiveProvider);
            if (target != null) { try { CredentialStore.Delete(target); } catch { } }
            RefreshKey();
            return;
          }
          if (cmd == "reconcile")
          {
            // list-models truth-check against the user's key (ADR-081), off the UI thread.
            var prov = DwightSettings.Current.EffectiveProvider;
            Run($"dwightSetStatus({Js("Checking models…")})");
            Task.Run(() =>
            {
              try { ModelReconciler.Reconcile(prov); } catch { }
              Run($"dwightReconcile({Js(ModelsView(prov).ToJsonString())})");
              Run($"dwightSetStatus({Js("Checked")})");
            });
            return;
          }
          if (cmd == "openmodels")
          {
            try { var _ = ModelCatalogue.All; } catch { }   // ensure the user copy is seeded
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ModelCatalogue.UserPath) { UseShellExecute = true }); } catch { }
            return;
          }
        }
        catch { }
      };
      if (app != null) app.AsyncInvoke(act); else act();
    }

    private void RefreshKey()
    {
      var prov = DwightSettings.Current.EffectiveProvider;
      Run($"dwightKey({(HasKey(prov) ? "true" : "false")}, {(DwightConfig.ProviderNeedsKey(prov) ? "true" : "false")})");
    }
    private void Run(string js) { var app = Application.Instance; Action a = () => { if (_loaded) Exec(js); else _pending.Add(js); }; if (app != null) app.AsyncInvoke(a); else a(); }
    private void Exec(string js) { try { _web.ExecuteScript(js); } catch { } }
    private static string Js(string s) => JsonSerializer.Serialize(s ?? "");
  }
}
