using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows.Forms;
using Grasshopper;
using Grasshopper.Kernel;
using Dwight.Agent;
using Dwight.Direct;
using Dwight.Session;
using Rhino;

namespace Dwight.Mcp
{
  /// <summary>
  /// The Grasshopper side of the MCP server (ADR-109): the one scope per document, the UI-thread marshal, the
  /// history row and the id-space save after a change lands, and the "MCP" menu (shown while MCP mode is on). This is the only file
  /// in <c>Dwight/Mcp/</c> that touches Grasshopper, Rhino or Eto; the listener, the door and the wire are GH-free.
  ///
  /// THE OUTSIDE TRACK: Dwight raises no consent card here. The agent's own harness is the human gate. Dwight
  /// still does its part on every call - the tool's own one undo record, the verdict returned, a history row.
  /// </summary>
  internal static class McpHost
  {
    /// <summary>The bound on one call, the chat loop's own ToolWaitMs.</summary>
    private const int ToolWaitMs = 150_000;

    private static readonly object _lock = new object();
    private static McpServer _server;
    private static McpSettings _settings;
    private static readonly Dictionary<Guid, AgentScope> _scopes = new Dictionary<Guid, AgentScope>();
    private static bool _closeHooked;

    public static bool IsRunning => _server != null && _server.IsRunning;

    // ---- start and stop -----------------------------------------------------------------------------

    public static bool Start(out string message)
    {
      lock (_lock)
      {
        message = null;
        if (IsRunning) return true;
        try
        {
          var path = McpSettings.DefaultPath;
          var s = McpSettings.Load(path);
          s.EnsureToken(path);
          var version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "";
          McpProtocol.Memory = Dwight.Memory.MemoryHost.Preamble;   // Brief GO
          // 17 Dec: a busy or Windows-reserved port no longer stops the server. Try the saved port, the next ones, then any free
          // one; save the one that worked (the Desktop relay reads mcp.json, so it follows by itself).
          var saved = s.Port;
          var avoid = new[] { McpSettings.DefaultPortFor(7), McpSettings.DefaultPortFor(8), McpSettings.DefaultPortFor(9) };
          var tries = McpPorts.Candidates(saved, System.Linq.Enumerable.Where(avoid, p => p != saved));
          try { tries.Add(McpPorts.AnyFree()); } catch { }
          McpServer server = null; string error = null;
          foreach (var port in tries)
          {
            var candidate = new McpServer(port, s.Token, version, RunTool, () => DwightSession.IsBusy, Log);
            if (candidate.Start(out error)) { server = candidate; break; }
          }
          if (server == null)
          {
            message = "Dwight could not start the MCP server: " + McpPorts.Why(saved, McpPorts.ReadExcluded()) + ", and no nearby port was free either.";
            Log(message); return false;
          }
          _settings = s; _server = server;
          HookClose();
          message = "Dwight's MCP server is listening on " + "http://127.0.0.1:" + server.Port + "/mcp" + ".";
          if (server.Port != saved)
          {
            var why = McpPorts.Why(saved, McpPorts.ReadExcluded());
            s.Port = server.Port; s.Save(path);
            message = "Dwight's MCP server is listening on port " + server.Port + " because " + why + ". Claude Desktop, Claude Code and Codex follow by themselves " +
                      "when connected from Dwight; an app given the address by hand needs the new port.";
            Log(message);
            try { Notify(message); } catch { }
          }
          return true;
        }
        catch (Exception ex)
        {
          message = "Dwight could not start the MCP server: " + ex.Message;
          return false;
        }
      }
    }

    // ---- Brief GR: the Build chat's private endpoint ---------------------------------------------------

    private static McpServer _chat;
    private static string _chatToken;

