using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dwight.Mcp
{
  /// <summary>
  /// "CONNECT CLAUDE DESKTOP": puts <c>dwight-mcp.exe</c> in the person's own <c>%APPDATA%\Dwight\bin</c> and adds one entry to Claude
  /// Desktop's <c>claude_desktop_config.json</c> that starts it, keeping every other server and setting and a backup of the file. No
  /// installer and no admin rights: both places are the person's own. The entry holds no token; the launcher reads it from
  /// Dwight's <c>mcp.json</c>. GH-free, folders passed in, so the tests run it on a temp folder.
  /// </summary>
  internal static class DesktopConnect
  {
    public const string LauncherFile = "dwight-mcp.exe";
    public const string LauncherResource = "Dwight.McpLauncher.exe";
    public const string ConfigFile = "claude_desktop_config.json";

    internal sealed class Result
    {
      public bool Ok;
      public string Message;
      public List<string> Configs = new List<string>();
    }

    public static string LauncherDir(string appData) => Path.Combine(appData, "Dwight", "bin");

    /// <summary>
    /// Where Claude Desktop keeps its config: <c>%APPDATA%\Claude</c> for the usual install, and the Microsoft Store install's own
    /// copy under <c>%LOCALAPPDATA%\Packages\Claude_*\LocalCache\Roaming\Claude</c>. Every one whose folder exists; the usual path
    /// alone when none does (Desktop reads it once installed).
    /// </summary>
    public static List<string> ConfigPaths(string appData, string localAppData)
    {
      var list = new List<string>();
      var usual = Path.Combine(appData, "Claude");
      if (Directory.Exists(usual)) list.Add(Path.Combine(usual, ConfigFile));
      try
      {
        var packages = Path.Combine(localAppData ?? "", "Packages");
        if (!string.IsNullOrEmpty(localAppData) && Directory.Exists(packages))
          foreach (var d in Directory.GetDirectories(packages, "Claude_*"))
          {
            var store = Path.Combine(d, "LocalCache", "Roaming", "Claude");
            if (Directory.Exists(store)) list.Add(Path.Combine(store, ConfigFile));
          }
      }
      catch { }
      if (list.Count == 0) list.Add(Path.Combine(usual, ConfigFile));
      return list;
    }

    /// <summary>
    /// The config text with Dwight's entry set: <c>mcpServers[name] = { command, args }</c>, everything else unchanged. Null and
    /// <paramref name="why"/> when the existing text is not a JSON object, so a file Dwight cannot read is never overwritten.
    /// </summary>
    public static string Merge(string existing, string serverName, string exePath, int rhinoMajor, out string why)
    {
      why = null;
      JsonObject root;
      if (string.IsNullOrWhiteSpace(existing)) root = new JsonObject();
      else
      {
        try { root = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject; }
        catch (Exception) { root = null; }
        if (root == null) { why = "Claude Desktop's config file is not valid JSON, so Dwight left it alone."; return null; }
      }
      if (root["mcpServers"] != null && !(root["mcpServers"] is JsonObject))
      { why = "Claude Desktop's config has an \"mcpServers\" entry Dwight does not recognise, so Dwight left it alone."; return null; }
      var servers = root["mcpServers"] as JsonObject;
      if (servers == null) root["mcpServers"] = servers = new JsonObject();
      servers[serverName] = new JsonObject
      {
        ["command"] = exePath,
        ["args"] = Args(rhinoMajor),
      };
      return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
    }

    /// <summary>
    /// Write the launcher (only when its bytes differ, so a copy Claude Desktop is running stays put) and set the entry in every
    /// config. <paramref name="now"/> names the backup.
    /// </summary>
    /// <summary>Put dwight-mcp.exe in %APPDATA%\Dwight\bin (only when its bytes differ). Null and <paramref name="why"/> when it can't.</summary>
    public static string WriteLauncher(byte[] launcher, string appData, out string why)
    {
      why = null;
      if (launcher == null || launcher.Length == 0) { why = "This build of Dwight does not carry dwight-mcp.exe."; return null; }
      var exe = Path.Combine(LauncherDir(appData), LauncherFile);
      try
      {
        Place(launcher, exe);
        return exe;
      }
      catch (Exception)
      {
        // An app still running the older relay keeps it; it is a working relay, so the connection goes on through it.
        if (File.Exists(exe)) { why = "dwight-mcp.exe is in use, so the older copy stays until the apps using it are closed."; return exe; }
        why = "Dwight could not write " + exe + ".";
        return null;
      }
    }

    /// <summary>
    /// Put the relay in place. Windows refuses to delete or overwrite an exe while an app (Claude Desktop, Claude Code, the Codex
    /// app) runs it, but it allows renaming it: the running copy moves aside to dwight-mcp.exe.old-&lt;ticks&gt;, the new one takes its
    /// name, and the old copies are removed once nothing runs them. A failed write leaves no .tmp behind.
    /// </summary>
    internal static void Place(byte[] launcher, string exe)
    {
      Directory.CreateDirectory(Path.GetDirectoryName(exe));
      foreach (var old in Directory.GetFiles(Path.GetDirectoryName(exe), Path.GetFileName(exe) + ".old-*"))
        try { File.Delete(old); } catch { }
      if (File.Exists(exe) && File.ReadAllBytes(exe).SequenceEqual(launcher)) return;
      var tmp = exe + ".tmp";
      try
      {
        File.WriteAllBytes(tmp, launcher);
        if (File.Exists(exe))
        {
          try { File.Delete(exe); }
          catch (Exception) { File.Move(exe, exe + ".old-" + DateTime.UtcNow.Ticks); }
        }
        File.Move(tmp, exe);
      }
      finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
    }

    public static Result Connect(byte[] launcher, string appData, string localAppData, string serverName, int rhinoMajor, DateTime now)
    {
      var r = new Result();
      if (launcher == null || launcher.Length == 0) return Fail(r, "This build of Dwight does not carry dwight-mcp.exe, so Claude Desktop cannot be connected from it.");

      var exe = Path.Combine(LauncherDir(appData), LauncherFile);
      try
      {
        Place(launcher, exe);
      }
      catch (Exception) when (!File.Exists(exe))
      {
        return Fail(r, "Dwight could not write " + exe + ".");
      }

      foreach (var path in ConfigPaths(appData, localAppData))
      {
        try
        {
          var existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
          var merged = Merge(existing, serverName, exe, rhinoMajor, out var why);
          if (merged == null) return Fail(r, why + " (" + path + ")");
          Directory.CreateDirectory(Path.GetDirectoryName(path));
          if (existing != null)
            File.WriteAllText(path + ".before-dwight-" + now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".bak", existing, new UTF8Encoding(false));
          var tmp = path + ".dwight.tmp";
          File.WriteAllText(tmp, merged, new UTF8Encoding(false));
          if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
          r.Configs.Add(path);
        }
        catch (Exception ex) { return Fail(r, "Dwight could not write " + path + ": " + ex.Message); }
      }

      r.Ok = true;
      r.Message = "Claude Desktop is connected to Dwight as \"" + serverName + "\". Quit Claude Desktop completely (from the tray icon too) " +
                  "and open it again; Dwight's tools then show under the tools button. Keep Rhino with Grasshopper open while you use them.";
      return r;
    }

    // ---- the bundle: Desktop's own install window, with Dwight's name and publisher -----------------------------------------

    /// <summary>The publisher Claude Desktop shows for Dwight (Tharun's word, 14 Dec 2026). A config-file entry has none.</summary>
    public const string Author = "Tharun Eswar";
    public const string ExtensionsDir = "Claude Extensions";
    public const string IconResource = "Dwight.McpbIcon.png";

    /// <summary>The launcher's arguments: none for every open Rhino (major 0, the default since 17 Dec), else <c>--rhino N</c>.</summary>
    public static JsonArray Args(int rhinoMajor) =>
      rhinoMajor <= 0 ? new JsonArray() : new JsonArray("--rhino", rhinoMajor.ToString(System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The per-Rhino entries an earlier Connect wrote, which the one entry for every Rhino replaces.</summary>
    public static readonly string[] OldPerRhinoNames = { "dwight-rh7", "dwight-rh9", "dwight-rh10" };

    public static string BundleFile(string serverName) => (serverName == "dwight" ? "Dwight" : "Dwight-" + serverName.Replace("dwight-", "")) + ".mcpb";

    /// <summary>The manifest.json of the bundle: a binary stdio server, the launcher inside it, Windows only, tools listed live.</summary>
    public static string Manifest(string serverName, int rhinoMajor, string version, bool withIcon = false)
    {
      var major = rhinoMajor.ToString(System.Globalization.CultureInfo.InvariantCulture);
      var m = new JsonObject
      {
        ["manifest_version"] = "0.3",
        ["name"] = serverName,
        ["display_name"] = serverName == "dwight" || rhinoMajor <= 0 ? "Dwight" : "Dwight (Rhino " + major + ")",
        ["version"] = version,
        ["description"] = rhinoMajor <= 0
          ? "Read, build and edit Grasshopper definitions through Dwight, in every Rhino you have open (7, 8 or 9). Keep Rhino with Grasshopper open while you use it."
          : "Read, build and edit Grasshopper definitions in Rhino " + major + " through Dwight. Keep Rhino with Grasshopper open while you use it.",
        ["author"] = new JsonObject { ["name"] = Author, ["url"] = "https://dwight.tha.run" },
        ["homepage"] = "https://dwight.tha.run",
        ["documentation"] = "https://dwight.tha.run",
        ["license"] = "Apache-2.0",
        ["server"] = new JsonObject
        {
          ["type"] = "binary",
          ["entry_point"] = "server/" + LauncherFile,
          ["mcp_config"] = new JsonObject
          {
            ["command"] = "${__dirname}/server/" + LauncherFile,
            ["args"] = Args(rhinoMajor),
          },
        },
        ["tools_generated"] = true,
        ["keywords"] = new JsonArray("grasshopper", "rhino", "parametric"),
        ["compatibility"] = new JsonObject { ["platforms"] = new JsonArray("win32") },
      };
      if (withIcon) m["icon"] = "icon.png";
      return m.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    /// <summary>The .mcpb (a zip): manifest.json at the root and the launcher under server/.</summary>
    public static byte[] BuildBundle(byte[] launcher, string serverName, int rhinoMajor, string version, byte[] icon = null)
    {
      using (var ms = new MemoryStream())
      {
        using (var zip = new System.IO.Compression.ZipArchive(ms, System.IO.Compression.ZipArchiveMode.Create, true))
        {
          var man = zip.CreateEntry("manifest.json");
          using (var w = man.Open()) { var b = new UTF8Encoding(false).GetBytes(Manifest(serverName, rhinoMajor, version, icon != null && icon.Length > 0)); w.Write(b, 0, b.Length); }
          var exe = zip.CreateEntry("server/" + LauncherFile);
          using (var w = exe.Open()) w.Write(launcher, 0, launcher.Length);
          if (icon != null && icon.Length > 0)
          {
            var png = zip.CreateEntry("icon.png");
            using (var w = png.Open()) w.Write(icon, 0, icon.Length);
          }
        }
        return ms.ToArray();
      }
    }

    /// <summary>
    /// Write <c>%APPDATA%\Dwight\bin\Dwight.mcpb</c> for Claude Desktop to install (the caller opens it), and take out any
    /// config-file entry of the same name an earlier Connect wrote, so Desktop never runs two (a backup is kept).
    /// </summary>
    public static Result WriteBundle(byte[] launcher, byte[] icon, string appData, string localAppData, string serverName, int rhinoMajor, string version, DateTime now, out string bundlePath, bool removeEntry = true)
    {
      var r = new Result();
      bundlePath = null;
      if (launcher == null || launcher.Length == 0) return Fail(r, "This build of Dwight does not carry dwight-mcp.exe, so Claude Desktop cannot be connected from it.");
      try
      {
        Directory.CreateDirectory(LauncherDir(appData));
        bundlePath = Path.Combine(LauncherDir(appData), BundleFile(serverName));
        File.WriteAllBytes(bundlePath, BuildBundle(launcher, serverName, rhinoMajor, version, icon));
      }
      catch (Exception ex) { return Fail(r, "Dwight could not write the Claude Desktop bundle: " + ex.Message); }

      if (removeEntry) RemoveConfigEntries(appData, localAppData, serverName, now, r);
      r.Ok = true;
      r.Message = "Claude Desktop opens an install window for Dwight by " + Author + ": press Install. Keep Rhino with Grasshopper open while you use Dwight's tools.";
      return r;
    }

    /// <summary>
    /// Connect, the extension way (Tharun, 18 Dec: "the better way is to just go and install the extension"). The bundle is written
    /// and, when something on this computer opens a <c>.mcpb</c> (<paramref name="bundleHandler"/>), opened in Desktop's install
    /// window. Otherwise (measured 14 Dec 2026: the Microsoft Store Desktop 19.9903 registers no handler, and Windows shows its
    /// "Select an app" list, which reads as success while Desktop gets nothing) the folder holding it is shown
    /// (<paramref name="reveal"/>) with the steps to install it from Desktop's own extension settings. No plain config entry is
    /// written any more; one an earlier Connect wrote is left as it is until the extension is in, so Desktop never loses Dwight
    /// (the 14 Dec gate), and <see cref="TidyAfterExtension"/> takes it out then.
    /// </summary>
    public static Result ConnectChoosing(byte[] launcher, byte[] icon, string appData, string localAppData, string serverName, int rhinoMajor,
                                         string version, DateTime now, bool bundleHandler, Func<string, bool> open, Func<string, bool> reveal = null)
    {
      var b = WriteBundle(launcher, icon, appData, localAppData, serverName, rhinoMajor, version, now, out var path, removeEntry: false);
      if (!b.Ok) return b;
      if (bundleHandler)
      {
        var opened = false;
        try { opened = open(path); } catch { opened = false; }
        if (opened) return b;
      }
      var shown = false;
      try { shown = reveal != null && reveal(path); } catch { shown = false; }
      b.Message = (shown ? "The folder with " + Path.GetFileName(path) + " is open. " : "Dwight's extension is at " + path + ". ") +
                  InstallSteps + " Keep Rhino with Grasshopper open while you use Dwight's tools.";
      return b;
    }

    /// <summary>How to install the bundle when nothing on this computer opens it: Desktop's own extension settings.</summary>
    public const string InstallSteps = "In Claude Desktop open Settings > Extensions > Advanced settings > Install Extension and pick Dwight.mcpb, " +
                                       "or drag the file onto the Extensions page, then press Install.";

    /// <summary>True when a Desktop config file has a plain <c>mcpServers</c> entry named <paramref name="serverName"/>.</summary>
    public static bool HasConfigEntry(string appData, string localAppData, string serverName)
    {
      foreach (var p in ConfigPaths(appData, localAppData))
      {
        try
        {
          if (!File.Exists(p)) continue;
          if ((JsonNode.Parse(File.ReadAllText(p, Encoding.UTF8), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
               as JsonObject)?["mcpServers"] is JsonObject s && s.ContainsKey(serverName)) return true;
        }
        catch { }
      }
      return false;
    }

    /// <summary>
    /// Once Desktop has the Dwight extension installed, take out a config-file entry of the same name, so Desktop never runs two
    /// (a backup is kept). Called when Grasshopper starts. True when an entry was taken out.
    /// </summary>
    public static bool TidyAfterExtension(string appData, string localAppData, string serverName, DateTime now)
    {
      try
      {
        if (!ExtensionInstalled(appData, localAppData, serverName)) return false;
        var r = new Result();
        RemoveConfigEntries(appData, localAppData, serverName, now, r);
        return r.Configs.Count > 0;
      }
      catch { return false; }
    }

    /// <summary>True when Windows has an application that opens <paramref name="extension"/> (not its "Select an app" list).</summary>
    public static bool HasFileHandler(string extension)
    {
      try
      {
        uint size = 0;
        // ASSOCF_INIT_IGNOREUNKNOWN (0x400): an extension with no handler fails instead of answering with the Open With dialog.
        var hr = AssocQueryString(0x400, 2 /* ASSOCSTR_EXECUTABLE */, extension, "open", null, ref size);
        return hr == 1 /* S_FALSE: size returned */ || hr == 0;
      }
      catch { return false; }
    }

    [System.Runtime.InteropServices.DllImport("shlwapi.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, int str, string assoc, string extra, StringBuilder outText, ref uint outSize);

    internal static void RemoveConfigEntries(string appData, string localAppData, string serverName, DateTime now, Result r)
    {
      foreach (var path in ConfigPaths(appData, localAppData))
      {
        try
        {
          if (!File.Exists(path)) continue;
          var existing = File.ReadAllText(path, Encoding.UTF8);
          var removed = RemoveEntry(existing, serverName);
          if (removed == null) continue;
          File.WriteAllText(path + ".before-dwight-" + now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".bak", existing, new UTF8Encoding(false));
          var tmp = path + ".dwight.tmp";
          File.WriteAllText(tmp, removed, new UTF8Encoding(false));
          File.Replace(tmp, path, null);
          r.Configs.Add(path);
        }
        catch { }
      }
    }

    /// <summary>The config text without <c>mcpServers[name]</c>; null when there is nothing to take out or the file is not readable JSON.</summary>
    public static string RemoveEntry(string existing, string serverName)
    {
      try
      {
        var root = JsonNode.Parse(existing, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject;
        if (!(root?["mcpServers"] is JsonObject servers) || !servers.ContainsKey(serverName)) return null;
        servers.Remove(serverName);
        return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
      }
      catch { return null; }
    }

    /// <summary>True when Desktop has an installed extension whose manifest names <paramref name="serverName"/>.</summary>
    public static bool ExtensionInstalled(string appData, string localAppData, string serverName)
    {
      foreach (var cfg in ConfigPaths(appData, localAppData))
      {
        var dir = Path.Combine(Path.GetDirectoryName(cfg), ExtensionsDir);
        try
        {
          if (!Directory.Exists(dir)) continue;
          foreach (var d in Directory.GetDirectories(dir))
          {
            var man = Path.Combine(d, "manifest.json");
            if (File.Exists(man) && (string)JsonNode.Parse(File.ReadAllText(man, Encoding.UTF8))?["name"] == serverName) return true;
          }
        }
        catch { }
      }
      return false;
    }

    public const string OfferFlag = "desktop-offer.json";

    /// <summary>
    /// The one-time offer: ask only when Claude Desktop is installed (its folder exists), no Desktop config already names
    /// <paramref name="serverName"/>, and the person has not been asked before (a flag file in Dwight's own folder).
    /// </summary>
    public static bool ShouldOffer(string appData, string localAppData, string serverName)
    {
      try
      {
        if (File.Exists(Path.Combine(appData, "Dwight", OfferFlag))) return false;
        var paths = ConfigPaths(appData, localAppData);
        if (!paths.Any(p => Directory.Exists(Path.GetDirectoryName(p)))) return false;   // Desktop is not installed
        if (ExtensionInstalled(appData, localAppData, serverName)) return false;
        foreach (var p in paths)
        {
          if (!File.Exists(p)) continue;
          if ((JsonNode.Parse(File.ReadAllText(p, Encoding.UTF8), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true })
               as JsonObject)?["mcpServers"] is JsonObject s && s.ContainsKey(serverName)) return false;
        }
        return true;
      }
      catch { return false; }
    }

    /// <summary>Remember that the person was asked, whatever they answered.</summary>
    public static void MarkOffered(string appData, string answer, DateTime now)
    {
      try
      {
        Directory.CreateDirectory(Path.Combine(appData, "Dwight"));
        File.WriteAllText(Path.Combine(appData, "Dwight", OfferFlag),
          new JsonObject { ["answer"] = answer, ["at"] = now.ToString("o", System.Globalization.CultureInfo.InvariantCulture) }.ToJsonString(),
          new UTF8Encoding(false));
      }
      catch { }
    }

    private static Result Fail(Result r, string message) { r.Ok = false; r.Message = message; return r; }
  }
}
