using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;

namespace Dwight.UI
{
  /// <summary>
  /// What Simplify's plain windows say when WebView2 is missing, read from the same JSON the full panel draws (<c>panel-shell.html</c>). GH-free and Eto-free, so a
  /// test holds the words, the ticks and the buttons; <see cref="ResultPopup"/> only lays them out. It decides nothing about the change itself: the checks before
  /// anything is applied are <c>LlmActions</c>'s, one copy for both windows.
  /// </summary>
  internal static class PlainSimplify
  {
    internal sealed class Mode { public string Id, Name, Description; public bool Experimental; }

    /// <summary>One change. <see cref="Ticked"/> is false for a change marked confirm: the person chooses that one.</summary>
    internal sealed class Change { public int Index; public string Class, Text, Operations; public bool Confirm, Ticked; }

    internal sealed class Choice { public string Label, Command; public bool Primary; }

    internal sealed class View
    {
      public string Lead = "";
      public List<string> Notes = new List<string>();
      public List<Change> Changes = new List<Change>();
      public string Specification = "";
      /// <summary>The script, whole. It runs on the person's machine once they accept, so it is never shortened.</summary>
      public string Source = "";
      public string After = "";
      public string Advice = "";
      public bool CanGoToSelection;
      public List<Choice> Choices = new List<Choice>();

      /// <summary>The window's Copy button: everything on it, as text.</summary>
      public string AsText()
      {
        var parts = new List<string> { Lead };
        parts.AddRange(Notes);
        parts.AddRange(Changes.Select(c => "- " + ChangeLine(c) + (c.Operations.Length == 0 ? "" : "\n  " + c.Operations)));
        parts.Add(Specification);
        parts.Add(Source);
        parts.Add(After);
        parts.Add(Advice);
        return string.Join("\n\n", parts.Where(p => !string.IsNullOrWhiteSpace(p)));
      }
    }

    public const string ChooserLead = "What would you like to improve?";
    public const string ChooserNote = "Previewed - nothing changes until you accept.";
    public const string TickNote = "Tick the changes to apply - nothing changes until you do.";
    public const string CleanNote = "The selection is already clean - nothing to change.";
    public const string ReadFirst = "This code will run inside your definition - read it before you accept. Nothing changes until you do.";
    public const string BuiltAndMatched = "Dwight already built this, ran it beside your components, and every output matched exactly. Accepting re-checks against your components before anything lands.";
    public const string DraftNote = "Unverified draft. Dwight built and ran this, but couldn't confirm it does the same thing as your components.";
    public const string DraftUse = "It's real, working code you may want to finish by hand - so Dwight can add it alongside your components, never replacing them. Read it before you accept; nothing changes until you do.";
    public const string SolvesFirst = "Dwight solves the script beside your components first and compares every output. If they differ, nothing is replaced.";
    public const string WhatWasSent = "To write this, Dwight sent the selection's structure, the source of any script components in it, and the constant values on its boundary. Geometry is never uploaded. With a local model, nothing leaves your machine.";
    public const string AppliedDraft = "Unverified draft. Dwight couldn't confirm this reproduces your components. Inspect it before you use it - your components are untouched.";
    public const string UndoneNote = "This change is no longer on the canvas - Re-apply to restore it.";

    /// <summary>The modes that work here. One that does not is not offered (#883).</summary>
    public static List<Mode> Modes(string json) => Items(Parse(json)).Where(m => m["live"] == null || Flag(m, "live"))
      .Select(m => new Mode { Id = Text(m, "id"), Name = Text(m, "name"), Description = Text(m, "desc"), Experimental = Flag(m, "experimental") }).ToList();

    public static View Preview(string json)
    {
      var d = Parse(json);
      var view = new View { Lead = Or(Text(d, "title"), "Better logic") + ".", Advice = Advice(d?["advice"]) };
      if (!Flag(d, "canApply"))
      {
        view.Notes.Add(CleanNote);
        view.Choices.Add(new Choice { Label = "Dismiss", Command = "dismiss" });
        return view;
      }
      view.Notes.Add(TickNote);
      view.CanGoToSelection = true;
      foreach (var c in Items(d?["changes"]))
      {
        var ops = Items(c["removes"]).Select(r => "remove " + Text(r, "type") + " (" + Text(r, "id") + ")")
          .Concat(Items(c["adds"]).Select(a => "add " + Text(a, "type") + Named(Text(a, "nick"))))
          .Concat(Items(c["renames"]).Select(r => "name " + Text(r, "type") + " (" + Text(r, "id") + ") “" + Text(r, "nick") + "”"));
        var confirm = Flag(c, "confirm");
        view.Changes.Add(new Change { Index = Number(c, "i"), Class = Text(c, "cls"), Text = Text(c, "text"), Operations = string.Join("; ", ops), Confirm = confirm, Ticked = !confirm });
      }
      view.Choices.Add(new Choice { Label = "Apply selected", Command = "apply", Primary = true });
      view.Choices.Add(new Choice { Label = "Dismiss", Command = "dismiss" });
      return view;
    }