    /// <summary>
    /// The endpoint the Build chat's own Claude Code calls Dwight's tools through: a second server on a free localhost port with a token
    /// held only in memory, so no outside app can reach it (they know mcp.json's port and token, never these). It runs whether MCP mode is
    /// on or off, starts with the first Claude Code Build turn and stops with Rhino. Its calls skip the outside-app lock and the Activity
    /// list, because the chat's turn already holds Dwight's session; each still gets its history row and its one undo.
    /// </summary>
    public static bool ChatEndpoint(out string url, out string token, out string error)
    {
      lock (_lock)
      {
        url = null; token = null; error = null;
        if (_chat == null || !_chat.IsRunning)
        {
          var t = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N");
          var version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "";
          McpProtocol.Memory = Dwight.Memory.MemoryHost.Preamble;
          McpServer started = null;
          for (var i = 0; i < 3 && started == null; i++)
          {
            int port;
            try { port = McpPorts.AnyFree(); } catch (Exception ex) { error = ex.Message; continue; }
            var candidate = new McpServer(port, t, version, RunChatTool, () => false, Log);
            if (candidate.Start(out error)) started = candidate;
          }
          if (started == null) { error = "Dwight could not open its chat connection for Claude Code" + (string.IsNullOrEmpty(error) ? "." : ": " + error); return false; }
          _chat = started; _chatToken = t;
          HookClose();
        }
        url = "http://127.0.0.1:" + _chat.Port + "/mcp";
        token = _chatToken;
        return true;
      }
    }

    private static void StopChat()
    {
      lock (_lock) { try { _chat?.Stop(); } catch { } _chat = null; _chatToken = null; }
    }

    private static string RunChatTool(string name, string argsJson, CancellationToken ct) => RunToolInner(name, argsJson, ct, _ => { });

    public static void Stop()
    {
      lock (_lock)
      {
        try { _server?.Stop(); } catch { }
        _server = null;
        _scopes.Clear();
      }
    }

    /// <summary>Called once at startup: starts the server only when the person asked it to with Grasshopper.</summary>
    public static void StartIfConfigured()
    {
      try
      {
        if (!McpSettings.Load(McpSettings.DefaultPath).AutoStart) return;
        if (!Start(out var msg) && msg != null) Log(msg);
      }
      catch { }
    }

    private static void HookClose()
    {
      if (_closeHooked) return;
      _closeHooked = true;
      try { RhinoApp.Closing += (s, e) => { Stop(); StopChat(); } ; } catch { }
      try { Instances.DocumentServer.DocumentRemoved += (s, d) => { lock (_lock) { if (d != null) _scopes.Remove(d.DocumentID); } }; } catch { }
    }

    private static void Log(string line)
    {
      try { RhinoApp.WriteLine("Dwight MCP: " + line); } catch { }
    }

    // ---- one tool call, from the HTTP worker thread -------------------------------------------------

    /// <summary>
    /// Marshals exactly as the chat loop does: <c>AsyncInvoke</c> onto the Eto UI thread, then waits OFF it for
    /// the callback, bounded. Nothing here touches Grasshopper from the listener thread.
    /// </summary>
    private static string RunTool(string name, string argsJson, CancellationToken ct)
    {
      // PR B (17 Dec): every call is a row in the live Activity list, and a change holds the canvas so Dwight's own tools wait.
      var app = McpServer.CallingApp;
      var changes = McpToolSurface.Acts(name);
      if (changes) DwightSession.SetExternal(string.IsNullOrWhiteSpace(app) ? "An agent" : app);
      var row = McpActivity.Start(app, name, changes, DateTime.Now);
      List<Guid> touched = null;
      string final = null;
      try { final = RunToolInner(name, argsJson, ct, g => touched = g); return final; }
      finally
      {
        if (changes) DwightSession.SetExternal(null);
        var ok = McpProtocol.EnvelopeOk(final);
        McpActivity.Finish(row, ok, ok ? McpProtocol.HistorySummary(final) : RefusalLine(final), touched);
      }
    }

    /// <summary>The Activity row's Select: the components the call named, selected on the canvas (UI thread).</summary>
    public static bool SelectActivity(int row)
    {
      try
      {
        var canvas = Instances.ActiveCanvas; var doc = canvas?.Document;
        var wanted = new HashSet<Guid>(McpActivity.Touched(row));
        if (doc == null || wanted.Count == 0) return false;
        foreach (var o in doc.Objects)
          if (o?.Attributes != null) o.Attributes.Selected = wanted.Contains(o.InstanceGuid);
        canvas.Refresh();
        return true;
      }
      catch { return false; }
    }

    private static string RefusalLine(string envelope)
    {
      try { var m = System.Text.Json.Nodes.JsonNode.Parse(envelope ?? "")?["error"]?["message"]?.GetValue<string>(); if (!string.IsNullOrWhiteSpace(m)) return m; } catch { }
      return "refused";
    }

