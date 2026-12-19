using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using GH_IO.Serialization;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;
using Grasshopper.Kernel.Undo;
using Grasshopper.Kernel.Undo.Actions;
using Dwight.Agent;
using Dwight.Simplify;

namespace Dwight.Direct
{
  /// <summary>
  /// v1.1 step 4 (Brief GE): checkpoints and Compare (the v1.1 version-control part), and the two test tools.
  ///
  /// <c>dw_checkpoint</c> keeps the whole definition (Grasshopper's own archive, as XML) and a signature of every object and output, for
  /// this Rhino session. <c>dw_rollback</c> puts the definition back to a checkpoint as ONE Ctrl-Z, after keeping a checkpoint of the
  /// state it leaves, so a rollback is itself reversible two ways. <c>dw_compare</c> reports the difference between two checkpoints, or
  /// a checkpoint and now: objects added, removed, changed, moved, and outputs whose data changed (CompareCore).
  ///
  /// <c>gh_test</c> sets inputs, solves, checks (gh_verify's expectations), and puts the inputs back, leaving no undo record.
  /// <c>gh_sweep</c> walks one slider through a range, checks at every step, and puts the slider back.
  /// </summary>
  internal static partial class GhDirect
  {
    private sealed class Checkpoint
    {
      public CompareCore.Moment Moment;
      public string Xml;
      public int Objects;
    }

    private static readonly Dictionary<Guid, List<Checkpoint>> Checkpoints = new Dictionary<Guid, List<Checkpoint>>();

    private static List<Checkpoint> CheckpointsOf(GH_Document doc)
    {
      lock (Checkpoints)
      {
        if (!Checkpoints.TryGetValue(doc.DocumentID, out var l)) Checkpoints[doc.DocumentID] = l = new List<Checkpoint>();
        return l;
      }
    }

