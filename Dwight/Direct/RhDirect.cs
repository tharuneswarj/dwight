using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using Grasshopper;
using Grasshopper.Kernel;
using Rhino;
using Rhino.DocObjects;
using Rhino.Geometry;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 3 part A (Brief GC): Rhino reach - <c>rh_read</c>, <c>rh_command</c> and <c>gh_documents</c>. None of them needs a
  /// Grasshopper document open (Tharun's ruling, 12 Dec 2026: the one v1.2 item in v1.1), so the MCP host calls them before its
  /// document check. Called on the UI thread. <paramref name="done"/> may be called from ANOTHER thread: rh_command's watchdog reports a
  /// waiting dialog while Rhino's UI thread is still held by the command, so callers must not marshal the answer through the UI thread.
  /// </summary>
  internal static class RhDirect
  {
    /// <summary>The tools that run with no Grasshopper document.</summary>
    public static bool Handles(string name) =>
      string.Equals(name, DirectToolCatalog.RhRead, StringComparison.OrdinalIgnoreCase) ||
      string.Equals(name, DirectToolCatalog.RhCommand, StringComparison.OrdinalIgnoreCase) ||
      string.Equals(name, DirectToolCatalog.Documents, StringComparison.OrdinalIgnoreCase) ||
      string.Equals(name, DirectToolCatalog.RhCapture, StringComparison.OrdinalIgnoreCase) ||
      string.Equals(name, DirectToolCatalog.RhRunCSharp, StringComparison.OrdinalIgnoreCase) ||   // v1.1 finish: C# against Rhino, no GH document
      string.Equals(name, DirectToolCatalog.Guide, StringComparison.OrdinalIgnoreCase) ||   // Brief GN: read-only, no document, no undo, no history row
      string.Equals(name, DirectToolCatalog.Memory, StringComparison.OrdinalIgnoreCase);    // Brief GO: Dwight's own files, not the canvas

    public static void Invoke(string name, string argsJson, Action<string> done)
    {
      var reported = 0;
      Action<ToolResult> finish = r =>
      {
        if (System.Threading.Interlocked.Exchange(ref reported, 1) == 1) return;
        try { done?.Invoke(r.ToJson()); } catch { }
      };
      try
      {
        var args = AgentToolCore.ParseArgs(argsJson, out var argError) ?? new JsonObject();
        if (argError != null) { finish(argError); return; }
        switch ((name ?? "").ToLowerInvariant())
        {
          case DirectToolCatalog.RhRead: finish(Read(args)); return;
          case DirectToolCatalog.RhCommand: Command(args, finish); return;
          case DirectToolCatalog.Documents: finish(Documents(args)); return;
          case DirectToolCatalog.RhCapture: finish(Capture(args)); return;
          case DirectToolCatalog.RhRunCSharp: finish(RunCSharp(args)); return;
          case DirectToolCatalog.Guide: finish(SkillLibrary.Guide(args)); return;
          case DirectToolCatalog.Memory: finish(Dwight.Memory.MemoryHost.Run(args)); return;
          default: finish(ToolResult.Fail(ToolErrors.UnknownTool, "No Rhino tool named \"" + name + "\".")); return;
        }
      }
      catch (Exception ex)
      {
        finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool could not complete (" + ex.Message + ")."));
      }
    }

    // ---- shared ------------------------------------------------------------------------------------------------

    private static string Str(JsonObject a, string k) { try { return (a[k] as JsonValue)?.GetValue<string>(); } catch { return null; } }
    private static bool Bool(JsonObject a, string k) { try { return (a[k] as JsonValue)?.GetValue<bool>() ?? false; } catch { return false; } }
    private static int? Int(JsonObject a, string k) { try { return (a[k] as JsonValue)?.GetValue<int>(); } catch { return null; } }
    private static double R(double v) => Math.Round(v, 4);
    private static JsonArray Pt(Point3d p) => new JsonArray(R(p.X), R(p.Y), R(p.Z));
    private static string Cap(string s, int n) => s == null || s.Length <= n ? s : s.Substring(0, n) + "... (cut at " + n + " characters)";
    private static ToolResult Refuse(string message) => ToolResult.Fail(ToolErrors.InvalidArgs, message);

    // =============================================================================================================
    // rh_read
    // =============================================================================================================

    private static ToolResult Read(JsonObject args)
    {
      var doc = RhinoDoc.ActiveDoc;
      if (doc == null) return ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.");
      var map = RhinoIdMap.For(doc.RuntimeSerialNumber);

      var kind = Str(args, "type");
      if (kind != null && !RhinoReachCore.IsKind(kind)) return Refuse("\"type\" must be one of: " + string.Join(", ", RhinoReachCore.Kinds) + ".");
      var layer = Str(args, "layer");
      var name = Str(args, "name");
      var selection = Bool(args, "selection");
      var limit = Math.Max(1, Math.Min(Int(args, "limit") ?? DirectToolCatalog.DefaultRhinoLimit, DirectToolCatalog.MaxRhinoLimit));
      var start = Math.Max(0, Int(args, "start") ?? 0);

      IEnumerable<RhinoObject> source;
      var ids = args["ids"] as JsonArray;
      if (ids != null && ids.Count > 0)
      {
        var list = new List<RhinoObject>();
        foreach (var n in ids)
        {
          var id = (n as JsonValue)?.ToString();
          if (!map.TryGuid(id, out var g)) return Refuse("No Rhino object \"" + id + "\" in this session. Read without ids first to get them.");
          var o = doc.Objects.FindId(g);
          if (o == null || o.IsDeleted) return Refuse("Rhino object \"" + id + "\" is no longer in the document.");
          list.Add(o);
        }
        source = list;
      }
      else if (selection) source = doc.Objects.GetSelectedObjects(false, false);
      else source = doc.Objects.GetObjectList(new ObjectEnumeratorSettings
      {
        NormalObjects = true, LockedObjects = true, HiddenObjects = true, ActiveObjects = true, ReferenceObjects = true,
        DeletedObjects = false, IncludeLights = true,
      });

      var matched = source.Where(o =>
      {
        if (kind != null && !string.Equals(KindOf(o), kind.Trim(), StringComparison.OrdinalIgnoreCase)) return false;
        if (layer != null && !string.Equals(LayerOf(doc, o), layer, StringComparison.OrdinalIgnoreCase)
            && !LayerOf(doc, o).StartsWith(layer + "::", StringComparison.OrdinalIgnoreCase)) return false;
        if (name != null && (o.Attributes.Name ?? "").IndexOf(name, StringComparison.OrdinalIgnoreCase) < 0) return false;
        return true;
      }).ToList();

      var objects = new JsonArray();
      foreach (var o in matched.Skip(start).Take(limit)) objects.Add(Describe(doc, map, o));

      var result = new JsonObject
      {
        ["document"] = new JsonObject
        {
          ["name"] = string.IsNullOrEmpty(doc.Name) ? "(unsaved)" : doc.Name,
          ["units"] = doc.ModelUnitSystem.ToString(),
          ["absoluteTolerance"] = doc.ModelAbsoluteTolerance,
          ["angleToleranceDegrees"] = R(doc.ModelAngleToleranceDegrees),
          ["objects"] = LiveCount(doc),
        },
        ["matched"] = matched.Count,
        ["objects"] = objects,
      };
      if (start + limit < matched.Count) result["next"] = start + limit;
      if (Bool(args, "layers") || (ids == null && !selection && kind == null && layer == null && name == null && start == 0))
        result["layers"] = Layers(doc);
      if (selection && matched.Count == 0) result["note"] = "Nothing is selected in Rhino.";
      return ToolResult.Success(result);
    }

    private static string LayerOf(RhinoDoc doc, RhinoObject o)
    {
      try { return doc.Layers[o.Attributes.LayerIndex]?.FullPath ?? ""; } catch { return ""; }
    }

    internal static string KindOf(RhinoObject o)
    {
      switch (o.ObjectType)
      {
        case ObjectType.Point: return "point";
        case ObjectType.Curve: return "curve";
        case ObjectType.Surface: return "surface";
        case ObjectType.Brep: return "brep";
        case ObjectType.Extrusion: return "extrusion";
        case ObjectType.Mesh: return "mesh";
        case ObjectType.SubD: return "subd";
        case ObjectType.TextDot: return "text";
        case ObjectType.Annotation: return o.Geometry is TextEntity ? "text" : "annotation";
        case ObjectType.InstanceReference: return "block";
        case ObjectType.PointSet: return "pointcloud";
        case ObjectType.Hatch: return "hatch";
        case ObjectType.Light: return "light";
        default: return "other";
      }
    }

    private static JsonObject Describe(RhinoDoc doc, RhinoIdMap map, RhinoObject o)
    {
      var j = new JsonObject { ["id"] = map.IdOf(o.Id), ["type"] = KindOf(o), ["layer"] = LayerOf(doc, o) };
      if (!string.IsNullOrEmpty(o.Attributes.Name)) j["name"] = o.Attributes.Name;
      if (o.IsHidden) j["hidden"] = true;
      if (o.IsLocked) j["locked"] = true;
      if (o.IsSelected(false) > 0) j["selected"] = true;
      try
      {
        var bb = o.Geometry.GetBoundingBox(true);
        if (bb.IsValid) j["box"] = new JsonObject { ["min"] = Pt(bb.Min), ["max"] = Pt(bb.Max) };
      }
      catch { }
      try
      {
        switch (o.Geometry)
        {
          case Rhino.Geometry.Point p: j["location"] = Pt(p.Location); break;
          case Curve c: j["length"] = R(c.GetLength()); j["closed"] = c.IsClosed; j["degree"] = c.Degree; if (c.IsLinear()) j["linear"] = true; break;
          case Brep b: j["faces"] = b.Faces.Count; j["solid"] = b.IsSolid; break;
          case Extrusion e: j["solid"] = e.IsSolid; j["capped"] = e.IsCappedAtBottom && e.IsCappedAtTop; using (var eb = e.ToBrep()) if (eb != null) j["faces"] = eb.Faces.Count; break;
          case Mesh m: j["vertices"] = m.Vertices.Count; j["faces"] = m.Faces.Count; j["closed"] = m.IsClosed; break;
          case TextEntity t: j["text"] = Cap(t.PlainText, 200); break;
          case TextDot d: j["text"] = Cap(d.Text, 200); j["location"] = Pt(d.Point); break;
          case InstanceReferenceGeometry ir:
            var def = doc.InstanceDefinitions.FindId(ir.ParentIdefId);
            if (def != null) j["block"] = def.Name;
            break;
          case PointCloud pc: j["points"] = pc.Count; break;
        }
      }
      catch { }
      try
      {
        var us = o.Attributes.GetUserStrings();
        if (us != null && us.Count > 0)
        {
          var u = new JsonObject();
          foreach (var key in us.AllKeys.Take(20)) u[key] = Cap(us[key], 200);
          j["userText"] = u;
        }
      }
      catch { }
      return j;
    }

    /// <summary>The objects in the document now. doc.Objects.Count also counts deleted ones Rhino keeps for Undo (Brief GC gate:
    /// it read 2 after both objects were deleted).</summary>
    private static int LiveCount(RhinoDoc doc)
    {
      try { return doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true, DeletedObjects = false }).Count(); }
      catch { return doc.Objects.Count; }
    }

    private static JsonArray Layers(RhinoDoc doc)
    {
      var counts = new Dictionary<int, int>();
      foreach (var o in doc.Objects.GetObjectList(new ObjectEnumeratorSettings { NormalObjects = true, LockedObjects = true, HiddenObjects = true, DeletedObjects = false }))
      {
        counts.TryGetValue(o.Attributes.LayerIndex, out var n);
        counts[o.Attributes.LayerIndex] = n + 1;
      }
      var arr = new JsonArray();
      foreach (var l in doc.Layers.Where(l => !l.IsDeleted).Take(DirectToolCatalog.MaxRhinoLimit))
      {
        counts.TryGetValue(l.Index, out var n);
        var lj = new JsonObject { ["layer"] = l.FullPath, ["objects"] = n, ["colour"] = "#" + l.Color.R.ToString("X2") + l.Color.G.ToString("X2") + l.Color.B.ToString("X2") };
        if (!l.IsVisible) lj["hidden"] = true;
        if (l.IsLocked) lj["locked"] = true;
        if (doc.Layers.CurrentLayerIndex == l.Index) lj["current"] = true;
        arr.Add(lj);
      }
      return arr;
    }

    // =============================================================================================================
    // rh_command
    // =============================================================================================================

    private static void Command(JsonObject args, Action<ToolResult> finish)
    {
      var doc = RhinoDoc.ActiveDoc;
      if (doc == null) { finish(ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.")); return; }
      var script = Str(args, "command");
      if (string.IsNullOrWhiteSpace(script)) { finish(Refuse("\"command\" must hold the command to run, e.g. \"-_Box 0,0,0 10,10,0 5\".")); return; }
      if (Rhino.Commands.Command.InCommand()) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "A Rhino command is already running. Wait for it to finish, or ask the person to finish or cancel it (Esc).")); return; }

      if (!Bool(args, "personApproved"))
      {
        var ask = RhinoReachCore.AskFirstIn(script, RhinoReachCore.ParseList(Dwight.Config.DwightSettings.Current.CommandsAskFirst));
        if (ask.Count > 0) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, RhinoReachCore.AskFirstRefusal(ask), new JsonObject { ["askFirst"] = new JsonArray(ask.Select(a => (JsonNode)a).ToArray()) })); return; }
      }

      var map = RhinoIdMap.For(doc.RuntimeSerialNumber);
      var added = new List<Guid>();
      var deleted = 0;
      var replaced = 0;
      EventHandler<RhinoObjectEventArgs> onAdd = (s, e) => { try { if (e.TheObject?.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) lock (added) added.Add(e.ObjectId); } catch { } };
      EventHandler<RhinoObjectEventArgs> onDelete = (s, e) => { try { if (e.TheObject?.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) System.Threading.Interlocked.Increment(ref deleted); } catch { } };
      EventHandler<RhinoReplaceObjectEventArgs> onReplace = (s, e) => { try { if (e.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) System.Threading.Interlocked.Increment(ref replaced); } catch { } };

      string historyBefore = null;
      try { historyBefore = RhinoApp.CommandHistoryWindowText; } catch { }

      var completed = 0;
      var uiThread = NativeWindows.CurrentThreadId();
      var mainWindow = IntPtr.Zero;
      try { mainWindow = RhinoApp.MainWindowHandle(); } catch { }
      // Windows already showing before the command ran are never its dialog. On Rhino 7 the Grasshopper editor is a top-level window
      // on Rhino's UI thread that a modal dialog does not disable, so it was reported as the dialog (Rhino 7 gate, 13 Dec: "_Options"
      // read "Grasshopper - No document..." instead of "Rhino Options").
      var preexisting = NativeWindows.VisibleWindows();
      var started = System.Diagnostics.Stopwatch.StartNew();

      // THE WATCHDOG (direction doc 4: "a dialog is detected and reported, not waited on forever"). RunScript holds Rhino's UI thread
      // until the command ends, so a dialog or a prompt at the command line would hold the agent too. The watchdog reports either from
      // its own thread; the command stays where it is for the person to finish or cancel.
      long untitledSince = -1;
      var watchdog = new System.Threading.Thread(() =>
      {
        try
        {
          while (System.Threading.Volatile.Read(ref completed) == 0)
          {
            System.Threading.Thread.Sleep(DirectToolCatalog.CommandPollMs);
            if (System.Threading.Volatile.Read(ref completed) != 0) return;
            var title = NativeWindows.ModalDialogTitle(uiThread, mainWindow, preexisting);
            // Rhino's main window goes disabled a moment before the dialog shows (Brief GC gate: "_Options" read "untitled" at 0.5 s,
            // then "Rhino Options" appeared). Give the dialog up to a second to get its title before reporting it untitled.
            if (title == "untitled" && untitledSince < 0) untitledSince = started.ElapsedMilliseconds;
            if (title == "untitled" && started.ElapsedMilliseconds - untitledSince < 1000) continue;
            if (title != null)
            {
              finish(ToolResult.Fail(ToolErrors.PreconditionRefused,
                "The command opened a dialog (\"" + title + "\") and is waiting for the person. Stop and tell them; Rhino can do nothing else until it is closed. " +
                "Next time use the scriptable form (-_Command with every option given) so no dialog opens.",
                new JsonObject { ["dialog"] = title, ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 1) }));
              return;
            }
            if (started.ElapsedMilliseconds >= DirectToolCatalog.CommandWaitMs)
            {
              finish(ToolResult.Fail(ToolErrors.PreconditionRefused,
                "The command is still running after " + DirectToolCatalog.CommandWaitMs / 1000 + " s. It is most likely waiting for input at Rhino's command line " +
                "(give every option and end with _Enter), or it is still working. Tell the person: Esc cancels it. Rhino can do nothing else until it ends.",
                new JsonObject { ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 1), ["prompt"] = LastLine(RhinoAppHistory()) }));
              return;
            }
          }
        }
        catch { }
      }) { IsBackground = true, Name = "Dwight rh_command watchdog" };

      bool ran;
      RhinoDoc.AddRhinoObject += onAdd;
      RhinoDoc.DeleteRhinoObject += onDelete;
      RhinoDoc.ReplaceRhinoObject += onReplace;
      try
      {
        watchdog.Start();
        ran = RhinoApp.RunScript(script, true);
      }
      finally
      {
        System.Threading.Volatile.Write(ref completed, 1);
        RhinoDoc.AddRhinoObject -= onAdd;
        RhinoDoc.DeleteRhinoObject -= onDelete;
        RhinoDoc.ReplaceRhinoObject -= onReplace;
      }
      started.Stop();

      // A replace raises delete then add for the same object; count what is new, not what moved.
      List<Guid> adds;
      lock (added) adds = added.Distinct().ToList();
      var live = adds.Where(g => { var o = doc.Objects.FindId(g); return o != null && !o.IsDeleted; }).ToList();
      var created = Math.Max(0, live.Count - replaced);

      var result = new JsonObject
      {
        ["ran"] = ran,
        ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 2),
        ["added"] = created,
        ["deleted"] = Math.Max(0, deleted - replaced),
        ["changed"] = replaced,
        ["objects"] = LiveCount(doc),
      };
      if (created > 0)
        result["newIds"] = new JsonArray(live.Take(DirectToolCatalog.DefaultRhinoLimit).Select(g => (JsonNode)map.IdOf(g)).ToArray());
      var output = HistoryDelta(historyBefore, RhinoAppHistory());
      if (!string.IsNullOrWhiteSpace(output)) result["output"] = Cap(output.Trim(), 3000);
      result["undo"] = "Rhino's own Undo reverses it, as for a command the person typed.";
      try { doc.Views.Redraw(); } catch { }
      finish(ran ? ToolResult.Success(result) : ToolResult.Fail(ToolErrors.PreconditionRefused, "Rhino reports the command did not complete (a wrong name or option, or it was cancelled). See output.", result));
    }

    // =============================================================================================================
    // rh_run_csharp (v1.1 finish; ruled into v1.1 on 17 Dec)
    // =============================================================================================================

    /// <summary>
    /// The compile and run gh_run_csharp uses (<see cref="GhRunCSharp.Execute"/>: RhinoCode on Rhino 8+, CodeDOM C# 5 on Rhino 7), with
    /// the Rhino document as the subject: no Grasshopper document needed, the whole run inside ONE Rhino undo record named by the
    /// purpose, and the objects it added, deleted or replaced counted from Rhino's own events, as rh_command counts them.
    /// </summary>
    private static ToolResult RunCSharp(JsonObject args)
    {
      var doc = RhinoDoc.ActiveDoc;
      if (doc == null) return ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.");
      var source = Str(args, "source");
      var purpose = Str(args, "purpose");
      if (string.IsNullOrWhiteSpace(source)) return Refuse("\"source\" must hold the C# statements to run.");
      if (string.IsNullOrWhiteSpace(purpose)) purpose = "agent script";
      if (Rhino.Commands.Command.InCommand())
        return ToolResult.Fail(ToolErrors.PreconditionRefused, "A Rhino command is running. Wait for it to finish, or ask the person to finish or cancel it (Esc).");

      var map = RhinoIdMap.For(doc.RuntimeSerialNumber);
      var added = new List<Guid>();
      var deleted = 0;
      var replaced = 0;
      EventHandler<RhinoObjectEventArgs> onAdd = (s, e) => { try { if (e.TheObject?.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) lock (added) added.Add(e.ObjectId); } catch { } };
      EventHandler<RhinoObjectEventArgs> onDelete = (s, e) => { try { if (e.TheObject?.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) System.Threading.Interlocked.Increment(ref deleted); } catch { } };
      EventHandler<RhinoReplaceObjectEventArgs> onReplace = (s, e) => { try { if (e.Document?.RuntimeSerialNumber == doc.RuntimeSerialNumber) System.Threading.Interlocked.Increment(ref replaced); } catch { } };

      GhRunScript.ScriptRun ran;
      var started = System.Diagnostics.Stopwatch.StartNew();
      uint undo = 0;
      RhinoDoc.AddRhinoObject += onAdd;
      RhinoDoc.DeleteRhinoObject += onDelete;
      RhinoDoc.ReplaceRhinoObject += onReplace;
      try
      {
        try { undo = doc.BeginUndoRecord("Dwight: " + purpose); } catch { }
        ran = GhRunCSharp.Execute(Instances.ActiveCanvas?.Document, source) ?? new GhRunScript.ScriptRun { Unavailable = "The script did not report." };
      }
      finally
      {
        try { if (undo != 0) doc.EndUndoRecord(undo); } catch { }
        RhinoDoc.AddRhinoObject -= onAdd;
        RhinoDoc.DeleteRhinoObject -= onDelete;
        RhinoDoc.ReplaceRhinoObject -= onReplace;
      }
      started.Stop();
      if (ran.Unavailable != null) return ToolResult.Fail(ToolErrors.PreconditionRefused, ran.Unavailable);

      List<Guid> adds;
      lock (added) adds = added.Distinct().ToList();
      var live = adds.Where(g => { var o = doc.Objects.FindId(g); return o != null && !o.IsDeleted; }).ToList();
      var created = Math.Max(0, live.Count - replaced);
      var result = new JsonObject
      {
        ["seconds"] = Math.Round(started.Elapsed.TotalSeconds, 2),
        ["added"] = created,
        ["deleted"] = Math.Max(0, deleted - replaced),
        ["changed"] = replaced,
        ["objects"] = LiveCount(doc),
        ["undo"] = undo != 0 ? "One Rhino Undo reverses the whole run." : "Rhino kept no undo record for this run.",
      };
      if (created > 0)
        result["newIds"] = new JsonArray(live.Take(DirectToolCatalog.DefaultRhinoLimit).Select(g => (JsonNode)map.IdOf(g)).ToArray());
      if (!string.IsNullOrEmpty(ran.Stdout)) result["printed"] = Cap(ran.Stdout, 4000);
      if (!string.IsNullOrEmpty(ran.Stderr)) result["stderr"] = Cap(ran.Stderr, 2000);
      if (!string.IsNullOrEmpty(ran.Exception)) result["exception"] = Cap(ran.Exception, 2000);
      try { doc.Views.Redraw(); } catch { }
      return string.IsNullOrEmpty(ran.Exception)
        ? ToolResult.Success(result)
        : ToolResult.Fail(ToolErrors.PreconditionRefused, "The script raised: " + Cap(ran.Exception, 600), result);
    }

    private static string RhinoAppHistory() { try { return RhinoApp.CommandHistoryWindowText; } catch { return null; } }

    private static string HistoryDelta(string before, string after)
    {
      if (string.IsNullOrEmpty(after)) return null;
      if (!string.IsNullOrEmpty(before) && after.StartsWith(before, StringComparison.Ordinal)) return after.Substring(before.Length);
      return after.Length > 3000 ? after.Substring(after.Length - 3000) : after;
    }

    private static string LastLine(string text)
    {
      if (string.IsNullOrWhiteSpace(text)) return null;
      var lines = text.Replace("\r\n", "\n").Split('\n').Where(l => l.Trim().Length > 0).ToList();
      return lines.Count == 0 ? null : Cap(lines[lines.Count - 1].Trim(), 300);
    }

    // =============================================================================================================
    // gh_documents
    // =============================================================================================================

    private static ToolResult Documents(JsonObject args)
    {
      var action = (Str(args, "action") ?? "list").Trim().ToLowerInvariant();
      var canvas = Instances.ActiveCanvas;
      var docs = Instances.DocumentServer?.ToList() ?? new List<GH_Document>();
      GH_Document Pick()
      {
        var i = Int(args, "index");
        if (i == null) return canvas?.Document;
        return i.Value >= 0 && i.Value < docs.Count ? docs[i.Value] : null;
      }

      switch (action)
      {
        case "list":
          return ToolResult.Success(new JsonObject { ["documents"] = List(docs, canvas?.Document) });

        case "new":
        {
          if (canvas == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "The Grasshopper window is not open.");
          var d = new GH_Document();
          Instances.DocumentServer.AddDocument(d);
          canvas.Document = d;
          return ToolResult.Success(new JsonObject { ["summary"] = "Opened a new, empty definition and made it the active one.", ["documents"] = List(Instances.DocumentServer.ToList(), d) });
        }

        case "switch":
        {
          if (canvas == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "The Grasshopper window is not open.");
          if (Int(args, "index") == null) return Refuse("\"switch\" needs \"index\" from the list.");
          var d = Pick();
          if (d == null) return Refuse("No open definition at that index. List them first.");
          canvas.Document = d;
          return ToolResult.Success(new JsonObject { ["summary"] = "Switched to " + Name(d) + ".", ["documents"] = List(docs, d) });
        }

        case "open":
        {
          if (canvas == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "The Grasshopper window is not open.");
          var path = Str(args, "path");
          if (!IsDefinitionPath(path) || !System.IO.File.Exists(path)) return Refuse("\"open\" needs \"path\" to an existing .gh or .ghx file.");
          var io = new GH_DocumentIO();
          if (!io.Open(path) || io.Document == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "Grasshopper could not open " + path + ".");
          Instances.DocumentServer.AddDocument(io.Document);
          canvas.Document = io.Document;
          return ToolResult.Success(new JsonObject { ["summary"] = "Opened " + Name(io.Document) + " and made it the active one.", ["documents"] = List(Instances.DocumentServer.ToList(), io.Document) });
        }

        case "save":
        case "saveas":
        {
          var d = Pick();
          if (d == null) return ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper document to save.");
          var path = action == "save" ? d.FilePath : Str(args, "path");
          if (action == "save" && string.IsNullOrEmpty(path)) return Refuse("This definition has never been saved; use saveAs with a path.");
          if (!IsDefinitionPath(path)) return Refuse("\"path\" must end in .gh or .ghx.");
          if (action == "saveas" && System.IO.File.Exists(path) && !Bool(args, "overwrite"))
            return Refuse("A file is already at " + path + ". Ask the person; only if they say yes, call again with overwrite: true.");
          var io = new GH_DocumentIO(d);
          if (!io.SaveQuiet(path)) return ToolResult.Fail(ToolErrors.PreconditionRefused, "Grasshopper could not save to " + path + ".");
          var was = Name(d);
          // SaveQuiet writes the file and leaves the definition unnamed; after Save As a person's definition is that file (gate of Brief GT, 22 December 2026).
          if (action == "saveas") try { d.FilePath = path; } catch { }
          return ToolResult.Success(new JsonObject { ["summary"] = "Saved " + was + " to " + path + "." });
        }

        default:
          return Refuse("\"action\" must be list, new, switch, open, save or saveAs.");
      }
    }

    private static bool IsDefinitionPath(string path) =>
      !string.IsNullOrWhiteSpace(path) && System.IO.Path.IsPathRooted(path) &&
      (path.EndsWith(".gh", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".ghx", StringComparison.OrdinalIgnoreCase));

    private static string Name(GH_Document d)
    {
      try { return string.IsNullOrEmpty(d.DisplayName) ? "the definition" : d.DisplayName; } catch { return "the definition"; }
    }

    private static JsonArray List(List<GH_Document> docs, GH_Document active)
    {
      var arr = new JsonArray();
      for (var i = 0; i < docs.Count; i++)
      {
        var d = docs[i];
        var j = new JsonObject { ["index"] = i, ["name"] = Name(d), ["objects"] = d.ObjectCount, ["modified"] = d.IsModified };
        if (!string.IsNullOrEmpty(d.FilePath)) j["path"] = d.FilePath;
        if (ReferenceEquals(d, active)) j["active"] = true;
        arr.Add(j);
      }
      return arr;
    }

    // =============================================================================================================
    // rh_capture
    // =============================================================================================================

    private static ToolResult Capture(JsonObject args)
    {
      var target = (Str(args, "target") ?? "viewport").Trim().ToLowerInvariant();
      var w = Math.Max(200, Math.Min(Int(args, "width") ?? 1200, DirectToolCatalog.MaxCaptureSide));
      var h = Math.Max(200, Math.Min(Int(args, "height") ?? 800, DirectToolCatalog.MaxCaptureSide));
      System.Drawing.Bitmap bmp = null;
      string what;
      if (target == "viewport")
      {
        var doc = RhinoDoc.ActiveDoc;
        if (doc == null) return ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.");
        var viewName = Str(args, "view");
        var view = viewName == null ? doc.Views.ActiveView : doc.Views.Find(viewName, false);
        if (view == null) return Refuse("No Rhino view named \"" + viewName + "\". Views: " + string.Join(", ", doc.Views.Select(v => v.ActiveViewport.Name)) + ".");
        if (Bool(args, "zoomExtents")) { try { view.ActiveViewport.ZoomExtents(); view.Redraw(); } catch { } }
        bmp = view.CaptureToBitmap(new System.Drawing.Size(w, h));
        what = "the " + view.ActiveViewport.Name + " viewport";
      }
      else if (target == "canvas")
      {
        var canvas = Instances.ActiveCanvas;
        if (canvas == null || canvas.Document == null) return ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper definition is open to capture.");
        var size = canvas.ClientSize;
        if (size.Width < 10 || size.Height < 10) return ToolResult.Fail(ToolErrors.PreconditionRefused, "The Grasshopper window is too small or minimised to capture.");
        bmp = new System.Drawing.Bitmap(size.Width, size.Height);
        canvas.DrawToBitmap(bmp, new System.Drawing.Rectangle(0, 0, size.Width, size.Height));
        what = "the Grasshopper canvas as it is on screen";
      }
      else return Refuse("\"target\" must be viewport or canvas.");

      if (bmp == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "Rhino did not return an image.");
      var folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Dwight", "captures");
      System.IO.Directory.CreateDirectory(folder);
      var path = System.IO.Path.Combine(folder, target + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".png");
      try { bmp.Save(path, System.Drawing.Imaging.ImageFormat.Png); }
      finally { bmp.Dispose(); }
      return ToolResult.Success(new JsonObject
      {
        ["path"] = path,
        ["width"] = target == "canvas" ? Instances.ActiveCanvas.ClientSize.Width : w,
        ["height"] = target == "canvas" ? Instances.ActiveCanvas.ClientSize.Height : h,
        ["summary"] = "Saved a picture of " + what + " as a PNG at the path. Open the file to look at it.",
      });
    }
  }

  /// <summary>Windows only (Dwight ships for Windows): is Rhino's UI thread showing a modal window, and what is it called.</summary>
  internal static class NativeWindows
  {
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint threadId, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder text, int max);

    public static uint CurrentThreadId() { try { return GetCurrentThreadId(); } catch { return 0; } }

    /// <summary>The title of a visible window on Rhino's UI thread while Rhino's main window is disabled (which is what a modal dialog
    /// does to it), or null when there is none.</summary>
    /// <summary>Every visible window of this process, as a snapshot taken before a command runs.</summary>
    public static HashSet<IntPtr> VisibleWindows()
    {
      var set = new HashSet<IntPtr>();
      try
      {
        var pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        EnumWindows((h, l) =>
        {
          if (!IsWindowVisible(h)) return true;
          GetWindowThreadProcessId(h, out var owner);
          if (owner == pid) set.Add(h);
          return true;
        }, IntPtr.Zero);
      }
      catch { }
      return set;
    }

    public static string ModalDialogTitle(uint uiThread, IntPtr mainWindow, HashSet<IntPtr> preexisting = null)
    {
      try
      {
        if (uiThread == 0 || mainWindow == IntPtr.Zero || IsWindowEnabled(mainWindow)) return null;
        string found = null;
        EnumThreadWindows(uiThread, (h, l) =>
        {
          if (h == mainWindow || !IsWindowVisible(h) || !IsWindowEnabled(h)) return true;
          if (preexisting != null && preexisting.Contains(h)) return true;
          var sb = new System.Text.StringBuilder(256);
          GetWindowText(h, sb, sb.Capacity);
          if (sb.Length == 0) return true;   // an untitled helper window can come first (Brief GC gate: "untitled" for Rhino Options)
          found = sb.ToString();
          return false;
        }, IntPtr.Zero);
        if (found == null)
        {
          // Rhino 8's Options dialog is not on the thread that ran the command (Brief GC gate), so look across Rhino's own windows.
          var pid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
          EnumWindows((h, l) =>
          {
            if (h == mainWindow || !IsWindowVisible(h) || !IsWindowEnabled(h)) return true;
            if (preexisting != null && preexisting.Contains(h)) return true;
            GetWindowThreadProcessId(h, out var owner);
            if (owner != pid) return true;
            var sb = new System.Text.StringBuilder(256);
            GetWindowText(h, sb, sb.Capacity);
            if (sb.Length == 0) return true;
            found = sb.ToString();
            return false;
          }, IntPtr.Zero);
        }
        return found ?? "untitled";
      }
      catch { return null; }
    }
  }
}
