using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Types;
using Grasshopper.Kernel.Undo;
using Grasshopper.Kernel.Undo.Actions;
using Rhino;
using Rhino.DocObjects;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 3 part B (Brief GD): the tools that cross between the canvas and the Rhino document - <c>rh_bake</c>, <c>rh_unbake</c>
  /// and <c>rh_reference</c>. They name canvas objects, so they need a definition open. A bake is ONE Rhino undo record and is
  /// tracked per canvas object for the session, so rh_unbake removes exactly what Dwight baked. A reference is one Grasshopper Ctrl-Z.
  /// </summary>
  internal static partial class GhDirect
  {
    /// <summary>What Dwight baked, per Rhino document and canvas object, for the session.</summary>
    private static readonly Dictionary<(uint, Guid), List<Guid>> Baked = new Dictionary<(uint, Guid), List<Guid>>();

    // =============================================================================================================
    // rh_bake
    // =============================================================================================================

    private static void Bake(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var rdoc = RhinoDoc.ActiveDoc;
      if (rdoc == null) { finish(ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.")); return; }
      if (!DirectArgs.TryIds(args, "ids", true, out var list, out var err)) { finish(err); return; }
      var port = StrArg(args, "output");
      var layerPath = StrArg(args, "layer");
      var name = StrArg(args, "name");
      var colour = StrArg(args, "colour") ?? StrArg(args, "color");
      System.Drawing.Color? col = null;
      if (colour != null)
      {
        try { col = System.Drawing.ColorTranslator.FromHtml(colour.Trim()); } catch { finish(Refuse("\"colour\" must be like \"#FF8800\".")); return; }
      }
      var userText = args["userText"] as JsonObject;

      // Brief GH: one layer per branch in one call (the ten-task run baked 12 levels to 12 layers through Python), with optional layer colours.
      var perBranch = StrList(args, "layers");
      var layerColours = StrList(args, "layerColours");
      if (perBranch != null && perBranch.Count == 0) { finish(Refuse("\"layers\" needs at least one layer path.")); return; }
      if (perBranch != null && layerPath != null) { finish(Refuse("Give \"layer\" or \"layers\", not both.")); return; }
      if (layerColours != null && (perBranch == null || layerColours.Count != perBranch.Count))
      { finish(Refuse("\"layerColours\" goes with \"layers\", one colour per layer (" + (perBranch?.Count ?? 0) + ").")); return; }
      var layerColourValues = new List<System.Drawing.Color>();
      if (layerColours != null)
        foreach (var c in layerColours)
        {
          try { layerColourValues.Add(System.Drawing.ColorTranslator.FromHtml(c.Trim())); }
          catch { finish(Refuse("\"layerColours\" entries must be like \"#FF8800\"; \"" + c + "\" is not.")); return; }
        }

      // Resolve every source before anything is baked.
      var sources = new List<(IGH_DocumentObject owner, IGH_Param param)>();
      foreach (var id in list)
      {
        var o = Obj(doc, ids, id);
        if (o == null) { finish(Refuse("Component " + id + " is not on the canvas.", ToolErrors.UnknownId)); return; }
        if (o is IGH_Param p) sources.Add((o, p));
        else if (o is IGH_Component c)
        {
          var outs = c.Params.Output.Where(q => port == null || Matches(q, port)).ToList();
          if (outs.Count == 0) { finish(Refuse(Label(o, ids) + " has no output named \"" + port + "\".")); return; }
          sources.AddRange(outs.Select(q => (o, q)));
        }
        else { finish(Refuse(Label(o, ids) + " has no data to bake.")); return; }
      }
      if (perBranch != null)
        foreach (var (owner, param) in sources)
        {
          var n = param.VolatileData?.PathCount ?? 0;
          if (n != perBranch.Count)
          { finish(Refuse(Label(owner, ids) + " " + param.NickName + " has " + n + " branch" + (n == 1 ? "" : "es") + " but \"layers\" names " + perBranch.Count + ": give one layer per branch (graft or group the data first if needed).")); return; }
        }

      var map = RhinoIdMap.For(rdoc.RuntimeSerialNumber);
      var made = new List<Guid>();
      var skipped = 0;
      var record = rdoc.BeginUndoRecord("Dwight: bake");
      try
      {
        var att = new ObjectAttributes();
        if (!string.IsNullOrWhiteSpace(layerPath)) att.LayerIndex = EnsureLayer(rdoc, layerPath.Trim());
        else att.LayerIndex = rdoc.Layers.CurrentLayerIndex;
        if (!string.IsNullOrWhiteSpace(name)) att.Name = name;
        if (col != null) { att.ColorSource = ObjectColorSource.ColorFromObject; att.ObjectColor = col.Value; }
        if (userText != null)
          foreach (var kv in userText) att.SetUserString(kv.Key, (kv.Value as JsonValue)?.ToString() ?? "");

        var branchLayers = new List<int>();
        if (perBranch != null)
          for (var b = 0; b < perBranch.Count; b++)
          {
            var li = EnsureLayer(rdoc, perBranch[b].Trim());
            branchLayers.Add(li);
            if (layerColourValues.Count > 0)
            {
              var layer = rdoc.Layers[li];
              layer.Color = layerColourValues[b];
              rdoc.Layers.Modify(layer, li, true);
            }
          }

        foreach (var (owner, param) in sources)
        {
          var mine = new List<Guid>();
          var data = param.VolatileData;
          for (var b = 0; b < data.PathCount; b++)
          {
            var a = att.Duplicate();
            if (perBranch != null) a.LayerIndex = branchLayers[b];
            foreach (var goo in data.get_Branch(data.Paths[b]))
            {
              if (goo is IGH_BakeAwareData bake && bake.BakeGeometry(rdoc, a.Duplicate(), out var g) && g != Guid.Empty) mine.Add(g);
              else skipped++;
            }
          }
          if (mine.Count == 0) continue;
          made.AddRange(mine);
          lock (Baked)
          {
            var key = (rdoc.RuntimeSerialNumber, owner.InstanceGuid);
            if (!Baked.TryGetValue(key, out var l)) Baked[key] = l = new List<Guid>();
            // Forget earlier bakes that are gone (an Undo, or the person deleted them), so rh_unbake's "alreadyGone" counts only what
            // vanished since (Brief GD gate: bake, Undo, bake, unbake read alreadyGone 2).
            l.RemoveAll(g => { var o = rdoc.Objects.FindId(g); return o == null || o.IsDeleted; });
            l.AddRange(mine);
          }
        }
      }
      finally { rdoc.EndUndoRecord(record); }
      try { rdoc.Views.Redraw(); } catch { }

      var result = new JsonObject
      {
        ["baked"] = made.Count,
        ["rhinoIds"] = new JsonArray(made.Take(DirectToolCatalog.DefaultRhinoLimit).Select(g => (JsonNode)map.IdOf(g)).ToArray()),
        ["layer"] = perBranch != null ? perBranch.Count + " layers, one per branch"
                  : rdoc.Layers[rdoc.Layers.CurrentLayerIndex] != null && string.IsNullOrWhiteSpace(layerPath) ? rdoc.Layers[rdoc.Layers.CurrentLayerIndex].FullPath : layerPath,
        ["undo"] = "One Rhino Undo removes the whole bake; rh_unbake with the same ids removes what Dwight baked from them.",
      };
      if (skipped > 0) result["notBaked"] = skipped + " item(s) were not geometry or were empty, and were skipped.";
      finish(made.Count > 0 ? ToolResult.Success(result)
                            : ToolResult.Fail(ToolErrors.PreconditionRefused, "Nothing was baked: the outputs hold no geometry. Call gh_solve, then gh_data to see what they hold.", result));
    }

    /// <summary>A list of strings, or null when the argument is absent. A non-string entry is kept as its text.</summary>
    private static List<string> StrList(JsonObject args, string key)
    {
      if (!(args?[key] is JsonArray a)) return null;
      return a.Select(n => n is JsonValue v && v.TryGetValue<string>(out var t) ? t : n?.ToJsonString() ?? "").ToList();
    }

    /// <summary>The layer at a full path ("A::B::C"), made with its parents when missing.</summary>
    private static int EnsureLayer(RhinoDoc rdoc, string path)
    {
      var found = rdoc.Layers.FindByFullPath(path, -1);
      if (found >= 0) return found;
      var parent = Guid.Empty;
      var sofar = "";
      var index = -1;
      foreach (var part in path.Split(new[] { "::" }, StringSplitOptions.RemoveEmptyEntries))
      {
        sofar = sofar.Length == 0 ? part : sofar + "::" + part;
        index = rdoc.Layers.FindByFullPath(sofar, -1);
        if (index < 0)
        {
          var l = new Layer { Name = part.Trim() };
          if (parent != Guid.Empty) l.ParentLayerId = parent;
          index = rdoc.Layers.Add(l);
          if (index < 0) throw new InvalidOperationException("Rhino would not make the layer \"" + sofar + "\".");
        }
        parent = rdoc.Layers[index].Id;
      }
      return index;
    }

    // =============================================================================================================
    // rh_unbake
    // =============================================================================================================

    private static void Unbake(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var rdoc = RhinoDoc.ActiveDoc;
      if (rdoc == null) { finish(ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.")); return; }
      if (!DirectArgs.TryIds(args, "ids", true, out var list, out var err)) { finish(err); return; }
      var targets = new List<Guid>();
      var keys = new List<(uint, Guid)>();
      foreach (var id in list)
      {
        if (!ids.TryGetGuid(id, out var g)) { finish(Refuse("Component " + id + " is not on the canvas.", ToolErrors.UnknownId)); return; }
        var key = (rdoc.RuntimeSerialNumber, g);
        lock (Baked) if (Baked.TryGetValue(key, out var l)) { targets.AddRange(l); keys.Add(key); }
      }
      if (targets.Count == 0) { finish(Refuse("Dwight has baked nothing from those ids in this session.")); return; }
      var removed = 0;
      var record = rdoc.BeginUndoRecord("Dwight: unbake");
      try
      {
        foreach (var g in targets.Distinct())
        {
          var o = rdoc.Objects.FindId(g);
          if (o != null && !o.IsDeleted && rdoc.Objects.Delete(g, true)) removed++;
        }
      }
      finally { rdoc.EndUndoRecord(record); }
      lock (Baked) foreach (var k in keys) Baked.Remove(k);
      try { rdoc.Views.Redraw(); } catch { }
      finish(ToolResult.Success(new JsonObject
      {
        ["removed"] = removed,
        ["alreadyGone"] = targets.Distinct().Count() - removed,
        ["undo"] = "One Rhino Undo puts them back.",
      }));
    }

    // =============================================================================================================
    // rh_reference
    // =============================================================================================================

    private static void Reference(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var rdoc = RhinoDoc.ActiveDoc;
      if (rdoc == null) { finish(ToolResult.Fail(ToolErrors.NoDocument, "No Rhino document is open.")); return; }
      var rhinoIds = args["rhinoIds"] as JsonArray;
      if (rhinoIds == null || rhinoIds.Count == 0) { finish(Refuse("\"rhinoIds\" must list Rhino ids from rh_read or rh_command, e.g. [\"r3\"].")); return; }
      if (rhinoIds.Count > DirectToolCatalog.MaxItemsPerCall) { finish(Refuse("At most " + DirectToolCatalog.MaxItemsPerCall + " Rhino ids in one call.")); return; }
      var map = RhinoIdMap.For(rdoc.RuntimeSerialNumber);

      // Resolve every Rhino object before the canvas is touched.
      var goos = new List<IGH_GeometricGoo>();
      foreach (var n in rhinoIds)
      {
        var rid = (n as JsonValue)?.ToString();
        if (!map.TryGuid(rid, out var g)) { finish(Refuse("No Rhino object \"" + rid + "\" in this session. Call rh_read first.")); return; }
        var ro = rdoc.Objects.FindId(g);
        if (ro == null || ro.IsDeleted) { finish(Refuse("Rhino object \"" + rid + "\" is no longer in the document.")); return; }
        IGH_GeometricGoo goo = null;
        try { goo = GH_Convert.ObjRefToGeometry(new ObjRef(g)); } catch { }
        if (goo == null) { finish(Refuse("Rhino object \"" + rid + "\" (" + RhDirect.KindOf(ro) + ") cannot be referenced by Grasshopper.")); return; }
        goos.Add(goo);
      }

      int? into = null;
      if (args["into"] is JsonValue iv) { try { into = iv.GetValue<int>(); } catch { finish(Refuse("\"into\" must be the id of a parameter on the canvas.")); return; } }
      float x = 0, y = 0;
      var hasPos = DirectArgs.TryFloat(args["x"], out x) & DirectArgs.TryFloat(args["y"], out y);

      Change(doc, "reference " + goos.Count + " Rhino object" + (goos.Count == 1 ? "" : "s"), (d, actions) =>
      {
        IGH_Param target;
        var fresh = false;
        if (into != null)
        {
          target = Obj(d, ids, into.Value) as IGH_Param;
          if (target == null) return Refuse("Id " + into + " is not a standalone parameter on the canvas.", ToolErrors.UnknownId);
          if (target.SourceCount > 0) return Refuse(Label(target, ids) + " is wired from another component, so it does not keep its own data. Use a free parameter, or leave \"into\" out to place a new one.");
        }
        else
        {
          target = new Param_Geometry { NickName = "Rhino" };
          target.CreateAttributes();
          target.Attributes.Pivot = hasPos ? new System.Drawing.PointF(x, y) : NextFreeSpot(d);
          d.AddObject(target, false);
          actions.Add(new GH_AddObjectAction(target));
          fresh = true;
        }
        var set = target.GetType().GetMethod("SetPersistentData", new[] { typeof(object[]) });
        if (set == null) return Refuse(Label(target, ids) + " does not keep its own data, so it cannot hold Rhino references.");
        if (!fresh) actions.Add(new GH_GenericObjectAction(target));
        var before = new HashSet<Guid>(d.UndoServer.UndoGuids);
        set.Invoke(target, new object[] { goos.Cast<object>().ToArray() });
        // SetPersistentData records its own undo ("Set Multiple Curves"). Dwight's one record already covers it, and the stray one
        // raised "Undo failed: Undo target object could not be found" on a second Ctrl-Z once the parameter was gone (Brief GD gate).
        foreach (var stray in d.UndoServer.UndoGuids.Where(u => !before.Contains(u)).ToList())
          try { d.UndoServer.RemoveRecord(stray); } catch { }
        target.ExpireSolution(false);
        return ToolResult.Success(new JsonObject
        {
          ["id"] = ids.Issue(target.InstanceGuid),
          ["referenced"] = goos.Count,
          ["summary"] = (fresh ? "Placed a Geometry parameter, " + Label(target, ids) + ", holding " : "Set " + Label(target, ids) + " to ") +
                        goos.Count + " Rhino reference" + (goos.Count == 1 ? "" : "s") + ". It follows the Rhino objects when they change.",
        });
      }, finish);
    }

    /// <summary>Left of the canvas's objects, so a new parameter does not land on top of one.</summary>
    private static System.Drawing.PointF NextFreeSpot(GH_Document d)
    {
      try
      {
        var objs = d.Objects.Where(o => o.Attributes != null).ToList();
        if (objs.Count == 0) return new System.Drawing.PointF(100, 100);
        var minX = objs.Min(o => o.Attributes.Bounds.Left);
        var minY = objs.Min(o => o.Attributes.Bounds.Top);
        return new System.Drawing.PointF(minX - 160, minY);
      }
      catch { return new System.Drawing.PointF(100, 100); }
    }
  }
}