    public static View Script(string json)
    {
      var d = Parse(json);
      // Only an explicit true is verified, and only an explicit true may replace: a missing field never fakes either.
      var draft = !Flag(d, "verified");
      var replace = Flag(d, "allowReplace");
      var count = Number(d, "replaces");
      var diagnosis = Text(d, "diagnosis");
      var view = new View
      {
        Lead = "One " + Or(Text(d, "language"), "script") + " component in place of " + count + " component" + (count == 1 ? "" : "s") + ".",
        Source = Text(d, "source"),
        Specification = Ports("Inputs", d?["inputs"]) + Ports("Outputs", d?["outputs"]),
        After = (draft ? "" : (replace ? "Either way, " : "") + SolvesFirst + "\n\n") + WhatWasSent,
        CanGoToSelection = true,
      };
      Note(view, Text(d, "summary"));
      if (draft) { Note(view, DraftNote); Note(view, diagnosis); Note(view, DraftUse); }
      else { Note(view, "Verified. " + ReadFirst); Note(view, BuiltAndMatched); if (!replace) Note(view, diagnosis); }
      if (replace) view.Choices.Add(new Choice { Label = "Verify & replace", Command = "replace", Primary = true });
      view.Choices.Add(new Choice { Label = draft ? "Add as draft" : "Add alongside", Command = "alongside", Primary = !replace });
      view.Choices.Add(new Choice { Label = "Dismiss", Command = "dismiss" });
      return view;
    }

    public static View Applied(string json, out string verified)
    {
      var d = Parse(json);
      verified = Or(Text(d, "verified"), "verified by re-solve");
      var undone = d?["inPlace"] != null && !Flag(d, "inPlace");
      var view = new View { Lead = Or(Text(d, "summary"), "Simplified."), Source = Text(d, "source"), Advice = Advice(d?["advice"]), CanGoToSelection = !undone };
      if (Flag(d, "draft")) Note(view, AppliedDraft);
      if (undone) Note(view, UndoneNote);
      foreach (var s in (d?["skipped"] as JsonArray ?? new JsonArray())) Note(view, s?.ToString());
      foreach (var c in Items(d?["changes"]))
      {
        var ops = Items(c["ops"]).Select(o =>
          Text(o, "k") == "remove" ? "removed " + Text(o, "type") + (Text(o, "id") == "0" ? "" : " (" + Text(o, "id") + ")")
          : Text(o, "k") == "add" ? "added " + Text(o, "type") + Named(Text(o, "nick"))
          : "named " + Text(o, "type") + " (" + Text(o, "id") + ") “" + Text(o, "to") + "”");
        view.Changes.Add(new Change { Index = Number(c, "i"), Class = Text(c, "cls"), Text = Text(c, "text"), Operations = string.Join("; ", ops) });
      }
      view.Choices.Add(undone ? new Choice { Label = "Re-apply", Command = "reapply", Primary = true } : new Choice { Label = "Undo", Command = "undo" });
      view.Choices.Add(new Choice { Label = "Dismiss", Command = "dismiss" });
      return view;
    }

    public static View Outcome(string title, string message, string adviceJson, string retryLabel)
    {
      var view = new View { Lead = Or(title, message), Advice = Advice(Parse(adviceJson)) };
      if (!string.IsNullOrEmpty(title)) Note(view, message);
      if (!string.IsNullOrEmpty(retryLabel)) view.Choices.Add(new Choice { Label = retryLabel, Command = "retry", Primary = true });
      return view;
    }

    public static string ChangeLine(Change c) => c.Text + (c.Class.Length == 0 ? "" : " [" + c.Class + "]") + (c.Confirm ? " - check this one before you tick it" : "");

    private static string Advice(JsonNode node)
    {
      var items = Items(node).ToList();
      if (items.Count == 0) return "";
      var sb = new StringBuilder("Dwight also noticed");
      foreach (var a in items)
      {
        sb.Append("\n\n").Append(Text(a, "observation"));
        if (Text(a, "suggestion").Length > 0) sb.Append("\n").Append(Text(a, "suggestion"));
      }
      return sb.ToString();
    }

    private static string Ports(string title, JsonNode ports)
    {
      var lines = Items(ports).Select(p => "\n  " + Text(p, "name") + " - " + Text(p, "type") + ", " + Text(p, "access")).ToList();
      return lines.Count == 0 ? "" : title + string.Concat(lines) + "\n";
    }

    private static void Note(View view, string note) { if (!string.IsNullOrWhiteSpace(note)) view.Notes.Add(note); }
    private static string Named(string nick) => nick.Length == 0 ? "" : " (" + nick + ")";
    private static string Or(string s, string other) => string.IsNullOrEmpty(s) ? other ?? "" : s;
    private static JsonNode Parse(string json) { try { return string.IsNullOrEmpty(json) ? null : JsonNode.Parse(json); } catch { return null; } }
    private static IEnumerable<JsonObject> Items(JsonNode node) => (node as JsonArray)?.OfType<JsonObject>() ?? Enumerable.Empty<JsonObject>();
    private static string Text(JsonNode node, string key) { try { return (node as JsonObject)?[key]?.ToString() ?? ""; } catch { return ""; } }
    private static bool Flag(JsonNode node, string key) => Text(node, key) == "true";
    private static int Number(JsonNode node, string key) => int.TryParse(Text(node, key), out var n) ? n : 0;
  }
}