    /// <summary>The ids a call names, as live components of this document (the Activity row's Select).</summary>
    private static List<Guid> TouchedGuids(GH_Document doc, AgentScope scope, string argsJson, string envelope)
    {
      var list = new List<Guid>();
      try
      {
        foreach (var id in McpActivity.CollectIds(argsJson, envelope))
          if (scope.Ids.TryGetGuid(id, out var g) && doc.FindObject(g, true) != null && !list.Contains(g)) list.Add(g);
      }
      catch { }
      return list;
    }

    private static string RunToolInner(string name, string argsJson, CancellationToken ct, Action<List<Guid>> onTouched)
    {
      string answer = null;
      var done = new ManualResetEventSlim(false);   // not disposed: a late callback must never set a disposed event

      Ui(() =>
      {
        try
        {
          // v1.1 step 3: the Rhino tools and gh_documents need no Grasshopper document. Their answer is set from the reporting thread
          // itself, not marshalled back to the UI thread: rh_command's watchdog reports a waiting dialog while the command still holds it.
          if (Dwight.Direct.RhDirect.Handles(name))
          {
            Dwight.Direct.RhDirect.Invoke(name, argsJson, json => { answer = json; try { done.Set(); } catch { } });
            return;
          }
          var doc = Instances.ActiveCanvas?.Document;
          if (doc == null)
          {
            answer = ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper document is open.").ToJson();
            done.Set();
            return;
          }
          var scope = ScopeFor(doc);
          // The tool reports from its own callback; the bookkeeping runs on the UI thread, then the worker is released.
          Action<string> reported = json => Ui(() =>
          {
            try { AfterCall(doc, scope, name, json); } catch { }
            try { onTouched(TouchedGuids(doc, scope, argsJson, json)); } catch { }
            answer = json;
            try { done.Set(); } catch { }
          });
          // ADR-111: the direct tools act on the document with no card; the catalogue's go through the agent's own dispatcher.
          // v1.1 step 5: a folded call (a view, a lookup, dw_diagnose, dw_geometry, gh_show) runs the catalogue's reads it stands for.
          if (Dwight.Direct.FoldedTools.TryInvoke(name, argsJson, scope, reported)) { }
          else if (McpToolSurface.IsDirect(name)) Dwight.Direct.GhDirect.Invoke(name, argsJson, doc, scope.Ids, reported);
          else AgentTools.InvokeAsync(name, argsJson, scope, reported);
        }
        catch (Exception ex)
        {
          answer = ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool could not complete (" + ex.Message + ").").ToJson();
          try { done.Set(); } catch { }
        }
      });

      try
      {
        if (!done.Wait(ToolWaitMs, ct)) return McpProtocol.TimeoutEnvelope(ToolWaitMs / 1000);
      }
      catch (OperationCanceledException)
      {
        return ToolResult.Fail(ToolErrors.PreconditionRefused, "Dwight's MCP server was stopped.").ToJson();
      }
      return answer;
    }

    private static void Ui(Action a)
    {
      var app = Eto.Forms.Application.Instance;
      if (app != null) app.AsyncInvoke(a); else a();
    }

    /// <summary>One scope per document for the server's lifetime. Called on the UI thread. Its id space is
    /// restored from the file's stored one, as the chat does, so ids the chat pinned keep their meaning and
    /// the save after a call does not overwrite them with a fresh space.</summary>
    private static AgentScope ScopeFor(GH_Document doc)
    {
      lock (_lock)
      {
        if (_scopes.TryGetValue(doc.DocumentID, out var existing) && existing.IsBoundTo(doc)) return existing;
        var scope = new AgentScope(doc);
        try { scope.Ids.FromJson(CommandHistory.IdSpace(doc)); } catch { }
        _scopes[doc.DocumentID] = scope;
        return scope;
      }
    }

