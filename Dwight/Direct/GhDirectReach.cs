using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Types;
using Grasshopper.Kernel.Undo;
using Grasshopper.Kernel.Undo.Actions;
using Dwight.Agent;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 2, part A (Brief GA): canvas reach - gh_data, gh_trace, gh_set_properties and gh_replace. Same rules as the first
  /// thirteen: reads answer at once; a change resolves everything first and goes through <c>Change</c> (scheduled, one undo
  /// record, put back on a throw).
  /// </summary>
  internal static partial class GhDirect
  {
    private const int MaxItemChars = 200;

    // ---- gh_data --------------------------------------------------------------------------------------------------

    private static ToolResult Data(GH_Document doc, AgentIdRegistry ids, JsonObject args)
    {
      if (!ReachArgs.TryData(args, out var req, out var err)) return err;
      var o = Obj(doc, ids, req.Port.Id.Value);
      if (o == null) return Refuse("Component " + req.Port.Id.Value + " is not on the canvas. Read the document again for current ids.", ToolErrors.UnknownId);
      var p = req.Input ? Input(o, req.Port, out var why) : Output(o, req.Port, out why);
      if (p == null) return Refuse(why);

      var data = p.VolatileData;
      var branches = new JsonArray();
      int total = 0, shown = 0, skipped = 0, unlisted = 0;
      var matched = req.Branch == null;
      if (data != null)
      {
        foreach (var path in data.Paths)
        {
          var text = path.ToString();
          if (req.Branch != null && !SamePath(text, req.Branch)) continue;
          matched = true;
          var list = data.get_Branch(path);
          var count = list?.Count ?? 0;
          total += count;
          // Brief GH: a tree of thousands of branches listed every branch, even past the page, and the reply outgrew what Claude Code keeps
          // (ten-task run). Branches past the page, or past MaxDataBranches, are counted, not listed.
          if (shown >= req.Limit || branches.Count >= DirectToolCatalog.MaxDataBranches) { unlisted++; continue; }
          var items = new JsonArray();
          for (var i = 0; i < count; i++)
          {
            if (skipped < req.Start) { skipped++; continue; }
            if (shown >= req.Limit) break;
            items.Add(Item(list[i]));
            shown++;
          }
          branches.Add(new JsonObject { ["path"] = text, ["count"] = count, ["items"] = items });
        }
      }
      if (!matched) return Refuse("The " + (req.Input ? "input" : "output") + " has no branch " + req.Branch + ". Omit \"branch\" to see its paths.", ToolErrors.InvalidArgs);

      var result = new JsonObject
      {
        ["id"] = req.Port.Id.Value,
        ["port"] = string.IsNullOrWhiteSpace(p.NickName) ? p.Name : p.NickName,
        ["type"] = p.TypeName ?? "",
        ["branchCount"] = data?.PathCount ?? 0,
        ["itemCount"] = total,
        ["branches"] = branches,
      };
      var next = req.Start + shown;
      if (next < total) result["next"] = new JsonObject { ["start"] = next, ["remaining"] = total - next };
      if (unlisted > 0) result["branchesNotListed"] = unlisted;
      if (total == 0) result["note"] = "The port holds nothing. If the definition changed, call gh_solve first; if it has an error, gh_trace upstream finds where it starts.";
      return ToolResult.Success(result);
    }

    private static bool SamePath(string a, string b) =>
      string.Equals(a.Replace(" ", ""), b.Replace(" ", ""), StringComparison.Ordinal);

    private static JsonNode Item(object goo)
    {
      if (goo == null) return null;
      try
      {
        switch (goo)
        {
          case GH_Number n: return n.Value;
          case GH_Integer i: return i.Value;
          case GH_Boolean b: return b.Value;
          case GH_String s: return Cap(s.Value, MaxItemChars);
          case GH_Curve c when c.Value != null:
            return Cap("Curve (" + (c.Value.IsClosed ? "closed" : "open") + ", length " + Math.Round(c.Value.GetLength(), 4) + ")", MaxItemChars);
        }
        var g = goo as IGH_Goo;
        var text = g?.ToString() ?? goo.ToString();
        return Cap((g != null && !string.IsNullOrEmpty(g.TypeName) && !text.StartsWith(g.TypeName, StringComparison.Ordinal) ? g.TypeName + ": " : "") + text, MaxItemChars);
      }
      catch (Exception ex) { return "(unreadable: " + Cap(ex.Message, 80) + ")"; }
    }

    // ---- gh_trace -------------------------------------------------------------------------------------------------

    private static ToolResult Trace(GH_Document doc, AgentIdRegistry ids, JsonObject args)
    {
      if (!ReachArgs.TryTrace(args, out var req, out var err)) return err;
      var start = Obj(doc, ids, req.Id);
      if (start == null) return Refuse("Component " + req.Id + " is not on the canvas. Read the document again for current ids.", ToolErrors.UnknownId);

      var seen = new HashSet<Guid> { start.InstanceGuid };
      var frontier = new List<IGH_DocumentObject> { start };
      var found = new JsonArray();
      JsonObject firstError = null, firstWarning = null;
      var cut = false;
      for (var depth = 1; frontier.Count > 0; depth++)
      {
        var next = new List<IGH_DocumentObject>();
        foreach (var o in frontier)
          foreach (var n in req.Upstream ? Feeders(o) : Reached(o))
          {
            if (!seen.Add(n.InstanceGuid)) continue;
            if (depth > req.Depth) { cut = true; continue; }
            next.Add(n);
            var row = new JsonObject { ["id"] = ids.Issue(n.InstanceGuid), ["type"] = n.Name ?? "", ["distance"] = depth };
            if (!string.IsNullOrWhiteSpace(n.NickName) && !string.Equals(n.NickName, n.Name, StringComparison.Ordinal)) row["nickname"] = n.NickName;
            if (n is IGH_ActiveObject a)
            {
              var e = a.RuntimeMessages(GH_RuntimeMessageLevel.Error);
              var w = a.RuntimeMessages(GH_RuntimeMessageLevel.Warning);
              if (e != null && e.Count > 0) { row["errors"] = new JsonArray(e.Take(3).Select(x => (JsonNode)Cap(x, 200)).ToArray()); firstError = firstError ?? row; }
              if (w != null && w.Count > 0) { row["warnings"] = new JsonArray(w.Take(3).Select(x => (JsonNode)Cap(x, 200)).ToArray()); firstWarning = firstWarning ?? row; }
              if (a.Locked) row["disabled"] = true;
            }
            found.Add(row);
          }
        frontier = next;
      }

      var result = new JsonObject
      {
        ["from"] = Label(start, ids),
        ["direction"] = req.Upstream ? "upstream" : "downstream",
        ["count"] = found.Count,
        ["objects"] = found,
      };
      if (req.Upstream)
      {
        var fault = firstError ?? firstWarning;
        result["firstFault"] = fault == null ? null : (JsonNode)new JsonObject
        {
          ["id"] = fault["id"]!.GetValue<int>(),
          ["type"] = fault["type"]!.GetValue<string>(),
          ["level"] = firstError != null ? "error" : "warning",
          ["distance"] = fault["distance"]!.GetValue<int>(),
        };
      }
      if (cut) result["cut"] = "Stopped at depth " + req.Depth + "; more lies beyond. Ask with a larger \"depth\" or start from a listed id.";
      return ToolResult.Success(result);
    }

    private static IEnumerable<IGH_DocumentObject> Feeders(IGH_DocumentObject o) =>
      InputsOf(o).SelectMany(p => p.Sources).Select(s => s.Attributes?.GetTopLevel?.DocObject).Where(x => x != null);

    private static IEnumerable<IGH_DocumentObject> Reached(IGH_DocumentObject o) =>
      OutputsOf(o).SelectMany(p => p.Recipients).Select(r => r.Attributes?.GetTopLevel?.DocObject).Where(x => x != null);

    private static IEnumerable<IGH_Param> OutputsOf(IGH_DocumentObject o)
    {
      if (o is IGH_Component c) return c.Params.Output;
      if (o is IGH_Param p) return new[] { p };
      return Enumerable.Empty<IGH_Param>();
    }

    // ---- gh_set_properties --------------------------------------------------------------------------------------

    private static void SetProperties(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!ReachArgs.TryProperties(args, out var settings, out var err)) { finish(err); return; }
      Change(doc, "set " + settings.Count + " propert" + (settings.Count == 1 ? "y" : "ies"), (d, actions) =>
      {
        var plan = new List<(PropertySetting s, IGH_DocumentObject obj, IGH_Param port)>();
        foreach (var (s, i) in settings.Select((s, i) => (s, i)))
        {
          var obj = Obj(d, ids, s.Id);
          if (obj == null) return Refuse("settings[" + i + "]: component " + s.Id + " is not on the canvas.", ToolErrors.UnknownId);
          IGH_Param port = null;
          if (s.Port != null)
          {
            port = s.Side == "input" ? Input(obj, s.Port, out var e)
                 : s.Side == "output" ? Output(obj, s.Port, out e)
                 : PortEither(obj, s.Port, out e);
            if (port == null) return Refuse("settings[" + i + "]: " + e);
            if (s.Side == null && obj is IGH_Component && !s.Port.PortIndex.HasValue
                && Input(obj, s.Port, out _) != null && Output(obj, s.Port, out _) != null)
              return Refuse("settings[" + i + "]: \"" + s.Port.PortName + "\" names both an input and an output of " + Label(obj, ids) +
                            "; say which with \"side\": \"input\" or \"output\".");
          }
          else if (s.PortOnly)
          {
            if (obj is IGH_Param p) port = p;
            else return Refuse("settings[" + i + "]: mapping, simplify and reverse belong to a port; a " + obj.Name + " needs \"port\" to say which.");
          }
          if (s.Enabled.HasValue && !(obj is IGH_ActiveObject)) return Refuse("settings[" + i + "]: a " + obj.Name + " cannot be enabled or disabled.");
          if (s.Preview.HasValue && !(obj is IGH_PreviewObject)) return Refuse("settings[" + i + "]: a " + obj.Name + " has no preview.");
          plan.Add((s, obj, port));
        }

        var snapshotted = new HashSet<Guid>();
        var done = new List<string>();
        foreach (var (s, obj, port) in plan)
        {
          if (snapshotted.Add(obj.InstanceGuid)) actions.Add(new GH_GenericObjectAction(obj));
          var what = new List<string>();
          var target = s.Port != null ? port : null;
          if (s.Nickname != null) { if (target != null) target.NickName = s.Nickname; else obj.NickName = s.Nickname; what.Add("nickname \"" + s.Nickname + "\""); }
          if (s.Mapping.HasValue)
          {
            port.DataMapping = s.Mapping.Value == DataMapping.Flatten ? GH_DataMapping.Flatten
                             : s.Mapping.Value == DataMapping.Graft ? GH_DataMapping.Graft : GH_DataMapping.None;
            what.Add(s.Mapping.Value.ToString().ToLowerInvariant());
          }
          if (s.Simplify.HasValue) { port.Simplify = s.Simplify.Value; what.Add(s.Simplify.Value ? "simplify" : "no simplify"); }
          if (s.Reverse.HasValue) { port.Reverse = s.Reverse.Value; what.Add(s.Reverse.Value ? "reverse" : "no reverse"); }
          if (s.Enabled.HasValue) { ((IGH_ActiveObject)obj).Locked = !s.Enabled.Value; what.Add(s.Enabled.Value ? "enabled" : "disabled"); }
          if (s.Preview.HasValue) { ((IGH_PreviewObject)obj).Hidden = !s.Preview.Value; what.Add(s.Preview.Value ? "preview on" : "preview off"); }
          try { obj.Attributes?.ExpireLayout(); } catch { }
          // Brief GH: an input's mapping, simplify and reverse act when the PORT collects its data, and expiring the component leaves its
          // inputs' collected data as it was, so a graft set here did not recompute (ten-task run, task 6). Expire the port too.
          if (port != null && (s.Mapping.HasValue || s.Simplify.HasValue || s.Reverse.HasValue)) { try { port.ExpireSolution(false); } catch { } }
          try { (obj as IGH_ActiveObject)?.ExpireSolution(false); } catch { }
          done.Add(Label(obj, ids) + (target != null ? (obj is IGH_Component oc && oc.Params.Output.Contains(target) ? " output " : obj is IGH_Component ? " input " : ".") + (string.IsNullOrWhiteSpace(target.NickName) ? target.Name : target.NickName) : "") + ": " + string.Join(", ", what));
        }
        return ToolResult.Success(new JsonObject
        {
          ["set"] = new JsonArray(done.Select(x => (JsonNode)x).ToArray()),
          ["summary"] = "Changed " + done.Count + " object" + (done.Count == 1 ? "" : "s") + " or port" + (done.Count == 1 ? "" : "s") + ". The definition re-solves after this call.",
        });
      }, finish);
    }

    /// <summary>
    /// Put <paramref name="fresh"/> where <paramref name="old"/> is and move its wires: each input's sources and each output's
    /// recipients go to the fresh port with the same name, else nickname, else position when the counts match
    /// (<see cref="ReachArgs.MatchPort"/>). Every undo action goes on <paramref name="actions"/>, so the caller's one record restores
    /// the old object with every wire. Returns how many wires moved and which ports had no match.
    /// </summary>
    private static (int moved, List<string> dropped) Swap(GH_Document d, AgentIdRegistry ids, IGH_DocumentObject old, IGH_DocumentObject fresh,
                                                          bool keepNickname, List<IGH_UndoAction> actions)
    {
        var oldIn = InputsOf(old).ToList();
        var oldOut = OutputsOf(old).ToList();
        var newIn = InputsOf(fresh).ToList();
        var newOut = OutputsOf(fresh).ToList();
        var dropped = new List<string>();
        var moved = 0;

        // Every input elsewhere that the old object feeds is snapshotted before its wires move, so one Ctrl-Z restores them.
        var recipients = oldOut.SelectMany(p => p.Recipients).Distinct().ToList();
        foreach (var r in recipients) actions.Add(new GH_WireAction(r));

        try { fresh.Attributes.Pivot = old.Attributes.Pivot; fresh.Attributes.ExpireLayout(); } catch { }
        if (keepNickname && !string.Equals(old.NickName, old.Name, StringComparison.Ordinal)) { try { fresh.NickName = old.NickName; } catch { } }
        d.AddObject(fresh, false, d.Objects.Count);

        var newInNames = newIn.Select(p => (p.Name, p.NickName)).ToList();
        for (var i = 0; i < oldIn.Count; i++)
        {
          if (oldIn[i].SourceCount == 0) continue;
          var j = ReachArgs.MatchPort(newInNames, oldIn[i].Name, oldIn[i].NickName, i, oldIn.Count);
          if (j < 0) { dropped.Add("input \"" + oldIn[i].NickName + "\" (" + oldIn[i].SourceCount + " wire" + (oldIn[i].SourceCount == 1 ? "" : "s") + ")"); continue; }
          foreach (var s in oldIn[i].Sources.ToList()) { newIn[j].AddSource(s); moved++; }
        }
        var newOutNames = newOut.Select(p => (p.Name, p.NickName)).ToList();
        for (var i = 0; i < oldOut.Count; i++)
        {
          var targets = oldOut[i].Recipients.ToList();
          if (targets.Count == 0) continue;
          var j = ReachArgs.MatchPort(newOutNames, oldOut[i].Name, oldOut[i].NickName, i, oldOut.Count);
          foreach (var t in targets) t.RemoveSource(oldOut[i]);
          if (j < 0) { dropped.Add("output \"" + oldOut[i].NickName + "\" (" + targets.Count + " wire" + (targets.Count == 1 ? "" : "s") + ")"); continue; }
          foreach (var t in targets) { t.AddSource(newOut[j]); moved++; }
        }

        actions.Add(new GH_AddObjectAction(fresh));
        actions.Add(new GH_RemoveObjectAction(old));
        d.RemoveObject(old, false);
        ids.Retire(ids.Issue(old.InstanceGuid));
        foreach (var r in recipients) { try { r.ExpireSolution(false); } catch { } }
        try { (fresh as IGH_ActiveObject)?.ExpireSolution(false); } catch { }

        return (moved, dropped);
    }

    // ---- gh_edit_script with ports (part B) -----------------------------------------------------------------------

    /// <summary>
    /// A script's inputs or outputs changed: a fresh script of the same language, shaped by the same path gh_add_script uses (so Rhino
    /// 7's legacy C# and Rhino 8's components both work), takes the old one's place, source and wires; a port that no longer exists
    /// drops its wires and says so. One Ctrl-Z puts the old script back. The id changes, and the answer gives the new one.
    /// </summary>
    private static void ReshapeScript(GH_Document doc, AgentIdRegistry ids, int id, JsonObject args, Action<ToolResult> finish)
    {
      Change(doc, "reshape a script", (d, actions) =>
      {
        if (!(Obj(d, ids, id) is IGH_Component old) || !IsScript(old)) return Refuse("Component " + id + " is not a C# or Python script component on the canvas.", ToolErrors.UnknownId);
        var lang = Dwight.Agent.SourceBound.LanguageOf(old.GetType().FullName);
        if (lang != "csharp" && lang != "python") return Refuse("Component " + id + " is a " + old.Name + "; only C# and Python 3 scripts can be reshaped.");
        var source = StrArg(args, "source");
        if (string.IsNullOrWhiteSpace(source)) source = ScriptSource(old);
        if (string.IsNullOrWhiteSpace(source)) return Refuse("Dwight could not read the script's source; give \"source\" with the new ports.");

        var spec = new JsonObject { ["language"] = lang, ["source"] = source };
        spec["inputs"] = args["inputs"] != null ? args["inputs"].DeepClone()
          : new JsonArray(ScriptPorts(old, true).Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray());
        spec["outputs"] = args["outputs"] != null ? args["outputs"].DeepClone()
          : new JsonArray(ScriptPorts(old, false).Select(n => (JsonNode)n).ToArray());
        if (!DirectArgs.TryScript(spec, out var s, out var err)) return err;

        var fresh = Dwight.Simplify.ScriptComponentShim.TryCreate(s.Language, out var why);
        if (fresh == null) return Refuse(why, ToolErrors.PreconditionRefused);
        var iface = new Dwight.Simplify.ScriptInterface();
        foreach (var (n, access) in s.Inputs) iface.Inputs.Add(new Dwight.Simplify.ScriptParam { Name = n, Variable = n, Access = access });
        foreach (var n in s.Outputs) iface.Outputs.Add(new Dwight.Simplify.ScriptParam { Name = n, Variable = n, Access = Dwight.Simplify.ScriptAccess.Item });
        if (!Dwight.Simplify.ScriptComponentShim.Shape(fresh, iface, s.Language, s.Source, out why)) return Refuse(why, ToolErrors.PreconditionRefused);
        try { fresh.CreateAttributes(); } catch { }

        var oldLabel = Label(old, ids);
        var (moved, dropped) = Swap(d, ids, old, fresh, true, actions);
        var result = new JsonObject
        {
          ["reshaped"] = oldLabel,
          ["script"] = Describe(fresh, ids, false),
          ["wiresMoved"] = moved,
          ["summary"] = "Reshaped " + oldLabel + " as " + Label(fresh, ids) + " (new id); " + moved + " wire" + (moved == 1 ? "" : "s") + " kept" +
                        (dropped.Count > 0 ? ", " + dropped.Count + " port" + (dropped.Count == 1 ? "" : "s") + " gone with their wires" : "") +
                        ". Call gh_solve to see whether it runs.",
        };
        if (dropped.Count > 0) result["dropped"] = new JsonArray(dropped.Select(x => (JsonNode)x).ToArray());
        return ToolResult.Success(result);
      }, finish);
    }

    /// <summary>A script's own variable ports by name, without Rhino 7's "out" print output.</summary>
    private static IEnumerable<string> ScriptPorts(IGH_Component c, bool inputs) =>
      (inputs ? c.Params.Input : c.Params.Output)
        .Where(p => inputs || Dwight.Simplify.ScriptComponentShim.IsScriptPort(c, p))
        .Select(p => p.NickName)
        .Where(n => DirectArgs.IsIdentifier(n) && !string.Equals(n, "out", StringComparison.OrdinalIgnoreCase));

    /// <summary>A port named on either side: inputs first, then outputs. A name both sides have (Series' "S" is its Start input and its output) is refused by the caller unless "side" says which.</summary>
    private static IGH_Param PortEither(IGH_DocumentObject o, PortRef r, out string error)
    {
      var p = Input(o, r, out error);
      if (p != null) return p;
      var first = error;
      p = Output(o, r, out var e2);
      if (p != null) { error = null; return p; }
      error = r.PortIndex.HasValue ? first + " (inputs are counted first)" : first;
      return null;
    }

    // ---- gh_replace -----------------------------------------------------------------------------------------------

    private static void Replace(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!ReachArgs.TryReplace(args, out var req, out var err)) { finish(err); return; }
      Change(doc, "replace " + req.Id + " with " + req.Type, (d, actions) =>
      {
        var old = Obj(d, ids, req.Id);
        if (old == null) return Refuse("Component " + req.Id + " is not on the canvas.", ToolErrors.UnknownId);
        if (!(old is IGH_Component) && !(old is IGH_Param)) return Refuse("A " + old.Name + " has no ports to carry over; delete it and add the new one.");
        var fresh = Create(req.Type, out var why);
        if (fresh == null) return Refuse(why, ToolErrors.UnknownComponentType);
        if (!(fresh is IGH_Component) && !(fresh is IGH_Param)) return Refuse("\"" + req.Type + "\" has no ports, so it cannot take the wires.");
        try { fresh.CreateAttributes(); } catch { }

        var oldLabel = Label(old, ids);
        var (moved, dropped) = Swap(d, ids, old, fresh, req.KeepNickname, actions);

        var result = new JsonObject
        {
          ["replaced"] = oldLabel,
          ["with"] = Describe(fresh, ids, false),
          ["wiresMoved"] = moved,
          ["summary"] = "Replaced " + oldLabel + " with " + Label(fresh, ids) + "; " + moved + " wire" + (moved == 1 ? "" : "s") + " moved" +
                        (dropped.Count > 0 ? ", " + dropped.Count + " port" + (dropped.Count == 1 ? "" : "s") + " had no match" : "") + ".",
        };
        if (dropped.Count > 0) result["dropped"] = new JsonArray(dropped.Select(x => (JsonNode)x).ToArray());
        return ToolResult.Success(result);
      }, finish);
    }
  }
}
