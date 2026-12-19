using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.Json.Nodes;
using Grasshopper;
using Grasshopper.Kernel;
using Grasshopper.Kernel.Data;
using Grasshopper.Kernel.Parameters;
using Grasshopper.Kernel.Special;
using Grasshopper.Kernel.Types;
using Grasshopper.Kernel.Undo;
using Grasshopper.Kernel.Undo.Actions;
using Dwight.Agent;
using Dwight.Components;
using Dwight.Simplify;

namespace Dwight.Direct
{
  /// <summary>
  /// THE DIRECT TOOLS' APPLIER (ADR-111, Brief FX). Every call arrives on the UI thread (the MCP host marshals it) and
  /// reports exactly once through <c>done</c> with a Dwight envelope. Reads answer at once. A changing call runs inside
  /// <c>ScheduleSolution</c>, resolves everything it names BEFORE it touches anything, collects one undo action per change
  /// and records them as ONE event at the end (one Ctrl-Z); an exception before that puts back what it had done and records
  /// nothing. There is no card, no region, no scope and no prediction check: the verdict is what changed.
  /// </summary>
  internal static partial class GhDirect
  {
    private const int MaxTextChars = 600;
    private const int MaxItemsShown = 8;

    public static void Invoke(string name, string argsJson, GH_Document doc, AgentIdRegistry ids, Action<string> done)
    {
      var reported = false;
      Action<ToolResult> finish = r => { if (reported) return; reported = true; try { done?.Invoke(r.ToJson()); } catch { } };
      if (RhDirect.Handles(name)) { RhDirect.Invoke(name, argsJson, done); return; }
      try
      {
        if (doc == null) { finish(ToolResult.Fail(ToolErrors.NoDocument, "No Grasshopper document is open.")); return; }
        var args = AgentToolCore.ParseArgs(argsJson, out var argError) ?? new JsonObject();
        if (argError != null) { finish(argError); return; }

        switch ((name ?? "").ToLowerInvariant())
        {
          case DirectToolCatalog.ReadDocument: finish(Read(doc, ids, args)); return;
          case DirectToolCatalog.FindComponents: finish(Find(args)); return;
          case DirectToolCatalog.AddComponents: AddComponents(doc, ids, args, finish); return;
          case DirectToolCatalog.Connect: Wire(doc, ids, args, true, finish); return;
          case DirectToolCatalog.Disconnect: Wire(doc, ids, args, false, finish); return;
          case DirectToolCatalog.SetInputs: SetInputs(doc, ids, args, finish); return;
          case DirectToolCatalog.Delete: Delete(doc, ids, args, finish); return;
          case DirectToolCatalog.Move: Move(doc, ids, args, finish); return;
          case DirectToolCatalog.Group: Group(doc, ids, args, finish); return;
          case DirectToolCatalog.Arrange: Arrange(doc, ids, args, finish); return;
          case DirectToolCatalog.AddScript: AddScript(doc, ids, args, finish); return;
          case DirectToolCatalog.EditScript: EditScript(doc, ids, args, finish); return;
          case DirectToolCatalog.Solve: GhSolveCheck.Run(doc, ids, finish, fresh: args["fresh"] is JsonValue fv && fv.TryGetValue<bool>(out var fb) && fb); return;
          case DirectToolCatalog.Verify: Verify(doc, ids, args, finish); return;
          case DirectToolCatalog.Data: finish(Data(doc, ids, args)); return;
          case DirectToolCatalog.Trace: finish(Trace(doc, ids, args)); return;
          case DirectToolCatalog.SetProperties: SetProperties(doc, ids, args, finish); return;
          case DirectToolCatalog.Replace: Replace(doc, ids, args, finish); return;
          case DirectToolCatalog.RunPython: RunPython(doc, ids, args, finish); return;
          case DirectToolCatalog.RunCSharp: RunCSharp(doc, args, finish); return;
          case DirectToolCatalog.RhBake: Bake(doc, ids, args, finish); return;
          case DirectToolCatalog.RhUnbake: Unbake(doc, ids, args, finish); return;
          case DirectToolCatalog.RhReference: Reference(doc, ids, args, finish); return;
          case DirectToolCatalog.Checkpoint: MakeCheckpoint(doc, ids, args, finish); return;
          case DirectToolCatalog.Rollback: Rollback(doc, ids, args, finish); return;
          case DirectToolCatalog.Compare: Compare(doc, ids, args, finish); return;
          case DirectToolCatalog.Test: Test(doc, ids, args, finish); return;
          case DirectToolCatalog.Sweep: Sweep(doc, ids, args, finish); return;
          default: finish(ToolResult.Fail(ToolErrors.UnknownTool, "No direct tool named \"" + name + "\".")); return;
        }
      }
      catch (Exception ex)
      {
        finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool could not complete (" + ex.Message + ")."));
      }
    }

    // =============================================================================================================
    // reads
    // =============================================================================================================

    private static ToolResult Read(GH_Document doc, AgentIdRegistry ids, JsonObject args)
    {
      if (!DirectArgs.TryIds(args, "ids", false, out var only, out var err)) return err;
      if (!ReachArgs.TryRead(args, out var options, out err)) return err;
      var objects = new JsonArray();
      var groups = new JsonArray();
      var total = 0;
      var cut = false;
      var wanted = only.Count > 0 ? new HashSet<int>(only) : null;
      var missing = new List<int>(only);

      foreach (var o in doc.Objects.ToList())
      {
        var id = ids.Issue(o.InstanceGuid);
        if (wanted != null && !wanted.Contains(id)) continue;
        if (options.Selection && !IsSelected(o)) continue;
        missing.Remove(id);
        if (o is GH_Group g)
        {
          groups.Add(new JsonObject
          {
            ["id"] = id,
            ["name"] = g.NickName ?? "",
            ["members"] = new JsonArray((g.ObjectIDs ?? new List<Guid>()).Select(m => (JsonNode)ids.Issue(m)).ToArray()),
          });
          continue;
        }
        total++;
        if (objects.Count >= DirectToolCatalog.MaxReadObjects) { cut = true; continue; }
        objects.Add(Describe(o, ids, !options.Concise));
      }

      var result = new JsonObject
      {
        ["objects"] = objects,
        ["groups"] = groups,
        ["count"] = total,
      };
      if (cut) result["cut"] = "The document holds " + total + " objects; the first " + DirectToolCatalog.MaxReadObjects + " are here. Ask for the rest by \"ids\".";
      if (options.Selection && total == 0 && groups.Count == 0) result["note"] = "Nothing is selected on the canvas.";
      if (missing.Count > 0) result["notOnCanvas"] = new JsonArray(missing.Select(m => (JsonNode)m).ToArray());
      return ToolResult.Success(result);
    }

    private static bool IsSelected(IGH_DocumentObject o)
    {
      try { return o.Attributes != null && o.Attributes.Selected; } catch { return false; }
    }

    private static ToolResult Find(JsonObject args)
    {
      if (!DirectArgs.TryFind(args, out var words, out var limit, out var err)) return err;
      var hits = ComponentWhitelist.All()
        .Select(c => (c, score: DirectArgs.Score(words, c.Name, c.Category, c.SubCategory, c.Description)))
        .Where(t => t.score > 0)
        .OrderByDescending(t => t.score).ThenBy(t => (t.c.Name ?? "").Length).ThenBy(t => t.c.Name, StringComparer.OrdinalIgnoreCase)
        .Take(limit)
        .Select(t => (JsonNode)new JsonObject
        {
          ["name"] = ComponentWhitelist.CanonicalName(t.c),
          ["category"] = t.c.Category ?? "",
          ["subcategory"] = t.c.SubCategory ?? "",
          ["description"] = Cap(t.c.Description, 200),
        }).ToArray();
      return ToolResult.Success(new JsonObject { ["matches"] = new JsonArray(hits), ["count"] = hits.Length });
    }