    private static Checkpoint FindCheckpoint(GH_Document doc, string name)
    {
      var list = CheckpointsOf(doc);
      lock (list)
      {
        if (string.IsNullOrWhiteSpace(name)) return list.LastOrDefault();
        return list.LastOrDefault(c => string.Equals(c.Moment.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
      }
    }

    // ---- the moment: signatures of every object and output -----------------------------------------------------------

    private static CompareCore.Moment Capture(GH_Document d, AgentIdRegistry ids, string name)
    {
      var m = new CompareCore.Moment { Name = name, Time = DateTime.Now };
      foreach (var o in d.Objects.ToList())
      {
        try
        {
          string xml = "";
          try
          {
            var chunk = new GH_LooseChunk("Object");
            if (o is GH_IO.GH_ISerializable ser) { ser.Write(chunk); xml = chunk.Serialize_Xml(); }
          }
          catch { xml = o.ComponentGuid + "|" + o.NickName; }
          var pivot = o.Attributes?.Pivot ?? new System.Drawing.PointF();
          m.Objects.Add(new CompareCore.ObjectSig
          {
            Id = o.InstanceGuid, Label = Label(o, ids), Hash = CompareCore.Hash(CompareCore.WithoutAttributes(xml)), X = pivot.X, Y = pivot.Y,
          });

          IEnumerable<IGH_Param> outs = o is IGH_Component c ? c.Params.Output : o is IGH_Param p ? new[] { p } : Enumerable.Empty<IGH_Param>();
          var k = 0;
          foreach (var port in outs)
          {
            m.Outputs.Add(OutputSignature(o, port, k, ids));
            k++;
          }
        }
        catch { }
      }
      return m;
    }

    private static CompareCore.OutputSig OutputSignature(IGH_DocumentObject owner, IGH_Param p, int index, AgentIdRegistry ids)
    {
      var parts = new List<string>();
      var types = new SortedSet<string>(StringComparer.Ordinal);
      double? min = null, max = null;
      var data = p.VolatileData;
      var seen = 0;
      foreach (var path in data.Paths)
      {
        parts.Add(path.ToString());
        foreach (var item in data.get_Branch(path))
        {
          if (seen++ >= DirectToolCatalog.MaxSignatureItems) break;
          if (item is IGH_Goo g)
          {
            types.Add(g.TypeName);
            parts.Add(g.ToString());
            double? n = g is GH_Number gn ? gn.Value : g is GH_Integer gi ? gi.Value : (double?)null;
            if (n.HasValue) { min = min.HasValue ? Math.Min(min.Value, n.Value) : n; max = max.HasValue ? Math.Max(max.Value, n.Value) : n; }
          }
          else parts.Add(item?.ToString() ?? "null");
        }
      }
      var errors = 0;
      try { if (owner is IGH_ActiveObject a) errors = a.RuntimeMessages(GH_RuntimeMessageLevel.Error).Count; } catch { }
      var portName = string.IsNullOrWhiteSpace(p.NickName) ? p.Name : p.NickName;
      return new CompareCore.OutputSig
      {
        Key = owner.InstanceGuid + ":" + index,
        Label = Label(owner, ids) + (owner is IGH_Component ? "." + portName : ""),
        Count = data.DataCount,
        Branches = data.PathCount,
        Types = string.Join(", ", types),
        Min = min, Max = max,
        Hash = CompareCore.Hash(parts),
        Errors = errors,
      };
    }

    private static string ArchiveXml(GH_Document d)
    {
      var archive = new GH_Archive();
      archive.CreateNewRoot(true);
      if (!archive.AppendObject(d, "Definition")) throw new InvalidOperationException("Grasshopper could not write the definition.");
      return archive.Serialize_Xml();
    }

    private static Checkpoint Keep(GH_Document d, AgentIdRegistry ids, string name)
    {
      var cp = new Checkpoint { Moment = Capture(d, ids, name), Xml = ArchiveXml(d), Objects = d.ObjectCount };
      var list = CheckpointsOf(d);
      lock (list)
      {
        list.Add(cp);
        while (list.Count > DirectToolCatalog.MaxCheckpoints) list.RemoveAt(0);
      }
      return cp;
    }

    private static JsonArray ListCheckpoints(GH_Document d)
    {
      var list = CheckpointsOf(d);
      lock (list)
        return new JsonArray(list.Select(c => (JsonNode)new JsonObject
        {
          ["name"] = c.Moment.Name, ["time"] = c.Moment.Time.ToString("HH:mm:ss"), ["objects"] = c.Objects,
        }).ToArray());
    }

    // =============================================================================================================
    // dw_checkpoint
    // =============================================================================================================

    private static void MakeCheckpoint(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (args["list"] is JsonValue lv && lv.TryGetValue<bool>(out var listOnly) && listOnly)
      { finish(ToolResult.Success(new JsonObject { ["checkpoints"] = ListCheckpoints(doc) })); return; }
      var name = StrArg(args, "name");
      if (string.IsNullOrWhiteSpace(name)) name = "checkpoint " + (CheckpointsOf(doc).Count + 1);
      try
      {
        var cp = Keep(doc, ids, name.Trim());
        finish(ToolResult.Success(new JsonObject
        {
          ["name"] = cp.Moment.Name,
          ["objects"] = cp.Objects,
          ["outputs"] = cp.Moment.Outputs.Count,
          ["summary"] = "Kept \"" + cp.Moment.Name + "\": the whole definition and what every output holds now. dw_rollback returns to it; " +
                        "dw_compare shows what changed since. Checkpoints last for this Rhino session.",
          ["checkpoints"] = ListCheckpoints(doc),
        }));
      }
      catch (Exception ex) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "The checkpoint could not be kept (" + ex.Message + ").")); }
    }

    // =============================================================================================================
    // dw_rollback
    // =============================================================================================================

