using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;

namespace Dwight.Memory
{
  /// <summary>One change as the resume card lists it: what it did and when (ISO 8601 UTC).</summary>
  internal sealed class ResumeChange
  {
    public string Words { get; set; }
    public string Utc { get; set; }
    public bool Reverted { get; set; }
  }

  /// <summary>
  /// THE RESUME CARD (phase 15, Brief GP): at the top of History for a file with a resume note, the note, the last three changes that
  /// still stand, and Continue, which opens the file's last chat. GH-free; the dock reads the note, the change list and its own rows.
  /// </summary>
  internal static class ResumeCard
  {
    public const string Heading = "Where you left off";
    public const string ContinueWord = "Continue";
    public const int ChangeCount = 3;

    /// <param name="note">The resume note's text; nothing shows when it is empty.</param>
    /// <param name="changes">The file's changes, in any order.</param>
    /// <param name="lastChatIndex">The History row of the file's most recent chat, or -1 when it has none (then no Continue).</param>
    public static JsonObject Json(string note, IEnumerable<ResumeChange> changes, int lastChatIndex, DateTime nowUtc)
    {
      if (string.IsNullOrWhiteSpace(note)) return null;
      var list = new JsonArray();
      foreach (var c in (changes ?? Enumerable.Empty<ResumeChange>())
                 .Where(c => c != null && !c.Reverted && !string.IsNullOrWhiteSpace(c.Words))
                 .OrderByDescending(c => c.Utc ?? "", StringComparer.Ordinal)
                 .Take(ChangeCount))
        list.Add(new JsonObject { ["words"] = c.Words.Trim(), ["ago"] = Ago(c.Utc, nowUtc) });
      var o = new JsonObject { ["heading"] = Heading, ["note"] = note.Trim(), ["changes"] = list };
      if (lastChatIndex >= 0) { o["open"] = lastChatIndex; o["continue"] = ContinueWord; }
      return o;
    }

    public static string Ago(string utc, DateTime nowUtc)
    {
      if (!DateTime.TryParse(utc, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var t)) return "";
      var d = nowUtc - t;
      if (d.TotalMinutes < 1) return "just now";
      if (d.TotalHours < 1) return (int)d.TotalMinutes + " min ago";
      if (d.TotalDays < 1) return (int)d.TotalHours + " h ago";
      return (int)d.TotalDays == 1 ? "yesterday" : (int)d.TotalDays + " days ago";
    }
  }
}