    /// <summary>
    /// gh_verify (v1.1 step 1): solve through <see cref="GhSolveCheck"/> (scheduled, watchdogged, never a synchronous solve), then
    /// read each named output's data and its component's messages, and judge them with <see cref="VerifyCore"/>. The arguments are
    /// parsed and every id resolved BEFORE the solve, so a bad call costs no solve. Changes nothing.
    /// </summary>
    private static void Verify(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!VerifyCore.TryParse(args, out var checks, out var err)) { finish(err); return; }
      foreach (var c in checks)
      {
        var o = Obj(doc, ids, c.Port.Id.Value);
        if (o == null) { finish(Refuse("Nothing on the canvas has id " + c.Port.Id.Value + ". Read the document again for current ids.", ToolErrors.UnknownId)); return; }
        if (Output(o, c.Port, out var why) == null) { finish(Refuse(why)); return; }
      }

      GhSolveCheck.Run(doc, ids, solved =>
      {
        if (solved == null || !solved.Ok) { finish(solved ?? Refuse("The definition could not be solved.", ToolErrors.PreconditionRefused)); return; }
        try
        {
          var rows = new List<JsonObject>();
          foreach (var c in checks)
          {
            var o = Obj(doc, ids, c.Port.Id.Value);
            var output = o == null ? null : Output(o, c.Port, out _);
            var row = new JsonObject { ["id"] = c.Port.Id.Value };
            if (output == null)
            {
              row["pass"] = false;
              row["failures"] = new JsonArray((JsonNode)"the output is gone: it was removed while the definition solved");
              rows.Add(row);
              continue;
            }
            row["port"] = string.IsNullOrWhiteSpace(output.NickName) ? output.Name : output.NickName;
            var found = Found(output);
            var fails = VerifyCore.Judge(c, found);
            row["pass"] = fails.Count == 0;
            if (fails.Count > 0) row["failures"] = new JsonArray(fails.Select(f => (JsonNode)f).ToArray());
            row["found"] = VerifyCore.FoundJson(found);
            rows.Add(row);
          }
          finish(ToolResult.Success(VerifyCore.Result(rows)));
        }
        catch (Exception ex)
        {
          finish(Refuse("The outputs could not be read after the solve (" + ex.Message + ").", ToolErrors.PreconditionRefused));
        }
      });
    }

    /// <summary>What an output holds after the solve, and its owner's runtime messages.</summary>
    private static VerifyFound Found(IGH_Param output)
    {
      var f = new VerifyFound();
      var data = output.VolatileData;
      f.Branches = data?.PathCount ?? 0;
      if (data != null)
      {
        foreach (var goo in data.AllData(false))
        {
          f.Count++;
          if (goo == null) { f.Nulls++; continue; }
          f.AddType(goo.TypeName);
          if (goo is GH_Number n) f.AddNumber(n.Value);
          else if (goo is GH_Integer i) f.AddNumber(i.Value);
        }
      }
      IGH_ActiveObject owner = null;
      try { owner = output.Attributes?.GetTopLevel?.DocObject as IGH_ActiveObject; } catch { }
      owner = owner ?? output;
      var errors = owner.RuntimeMessages(GH_RuntimeMessageLevel.Error);
      var warnings = owner.RuntimeMessages(GH_RuntimeMessageLevel.Warning);
      if (errors != null) f.Errors.AddRange(errors.Take(5).Select(e => Cap(e, 300)));
      if (warnings != null) f.Warnings.AddRange(warnings.Take(5).Select(e => Cap(e, 300)));
      return f;
    }

    /// <summary>One object as the agent reads it: id, type, nickname, position, ports with their wires and stored data, state, messages.</summary>
    internal static JsonObject Describe(IGH_DocumentObject o, AgentIdRegistry ids, bool full)
    {
      var j = new JsonObject
      {
        ["id"] = ids.Issue(o.InstanceGuid),
        ["type"] = o.Name ?? "",
      };
      if (!string.IsNullOrWhiteSpace(o.NickName) && !string.Equals(o.NickName, o.Name, StringComparison.Ordinal)) j["nickname"] = o.NickName;
      try { var p = o.Attributes.Pivot; j["x"] = Math.Round(p.X, 1); j["y"] = Math.Round(p.Y, 1); } catch { }

      switch (o)
      {
        case GH_NumberSlider s:
          j["kind"] = "slider";
          j["slider"] = new JsonObject
          {
            ["min"] = (double)s.Slider.Minimum, ["max"] = (double)s.Slider.Maximum, ["value"] = (double)s.Slider.Value,
            ["rounding"] = s.Slider.Type.ToString().ToLowerInvariant(),
          };
          break;
        case GH_Panel panel:
          j["kind"] = "panel";
          j["text"] = Cap(panel.UserText, MaxTextChars);
          // Step 2 part A gate: a Panel is a parameter, so what feeds it is its own sources; without them every Panel read as unwired.
          var panelSources = Sources(panel, ids);
          if (panelSources.Count > 0) j["sources"] = panelSources;
          break;
        case GH_BooleanToggle t:
          j["kind"] = "toggle";
          j["toggle"] = t.Value;
          break;
        case IGH_Component c:
          j["kind"] = IsScript(c) ? "script" : "component";
          j["inputs"] = new JsonArray(c.Params.Input.Select((p, i) => (JsonNode)Port(p, i, ids, true, full)).ToArray());
          j["outputs"] = new JsonArray(c.Params.Output.Select((p, i) => (JsonNode)Port(p, i, ids, false, full)).ToArray());
          if (full && IsScript(c)) { var src = ScriptSource(c); if (src != null) j["source"] = Cap(src, 4000); }
          break;
        case IGH_Param p:
          j["kind"] = "param";
          j["paramType"] = p.TypeName ?? "";
          var sources = Sources(p, ids);
          if (sources.Count > 0) j["sources"] = sources;
          var stored = full ? Stored(p) : null;
          if (stored != null) j["stored"] = stored;
          break;
        default:
          j["kind"] = "other";
          break;
      }

      if (o is IGH_ActiveObject a)
      {
        var errors = a.RuntimeMessages(GH_RuntimeMessageLevel.Error);
        var warnings = a.RuntimeMessages(GH_RuntimeMessageLevel.Warning);
        if (errors != null && errors.Count > 0) j["errors"] = new JsonArray(errors.Take(5).Select(e => (JsonNode)Cap(e, 300)).ToArray());
        if (warnings != null && warnings.Count > 0) j["warnings"] = new JsonArray(warnings.Take(5).Select(e => (JsonNode)Cap(e, 300)).ToArray());
        if (a.Locked) j["disabled"] = true;
      }
      return j;
    }