    /// <summary>After a call: save the id space the call may have grown, and, for a successful change, write
    /// the file's history row. Best-effort, as the chat's bookkeeping is: it never fails the call.</summary>
    private static void AfterCall(GH_Document doc, AgentScope scope, string name, string envelope)
    {
      try
      {
        var ids = scope?.Ids?.ToJson();
        if (ids != null) CommandHistory.SetIdSpace(doc, ids);
      }
      catch { }

      var descriptor = McpToolSurface.Acts(name) ? McpToolSurface.Find(name) : null;
      if (descriptor == null || !descriptor.Mutates || !McpProtocol.EnvelopeOk(envelope)) return;

      var summary = McpProtocol.HistorySummary(envelope);
      var text = "**Agent (MCP)** called `" + name + "`: " + summary;
      CommandHistory.Record(doc, new DwightCommand
      {
        Action = "Agent (MCP)",
        Subtitle = name + " - " + summary,
        CostLine = " - ",
        State = "ok",
        Script = PanelScript.New().Op(PanelScript.SetMarkdown, text).Build(),
      });
    }


    // ---- the menu ---------------------------------------------------------------------------------

    // ---- MCP mode (streamline redesign, 17 Dec 2026) -----------------------------------------------------

    /// <summary>MCP mode: the one switch. On = the server runs now and starts with Grasshopper; off = it stops and stays off.
    /// It is the saved autoStart flag, so a person who already had the server start with Grasshopper finds MCP mode on.</summary>
    public static bool ModeOn
    {
      get { try { return McpSettings.Load(McpSettings.DefaultPath).AutoStart; } catch { return false; } }
    }

    public static string SetMode(bool on)
    {
      var path = McpSettings.DefaultPath;
      var s = McpSettings.Load(path);
      s.EnsureToken(path);
      if (s.AutoStart != on) { s.AutoStart = on; s.Save(path); }
      try { McpActivity.Touch(); } catch { }   // the dock's Activity icon follows the mode
      if (!on) { Stop(); return "MCP mode is off. Dwight's MCP server is stopped."; }
      if (Start(out var msg)) return "MCP mode is on. " + (msg ?? "Dwight's MCP server is running.");
      return msg ?? "Dwight could not start the MCP server.";
    }

    /// <summary>Connect Codex: the server entry in Codex's config.toml and the skills under ~/.agents/skills.</summary>
    public static string ConnectCodex()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      if (string.IsNullOrWhiteSpace(s.Token)) s.EnsureToken(McpSettings.DefaultPath);
      // 17 Dec: Codex starts dwight-mcp.exe (stdio) like Claude Desktop and Claude Code: every open Rhino, no token, any port.
      var exe = DesktopConnect.WriteLauncher(Resource(DesktopConnect.LauncherResource), AppData, out _);
      if (!Dwight.Direct.CodexConfig.Write(s.ServerName, s.Url, s.Token, out var msg, command: exe)) return msg;
      var skills = SkillInstaller.InstallAgents(Dwight.Direct.SkillLibrary.All());
      return skills.Ok ? msg : msg + " " + skills.Message;
    }