    private static void Rollback(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var name = StrArg(args, "name");
      var cp = FindCheckpoint(doc, name);
      if (cp == null) { finish(Refuse(string.IsNullOrWhiteSpace(name) ? "There is no checkpoint yet. Call dw_checkpoint first." : "No checkpoint named \"" + name + "\". Call dw_checkpoint with list: true.")); return; }

      // Read the checkpoint into a document of its own before the canvas is touched.
      GH_Document restored;
      try
      {
        var archive = new GH_Archive();
        if (!archive.Deserialize_Xml(cp.Xml)) throw new InvalidOperationException("the archive did not read");
        restored = new GH_Document();
        if (!archive.ExtractObject(restored, "Definition")) throw new InvalidOperationException("the definition did not read");
      }
      catch (Exception ex) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "The checkpoint could not be read (" + ex.Message + "). Nothing was changed.")); return; }

      string safety;
      try { safety = Keep(doc, ids, "before rollback to " + cp.Moment.Name).Moment.Name; }
      catch (Exception ex) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "Dwight could not keep the current state first (" + ex.Message + "), so it did not roll back.")); return; }

      Change(doc, "roll back to " + cp.Moment.Name, (d, actions) =>
      {
        foreach (var o in d.Objects.ToList())
        {
          actions.Add(new GH_RemoveObjectAction(o));
          d.RemoveObject(o, false);
        }
        var incoming = restored.Objects.ToList();
        d.MergeDocument(restored, true, true);
        foreach (var o in incoming) actions.Add(new GH_AddObjectAction(o));
        foreach (var o in incoming) { try { ids.Issue(o.InstanceGuid); } catch { } }
        foreach (var o in incoming.OfType<IGH_ActiveObject>()) { try { o.ExpireSolution(false); } catch { } }
        return ToolResult.Success(new JsonObject
        {
          ["restored"] = cp.Moment.Name,
          ["objects"] = incoming.Count,
          ["kept"] = safety,
          ["summary"] = "Put the definition back to \"" + cp.Moment.Name + "\" (" + incoming.Count + " objects). One Ctrl-Z undoes it, and the state it " +
                        "replaced is kept as \"" + safety + "\". Ids of objects that existed then are the same again. Call gh_verify to check.",
        });
      }, finish);
    }

    // =============================================================================================================
    // dw_compare
    // =============================================================================================================

    private static void Compare(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var fromName = StrArg(args, "from");
      var toName = StrArg(args, "to");
      var from = FindCheckpoint(doc, fromName);
      if (from == null) { finish(Refuse(string.IsNullOrWhiteSpace(fromName) ? "There is no checkpoint yet. Call dw_checkpoint first." : "No checkpoint named \"" + fromName + "\".")); return; }
      CompareCore.Moment to;
      if (string.IsNullOrWhiteSpace(toName) || string.Equals(toName.Trim(), "now", StringComparison.OrdinalIgnoreCase))
        to = Capture(doc, ids, "now");
      else
      {
        var cp = FindCheckpoint(doc, toName);
        if (cp == null) { finish(Refuse("No checkpoint named \"" + toName + "\".")); return; }
        to = cp.Moment;
      }
      var result = new JsonObject
      {
        ["from"] = from.Moment.Name,
        ["to"] = to.Name,
        ["definition"] = CompareCore.DiffObjects(from.Moment, to),
        ["outputs"] = CompareCore.DiffOutputs(from.Moment, to),
      };
      if (to.Name == "now") result["note"] = "\"now\" is the outputs as the last solution left them; call gh_solve first if you changed something since.";
      finish(ToolResult.Success(result));
    }

    // =============================================================================================================
    // gh_test
    // =============================================================================================================

    private static void Test(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TrySettings(args, out var settings, out var err)) { finish(err); return; }
      if (!VerifyCore.TryParse(args, out _, out var verr)) { finish(verr); return; }
      var actions = new List<IGH_UndoAction>();
      List<string> set = null;
      try
      {
        doc.ScheduleSolution(5, d =>
        {
          try
          {
            var refused = ApplySettings(d, ids, settings, actions, out set);
            if (refused != null) { SimplifyApply.Rollback(d, actions); finish(refused); return; }
          }
          catch (Exception ex) { try { SimplifyApply.Rollback(d, actions); } catch { } finish(Refuse("The inputs could not be set (" + ex.Message + "). Nothing was changed.", ToolErrors.PreconditionRefused)); return; }

          // Check with the test's inputs in place, then put every input back, whatever the check found.
          Verify(d, ids, args, verdict =>
          {
            Restore(d, actions, () =>
            {
              var j = (verdict.Result as JsonObject) ?? verdict.Detail ?? new JsonObject();
              j["inputsSet"] = new JsonArray((set ?? new List<string>()).Select(x => (JsonNode)x).ToArray());
              j["restored"] = "The inputs are back as they were; the test left nothing on the undo stack.";
              finish(verdict.Ok ? ToolResult.Success(j) : ToolResult.Fail(verdict.Code ?? ToolErrors.PreconditionRefused, verdict.Message ?? "The check could not run.", j));
            });
          });
        });
      }
      catch (Exception ex) { finish(Refuse("The test could not be scheduled (" + ex.Message + ").", ToolErrors.PreconditionRefused)); }
    }

    /// <summary>Undo the given actions inside a scheduled solution, so the definition solves again with what it had; then continue.</summary>
    private static void Restore(GH_Document doc, List<IGH_UndoAction> actions, Action then)
    {
      try
      {
        doc.ScheduleSolution(5, d =>
        {
          try { SimplifyApply.Rollback(d, actions); } catch { }
          foreach (var o in d.Objects.OfType<IGH_ActiveObject>()) { try { if (o.Phase == GH_SolutionPhase.Blank) o.ExpireSolution(false); } catch { } }
          then();
        });
      }
      catch { then(); }
    }

    // =============================================================================================================
    // gh_sweep
    // =============================================================================================================

    private static void Sweep(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!(args["id"] is JsonValue idv) || !idv.TryGetValue<int>(out var sliderId)) { finish(Refuse("\"id\" must be a Number Slider's id.")); return; }
      if (!(Obj(doc, ids, sliderId) is GH_NumberSlider slider)) { finish(Refuse("Id " + sliderId + " is not a Number Slider on the canvas.", ToolErrors.UnknownId)); return; }
      if (!VerifyCore.TryParse(args, out _, out var verr)) { finish(verr); return; }
      var min = (double)slider.Slider.Minimum;
      var max = (double)slider.Slider.Maximum;
      double from = min, to = max;
      if (args["from"] is JsonValue fv && !fv.TryGetValue(out from)) { finish(Refuse("\"from\" must be a number.")); return; }
      if (args["to"] is JsonValue tv && !tv.TryGetValue(out to)) { finish(Refuse("\"to\" must be a number.")); return; }
      if (from < min || from > max || to < min || to > max)
      { finish(Refuse("The slider runs from " + min + " to " + max + "; \"from\" and \"to\" must be inside it.")); return; }
      var steps = 5;
      if (args["steps"] is JsonValue sv && (!sv.TryGetValue(out steps) || steps < 2 || steps > DirectToolCatalog.MaxSweepSteps))
      { finish(Refuse("\"steps\" must be a whole number from 2 to " + DirectToolCatalog.MaxSweepSteps + ".")); return; }

      var values = CompareCore.SweepValues(from, to, steps);
      var actions = new List<IGH_UndoAction>();
      var rows = new JsonArray();
      var label = Label(slider, ids);
      double? firstFail = null;

      void Step(int i)
      {
        if (i >= values.Count)
        {
          Restore(doc, actions, () =>
          {
            var j = new JsonObject
            {
              ["slider"] = label,
              ["steps"] = rows,
              ["verdict"] = firstFail.HasValue ? "The checks fail from " + firstFail.Value + " (first failing step)." : "Every check passes at every step.",
              ["restored"] = "The slider is back at its value; the sweep left nothing on the undo stack.",
            };
            if (firstFail.HasValue) j["firstFailingValue"] = firstFail.Value;
            finish(ToolResult.Success(j));
          });
          return;
        }
        var value = values[i];
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
          doc.ScheduleSolution(5, d =>
          {
            try
            {
              if (actions.Count == 0) actions.Add(new GH_GenericObjectAction(slider));
              slider.TrySetSliderValue((decimal)value);
              slider.ExpireSolution(false);
            }
            catch (Exception ex)
            {
              Restore(d, actions, () => finish(Refuse("The slider could not be set to " + value + " (" + ex.Message + "). It is back at its value.", ToolErrors.PreconditionRefused)));
              return;
            }
            Verify(d, ids, args, verdict =>
            {
              watch.Stop();
              var actual = (double)slider.Slider.Value;
              var row = new JsonObject { ["value"] = actual, ["seconds"] = Math.Round(watch.Elapsed.TotalSeconds, 2) };
              if (!verdict.Ok) { row["pass"] = false; row["error"] = verdict.Message; }
              else
              {
                var res = verdict.Result as JsonObject;
                var checks = res?["checks"] as JsonArray;
                var failed = checks?.OfType<JsonObject>().Where(c => c["pass"] is JsonValue p && p.TryGetValue<bool>(out var ok) && !ok).ToList() ?? new List<JsonObject>();
                row["pass"] = failed.Count == 0;
                if (failed.Count > 0) row["failures"] = new JsonArray(failed.Select(f => (JsonNode)f.DeepClone()).ToArray());
              }
              if (row["pass"] is JsonValue pv && pv.TryGetValue<bool>(out var passed) && !passed && !firstFail.HasValue) firstFail = actual;
              rows.Add(row);
              Step(i + 1);
            });
          });
        }
        catch (Exception ex) { Restore(doc, actions, () => finish(Refuse("The sweep could not continue (" + ex.Message + ").", ToolErrors.PreconditionRefused))); }
      }
      Step(0);
    }
  }
}