    private static JsonObject Port(IGH_Param p, int index, AgentIdRegistry ids, bool input, bool full)
    {
      var j = new JsonObject { ["index"] = index, ["name"] = p.Name ?? "" };
      if (!string.IsNullOrWhiteSpace(p.NickName) && !string.Equals(p.NickName, p.Name, StringComparison.Ordinal)) j["nickname"] = p.NickName;
      j["type"] = p.TypeName ?? "";
      if (p.Access != GH_ParamAccess.item) j["access"] = p.Access.ToString();
      if (input)
      {
        var sources = Sources(p, ids);
        if (sources.Count > 0) j["sources"] = sources;
        else if (full) { var stored = Stored(p); if (stored != null) j["stored"] = stored; }
        if (p.Optional) j["optional"] = true;
      }
      else if (full)
      {
        try { j["items"] = p.VolatileData?.DataCount ?? 0; } catch { }
      }
      return j;
    }

    private static JsonArray Sources(IGH_Param p, AgentIdRegistry ids)
    {
      var a = new JsonArray();
      foreach (var s in p.Sources)
      {
        var top = s.Attributes?.GetTopLevel?.DocObject;
        if (top == null) continue;
        var j = new JsonObject { ["id"] = ids.Issue(top.InstanceGuid) };
        if (top is IGH_Component c)
        {
          var i = c.Params.Output.IndexOf(s);
          j["port"] = string.IsNullOrWhiteSpace(s.NickName) ? (JsonNode)i : s.NickName;
        }
        a.Add(j);
      }
      return a;
    }

    /// <summary>A parameter's stored (persistent) data as text, a few items, or null when it holds none.</summary>
    private static JsonNode Stored(IGH_Param p)
    {
      try
      {
        if (!(p.GetType().GetProperty("PersistentData")?.GetValue(p) is IGH_Structure data) || data.DataCount == 0) return null;
        var items = data.AllData(true).Take(MaxItemsShown).Select(g => (JsonNode)Cap(g?.ToString(), 120)).ToArray();
        var j = new JsonArray(items);
        if (data.DataCount > MaxItemsShown) j.Add("... " + data.DataCount + " items in all");
        return j;
      }
      catch { return null; }
    }

    /// <summary>A script component Dwight can drive: Rhino 8's (SetSource) or Rhino 7's C# Script (port phase 1).</summary>
    private static bool IsScript(IGH_Component c) =>
      c is IGH_VariableParameterComponent &&
      (c.GetType().GetMethod("SetSource", new[] { typeof(string) }) != null || Dwight.Simplify.ScriptComponentShim.IsLegacy(c));

    /// <summary>The source as Dwight's reader gives it, so Rhino 7's three texts read as one (ScriptSourceReflect).</summary>
    private static string ScriptSource(IGH_Component c) =>
      Dwight.Data.ScriptSourceReflect.TryRead(c, out var s) ? s : null;

    private static string StrArg(JsonObject args, string key) =>
      args?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string Cap(string s, int n) =>
      s == null ? "" : s.Length <= n ? s : s.Substring(0, n) + "...";

    // =============================================================================================================
    // resolution, before anything is touched
    // =============================================================================================================

    private static IGH_DocumentObject Obj(GH_Document d, AgentIdRegistry ids, int id)
    {
      if (!ids.TryGetGuid(id, out var g)) return null;
      try { return d.FindObject(g, false); } catch { return null; }
    }

    /// <summary>The output a wire leaves from. A standalone parameter is its own output.</summary>
    private static IGH_Param Output(IGH_DocumentObject o, PortRef r, out string error)
    {
      error = null;
      if (o is IGH_Param p)
      {
        if (r.HasPort && !(r.PortIndex == 0) && !Matches(p, r.PortName)) { error = r.Describe() + ": a " + o.Name + " has one output, \"" + p.NickName + "\"."; return null; }
        return p;
      }
      if (o is IGH_Component c) return Pick(c.Params.Output, r, "output", c, out error);
      error = r.Describe() + " is a " + o.Name + ", which has no outputs.";
      return null;
    }

    /// <summary>The input a wire goes into. A standalone parameter is its own input.</summary>
    private static IGH_Param Input(IGH_DocumentObject o, PortRef r, out string error)
    {
      error = null;
      if (o is IGH_Param p)
      {
        if (r.HasPort && !(r.PortIndex == 0) && !Matches(p, r.PortName)) { error = r.Describe() + ": a " + o.Name + " has one input, \"" + p.NickName + "\"."; return null; }
        return p;
      }
      if (o is IGH_Component c) return Pick(c.Params.Input, r, "input", c, out error);
      error = r.Describe() + " is a " + o.Name + ", which has no inputs.";
      return null;
    }

    private static IGH_Param Pick(List<IGH_Param> ports, PortRef r, string side, IGH_Component c, out string error)
    {
      error = null;
      if (!r.HasPort)
      {
        if (ports.Count == 1) return ports[0];
        error = r.Describe() + " (" + c.Name + ") has " + ports.Count + " " + side + "s; name one: " + Names(ports) + ".";
        return null;
      }
      if (r.PortIndex.HasValue)
      {
        if (r.PortIndex.Value < ports.Count) return ports[r.PortIndex.Value];
        error = r.Describe() + ": " + c.Name + " has " + ports.Count + " " + side + "s (" + Names(ports) + ").";
        return null;
      }
      var byNick = ports.Where(p => string.Equals(p.NickName, r.PortName, StringComparison.OrdinalIgnoreCase)).ToList();
      if (byNick.Count == 1) return byNick[0];
      var byName = ports.Where(p => string.Equals(p.Name, r.PortName, StringComparison.OrdinalIgnoreCase)).ToList();
      if (byName.Count == 1) return byName[0];
      // Showreel finding (18 Dec): gh_find_components shows a port as "Points (P)", and the agent wired with that label.
      if (DirectArgs.TryPortLabel(r.PortName, out var labelName, out var labelNick))
      {
        var byLabel = ports.Where(p => string.Equals(p.NickName, labelNick, StringComparison.OrdinalIgnoreCase) &&
                                       string.Equals(p.Name, labelName, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byLabel.Count == 1) return byLabel[0];
      }
      error = r.Describe() + ": " + c.Name + " has no single " + side + " called \"" + r.PortName + "\"; its " + side + "s are " + Names(ports) + ".";
      return null;
    }

    private static bool Matches(IGH_Param p, string name) =>
      name != null && (string.Equals(p.NickName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase) ||
                       (DirectArgs.TryPortLabel(name, out var n, out var k) && string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase) && string.Equals(p.NickName, k, StringComparison.OrdinalIgnoreCase)));

    private static string Names(List<IGH_Param> ports) =>
      string.Join(", ", ports.Select((p, i) => i + " \"" + (string.IsNullOrWhiteSpace(p.NickName) ? p.Name : p.NickName) + "\""));

    private static IGH_DocumentObject Create(string type, out string error)
    {
      error = null;
      var res = ComponentWhitelist.Resolve(type, out var info, out var forms);
      if (res == NameResolution.Ambiguous)
      { error = "\"" + type + "\" is the name of several installed components; use one of: " + string.Join("; ", forms) + "."; return null; }
      if (res != NameResolution.Found || info == null)
      {
        var near = ComponentWhitelist.Nearest(type, 5);
        error = "\"" + type + "\" is not an installed component" + (near.Count > 0 ? "; the nearest are " + string.Join(", ", near) : "") + ". gh_find_components searches what is installed.";
        return null;
      }
      try
      {
        var obj = Instances.ComponentServer.EmitObjectProxy(info.ComponentGuid)?.CreateInstance();
        if (obj == null) error = "Grasshopper could not create \"" + type + "\".";
        return obj;
      }
      catch (Exception ex) { error = "Grasshopper could not create \"" + type + "\" (" + ex.Message + ")."; return null; }
    }