    /// <summary>Tharun, 18 Dec: Disconnect Codex - Dwight's entry out of Codex's config.toml and Dwight's skills out of ~/.agents/skills.</summary>
    public static string DisconnectCodex()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      var ok = Dwight.Direct.CodexConfig.Remove(s.ServerName, out var msg);
      if (s.ServerName != "dwight") Dwight.Direct.CodexConfig.Remove("dwight", out _);
      if (ok) SkillInstaller.UninstallAgents();
      return msg;
    }

    /// <summary>Tharun, 18 Dec: Disconnect Claude Code - Dwight's plugin (server connection and skills) out of ~/.claude/skills.</summary>
    public static string DisconnectClaudeCode() => SkillInstaller.UninstallClaude().Message;

    /// <summary>Tharun, 18 Dec: Disconnect Claude Desktop. Dwight takes out the plain config entry it wrote; an extension installed in
    /// Desktop is Desktop's to remove (Settings > Extensions), since Desktop keeps its own record of it.</summary>
    public static string DisconnectDesktop()
    {
      var r = new DesktopConnect.Result();
      foreach (var name in new[] { "dwight", "dwight-rh7", "dwight-rh9", "dwight-rh10" })
        try { DesktopConnect.RemoveConfigEntries(AppData, LocalAppData, name, DateTime.Now, r); } catch { }
      bool ext = false;
      try { ext = DesktopConnect.ExtensionInstalled(AppData, LocalAppData, "dwight"); } catch { }
      if (ext) return "Dwight is installed in Claude Desktop as an extension. Remove it there: Claude Desktop > Settings > Extensions > Dwight > Uninstall." +
                     (r.Configs.Count > 0 ? " Dwight's plain config entry is already out." : "");
      return r.Configs.Count > 0 ? "Claude Desktop is disconnected from Dwight (a backup of its config is beside the file). Restart Claude Desktop." : "Claude Desktop was not connected.";
    }

    /// <summary>Copy the connect command (for any other app). It goes into a terminal, never Rhino's command line.</summary>
    public static string CopyConnectCommand()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      var exe = DesktopConnect.WriteLauncher(Resource(DesktopConnect.LauncherResource), AppData, out _);
      if (exe != null)
      {
        Clipboard.SetText(McpSettings.StdioConnectCommand(exe));
        return "The connect command is on the clipboard. Paste it into a terminal (PowerShell), not Rhino's command line. It holds no token.";
      }
      if (string.IsNullOrWhiteSpace(s.Token)) s.EnsureToken(McpSettings.DefaultPath);
      Clipboard.SetText(s.ConnectCommand);
      return "The connect command is on the clipboard. Paste it into a terminal (PowerShell), not Rhino's command line. It holds the token, so paste it nowhere else.";
    }

    public static string NewToken()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      s.ReplaceToken(McpSettings.DefaultPath);
      var wasRunning = IsRunning;
      if (wasRunning) { Stop(); Start(out _); }
      var redo = new List<string>();
      if (SkillInstaller.ClaudeInstalled() && !InstallClaudeSkills(s).Ok) redo.Add("Claude Code");
      var exe = DesktopConnect.WriteLauncher(Resource(DesktopConnect.LauncherResource), AppData, out _);
      if (Dwight.Direct.CodexConfig.IsConnected() && !Dwight.Direct.CodexConfig.Write(s.ServerName, s.Url, s.Token, out _, command: exe)) redo.Add("Codex");
      return "A new token is set" + (wasRunning ? " and the server restarted" : "") + ". Claude Code and Codex, where connected, were updated with it." +
             (redo.Count == 0 ? "" : " Connect " + string.Join(" and ", redo) + " again.") +
             " An app connected with the copied command needs the command copied again.";
    }

    /// <summary>What the Settings MCP page shows: the mode, the server, and which apps are connected.</summary>
    public static System.Text.Json.Nodes.JsonObject StatusJson()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      bool desktop = false, desktopEntry = false, claude = false, codex = false;
      try { desktop = DesktopConnect.ExtensionInstalled(AppData, LocalAppData, "dwight"); } catch { }
      // Tharun, 18 Dec: a plain config entry an earlier Connect wrote also connects Desktop, so the row must not say "Not connected".
      try { desktopEntry = !desktop && DesktopConnect.HasConfigEntry(AppData, LocalAppData, "dwight"); } catch { }
      try { claude = SkillInstaller.ClaudeInstalled(); } catch { }
      try { codex = Dwight.Direct.CodexConfig.IsConnected(); } catch { }
      return new System.Text.Json.Nodes.JsonObject
      {
        ["on"] = s.AutoStart,
        ["running"] = IsRunning,
        ["url"] = s.Url,
        ["desktop"] = desktop || desktopEntry,
        ["desktopEntry"] = desktopEntry,
        ["claudecode"] = claude,
        ["codex"] = codex,
        ["found"] = FoundJson(),   // Brief GS (Tharun, 17 Dec): which MCP apps are on this PC, so the page can say they can connect
      };
    }

    /// <summary>Brief GS: the MCP apps installed on this PC, from the file system only (no process is started). Claude Desktop: its config
    /// folder, usual or Microsoft Store. Claude Code: the CLI the locator finds. Codex: the CLI, or Codex's own folder, which the Codex app
    /// and CLI share.</summary>
    public static System.Text.Json.Nodes.JsonObject FoundJson()
    {
      bool desktop = false, claude = false, codex = false;
      try
      {
        desktop = System.IO.Directory.Exists(System.IO.Path.Combine(AppData, "Claude"));
        var packages = System.IO.Path.Combine(LocalAppData ?? "", "Packages");
        if (!desktop && System.IO.Directory.Exists(packages)) desktop = System.IO.Directory.GetDirectories(packages, "Claude_*").Length > 0;
      }
      catch { }
      try { claude = !string.IsNullOrEmpty(Dwight.ClaudeCode.ClaudeCodeMode.Exe()); } catch { }
      try { codex = !string.IsNullOrEmpty(Dwight.Codex.CodexMode.Exe()) || System.IO.Directory.Exists(Dwight.Direct.CodexConfig.Folder()); } catch { }
      return new System.Text.Json.Nodes.JsonObject { ["desktop"] = desktop, ["claudecode"] = claude, ["codex"] = codex };
    }

    // ---- the menu ---------------------------------------------------------------------------------

    /// <summary>Build the "MCP" submenu. The top-bar menu shows it only while MCP mode is on; its state is read when it opens.</summary>
    public static ToolStripMenuItem BuildMenu(Action<ToolStripMenuItem, string, Action> addSub)
    {
      var root = new ToolStripMenuItem("MCP");
      var status = new ToolStripMenuItem("") { Enabled = false };
      root.DropDownItems.Add(status);
      root.DropDownItems.Add(new ToolStripSeparator());
      var desktop = new ToolStripMenuItem("Connect Claude Desktop");
      desktop.Click += (s, e) => Dwight.DwightCanvasPopup.Safe(() => Notify(ConnectDesktop().Message));
      var claude = new ToolStripMenuItem("Connect Claude Code CLI");
      claude.Click += (s, e) => Dwight.DwightCanvasPopup.Safe(() => Notify(ConnectClaudeCode()));
      var codex = new ToolStripMenuItem("Connect Codex CLI");
      codex.Click += (s, e) => Dwight.DwightCanvasPopup.Safe(() => Notify(ConnectCodex()));
      root.DropDownItems.Add(desktop); root.DropDownItems.Add(claude); root.DropDownItems.Add(codex);
      root.DropDownItems.Add(new ToolStripSeparator());
      var toggle = new ToolStripMenuItem("Stop the server");
      toggle.Click += (s, e) => Dwight.DwightCanvasPopup.Safe(() =>
      {
        if (IsRunning) { Stop(); Notify("Dwight's MCP server is stopped. It starts again with Grasshopper while MCP mode is on."); }
        else { Start(out var msg); Notify(msg); }
      });
      root.DropDownItems.Add(toggle);
      addSub(root, "MCP settings...", () => LlmActions.OpenSettings("MCP"));

      root.DropDownOpening += (s, e) =>
      {
        try
        {
          var st = StatusJson();
          status.Text = IsRunning ? "Server running" : "Server stopped";
          desktop.Checked = (bool)st["desktop"];
          claude.Checked = (bool)st["claudecode"];
          codex.Checked = (bool)st["codex"];
          toggle.Text = IsRunning ? "Stop the server" : "Start the server";
        }
        catch { }
      };
      return root;
    }

    private static string AppData => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>
    /// Connect Claude Desktop: dwight-mcp.exe (embedded in Dwight.gha) into %APPDATA%\Dwight\bin and one entry in Desktop's own
    /// config. Per-user places only: no installer, no admin rights. After this one step nothing is manual: Desktop starts the
    /// launcher itself, and Dwight's server is set to start with Grasshopper.
    /// </summary>
    public static DesktopConnect.Result ConnectDesktop()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      if (string.IsNullOrWhiteSpace(s.Token)) s.EnsureToken(McpSettings.DefaultPath);
      var exe = Resource(DesktopConnect.LauncherResource);
      var icon = Resource(DesktopConnect.IconResource);
      // The bundle first, when something on this computer opens a .mcpb: Desktop's own install window shows Dwight with its
      // publisher. Otherwise (the Store Desktop of 14 Dec 2026 registers no handler) the config-file entry, with the bundle beside it.
      var version = typeof(McpHost).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
      // 17 Dec (Tharun): one entry, "dwight", for every open Rhino; each tool call names its target. Earlier per-Rhino entries go.
      foreach (var old in DesktopConnect.OldPerRhinoNames)
        try { var rr = new DesktopConnect.Result(); DesktopConnect.RemoveConfigEntries(AppData, LocalAppData, old, DateTime.Now, rr); } catch { }
      var r = DesktopConnect.ConnectChoosing(exe, icon, AppData, LocalAppData, "dwight", 0, version, DateTime.Now,
        DesktopConnect.HasFileHandler(".mcpb"),
        bundle => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(bundle) { UseShellExecute = true }); return true; },
        bundle => { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + bundle + "\"") { UseShellExecute = true }); return true; });
      if (r.Ok)
      {
        if (!s.AutoStart) { s.AutoStart = true; s.Save(McpSettings.DefaultPath); }
        if (!IsRunning) Start(out _);
        r.Message += " MCP mode is on: Dwight's server now starts with Grasshopper by itself.";
        DesktopConnect.MarkOffered(AppData, "connected", DateTime.UtcNow);
      }
      return r;
    }

    private static byte[] Resource(string name)
    {
      try
      {
        using (var res = typeof(McpHost).Assembly.GetManifestResourceStream(name))
        using (var ms = new System.IO.MemoryStream())
          if (res != null) { res.CopyTo(ms); return ms.ToArray(); }
      }
      catch { }
      return null;
    }

    /// <summary>
    /// At Grasshopper start: once Claude Desktop has the Dwight extension, the plain config entry an earlier Connect wrote comes out.
    /// The one-time "Connect Claude Desktop?" popup that used to follow is retired (streamline redesign, 17 Dec): it turned MCP mode on
    /// from a startup dialog, which is the confusion the redesign removes. The tour's Set up step and Settings > MCP are where it lives now.
    /// </summary>
    public static void TidyDesktopAtStart()
    {
      try
      {
        if (DesktopConnect.TidyAfterExtension(AppData, LocalAppData, "dwight", DateTime.Now))
          Notify("Claude Desktop has the Dwight extension, so its plain config entry was taken out (a backup is beside the file). Restart Claude Desktop once.");
      }
      catch { }
    }

    private static SkillInstaller.Result InstallClaudeSkills(McpSettings s)
    {
      // 17 Dec: the plugin starts dwight-mcp.exe too, when Dwight can write it; else the http entry as before.
      var exe = DesktopConnect.WriteLauncher(Resource(DesktopConnect.LauncherResource), AppData, out _);
      return SkillInstaller.InstallClaude(Dwight.Direct.SkillLibrary.All(),
        exe != null ? new SkillInstaller.Server { Name = "dwight", Command = exe } : new SkillInstaller.Server { Name = s.ServerName, Url = s.Url, Token = s.Token },
        typeof(McpHost).Assembly.GetName().Version?.ToString(3));
    }

    /// <summary>Connect Claude Code: Dwight's plugin carries the server connection (dwight-mcp.exe, stdio: every open Rhino, no
    /// token, any port) and the skills in one go. The old user-scope http entries (dwight, dwight-rh7, dwight-rh9) are removed
    /// with Claude Code's own CLI so the tools are not listed twice.</summary>
    public static string ConnectClaudeCode()
    {
      var s = McpSettings.Load(McpSettings.DefaultPath);
      if (string.IsNullOrWhiteSpace(s.Token)) s.EnsureToken(McpSettings.DefaultPath);
      var r = InstallClaudeSkills(s);
      if (!r.Ok) return r.Message;
      var claude = Dwight.ClaudeCode.ClaudeCodeMode.Exe();
      if (!string.IsNullOrEmpty(claude))
        foreach (var old in new[] { "dwight", "dwight-rh7", "dwight-rh9" }) RunClaude(claude, Dwight.ClaudeCode.ClaudeCodeArgs.McpRemove(old), out _);
      return "The Claude Code CLI is connected to Dwight in every Rhino you have open. Start a new Claude Code session (or run /reload-plugins).";
    }

    private static int RunClaude(string claude, System.Collections.Generic.IEnumerable<string> args, out string output)
    {
      output = null;
      try
      {
        var psi = new System.Diagnostics.ProcessStartInfo(claude)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        Dwight.ClaudeCode.ClaudeProcess.SetArgs(psi, args);
        using (var p = System.Diagnostics.Process.Start(psi))
        {
          p.StandardInput.Close();
          var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
          if (!p.WaitForExit(30_000)) { try { p.Kill(); } catch { } output = "timed out"; return -1; }
          output = (o.Result + " " + e.Result).Trim();
          return p.ExitCode;
        }
      }
      catch (Exception ex) { output = ex.Message; return -1; }
    }

    private static void Notify(string line)
    {
      if (string.IsNullOrEmpty(line)) return;
      try { RhinoApp.WriteLine("Dwight MCP: " + line); } catch { }
    }
  }
}