    // =============================================================================================================
    // the one shape every changing call has
    // =============================================================================================================

    /// <summary>
    /// Run <paramref name="body"/> inside a scheduled solution with one list of undo actions. The body returns the result
    /// and may refuse with an error BEFORE it changes anything. On success the actions become ONE undo event named
    /// <paramref name="undoName"/>; on an exception they are undone in reverse and nothing is recorded.
    /// </summary>
    private static void Change(GH_Document doc, string undoName, Func<GH_Document, List<IGH_UndoAction>, ToolResult> body, Action<ToolResult> finish)
    {
      try
      {
        doc.ScheduleSolution(5, d =>
        {
          var actions = new List<IGH_UndoAction>();
          try
          {
            var result = body(d, actions);
            if (result != null && result.Ok && actions.Count > 0)
            {
              // Brief AP: the record's id goes to the change log, so History and the Timeline can name it.
              var recordName = "Dwight agent: " + undoName;
              try { Dwight.Session.ChangeLog.NoteChat(d, d.UndoUtil.RecordEvent(recordName, actions), recordName, Summary(result)); } catch { }
              // Measured by the Reorganise gate (13 Dec 2026, Rhino 8): IsModified stayed false after a gh_ change, so closing could
              // skip the save prompt. Recording the undo event does not raise the flag; Dwight raises it.
              try { d.Modified(); } catch { }
            }
            else if (result != null && !result.Ok && actions.Count > 0)
            {
              SimplifyApply.Rollback(d, actions);
            }
            try { Instances.RedrawCanvas(); } catch { }
            finish(result ?? ToolResult.Fail(ToolErrors.PreconditionRefused, "The tool returned nothing."));
          }
          catch (Exception ex)
          {
            try { SimplifyApply.Rollback(d, actions); } catch { }
            finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "Dwight hit a problem and put back what it had changed (" + ex.Message + "). Nothing on the canvas is changed."));
          }
        });
      }
      catch (Exception ex)
      {
        finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "Dwight could not schedule the change, so nothing was changed (" + ex.Message + ")."));
      }
    }

    private static string Summary(ToolResult r)
    {
      try { return (r.Result?["summary"] as JsonValue)?.GetValue<string>() ?? "Agent change"; } catch { return "Agent change"; }
    }

    private static ToolResult Refuse(string message, string code = null) => ToolResult.Fail(code ?? ToolErrors.InvalidArgs, message);

    // =============================================================================================================
    // add components
    // =============================================================================================================

    private static void AddComponents(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryAddComponents(args, out var specs, out var wires, out var err)) { finish(err); return; }

      Change(doc, specs.Count == 1 ? "add " + specs[0].Type : "add " + specs.Count + " components", (d, actions) =>
      {
        // 1. create every object, off the canvas, and resolve every wire end, before anything is added.
        var created = new List<IGH_DocumentObject>();
        for (var i = 0; i < specs.Count; i++)
        {
          var obj = Create(specs[i].Type, out var why);
          if (obj == null) return Refuse("components[" + i + "]: " + why, ToolErrors.UnknownComponentType);
          if (specs[i].State != null && !StateFits(obj, specs[i].State, out why)) return Refuse("components[" + i + "]: " + why);
          if (specs[i].Value != null && !(obj is IGH_Param)) return Refuse("components[" + i + "]: a " + obj.Name + " is not a parameter, so it holds no \"value\"; set its inputs with gh_set_inputs or wire them.");
          if (!string.IsNullOrWhiteSpace(specs[i].Nickname)) { try { obj.NickName = specs[i].Nickname; } catch { } }
          try { obj.CreateAttributes(); } catch { }
          created.Add(obj);
        }

        var plan = new List<(IGH_Param from, IGH_Param to, bool toExisting)>();
        foreach (var (w, i) in wires.Select((w, i) => (w, i)))
        {
          var fromObj = w.From.New.HasValue ? created[w.From.New.Value] : Obj(d, ids, w.From.Id.Value);
          var toObj = w.To.New.HasValue ? created[w.To.New.Value] : Obj(d, ids, w.To.Id.Value);
          if (fromObj == null) return Refuse("wires[" + i + "].from: component " + w.From.Id + " is not on the canvas.", ToolErrors.UnknownId);
          if (toObj == null) return Refuse("wires[" + i + "].to: component " + w.To.Id + " is not on the canvas.", ToolErrors.UnknownId);
          var from = Output(fromObj, w.From, out var e1); if (from == null) return Refuse("wires[" + i + "].from: " + e1);
          var to = Input(toObj, w.To, out var e2); if (to == null) return Refuse("wires[" + i + "].to: " + e2);
          plan.Add((from, to, !w.To.New.HasValue));
        }

        // 2. place them: where asked, else in a column to the right of everything on the canvas.
        var origin = FreeOrigin(d);
        var auto = 0;
        for (var i = 0; i < created.Count; i++)
        {
          var obj = created[i];
          var s = specs[i];
          var at = s.X.HasValue ? new PointF(s.X.Value, s.Y.Value) : new PointF(origin.X + 180f * (auto / 8), origin.Y + 70f * (auto % 8));
          if (!s.X.HasValue) auto++;
          try { obj.Attributes.Pivot = at; obj.Attributes.ExpireLayout(); } catch { }
          d.AddObject(obj, false, d.Objects.Count);
          actions.Add(new GH_AddObjectAction(obj));
          if (s.State != null) GhBuildState.Apply(obj, s.State);
          if (s.Value != null && obj is IGH_Param p && !SetStored(p, s.Value, out var why)) throw new InvalidOperationException("components[" + i + "]: " + why);
        }

        // 3. wire them. An input that existed before this call gets its undo snapshot before its first change.
        var snapshotted = new HashSet<IGH_Param>();
        var made = 0;
        foreach (var (from, to, toExisting) in plan)
        {
          if (to.Sources.Contains(from)) continue;
          if (toExisting && snapshotted.Add(to)) actions.Add(new GH_WireAction(to));
          to.AddSource(from);
          made++;
        }

        foreach (var obj in created) { try { (obj as IGH_ActiveObject)?.ExpireSolution(false); } catch { } }
        foreach (var to in snapshotted) { try { to.ExpireSolution(false); } catch { } }

        return ToolResult.Success(new JsonObject
        {
          ["added"] = new JsonArray(created.Select((o, i) => { var j = Describe(o, ids, false); j["index"] = i; return (JsonNode)j; }).ToArray()),
          ["wires"] = made,
          ["summary"] = "Added " + created.Count + " component" + (created.Count == 1 ? "" : "s") + (made > 0 ? " and " + made + " wire" + (made == 1 ? "" : "s") : "") + ". One Ctrl-Z removes it all.",
        });
      }, finish);
    }

    private static bool StateFits(IGH_DocumentObject obj, BuildState state, out string why)
    {
      why = null;
      if (state.Kind == BuildStateKind.Slider && !(obj is GH_NumberSlider)) { why = "\"slider\" is for a Number Slider; this is a " + obj.Name + "."; return false; }
      if (state.Kind == BuildStateKind.PanelText && !(obj is GH_Panel)) { why = "\"text\" is for a Panel; this is a " + obj.Name + "."; return false; }
      return true;
    }

    /// <summary>Where new components go when no position is given: right of everything, level with the top.</summary>
    private static PointF FreeOrigin(GH_Document d)
    {
      try
      {
        var boxes = d.Objects.Where(o => o?.Attributes != null).Select(o => o.Attributes.Bounds).ToList();
        if (boxes.Count == 0) return new PointF(100f, 100f);
        return new PointF(boxes.Max(b => b.Right) + 120f, boxes.Min(b => b.Top) + 20f);
      }
      catch { return new PointF(100f, 100f); }
    }

    /// <summary>Replace a parameter's stored data with the given items, each converted to the parameter's own type.</summary>
    private static bool SetStored(IGH_Param p, DirectValue value, out string why)
    {
      why = null;
      var goo = new List<IGH_Goo>();
      foreach (var item in value.Items)
      {
        var g = ToGoo(p, item);
        if (g == null) { why = "a " + p.TypeName + " parameter cannot hold " + value.Describe() + "."; return false; }
        goo.Add(g);
      }
      var prop = p.GetType().GetProperty("PersistentData");
      if (!(prop?.GetValue(p) is IGH_Structure data)) { why = "\"" + p.NickName + "\" (" + p.TypeName + ") holds no stored data."; return false; }
      var clear = data.GetType().GetMethod("Clear", Type.EmptyTypes);
      var append = data.GetType().GetMethods().FirstOrDefault(m => m.Name == "Append" && m.GetParameters().Length == 1);
      if (clear == null || append == null) { why = "Dwight could not write \"" + p.NickName + "\"'s stored data."; return false; }
      clear.Invoke(data, null);
      var itemType = append.GetParameters()[0].ParameterType;
      foreach (var g in goo)
      {
        object v = g;
        if (!itemType.IsInstanceOfType(g))
        {
          // The param's own goo type, through its own cast: a GH_Number into a Param_Integer becomes a GH_Integer.
          var target = Activator.CreateInstance(itemType) as IGH_Goo;
          if (target == null || !target.CastFrom(g)) { why = "a " + p.TypeName + " parameter cannot hold " + value.Describe() + "."; return false; }
          v = target;
        }
        append.Invoke(data, new[] { v });
      }
      return true;
    }

    private static IGH_Goo ToGoo(IGH_Param p, object item)
    {
      switch (item)
      {
        case bool b: return new GH_Boolean(b);
        case string s: return new GH_String(s);
        case long l: return p is Param_Integer ? (IGH_Goo)new GH_Integer((int)l) : new GH_Number(l);
        case double d: return new GH_Number(d);
        default: return null;
      }
    }

    // =============================================================================================================
    // wires
    // =============================================================================================================

    private static void Wire(GH_Document doc, AgentIdRegistry ids, JsonObject args, bool connect, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryWires(args, "wires", connect, false, 0, out var wires, out var err)) { finish(err); return; }
      var clear = new List<PortRef>();
      if (!connect && !DirectArgs.TryInputs(args, "inputs", out clear, out err)) { finish(err); return; }
      if (!connect && wires.Count == 0 && clear.Count == 0) { finish(Refuse("Name \"wires\" to remove, or \"inputs\" to clear.")); return; }

      Change(doc, connect ? "connect " + wires.Count + " wire" + (wires.Count == 1 ? "" : "s") : "disconnect", (d, actions) =>
      {
        var plan = new List<(IGH_Param from, IGH_Param to)>();
        foreach (var (w, i) in wires.Select((w, i) => (w, i)))
        {
          var fo = Obj(d, ids, w.From.Id.Value); if (fo == null) return Refuse("wires[" + i + "].from: component " + w.From.Id + " is not on the canvas.", ToolErrors.UnknownId);
          var to = Obj(d, ids, w.To.Id.Value); if (to == null) return Refuse("wires[" + i + "].to: component " + w.To.Id + " is not on the canvas.", ToolErrors.UnknownId);
          var f = Output(fo, w.From, out var e1); if (f == null) return Refuse("wires[" + i + "].from: " + e1);
          var t = Input(to, w.To, out var e2); if (t == null) return Refuse("wires[" + i + "].to: " + e2);
          plan.Add((f, t));
        }
        var cleared = new List<IGH_Param>();
        foreach (var (r, i) in clear.Select((r, i) => (r, i)))
        {
          var o = Obj(d, ids, r.Id.Value); if (o == null) return Refuse("inputs[" + i + "]: component " + r.Id + " is not on the canvas.", ToolErrors.UnknownId);
          var t = Input(o, r, out var e); if (t == null) return Refuse("inputs[" + i + "]: " + e);
          cleared.Add(t);
        }

        var touched = new HashSet<IGH_Param>();
        int changed = 0, already = 0;
        foreach (var (f, t) in plan)
        {
          var has = t.Sources.Contains(f);
          if (connect == has) { already++; continue; }
          if (touched.Add(t)) actions.Add(new GH_WireAction(t));
          if (connect) t.AddSource(f); else t.RemoveSource(f);
          changed++;
        }
        foreach (var t in cleared)
        {
          if (t.SourceCount == 0) continue;
          if (touched.Add(t)) actions.Add(new GH_WireAction(t));
          changed += t.SourceCount;
          t.RemoveAllSources();
        }
        foreach (var t in touched) { try { t.ExpireSolution(false); } catch { } }

        var verb = connect ? "Added" : "Removed";
        return ToolResult.Success(new JsonObject
        {
          ["changed"] = changed,
          ["unchanged"] = already,
          ["summary"] = verb + " " + changed + " wire" + (changed == 1 ? "" : "s") + (already > 0 ? "; " + already + (connect ? " already there" : " were not there") : "") + ".",
        });
      }, finish);
    }

    // =============================================================================================================
    // values
    // =============================================================================================================

    private static void SetInputs(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TrySettings(args, out var settings, out var err)) { finish(err); return; }

      Change(doc, "set " + settings.Count + " value" + (settings.Count == 1 ? "" : "s"), (d, actions) =>
      {
        var refused = ApplySettings(d, ids, settings, actions, out var done);
        if (refused != null) return refused;
        return ToolResult.Success(new JsonObject
        {
          ["set"] = new JsonArray(done.Select(x => (JsonNode)x).ToArray()),
          ["summary"] = "Set " + done.Count + " value" + (done.Count == 1 ? "" : "s") + ". The definition re-solves after this call.",
        });
      }, finish);
    }

    /// <summary>Set inputs, values, states and toggles, one undo action per object. Shared by gh_set_inputs and gh_test (Brief GE).
    /// Returns a refusal when any target does not resolve, before anything is touched; else null.</summary>
    private static ToolResult ApplySettings(GH_Document d, AgentIdRegistry ids, List<InputSetting> settings, List<IGH_UndoAction> actions, out List<string> done)
    {
      done = new List<string>();
      // Resolve and check every target first.
      var plan = new List<(InputSetting s, IGH_DocumentObject obj, IGH_Param port)>();
      foreach (var (s, i) in settings.Select((s, i) => (s, i)))
      {
        var obj = Obj(d, ids, s.Id);
        if (obj == null) return Refuse("settings[" + i + "]: component " + s.Id + " is not on the canvas.", ToolErrors.UnknownId);
        IGH_Param port = null;
        if (s.Port != null)
        {
          port = Input(obj, s.Port, out var e);
          if (port == null) return Refuse("settings[" + i + "]: " + e);
        }
        else if (s.State != null && !StateFits(obj, s.State, out var why)) return Refuse("settings[" + i + "]: " + why);
        else if (s.Toggle.HasValue && !(obj is GH_BooleanToggle)) return Refuse("settings[" + i + "]: \"toggle\" is for a Boolean Toggle; this is a " + obj.Name + ".");
        else if (s.Value != null && !(obj is IGH_Param)) return Refuse("settings[" + i + "]: a " + obj.Name + " takes \"value\" on one of its inputs; add \"port\".");
        plan.Add((s, obj, port));
      }

      foreach (var (s, obj, port) in plan)
      {
        actions.Add(new GH_GenericObjectAction(port != null ? (IGH_DocumentObject)port.Attributes.GetTopLevel.DocObject : obj));
        if (s.State != null) GhBuildState.Apply(obj, s.State);
        else if (s.Toggle.HasValue) ((GH_BooleanToggle)obj).Value = s.Toggle.Value;
        else if (!SetStored(port ?? (IGH_Param)obj, s.Value, out var why)) throw new InvalidOperationException(why);
        try { (port ?? obj as IGH_ActiveObject)?.ExpireSolution(false); } catch { }
        try { (obj as IGH_ActiveObject)?.ExpireSolution(false); } catch { }
        done.Add(Label(obj, ids) + (port != null ? "." + (string.IsNullOrWhiteSpace(port.NickName) ? port.Name : port.NickName) : ""));
      }
      return null;
    }

    private static string Label(IGH_DocumentObject o, AgentIdRegistry ids) =>
      (string.IsNullOrWhiteSpace(o.NickName) ? o.Name : o.NickName) + " (" + ids.Issue(o.InstanceGuid) + ")";

    // =============================================================================================================
    // delete, move, group
    // =============================================================================================================

    private static void Delete(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryIds(args, "ids", true, out var list, out var err)) { finish(err); return; }
      Change(doc, "delete " + list.Count, (d, actions) =>
      {
        var objs = new List<IGH_DocumentObject>();
        foreach (var id in list)
        {
          var o = Obj(d, ids, id);
          if (o == null) return Refuse("Component " + id + " is not on the canvas.", ToolErrors.UnknownId);
          objs.Add(o);
        }
        // Inputs elsewhere that these feed lose a source: snapshot them first so one Ctrl-Z restores the wires too.
        var gone = new HashSet<Guid>(objs.Select(o => o.InstanceGuid));
        foreach (var other in d.Objects.Where(o => !gone.Contains(o.InstanceGuid)).ToList())
          foreach (var input in InputsOf(other))
            if (input.Sources.Any(s => gone.Contains(s.Attributes?.GetTopLevel?.DocObject?.InstanceGuid ?? Guid.Empty)))
              actions.Add(new GH_WireAction(input));
        var labels = objs.Select(o => Label(o, ids)).ToList();
        foreach (var o in objs)
        {
          actions.Add(new GH_RemoveObjectAction(o));
          d.RemoveObject(o, false);
          ids.Retire(ids.Issue(o.InstanceGuid));
        }
        return ToolResult.Success(new JsonObject
        {
          ["deleted"] = new JsonArray(labels.Select(x => (JsonNode)x).ToArray()),
          ["summary"] = "Removed " + labels.Count + " object" + (labels.Count == 1 ? "" : "s") + " and their wires.",
        });
      }, finish);
    }

    private static IEnumerable<IGH_Param> InputsOf(IGH_DocumentObject o)
    {
      if (o is IGH_Component c) return c.Params.Input;
      if (o is IGH_Param p) return new[] { p };
      return Enumerable.Empty<IGH_Param>();
    }

    private static void Move(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryMoves(args, out var moves, out var err)) { finish(err); return; }
      Change(doc, "move " + moves.Count, (d, actions) =>
      {
        var plan = new List<(IGH_DocumentObject o, PointF at)>();
        foreach (var m in moves)
        {
          var o = Obj(d, ids, m.Id);
          if (o?.Attributes == null) return Refuse("Component " + m.Id + " is not on the canvas.", ToolErrors.UnknownId);
          plan.Add((o, new PointF(m.X, m.Y)));
        }
        foreach (var (o, at) in plan)
        {
          actions.Add(new GH_PivotAction(o));
          o.Attributes.Pivot = at;
          o.Attributes.ExpireLayout();
        }
        return ToolResult.Success(new JsonObject { ["moved"] = plan.Count, ["summary"] = "Moved " + plan.Count + "." });
      }, finish);
    }

    /// <summary>gh_arrange: lay out components already on the canvas with Reorganise's engine (Flow by default, every
    /// wire left to right) and move them there, as one Ctrl-Z. Creates, names and rewires nothing; Grasshopper groups are
    /// kept together (or ignored) and a group's scribble moves with its members. dryRun answers the same metrics without
    /// moving anything. The fingerprint must not change: a move that would change what the definition computes is a bug,
    /// and is put back.</summary>
    private static void Arrange(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryIds(args, "ids", false, out var only, out var err)) { finish(err); return; }
      if (!Dwight.Layout.ArrangeGroups.TryParseMode(StrArg(args, "mode"), out var mode))
      { finish(Refuse("\"mode\" must be flow, compact, hchain, vertical or grid.")); return; }
      var groupsArg = (StrArg(args, "groups") ?? "keep").Trim().ToLowerInvariant();
      if (groupsArg != "keep" && groupsArg != "ignore") { finish(Refuse("\"groups\" must be keep or ignore.")); return; }
      var selection = BoolArg(args, "selection") ?? false;
      var inputsColumn = BoolArg(args, "inputsColumn") ?? (Dwight.Config.DwightSettings.Current?.ReorganiseInputsColumn ?? true);
      var dryRun = BoolArg(args, "dryRun") ?? false;

      Func<GH_Document, List<IGH_UndoAction>, ToolResult> body = (d, actions) =>
      {
        // which objects: these ids (a group id stands for its members), else the selection, else the whole canvas
        var targets = new HashSet<Guid>();
        if (only.Count > 0)
        {
          foreach (var id in only)
          {
            var o = Obj(d, ids, id);
            if (o == null) return Refuse("Component " + id + " is not on the canvas.", ToolErrors.UnknownId);
            if (o is GH_Group g) foreach (var m in g.ObjectIDs ?? new List<Guid>()) targets.Add(m);
            else targets.Add(o.InstanceGuid);
          }
        }
        else if (selection)
        {
          foreach (var o in d.SelectedObjects() ?? new List<IGH_DocumentObject>()) targets.Add(o.InstanceGuid);
          if (targets.Count == 0) return Refuse("Nothing is selected. Name \"ids\", or leave both out to arrange the whole canvas.");
        }

        var graph = Dwight.Data.DwightGraph.Build(d, new List<Guid>());
        var set = new HashSet<int>(graph.Nodes.Where(n => targets.Count == 0 || targets.Contains(n.Guid)).Select(n => n.Id));
        if (set.Count == 0) return Refuse("There are no components or parameters to arrange there.");
        if (set.Count > DwightConfig.ReorganiseMaxNodes)
          return Refuse("That is " + set.Count + " components, more than one arrange takes (" + DwightConfig.ReorganiseMaxNodes + "). Arrange it in parts by \"ids\".");

        var (lnodes, ledges) = Dwight.Layout.GhLayout.BuildInput(graph, d, set);
        var (fnodes, fedges) = Dwight.Layout.GhLayout.BuildFlowInput(graph, d, set);

        // the smallest Grasshopper group each component is in, unless groups are ignored
        var groupOf = new Dictionary<int, int>();
        var groupObjs = d.Objects.OfType<GH_Group>().ToList();
        if (groupsArg == "keep")
        {
          var size = new Dictionary<int, int>();
          for (var gi = 0; gi < groupObjs.Count; gi++)
          {
            var members = groupObjs[gi].ObjectIDs ?? new List<Guid>();
            foreach (var m in members)
            {
              var n = graph.NodeByGuid(m);
              if (n == null || !set.Contains(n.Id)) continue;
              if (!size.TryGetValue(n.Id, out var sz) || members.Count < sz) { groupOf[n.Id] = gi; size[n.Id] = members.Count; }
            }
          }
        }
        var order = set.OrderBy(i => i).ToList();
        var macro = Dwight.Layout.ArrangeGroups.Plan(mode, order, ledges.Select(e => (e.FromId, e.ToId)).ToList(), groupOf);

        var options = new Dwight.Layout.LayoutOptions { Arrangement = mode, InputsColumn = inputsColumn };
        var layout = mode == Dwight.Layout.ArrangementMode.Flow
          ? Dwight.Layout.FlowLayout.Layout(fnodes, fedges, macro, options, inputsColumn)
          : Dwight.Layout.ClusterLayout.Layout(lnodes, ledges, macro, null, options);

        var now = new Dictionary<int, Dwight.Layout.PointD>();
        foreach (var f in fnodes) now[f.Id] = new Dwight.Layout.PointD(f.PriorX, f.PriorY);
        var before = Dwight.Layout.LayoutMetrics.Of(lnodes, ledges, now);
        var after = Dwight.Layout.LayoutMetrics.Of(lnodes, ledges, layout.Centers);
        var report = new JsonObject
        {
          ["mode"] = ModeName(mode),
          ["components"] = set.Count,
          ["before"] = MetricsJson(before),
          ["after"] = MetricsJson(after),
        };
        if (dryRun)
        {
          report["dryRun"] = true;
          report["summary"] = "Would arrange " + set.Count + " (" + ModeName(mode) + "): backward wires " + before.BackwardWires + " to " +
                              after.BackwardWires + ", crossings " + before.Crossings + " to " + after.Crossings + ". Nothing moved.";
          return ToolResult.Success(report);
        }

        // each kept group's own top-left before the move, so its scribbles and other loose members can follow
        // A move sets a component's pivot at once, but its Bounds only at the next layout (the next paint), so the
        // top-left after the move is read as pivot + the bounds-to-pivot offset taken here, before it (gate
        // 2026-12-13: read from Bounds, every group's scribble header was left where the group used to be).
        var cornerOffset = new Dictionary<Guid, SizeF>();
        var groupMin = new Dictionary<GH_Group, PointF>();
        // Only a group whose components are ALL being arranged carries its loose members: a partly arranged group's
        // header belongs as much to the components that stay, and since the block may now move to open canvas, carrying
        // it by the arranged part's move put it on top of objects that were not being arranged (gate 13 Dec, O1).
        foreach (var g in groupObjs)
        {
          if ((g.ObjectIDs ?? new List<Guid>()).Any(m => { var n = graph.NodeByGuid(m); return n != null && !set.Contains(n.Id); })) continue;
          var mn = MemberMin(d, g, graph, set, cornerOffset); if (mn.HasValue) groupMin[g] = mn.Value;
        }

        var fingerprint = Dwight.Data.BehaviourFingerprint.Of(d);
        var moved = Dwight.Data.CanvasWriter.MoveLayoutInPlace(d, graph, layout, actions);

        var carried = 0;
        var carriedOnce = new HashSet<Guid>();   // a scribble in nested groups moves once, with its smallest group's members
        foreach (var kv in groupMin.OrderBy(kv => (kv.Key.ObjectIDs ?? new List<Guid>()).Count))
        {
          var mn = MemberMin(d, kv.Key, graph, set, cornerOffset);
          if (!mn.HasValue) continue;
          var dx = mn.Value.X - kv.Value.X; var dy = mn.Value.Y - kv.Value.Y;
          if (Math.Abs(dx) < 0.5f && Math.Abs(dy) < 0.5f) continue;
          foreach (var m in kv.Key.ObjectIDs ?? new List<Guid>())
          {
            if (graph.NodeByGuid(m) != null) continue;                      // components moved with the layout
            var o = d.FindObject(m, false);
            if (o?.Attributes == null || o is GH_Group) continue;           // a nested group follows its own members
            if (!carriedOnce.Add(m)) continue;
            actions.Add(new GH_PivotAction(o));
            var p = o.Attributes.Pivot;
            o.Attributes.Pivot = new PointF(p.X + dx, p.Y + dy);
            o.Attributes.ExpireLayout();
            carried++;
          }
        }

        if (!Equals(Dwight.Data.BehaviourFingerprint.Of(d), fingerprint))
          return Refuse("Arranging would have changed what the definition computes, so nothing was moved. This is a bug in Dwight.", ToolErrors.PreconditionRefused);

        report["moved"] = moved;
        if (carried > 0) report["carried"] = carried;
        report["summary"] = "Arranged " + set.Count + " (" + ModeName(mode) + "), moved " + moved + ": backward wires " + before.BackwardWires +
                            " to " + after.BackwardWires + ", crossings " + before.Crossings + " to " + after.Crossings + ".";
        return ToolResult.Success(report);
      };

      if (dryRun)
      {
        try { finish(body(doc, new List<IGH_UndoAction>())); }
        catch (Exception ex) { finish(ToolResult.Fail(ToolErrors.PreconditionRefused, "Dwight could not work out the arrangement (" + ex.Message + "). Nothing moved.")); }
        return;
      }
      Change(doc, "arrange", body, finish);
    }

    private static bool? BoolArg(JsonObject args, string key) =>
      args?[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : (bool?)null;

    private static string ModeName(Dwight.Layout.ArrangementMode m) =>
      m == Dwight.Layout.ArrangementMode.Flow ? "flow" : m == Dwight.Layout.ArrangementMode.Grid ? "grid"
      : m == Dwight.Layout.ArrangementMode.Vertical ? "vertical" : m == Dwight.Layout.ArrangementMode.HorizontalChain ? "hchain" : "compact";

    private static JsonObject MetricsJson(Dwight.Layout.LayoutMetrics m) => new JsonObject
    {
      ["wires"] = m.Wires,
      ["backwardWires"] = m.BackwardWires,
      ["crossings"] = m.Crossings,
      ["totalLength"] = Math.Round(m.TotalLength),
      ["longestWire"] = Math.Round(m.LongestWire),
      ["width"] = Math.Round(m.Width),
      ["height"] = Math.Round(m.Height),
    };

    /// <summary>The top-left of a group's arranged members. Each member's corner is its pivot plus its
    /// bounds-to-pivot offset, recorded in <paramref name="cornerOffset"/> on the first call (before the move) and
    /// reused after it, when Bounds is stale until Grasshopper lays the component out again.</summary>
    private static PointF? MemberMin(GH_Document d, GH_Group g, Dwight.Data.DwightGraph graph, HashSet<int> set,
      Dictionary<Guid, SizeF> cornerOffset)
    {
      float x = float.MaxValue, y = float.MaxValue;
      foreach (var m in g.ObjectIDs ?? new List<Guid>())
      {
        var n = graph.NodeByGuid(m);
        if (n == null || !set.Contains(n.Id)) continue;
        var a = d.FindObject(m, false)?.Attributes;
        if (a == null) continue;
        var p = a.Pivot;
        if (!cornerOffset.TryGetValue(m, out var off))
        {
          var b = a.Bounds;
          off = new SizeF(b.X - p.X, b.Y - p.Y);
          cornerOffset[m] = off;
        }
        x = Math.Min(x, p.X + off.Width); y = Math.Min(y, p.Y + off.Height);
      }
      return x == float.MaxValue ? (PointF?)null : new PointF(x, y);
    }

    private static void Group(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryIds(args, "ids", true, out var list, out var err)) { finish(err); return; }
      if (!DirectArgs.TryColour(args, out var argb, out err)) { finish(err); return; }
      var name = StrArg(args, "name");
      Change(doc, "group", (d, actions) =>
      {
        var members = new List<IGH_DocumentObject>();
        foreach (var id in list)
        {
          var o = Obj(d, ids, id);
          if (o == null) return Refuse("Component " + id + " is not on the canvas.", ToolErrors.UnknownId);
          members.Add(o);
        }
        var group = new GH_Group();
        if (!string.IsNullOrWhiteSpace(name)) group.NickName = name;
        if (argb.HasValue) group.Colour = Color.FromArgb(argb.Value);
        group.CreateAttributes();
        foreach (var o in members) group.AddObject(o.InstanceGuid);
        d.AddObject(group, false);
        actions.Add(new GH_AddObjectAction(group));
        return ToolResult.Success(new JsonObject
        {
          ["group"] = ids.Issue(group.InstanceGuid),
          ["summary"] = "Grouped " + members.Count + (string.IsNullOrWhiteSpace(name) ? "" : " as \"" + name + "\"") + ".",
        });
      }, finish);
    }

    // =============================================================================================================
    // scripts
    // =============================================================================================================

    private static void AddScript(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryScript(args, out var spec, out var err)) { finish(err); return; }
      Change(doc, "add a " + (spec.Language == ScriptLanguage.CSharp ? "C#" : "Python") + " script", (d, actions) =>
      {
        var comp = ScriptComponentShim.TryCreate(spec.Language, out var why);
        if (comp == null) return Refuse(why, ToolErrors.PreconditionRefused);
        var iface = new ScriptInterface();
        foreach (var (inName, access) in spec.Inputs) iface.Inputs.Add(new ScriptParam { Name = inName, Variable = inName, Access = access });
        foreach (var outName in spec.Outputs) iface.Outputs.Add(new ScriptParam { Name = outName, Variable = outName, Access = ScriptAccess.Item });
        if (!ScriptComponentShim.Shape(comp, iface, spec.Language, spec.Source, out why)) return Refuse(why, ToolErrors.PreconditionRefused);
        if (!string.IsNullOrWhiteSpace(spec.Nickname)) { try { comp.NickName = spec.Nickname; } catch { } }
        try { comp.CreateAttributes(); } catch { }
        var origin = spec.X.HasValue ? new PointF(spec.X.Value, spec.Y.Value) : FreeOrigin(d);
        try { comp.Attributes.Pivot = origin; comp.Attributes.ExpireLayout(); } catch { }
        d.AddObject(comp, false, d.Objects.Count);
        actions.Add(new GH_AddObjectAction(comp));
        try { comp.ExpireSolution(false); } catch { }
        var j = Describe(comp, ids, false);
        return ToolResult.Success(new JsonObject
        {
          ["added"] = j,
          ["summary"] = "Placed the " + (spec.Language == ScriptLanguage.CSharp ? "C#" : "Python") + " script. Call gh_solve to see whether it runs.",
        });
      }, finish);
    }

    private static void EditScript(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      if (!DirectArgs.TryInt(args?["id"], out var id)) { finish(Refuse("\"id\" must name a script component.")); return; }
      var source = StrArg(args, "source");
      // v1.1 step 2 part B: new inputs or outputs reshape the script, by a fresh component of the same language in its place.
      if (args?["inputs"] != null || args?["outputs"] != null) { ReshapeScript(doc, ids, id, args, finish); return; }
      if (string.IsNullOrWhiteSpace(source)) { finish(Refuse("\"source\" must hold the whole new source.")); return; }
      Change(doc, "edit a script", (d, actions) =>
      {
        if (!(Obj(d, ids, id) is IGH_Component comp) || !IsScript(comp)) return Refuse("Component " + id + " is not a C# or Python script component on the canvas.", ToolErrors.UnknownId);
        actions.Add(new GH_GenericObjectAction(comp));
        if (!ScriptComponentShim.SetSource(comp, source, out var why)) throw new InvalidOperationException(why);
        try { comp.ExpireSolution(false); } catch { }
        return ToolResult.Success(new JsonObject { ["id"] = id, ["summary"] = "Replaced the source. Call gh_solve to see whether it runs." });
      }, finish);
    }

    // =============================================================================================================
    // python
    // =============================================================================================================

    private static void RunPython(GH_Document doc, AgentIdRegistry ids, JsonObject args, Action<ToolResult> finish)
    {
      var source = StrArg(args, "source");
      var purpose = StrArg(args, "purpose");
      if (string.IsNullOrWhiteSpace(source)) { finish(Refuse("\"source\" must hold the Python 3 to run.")); return; }
      if (string.IsNullOrWhiteSpace(purpose)) purpose = "agent script";
      GhRunScript.Run(doc, source, purpose, o => finish(ScriptReport(o)));
    }

    private static void RunCSharp(GH_Document doc, JsonObject args, Action<ToolResult> finish)
    {
      var source = StrArg(args, "source");
      var purpose = StrArg(args, "purpose");
      if (string.IsNullOrWhiteSpace(source)) { finish(Refuse("\"source\" must hold the C# statements to run.")); return; }
      if (string.IsNullOrWhiteSpace(purpose)) purpose = "agent script";
      GhRunCSharp.Run(doc, source, purpose, o => finish(ScriptReport(o)));
    }

    /// <summary>The report of a gh_run_python or gh_run_csharp run.</summary>
    private static ToolResult ScriptReport(RunOutcome o)
    {
      if (o == null) return ToolResult.Fail(ToolErrors.PreconditionRefused, "The script did not report.");
      if (o.Unavailable != null) return ToolResult.Fail(ToolErrors.PreconditionRefused, o.Unavailable);
      var j = new JsonObject
      {
        ["seconds"] = Math.Round(o.Seconds, 2),
        ["added"] = o.Added,
        ["undoable"] = o.ScriptRecordedUndo
          ? "The script recorded its own undo event, so Dwight recorded none; Ctrl-Z undoes what the script recorded."
          : o.Added > 0 ? "One Ctrl-Z removes the " + o.Added + " object(s) it added; other changes it made are not on the undo stack."
          : "It added nothing to the canvas; changes it made otherwise are not on the undo stack.",
      };
      if (!string.IsNullOrEmpty(o.Stdout)) j["printed"] = Cap(o.Stdout, 4000);
      if (!string.IsNullOrEmpty(o.Stderr)) j["stderr"] = Cap(o.Stderr, 2000);
      if (!string.IsNullOrEmpty(o.Exception)) j["exception"] = Cap(o.Exception, 2000);
      if (o.Before != null && o.After != null)
        j["canvas"] = FullControl.CanvasLine(o.Before.Components, o.After.Components, o.Before.Wires, o.After.Wires, o.Before.Groups, o.After.Groups);
      var ok = string.IsNullOrEmpty(o.Exception);
      return ok ? ToolResult.Success(j) : ToolResult.Fail(ToolErrors.PreconditionRefused, "The script raised: " + Cap(o.Exception, 600), j);
    }
  }
}
